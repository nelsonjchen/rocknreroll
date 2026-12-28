using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using KatamariReroll.Data;
using UnityEngine;
using Object = UnityEngine.Object;

namespace KatamariReroll.Host.UsMode;

/// Scene-load-only, opt-in USA placement edits. Runs before any scene Awake.
public static class PlacementOverrides
{
    static readonly Lazy<bool> enabled = new(() => Platform.StandaloneSettings.UsLocalization);
    static readonly Lazy<Table> manifest = new(() => Table.Load(ManifestPath(), true));
    static string ManifestPath()
    {
        var import = Environment.GetEnvironmentVariable("KATAMARI_IMPORT") ??
            Path.GetFullPath(Path.Combine(Application.DataRoot, "../../imported/cs"));
        return Path.GetFullPath(Path.Combine(import, "../us/placements/manifest.json"));
    }

    public static void Apply(UnityLoader loader, LoadContext context)
    {
        // Do not inspect the preference, manifest or hierarchy for other scenes.
        if (context.File.Name is not ("BuildPlayer-m_08_ABCD" or "BuildPlayer-m_23_ABCD") || !enabled.Value) return;
        manifest.Value.Apply(context);
    }

    static readonly string[] fieldNames = {
        "u16MonoNameIdx", "u8LocPosType", "s8RandomLocGroupNo", "s16MonoMoveTypeNo",
        "s8MonoHitOnAreaNo", "u8MonoLinkActNo", "u8MonoExActTypeNo", "u8MonoIdNameNo",
        "s8MonoDispOffAreaNo", "u8VsMonoDropFlag", "s8MonoCommentNo", "s8MonoCommentGroupNo",
        "s8MonoTwinsNo", "u8MonoShakeOffFlag" };
    static readonly FieldInfo[] placementFields = fieldNames.Select(n => typeof(AttachableProp).GetField(n)).ToArray();
    static readonly int[] minimums = { 0, 0, -128, -32768, -128, 0, 0, 0, -128, 0, -128, -128, -128, 0 };
    static readonly int[] maximums = { 1717, 255, 127, 32767, 127, 255, 255, 255, 127, 255, 127, 127, 127, 255 };
    static bool Invalid(Exception e) => e is IOException or UnauthorizedAccessException or JsonException or
        InvalidOperationException or KeyNotFoundException or FormatException or OverflowException or ArgumentException;

    internal sealed record Edit(string Kind, string Key, long Target, long Prefab, int Area,
        int[] Fields, Vector3 Position, Quaternion Rotation, Vector3 Scale);
    internal sealed record Slot(int Area, int Index, string Key, string Parent);
    internal sealed record Bundle(string SourceHash, Edit[] Edits, Slot[] Order, int[] Counts);

    internal sealed class Table
    {
        readonly Dictionary<string, Bundle> bundles = new(StringComparer.Ordinal);
        readonly ConditionalWeakTable<LoadContext, object> applied = new();
        internal int Count => bundles.Count;

        internal static Table Load(string path, bool active)
        {
            var result = new Table();
            if (!active) return result; // No File.Exists, reads or path normalization.
            try
            {
                if (!File.Exists(path)) return result;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                Require(root.GetProperty("format_version").GetInt32() == 1 && root.GetProperty("coordinate_space").GetString() == "unity");
                foreach (var property in root.GetProperty("bundles").EnumerateObject())
                {
                    Require(property.Name is "m_08_abcd" or "m_23_abcd");
                    var b = property.Value;
                    var serialized = b.GetProperty("serialized").GetString();
                    Require(serialized == (property.Name == "m_08_abcd" ? "BuildPlayer-m_08_ABCD" : "BuildPlayer-m_23_ABCD"));
                    var hash = b.GetProperty("source_sha256").GetString();
                    Require(hash?.Length == 64 && hash.All(Uri.IsHexDigit));
                    var counts = b.GetProperty("us_counts").EnumerateArray().Select(v => v.GetInt32()).ToArray();
                    Require(counts.Length == 5 && counts.All(c => c >= 0 && c <= 10000));
                    var slots = b.GetProperty("order").EnumerateArray().Select(s => new Slot(
                        s.GetProperty("area").GetInt32(), s.GetProperty("index").GetInt32(),
                        s.GetProperty("key").GetString(), s.GetProperty("parent_key").GetString())).ToArray();
                    var keys = new HashSet<string>(StringComparer.Ordinal);
                    var indices = new int[5];
                    foreach (var s in slots)
                    {
                        Require(s.Area >= 0 && s.Area < 5 && s.Index == indices[s.Area]++ && !string.IsNullOrEmpty(s.Key) && keys.Add(s.Key));
                        Require(s.Key.StartsWith("us:", StringComparison.Ordinal) || long.TryParse(s.Key, out var id) && id > 0);
                    }
                    Require(counts.SequenceEqual(indices));
                    foreach (var s in slots) if (s.Parent != null) Require(s.Parent != s.Key && slots.Any(p => p.Area == s.Area && p.Key == s.Parent));
                    var edits = new List<Edit>();
                    var editKeys = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var e in b.GetProperty("edits").EnumerateArray())
                    {
                        var kind = e.GetProperty("kind").GetString(); var key = e.GetProperty("key").GetString();
                        Require(kind is "added" or "removed" or "prop_substitution" or "moved" or "flags_or_rotation" or "area_transfer");
                        Require(!string.IsNullOrEmpty(key) && editKeys.Add(key));
                        long target = 0, prefab = 0;
                        if (kind != "added")
                        {
                            var t = e.GetProperty("target");
                            Require(t.GetProperty("bundle").GetString() == property.Name);
                            target = long.Parse(t.GetProperty("component").GetString());
                            Require(target > 0 && key == target.ToString());
                        }
                        int area = -1; int[] values = null; Vector3 position = default, scale = default; Quaternion rotation = default;
                        if (kind != "removed")
                        {
                            Require(keys.Contains(key));
                            area = e.GetProperty("us").GetProperty("area").GetInt32();
                            Require(slots.Single(s => s.Key == key).Area == area);
                            var f = e.GetProperty("fields");
                            values = fieldNames.Select(n => f.GetProperty(n).GetInt32()).ToArray();
                            for (int i = 0; i < values.Length; i++) Require(values[i] >= minimums[i] && values[i] <= maximums[i]);
                            var t = e.GetProperty("transform"); position = Vector(t.GetProperty("position")); scale = Vector(t.GetProperty("scale"));
                            var q = t.GetProperty("rotation"); Require(q.GetArrayLength() == 4);
                            var qa = q.EnumerateArray().Select(v => v.GetSingle()).ToArray();
                            Require(qa.All(float.IsFinite) && Math.Abs(qa.Sum(v => v*v) - 1) < .001);
                            rotation = new Quaternion(qa[0], qa[1], qa[2], qa[3]);
                            if (kind is "added" or "prop_substitution")
                            {
                                var p = e.GetProperty("prefab");
                                Require(p.GetProperty("bundle").GetString() == property.Name && p.GetProperty("serialized").GetString() == serialized && p.GetProperty("source_sha256").GetString() == hash);
                                prefab = long.Parse(p.GetProperty("component").GetString()); Require(prefab > 0);
                            }
                        }
                        else Require(!keys.Contains(key));
                        edits.Add(new Edit(kind, key, target, prefab, area, values, position, rotation, scale));
                    }
                    foreach (var s in slots.Where(s => s.Key.StartsWith("us:", StringComparison.Ordinal))) Require(edits.Any(e => e.Key == s.Key && e.Kind == "added"));
                    // Refuse cyclic parent chains before touching a scene.
                    var parents = slots.ToDictionary(s => s.Key, s => s.Parent);
                    foreach (var s in slots)
                    {
                        var seen = new HashSet<string>(); var p = s.Key;
                        while (p != null) { Require(seen.Add(p)); p = parents[p]; }
                    }
                    result.bundles.Add(serialized, new Bundle(hash, edits.ToArray(), slots, counts));
                }
                return result;
            }
            catch (Exception e) when (Invalid(e))
            {
                Debug.LogWarning($"US placement manifest unavailable: {e.Message}");
                return new Table();
            }
        }

        internal bool Apply(LoadContext context)
        {
            if (!bundles.TryGetValue(context.File.Name, out var bundle) || applied.TryGetValue(context, out _)) return false;
            // Validate every object/template/root before constructing or destroying anything.
            try
            {
                var source = Path.Combine(context.File.Directory, context.File.Name + ".json.zst");
                using (var stream = File.OpenRead(source))
                    Require(string.Equals(Convert.ToHexString(SHA256.HashData(stream)), bundle.SourceHash, StringComparison.OrdinalIgnoreCase));
                AttachableProp Prop(long id) { Require(context.Objects.TryGetValue(id, out var value) && value is AttachableProp); return (AttachableProp)value; }
                var roots = context.Objects.Values.OfType<PropMaterialController>().ToDictionary(p => p.areaNo, p => p.transform);
                var props = new Dictionary<string, AttachableProp>(StringComparer.Ordinal);
                foreach (var slot in bundle.Order.Where(s => !s.Key.StartsWith("us:", StringComparison.Ordinal)))
                {
                    var prop = Prop(long.Parse(slot.Key));
                    Require(!prop.isReserve && roots.TryGetValue(slot.Area, out var root) && prop.transform.parent == root);
                    props.Add(slot.Key, prop);
                }
                foreach (var edit in bundle.Edits)
                {
                    if (edit.Target != 0) Require(!Prop(edit.Target).isReserve);
                    if (edit.Prefab != 0)
                    {
                        var template = Prop(edit.Prefab);
                        Require(template.u16MonoNameIdx == edit.Fields[0] && !template.isReserve && template.GetComponentsInChildren<AttachableProp>(true).Length == 1 && template.GetComponent<RandomPlacement>() == null);
                    }
                    if (edit.Kind != "removed") Require(roots.ContainsKey(edit.Area));
                }
                ApplyValidated(context, bundle, roots, props, Prop);
                applied.Add(context, new object());
                return true;
            }
            catch (Exception e) when (Invalid(e))
            {
                Debug.LogWarning($"US placements skipped for {context.File.Name}: {e.Message}");
                return false;
            }
        }

        static void ApplyValidated(LoadContext context, Bundle bundle, Dictionary<int, Transform> roots,
            Dictionary<string, AttachableProp> props, Func<long, AttachableProp> sourceProp)
        {
            // Freeze templates first: a source may itself be removed/substituted.
            var clones = new Dictionary<string, GameObject>();
            try
            {
                foreach (var e in bundle.Edits.Where(e => e.Prefab != 0)) clones.Add(e.Key, CloneRaw(sourceProp(e.Prefab).gameObject));
            }
            catch { foreach (var clone in clones.Values) Object.DestroyImmediate(clone); throw; }
            foreach (var e in bundle.Edits)
            {
                if (e.Kind == "removed") { Object.DestroyImmediate(sourceProp(e.Target).gameObject); continue; }
                AttachableProp prop;
                if (e.Prefab != 0)
                {
                    var clone = clones[e.Key]; prop = clone.GetComponent<AttachableProp>();
                    if (e.Kind == "prop_substitution")
                    {
                        var original = sourceProp(e.Target);
                        clone.transform.SetParentRaw(original.transform.parent);
                        clone.transform.SetSiblingIndex(original.transform.GetSiblingIndex());
                        clone.SetActiveSelfRaw(original.gameObject.activeSelf);
                        // Keep original logical root/component identities for source consumers.
                        foreach (var id in context.Objects.Keys.ToArray())
                        {
                            var value = context.Objects[id];
                            if (ReferenceEquals(value, original)) context.Objects[id] = prop;
                            else if (ReferenceEquals(value, original.gameObject)) context.Objects[id] = clone;
                            else if (ReferenceEquals(value, original.transform)) context.Objects[id] = clone.transform;
                        }
                        Object.DestroyImmediate(original.gameObject);
                    }
                    else { clone.transform.SetParentRaw(roots[e.Area]); clone.SetActiveSelfRaw(true); }
                    props[e.Key] = prop;
                    prop.monoControlIndex = -1; prop.parentPropID = -1; prop.parentProp = null;
                    prop.isSetup = false; prop.isReserve = false;
                }
                else prop = props[e.Key];
                if (e.Kind == "area_transfer") prop.transform.SetParentRaw(roots[e.Area]);
                prop.transform.position = e.Position; prop.transform.rotation = e.Rotation; prop.transform.localScale = e.Scale;
                for (int i = 0; i < placementFields.Length; i++) placementFields[i].SetValue(prop, Convert.ChangeType(e.Fields[i], placementFields[i].FieldType));
            }
            // Insert additions at surviving USA anchors. Existing source slots,
            // including reserves and nested random helpers, retain relative order.
            // The recovered native sort intentionally has unstable equal-key ties.
            var added = bundle.Edits.Where(e => e.Kind == "added").Select(e => e.Key).ToHashSet();
            foreach (var group in bundle.Order.GroupBy(s => s.Area))
            {
                var slots = group.ToArray();
                for (int i = 0; i < slots.Length; i++)
                {
                    if (!added.Contains(slots[i].Key)) continue;
                    var next = slots.Skip(i + 1).FirstOrDefault(s => !added.Contains(s.Key));
                    var t = props[slots[i].Key].transform;
                    if (next != null) t.SetSiblingIndex(props[next.Key].transform.GetSiblingIndex());
                    else if (i > 0) t.SetSiblingIndex(props[slots[i-1].Key].transform.GetSiblingIndex() + 1);
                }
            }
            foreach (var slot in bundle.Order)
            {
                var prop = props[slot.Key]; prop.parentProp = slot.Parent == null ? null : props[slot.Parent];
                prop.parentPropID = -1;
            }
        }
    }

    static Vector3 Vector(JsonElement a)
    {
        Require(a.GetArrayLength() == 3);
        var v = new Vector3(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle());
        Require(float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z)); return v;
    }
    static void Require(bool value) { if (!value) throw new FormatException("Invalid placement contract"); }

    // Instantiate activates immediately; scene-import clones must wait for normal Awake.
    internal static GameObject CloneRaw(GameObject source)
    {
        var map = new Dictionary<Object, Object>(ReferenceEqualityComparer.Instance);
        GameObject Structure(GameObject original, Transform parent)
        {
            var clone = new GameObject(original.name, original.transform is RectTransform, false) { layer = original.layer, tag = original.tag, isStatic = original.isStatic };
            clone.SetActiveSelfRaw(original.activeSelf); map.Add(original, clone); map.Add(original.transform, clone.transform);
            clone.transform.localPosition = original.transform.localPosition; clone.transform.localRotation = original.transform.localRotation; clone.transform.localScale = original.transform.localScale;
            clone.transform.SetParentRaw(parent);
            foreach (var component in original.components)
            {
                if (component is Transform || component.destroyed) continue;
                var copy = (Component)Activator.CreateInstance(component.GetType(), true); clone.AttachComponent(copy); map.Add(component, copy);
                if (component is Behaviour b) ((Behaviour)copy).SetEnabledRaw(b.enabled);
            }
            foreach (var child in original.transform.children) Structure(child.gameObject, clone.transform);
            return clone;
        }
        var result = Structure(source, null);
        foreach (var pair in map)
            if (pair.Key is Component from && pair.Value is Component to && from is not Transform) ObjectCloner.CopyFields(from, to, map);
        return result;
    }
}
