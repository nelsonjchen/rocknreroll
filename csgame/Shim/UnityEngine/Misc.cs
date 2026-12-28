// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;

namespace UnityEngine
{
    public interface ISerializationCallbackReceiver
    {
        void OnBeforeSerialize();
        void OnAfterDeserialize();
    }

    /// Asset lookup provided by the host: Resources paths and bundles map to
    /// dumped retail objects.
    public interface IAssetSource
    {
        Object LoadResource(string path, Type type);
        Object[] LoadAllResources(string path, Type type);
        AssetBundle LoadBundle(string path);
        Object LoadFromBundle(AssetBundle bundle, string name, Type type);
        Object[] LoadAllFromBundle(AssetBundle bundle, Type type);
        string[] BundleAssetNames(AssetBundle bundle);
        string[] BundleScenePaths(AssetBundle bundle);
        void UnloadBundle(AssetBundle bundle, bool unloadAllLoadedObjects);
        void UnloadUnusedAssets() { }
    }

    public sealed class ResourceRequest : AsyncOperation
    {
        public Object asset { get; internal set; }
    }

    public static class Resources
    {
        public static IAssetSource source;

        public static T Load<T>(string path) where T : Object => (T)Load(path, typeof(T));
        public static Object Load(string path) => Load(path, typeof(Object));
        public static Object Load(string path, Type systemTypeInstance) => source?.LoadResource(path, systemTypeInstance);

        public static T[] LoadAll<T>(string path) where T : Object
        {
            var all = LoadAll(path, typeof(T));
            var typed = new T[all.Length];
            for (var i = 0; i < all.Length; i++) typed[i] = (T)all[i];
            return typed;
        }

        public static Object[] LoadAll(string path) => LoadAll(path, typeof(Object));
        public static Object[] LoadAll(string path, Type systemTypeInstance) => source?.LoadAllResources(path, systemTypeInstance) ?? Array.Empty<Object>();

        public static ResourceRequest LoadAsync(string path) => LoadAsync(path, typeof(Object));
        public static ResourceRequest LoadAsync<T>(string path) where T : Object => LoadAsync(path, typeof(T));

        public static ResourceRequest LoadAsync(string path, Type type)
        {
            var request = new ResourceRequest { asset = Load(path, type) };
            request.Complete();
            return request;
        }

        public static AsyncOperation UnloadUnusedAssets()
        {
            source?.UnloadUnusedAssets();
            var op = new AsyncOperation();
            op.Complete();
            return op;
        }

        public static void UnloadAsset(Object assetToUnload) { }
    }

    public sealed class AssetBundleRequest : AsyncOperation
    {
        public Object asset { get; internal set; }
        public Object[] allAssets { get; internal set; } = Array.Empty<Object>();
    }

    public sealed class AssetBundleCreateRequest : AsyncOperation
    {
        public AssetBundle assetBundle { get; internal set; }
    }

    public sealed class AssetBundle : Object
    {
        static readonly List<AssetBundle> loaded = new();

        public string path { get; internal set; }
        public bool isStreamedSceneAssetBundle => GetAllScenePaths().Length > 0;

        public static AssetBundle LoadFromFile(string path) => LoadFromFile(path, 0, 0);
        public static AssetBundle LoadFromFile(string path, uint crc) => LoadFromFile(path, crc, 0);

        public static AssetBundle LoadFromFile(string path, uint crc, ulong offset)
        {
            var bundle = Resources.source?.LoadBundle(path);
            if (bundle != null && !loaded.Contains(bundle)) loaded.Add(bundle);
            return bundle;
        }

        public static AssetBundleCreateRequest LoadFromFileAsync(string path) => LoadFromFileAsync(path, 0, 0);
        public static AssetBundleCreateRequest LoadFromFileAsync(string path, uint crc) => LoadFromFileAsync(path, crc, 0);

        public static AssetBundleCreateRequest LoadFromFileAsync(string path, uint crc, ulong offset)
        {
            var request = new AssetBundleCreateRequest { assetBundle = LoadFromFile(path, crc, offset) };
            request.Complete();
            return request;
        }

        public static AssetBundle[] GetAllLoadedAssetBundles() => loaded.ToArray();

        public static void UnloadAllAssetBundles(bool unloadAllObjects)
        {
            foreach (var bundle in loaded.ToArray()) bundle.Unload(unloadAllObjects);
        }

        public T LoadAsset<T>(string name) where T : Object => (T)LoadAsset(name, typeof(T));
        public Object LoadAsset(string name) => LoadAsset(name, typeof(Object));
        public Object LoadAsset(string name, Type type) => Resources.source?.LoadFromBundle(this, name, type);

        public AssetBundleRequest LoadAssetAsync<T>(string name) where T : Object => LoadAssetAsync(name, typeof(T));
        public AssetBundleRequest LoadAssetAsync(string name) => LoadAssetAsync(name, typeof(Object));

        public AssetBundleRequest LoadAssetAsync(string name, Type type)
        {
            var asset = LoadAsset(name, type);
            var request = new AssetBundleRequest { asset = asset, allAssets = asset != null ? new[] { asset } : Array.Empty<Object>() };
            request.Complete();
            return request;
        }

        public T[] LoadAllAssets<T>() where T : Object
        {
            var all = LoadAllAssets(typeof(T));
            var typed = new T[all.Length];
            for (var i = 0; i < all.Length; i++) typed[i] = (T)all[i];
            return typed;
        }

        public Object[] LoadAllAssets() => LoadAllAssets(typeof(Object));
        public Object[] LoadAllAssets(Type type) => Resources.source?.LoadAllFromBundle(this, type) ?? Array.Empty<Object>();

        public AssetBundleRequest LoadAllAssetsAsync()
        {
            var request = new AssetBundleRequest { allAssets = LoadAllAssets() };
            request.Complete();
            return request;
        }

        public bool Contains(string name) => Array.Exists(GetAllAssetNames(), n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase) || Path.GetFileNameWithoutExtension(n).Equals(name, StringComparison.OrdinalIgnoreCase));
        public string[] GetAllAssetNames() => Resources.source?.BundleAssetNames(this) ?? Array.Empty<string>();
        public string[] GetAllScenePaths() => Resources.source?.BundleScenePaths(this) ?? Array.Empty<string>();

        public void Unload(bool unloadAllLoadedObjects)
        {
            loaded.Remove(this);
            Resources.source?.UnloadBundle(this, unloadAllLoadedObjects);
            // Unity destroys the bundle object, so held references compare equal to null.
            destroyed = true;
        }
    }

    /// PlayerPrefs persisted as JSON in the user directory.
    public static class PlayerPrefs
    {
        static Dictionary<string, object> values;
        static string FilePath => Path.Combine(Application.persistentDataPath, "playerprefs.json");

        static Dictionary<string, object> Values
        {
            get
            {
                if (values != null) return values;
                values = new Dictionary<string, object>();
                try
                {
                    if (File.Exists(FilePath))
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(FilePath));
                        foreach (var p in doc.RootElement.EnumerateObject())
                        {
                            values[p.Name] = p.Value.ValueKind switch
                            {
                                System.Text.Json.JsonValueKind.String => p.Value.GetString(),
                                System.Text.Json.JsonValueKind.Number when p.Value.TryGetInt32(out var i) && !p.Value.GetRawText().Contains('.') => i,
                                _ => (object)p.Value.GetSingle(),
                            };
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"PlayerPrefs unreadable, starting empty: {e.Message}");
                }
                return values;
            }
        }

        public static void SetInt(string key, int value) => Values[key] = value;
        public static void SetFloat(string key, float value) => Values[key] = value;
        public static void SetString(string key, string value) => Values[key] = value;
        public static int GetInt(string key, int defaultValue = 0) => Values.TryGetValue(key, out var v) && v is int i ? i : defaultValue;
        public static float GetFloat(string key, float defaultValue = 0f) => Values.TryGetValue(key, out var v) ? v switch { float f => f, int i => i, _ => defaultValue } : defaultValue;
        public static string GetString(string key, string defaultValue = "") => Values.TryGetValue(key, out var v) && v is string s ? s : defaultValue;
        public static bool HasKey(string key) => Values.ContainsKey(key);
        public static void DeleteKey(string key) => Values.Remove(key);
        public static void DeleteAll() => Values.Clear();

        public static void Save()
        {
            Directory.CreateDirectory(Application.persistentDataPath);
            File.WriteAllText(FilePath, System.Text.Json.JsonSerializer.Serialize(Values));
        }
    }

    /// JsonUtility semantics: serialized fields only, Unity's field rules.
    public static class JsonUtility
    {
        public static string ToJson(object obj) => ToJson(obj, false);
        public static string ToJson(object obj, bool prettyPrint) => obj == null ? "" : JsonFields.Write(obj, prettyPrint);
        public static T FromJson<T>(string json) => (T)FromJson(json, typeof(T));

        public static object FromJson(string json, Type type)
        {
            var instance = Activator.CreateInstance(type, true);
            FromJsonOverwrite(json, instance);
            return instance;
        }

        public static void FromJsonOverwrite(string json, object objectToOverwrite)
        {
            if (string.IsNullOrEmpty(json)) return;
            // Unity's native JSON reader accepts NUL-terminated strings. Retail
            // system saves decrypt to a zero-padded UTF-8 buffer.
            using var doc = System.Text.Json.JsonDocument.Parse(json.TrimEnd('\0'));
            JsonFields.Read(doc.RootElement, objectToOverwrite);
        }
    }

    static class JsonFields
    {
        public static string Write(object obj, bool pretty)
        {
            using var stream = new MemoryStream();
            using (var writer = new System.Text.Json.Utf8JsonWriter(stream, new System.Text.Json.JsonWriterOptions { Indented = pretty }))
                WriteObject(writer, obj);
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }

        static void WriteObject(System.Text.Json.Utf8JsonWriter w, object obj)
        {
            // Unity 2018 invokes serialization callbacks on classes, including inline objects.
            if (obj is ISerializationCallbackReceiver receiver && obj is not ValueType) receiver.OnBeforeSerialize();
            w.WriteStartObject();
            foreach (var f in SerializedLayout.For(obj.GetType()).fields)
            {
                w.WritePropertyName(f.Name);
                WriteValue(w, f.GetValue(obj), f.FieldType);
            }
            w.WriteEndObject();
        }

        static void WriteValue(System.Text.Json.Utf8JsonWriter w, object value, Type type)
        {
            switch (value)
            {
                case null when type == typeof(string): w.WriteStringValue(""); return;
                case null when type.IsArray || type.IsGenericType: w.WriteStartArray(); w.WriteEndArray(); return;
                case null: w.WriteStartObject(); w.WriteEndObject(); return;
                case string s: w.WriteStringValue(s); return;
                case bool b: w.WriteBooleanValue(b); return;
                case float f: w.WriteNumberValue(f); return;
                case double d: w.WriteNumberValue(d); return;
                case Enum e: w.WriteNumberValue(Convert.ToInt64(e)); return;
                case Object o: w.WriteStartObject(); w.WriteNumber("instanceID", o.GetInstanceID()); w.WriteEndObject(); return;
                case System.Collections.IList list:
                {
                    var element = type.IsArray ? type.GetElementType() : type.GetGenericArguments()[0];
                    w.WriteStartArray();
                    foreach (var item in list) WriteValue(w, item, element);
                    w.WriteEndArray();
                    return;
                }
            }
            if (type.IsPrimitive) { w.WriteNumberValue(Convert.ToDecimal(value)); return; }
            WriteObject(w, value);
        }

        public static void Read(System.Text.Json.JsonElement json, object target)
        {
            if (json.ValueKind != System.Text.Json.JsonValueKind.Object) return;
            foreach (var f in SerializedLayout.For(target.GetType()).fields)
            {
                if (!json.TryGetProperty(f.Name, out var element)) continue;
                var current = f.GetValue(target);
                f.SetValue(target, ReadValue(element, f.FieldType, current));
            }
            if (target is ISerializationCallbackReceiver receiver && target is not ValueType) receiver.OnAfterDeserialize();
        }

        static object ReadValue(System.Text.Json.JsonElement e, Type type, object current)
        {
            if (type == typeof(string)) return e.ValueKind == System.Text.Json.JsonValueKind.String ? e.GetString() : current;
            if (type == typeof(bool)) return e.ValueKind == System.Text.Json.JsonValueKind.True;
            if (type.IsEnum) return Enum.ToObject(type, e.GetInt64());
            if (type.IsPrimitive) return Convert.ChangeType(e.GetDouble(), type);
            if (typeof(Object).IsAssignableFrom(type)) return current;
            if (type.IsArray || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>)))
            {
                var element = type.IsArray ? type.GetElementType() : type.GetGenericArguments()[0];
                var items = new List<object>();
                foreach (var item in e.EnumerateArray()) items.Add(ReadValue(item, element, element.IsValueType ? Activator.CreateInstance(element) : null));
                if (type.IsArray)
                {
                    var array = Array.CreateInstance(element, items.Count);
                    for (var i = 0; i < items.Count; i++) array.SetValue(items[i], i);
                    return array;
                }
                var list = (System.Collections.IList)Activator.CreateInstance(type);
                foreach (var item in items) list.Add(item);
                return list;
            }
            var instance = current ?? Activator.CreateInstance(type, true);
            Read(e, instance);
            return instance;
        }
    }

    public static class Gizmos
    {
        public static Color color { get; set; } = Color.white;
        public static Matrix4x4 matrix { get; set; } = Matrix4x4.identity;
        public static void DrawLine(Vector3 from, Vector3 to) { }
        public static void DrawWireSphere(Vector3 center, float radius) { }
        public static void DrawSphere(Vector3 center, float radius) { }
        public static void DrawWireCube(Vector3 center, Vector3 size) { }
        public static void DrawCube(Vector3 center, Vector3 size) { }
        public static void DrawRay(Vector3 from, Vector3 direction) { }
    }

    [Serializable]
    public class RectOffset
    {
        [SerializeField] int m_Left, m_Right, m_Top, m_Bottom;
        public int left { get => m_Left; set => m_Left = value; }
        public int right { get => m_Right; set => m_Right = value; }
        public int top { get => m_Top; set => m_Top = value; }
        public int bottom { get => m_Bottom; set => m_Bottom = value; }
        public RectOffset() { }
        public RectOffset(int left, int right, int top, int bottom) { this.left = left; this.right = right; this.top = top; this.bottom = bottom; }
        public int horizontal => left + right;
        public int vertical => top + bottom;
    }

    public enum TextAnchor { UpperLeft, UpperCenter, UpperRight, MiddleLeft, MiddleCenter, MiddleRight, LowerLeft, LowerCenter, LowerRight }

    public class GUIContent
    {
        public string text { get; set; }
        public Texture image { get; set; }
        public string tooltip { get; set; }
        public GUIContent() { }
        public GUIContent(string text) { this.text = text; }
        public GUIContent(Texture image) { this.image = image; }
        public static GUIContent none => new();
    }

    public sealed class GUIStyleState
    {
        public Color textColor { get; set; } = Color.black;
        public Texture2D background { get; set; }
    }

    public sealed class GUIStyle
    {
        public GUIStyle() { }
        public GUIStyle(GUIStyle other) { fontSize = other.fontSize; alignment = other.alignment; }
        public int fontSize { get; set; }
        public FontStyle fontStyle { get; set; }
        public TextAnchor alignment { get; set; }
        public bool wordWrap { get; set; }
        public bool richText { get; set; }
        public Font font { get; set; }
        public GUIStyleState normal { get; set; } = new();
        public RectOffset padding { get; set; } = new();
        public RectOffset margin { get; set; } = new();
        public float lineHeight => fontSize > 0 ? fontSize * 1.15f : 16f;
        public static GUIStyle none => new();
    }

    public sealed class GUISkin : ScriptableObject
    {
        public GUIStyle label { get; set; } = new();
        public GUIStyle box { get; set; } = new();
        public GUIStyle button { get; set; } = new();
        public GUIStyle textField { get; set; } = new();
        public Font font { get; set; }
        public GUIStyle GetStyle(string styleName) => styleName switch { "box" => box, "button" => button, "textfield" => textField, _ => label };
    }

    // Immediate-mode GUI is debug-only in Reroll; draws nothing in release.
    public static class GUI
    {
        public static Color color { get; set; } = Color.white;
        public static Color backgroundColor { get; set; } = Color.white;
        public static Color contentColor { get; set; } = Color.white;
        public static bool enabled { get; set; } = true;
        public static int depth { get; set; }
        public static GUISkin skin { get; set; } = ScriptableObject.CreateInstance<GUISkin>();
        public static Matrix4x4 matrix { get; set; } = Matrix4x4.identity;
        public static void Label(Rect position, string text) { }
        public static void Label(Rect position, string text, GUIStyle style) { }
        public static void Label(Rect position, GUIContent content) { }
        public static void Label(Rect position, GUIContent content, GUIStyle style) { }
        public static void Box(Rect position, string text) { }
        public static void Box(Rect position, string text, GUIStyle style) { }
        public static void Box(Rect position, GUIContent content) { }
        public static bool Button(Rect position, string text) => false;
        public static bool Button(Rect position, string text, GUIStyle style) => false;
        public static void DrawTexture(Rect position, Texture image) { }
        public static void DrawTexture(Rect position, Texture image, ScaleMode scaleMode) { }
        public static void DrawTexture(Rect position, Texture image, ScaleMode scaleMode, bool alphaBlend) { }
        public static string TextField(Rect position, string text) => text;
        public static bool Toggle(Rect position, bool value, string text) => value;
        public static float HorizontalSlider(Rect position, float value, float leftValue, float rightValue) => value;
    }

    public enum ScaleMode { StretchToFill, ScaleAndCrop, ScaleToFit }

    public sealed class GUILayoutOption { }

    public static class GUILayout
    {
        public static void BeginArea(Rect screenRect) { }
        public static void BeginArea(Rect screenRect, GUIStyle style) { }
        public static void EndArea() { }
        public static void BeginHorizontal(params GUILayoutOption[] options) { }
        public static void EndHorizontal() { }
        public static void BeginVertical(params GUILayoutOption[] options) { }
        public static void EndVertical() { }
        public static void Label(string text, params GUILayoutOption[] options) { }
        public static void Label(string text, GUIStyle style, params GUILayoutOption[] options) { }
        public static bool Button(string text, params GUILayoutOption[] options) => false;
        public static void Space(float pixels) { }
        public static GUILayoutOption Width(float width) => new();
        public static GUILayoutOption Height(float height) => new();
    }

    public static class GUIUtility
    {
        public static int hotControl { get; set; }
        public static int keyboardControl { get; set; }
        public static Vector2 GUIToScreenPoint(Vector2 guiPoint) => guiPoint;
        public static Vector2 ScreenToGUIPoint(Vector2 screenPoint) => screenPoint;
    }

    public sealed class Event
    {
        public static Event current { get; set; }
        public KeyCode keyCode { get; set; }
        public EventType type { get; set; }
        public char character { get; set; }
        public bool isKey => type is EventType.KeyDown or EventType.KeyUp;
        public bool isMouse => type is EventType.MouseDown or EventType.MouseUp or EventType.MouseDrag;
        public Vector2 mousePosition { get; set; }
        public bool shift { get; set; }
        public bool control { get; set; }
        public bool alt { get; set; }
        public void Use() { }
    }

    public enum EventType { MouseDown = 0, MouseUp = 1, MouseMove = 2, MouseDrag = 3, KeyDown = 4, KeyUp = 5, ScrollWheel = 6, Repaint = 7, Layout = 8, Used = 12 }
}

namespace UnityEngine.Profiling
{
    public static class Profiler
    {
        public static void BeginSample(string name) { }
        public static void BeginSample(string name, Object targetObject) { }
        public static void EndSample() { }
        public static long GetTotalAllocatedMemoryLong() => GC.GetTotalMemory(false);
        public static long GetMonoUsedSizeLong() => GC.GetTotalMemory(false);
    }
}
