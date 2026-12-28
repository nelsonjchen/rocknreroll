using System;
using System.Collections.Generic;
using System.Text.Json;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace KatamariReroll.Data;

/// Where objects of one serialized file live while they are being built.
/// Scene files get a fresh context per load (Unity re-instantiates scene
/// objects every time); asset files share one cached context.
public sealed class LoadContext
{
    SerializedFileData file;
    readonly DumpStore store;
    readonly string fileName;
    public SerializedFileData File => file ??= store.Load(fileName);
    public readonly Dictionary<long, Object> Objects = new();
    public readonly bool IsScene;
    public Scene Scene;

    public LoadContext(SerializedFileData file, bool isScene, DumpStore store = null)
    {
        this.file = file;
        this.store = store;
        fileName = file.Name;
        IsScene = isScene;
    }

    // Asset identity lives in Objects. The source index can be reread if a
    // different scene subsequently requests an object we have never built.
    internal void ReleaseSource() => file = null;

    // Assets handed back by Release that something may still use: found again
    // here while they live, so an asset never exists twice.
    Dictionary<long, WeakReference<Object>> released;

    /// The object already built for `pathId`, if there is one.
    public bool TryGet(long pathId, out Object built)
    {
        if (Objects.TryGetValue(pathId, out built)) return true;
        if (released == null || !released.Remove(pathId, out var weak) || !weak.TryGetTarget(out built)) return false;
        Objects[pathId] = built;
        return true;
    }

    /// Every object built here that is still alive.
    public IEnumerable<KeyValuePair<long, Object>> Living()
    {
        foreach (var pair in Objects) yield return pair;
        if (released == null) yield break;
        foreach (var pair in released)
            if (pair.Value.TryGetTarget(out var built)) yield return KeyValuePair.Create(pair.Key, built);
    }

    /// Keeps the built assets only as long as something else does, as Unity's
    /// unused-assets sweep does. The next request builds a dropped one again.
    internal void Release()
    {
        var kept = new Dictionary<long, WeakReference<Object>>();
        foreach (var pair in Living()) kept[pair.Key] = new WeakReference<Object>(pair.Value);
        released = kept;
        Objects.Clear();
        Objects.TrimExcess();
    }
}

/// Builds shim objects from dumped type trees: GameObject hierarchies with
/// their components, assets, and ScriptableObjects. References resolve
/// lazily so loading one prefab only builds what it reaches.
public sealed partial class UnityLoader
{
    public readonly DumpStore Store;
    public readonly FieldReader Fields;
    readonly Dictionary<string, LoadContext> assetContexts = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Type> scriptTypes = new();
    readonly HashSet<string> reportedMissing = new();
    List<(Object target, JsonElement data, LoadContext context)> pendingFill = new();
    int fillDepth;

    /// Builtin tag ids; custom tags start at 20000 in TagManager order.
    readonly Dictionary<int, string> tags = new()
    {
        [0] = "Untagged", [1] = "Respawn", [2] = "Finish", [3] = "EditorOnly", [5] = "MainCamera", [6] = "Player", [7] = "GameController",
    };

    public UnityLoader(DumpStore store)
    {
        Store = store;
        Fields = new FieldReader(this);
    }

    public void SetCustomTags(IReadOnlyList<string> customTags)
    {
        for (var i = 0; i < customTags.Count; i++) tags[20000 + i] = customTags[i];
    }

    public LoadContext AssetContext(string serializedName)
    {
        if (assetContexts.TryGetValue(serializedName, out var context)) return context;
        var file = Store.Load(serializedName);
        if (file == null) return null;
        context = new LoadContext(file, false, Store);
        assetContexts[serializedName] = context;
        return context;
    }

    readonly HashSet<(string File, long Id)> cachedFonts = new();
    // Textures and Unity fonts already built from shared files: the read-ahead
    // worker must not read them a second time, or decode and upload the large ones.
    readonly HashSet<(string File, long Id)> cachedPictures = new();
    internal void CopyCachedFonts(PreparedFonts fonts)
    {
        fonts.AlreadyLoaded.UnionWith(cachedFonts);
        fonts.AlreadyLoaded.UnionWith(cachedPictures);
    }

    /// Lets go of the assets built from the files `unused` names
    /// (LoadContext.Release).
    internal void ReleaseAssets(Predicate<string> unused)
    {
        foreach (var pair in assetContexts)
            if (unused(pair.Key)) pair.Value.Release();
        cachedFonts.RemoveWhere(key => unused(key.File));
        cachedPictures.RemoveWhere(key => unused(key.File));
    }

    internal int ReleaseSource(string name)
    {
        if (assetContexts.TryGetValue(name, out var context)) context.ReleaseSource();
        return Store.ReleaseIndex(name);
    }

    static (int fileId, long pathId) PPtr(JsonElement e) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty("m_PathID", out var path)
            ? (e.GetProperty("m_FileID").GetInt32(), path.GetInt64())
            : (0, 0L);

    /// Resolve a PPtr seen inside `context`'s file.
    public Object Resolve(LoadContext context, JsonElement pptr)
    {
        var (fileId, pathId) = PPtr(pptr);
        if (pathId == 0) return null;
        if (fileId == 0) return Get(context, pathId);
        var target = Store.Target(context.File, fileId);
        if (target == null) return null;
        var other = AssetContext(target);
        return other == null ? null : Get(other, pathId);
    }

    public Object Get(LoadContext context, long pathId)
    {
        if (context.TryGet(pathId, out var existing)) return existing;
        if (!context.File.RuntimeObjects.TryGetValue(pathId, out var record)) return null;
        var type = SerializedFileData.Type(record);
        var data = SerializedFileData.Data(record);
        switch (type)
        {
            case "GameObject":
                BuildHierarchyOf(context, pathId);
                return context.TryGet(pathId, out existing) ? existing : null;
            case "Transform":
            case "RectTransform":
                return Get(context, PPtr(data.GetProperty("m_GameObject")).pathId) is GameObject owner ? owner.transform : null;
        }
        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("m_GameObject", out var ownerRef) && PPtr(ownerRef).pathId != 0)
        {
            BuildHierarchyOf(context, PPtr(ownerRef).pathId);
            return context.TryGet(pathId, out existing) ? existing : null;
        }
        return LoadAsset(context, pathId, record, type, data);
    }

    // ---------------------------------------------------------------- hierarchies

    long RootTransformOf(LoadContext context, long gameObjectId)
    {
        var transformId = TransformOf(context, gameObjectId);
        while (true)
        {
            var data = SerializedFileData.Data(context.File.RuntimeObjects[transformId]);
            var father = PPtr(data.GetProperty("m_Father")).pathId;
            if (father == 0) return transformId;
            transformId = father;
        }
    }

    long TransformOf(LoadContext context, long gameObjectId)
    {
        var data = SerializedFileData.Data(context.File.RuntimeObjects[gameObjectId]);
        foreach (var c in data.GetProperty("m_Component").EnumerateArray())
        {
            var id = PPtr(c.GetProperty("component")).pathId;
            if (context.File.RuntimeObjects.TryGetValue(id, out var record) && SerializedFileData.Type(record) is "Transform" or "RectTransform") return id;
        }
        throw new InvalidOperationException($"GameObject {gameObjectId} in {context.File.Name} has no Transform");
    }

    void BuildHierarchyOf(LoadContext context, long gameObjectId)
    {
        if (context.TryGet(gameObjectId, out _)) return;
        var root = RootTransformOf(context, gameObjectId);
        BuildHierarchy(context, root, null);
        FlushFill();
    }

    /// Creates the GameObject tree under `transformId` (structure only) and
    /// queues field filling; prefab hierarchies stay out of every scene.
    internal GameObject BuildHierarchy(LoadContext context, long transformId, Transform parent)
    {
        var go = CreateHierarchyObject(context, transformId, parent, out var transformData);
        foreach (var child in transformData.GetProperty("m_Children").EnumerateArray())
        {
            var childId = PPtr(child).pathId;
            if (context.File.RuntimeObjects.ContainsKey(childId)) BuildHierarchy(context, childId, go.transform);
        }
        return go;
    }

    GameObject CreateHierarchyObject(LoadContext context, long transformId, Transform parent, out JsonElement transformData)
    {
        transformData = SerializedFileData.Data(context.File.RuntimeObjects[transformId]);
        var goId = PPtr(transformData.GetProperty("m_GameObject")).pathId;
        var goData = SerializedFileData.Data(context.File.RuntimeObjects[goId]);
        var isRect = SerializedFileData.Type(context.File.RuntimeObjects[transformId]) == "RectTransform";
        var go = new GameObject(goData.GetProperty("m_Name").GetString(), isRect, false)
        {
            layer = goData.GetProperty("m_Layer").GetInt32(),
        };
        if (goData.TryGetProperty("m_Tag", out var tag)) go.tag = tags.TryGetValue(tag.GetInt32(), out var tagName) ? tagName : "Untagged";
        go.SetActiveSelfRaw(FieldReader.Bool(goData.GetProperty("m_IsActive")));
        context.Objects[goId] = go;
        context.Objects[transformId] = go.transform;

        var t = go.transform;
        t.localPosition = FieldReader.V3(transformData.GetProperty("m_LocalPosition"));
        t.localRotation = FieldReader.Q(transformData.GetProperty("m_LocalRotation"));
        t.localScale = FieldReader.V3(transformData.GetProperty("m_LocalScale"));
        if (parent != null) t.SetParentRaw(parent);
        if (t is RectTransform rt) pendingFill.Add((rt, transformData, context));

        foreach (var c in goData.GetProperty("m_Component").EnumerateArray())
        {
            var componentId = PPtr(c.GetProperty("component")).pathId;
            if (componentId == transformId || !context.File.RuntimeObjects.TryGetValue(componentId, out var record)) continue;
            var component = CreateComponent(context, record);
            if (component == null) continue;
            go.AttachComponent(component);
            context.Objects[componentId] = component;
            pendingFill.Add((component, SerializedFileData.Data(record), context));
        }

        return go;
    }

    void FlushFill()
    {
        if (fillDepth > 0) return;
        fillDepth++;
        try
        {
            while (pendingFill.Count > 0)
            {
                var batch = pendingFill.ToArray();
                pendingFill.Clear();
                foreach (var (target, data, context) in batch) FillComponent(target, data, context);
            }
        }
        finally
        {
            fillDepth--;
        }
    }

    Component CreateComponent(LoadContext context, JsonElement record)
    {
        var type = SerializedFileData.Type(record);
        // REROLL ships the default camera layer without any LensFlare components
        // or Light flare references, so the layer has no draws to reproduce.
        if (type == "FlareLayer") return null;
        if (type == "MonoBehaviour")
        {
            var script = ScriptType(context, SerializedFileData.Data(record).GetProperty("m_Script"));
            if (script == null) return null;
            if (!typeof(MonoBehaviour).IsAssignableFrom(script)) return null;
            return (Component)Activator.CreateInstance(script, true);
        }
        var builtin = BuiltinType(type);
        if (builtin == null)
        {
            if (reportedMissing.Add("component:" + type)) Debug.LogWarning($"Unsupported component type {type}; skipped");
            return null;
        }
        return (Component)Activator.CreateInstance(builtin, true);
    }

    Type ScriptType(LoadContext context, JsonElement scriptRef)
    {
        var (fileId, pathId) = PPtr(scriptRef);
        if (pathId == 0) return null;
        var file = fileId == 0 ? context.File : Store.Load(Store.Target(context.File, fileId) ?? "");
        if (file == null || !file.RuntimeObjects.TryGetValue(pathId, out var record)) return null;
        var data = SerializedFileData.Data(record);
        var ns = data.GetProperty("m_Namespace").GetString();
        var name = data.GetProperty("m_ClassName").GetString();
        var full = string.IsNullOrEmpty(ns) ? name : ns + "." + name;
        if (scriptTypes.TryGetValue(full, out var resolved)) return resolved;
        resolved = typeof(Object).Assembly.GetType(full);
#if RECOVERED_ALC
        resolved ??= KatamariReroll.Host.RecoveredAssembly.EnsureLoaded().GetType(full);
#endif
        scriptTypes[full] = resolved;
        if (resolved == null && reportedMissing.Add(full)) Debug.LogWarning($"No C# type for script {full}; component skipped");
        return resolved;
    }

    void FillComponent(Object target, JsonElement data, LoadContext context)
    {
        try
        {
            if (target is Behaviour behaviour && data.TryGetProperty("m_Enabled", out var enabled))
                behaviour.SetEnabledRaw(FieldReader.Bool(enabled));
            if (target is MonoBehaviour)
                Fields.Fill(target, data, context);
            else
                FillBuiltin(target, data, context);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"Loading {target.GetType().Name} on {(target as Component)?.gameObject?.name}: {e.Message}");
        }
    }

    // ---------------------------------------------------------------- scenes

    // Staged scene objects are detached until the load operation publishes
    // the complete scene. Shared assets still use this loader's normal cache.
    internal sealed class PreparedScene
    {
        internal readonly PreparedFonts Fonts = new();
        internal readonly List<GameObject> Roots = new();
        internal readonly List<SceneManager.PreparedRoot> Hierarchies = new();
        internal readonly List<Renderer> StagedMeshes = new();
        internal KatamariReroll.Host.Render.NativeRenderHost.PreparedScenePipelines Pipelines;
        internal readonly List<(Object target, JsonElement data, LoadContext context)> Fill = new();
        internal bool PlacementArea;
        /// A loading screen waits for this scene. Uploading the meshes of props that
        /// are not in view yet can take as long as building it: MeshWarm does the
        /// rest during the opening, as for a scene that was never prepared.
        internal bool Awaited, WarmLater;
        /// A mission's scene, prepared in the King's talk: its private draws wait for the load.
        internal bool Mission;
        /// A companion of a Home Planet return (the planet's guide): the
        /// planet's own warm-up runs then, and the guide is prepared during
        /// the Game Over and result screens, where a hidden draw costs a frame.
        internal bool SkipScenePipelines;
        internal Lifecycle.PreparedActivation Activation;
        internal RenderSettings.SceneState RenderSettings;
        /// Debug profiling: which part of PrepareScene the next step runs.
        internal string Phase = "prepare.hierarchy";
    }

    PreparedFonts preparingFonts;

    internal bool PrepareStep(PreparedScene scene, IEnumerator<int> steps)
    {
        // Asset references may build and fill a prefab recursively. Keep that
        // queue local to this scene while the preparation iterator executes.
        var previous = pendingFill;
        var previousFonts = preparingFonts;
        preparingFonts = scene.Fonts;
        pendingFill = scene.Fill;
        long mark = FrameProfile.Enabled ? FrameProfile.Now : 0;
        string phase = scene.Phase;
        try { return steps.MoveNext(); }
        finally
        {
            pendingFill = previous; preparingFonts = previousFonts;
            if (mark != 0) FrameProfile.Section(phase, mark);
        }
    }

    internal IEnumerable<int> PrepareScene(SerializedFileData file, PreparedScene scene, Func<bool> homePlanetActive)
    {
        var context = new LoadContext(file, true);
        var branches = new Stack<(JsonElement.ArrayEnumerator Children, Transform Parent)>();
        foreach (var id in file.Order)
        {
            var record = file.RuntimeObjects[id];
            var type = SerializedFileData.Type(record);
            if (type is "Transform" or "RectTransform")
            {
                var data = SerializedFileData.Data(record);
                if (PPtr(data.GetProperty("m_Father")).pathId != 0) { yield return 0; continue; }
                if (context.Objects.TryGetValue(id, out var built) && built is Transform existing)
                    scene.Roots.Add(existing.gameObject);
                else
                {
                    var root = CreateHierarchyObject(context, id, null, out var rootData);
                    scene.Roots.Add(root);
                    branches.Push((rootData.GetProperty("m_Children").EnumerateArray(), root.transform));
                    while (branches.TryPop(out var branch))
                    {
                        if (!branch.Children.MoveNext()) continue;
                        branches.Push(branch);
                        var child = PPtr(branch.Children.Current).pathId;
                        if (!file.RuntimeObjects.ContainsKey(child)) continue;
                        var go = CreateHierarchyObject(context, child, branch.Parent, out var transformData);
                        branches.Push((transformData.GetProperty("m_Children").EnumerateArray(), go.transform));
                        yield return 0;
                    }
                }
            }
            else if (type == "RenderSettings")
            {
                // Loading a skybox/reflector can call FlushFill from inside
                // Resolve. Keep its asset work from draining the scene's entire
                // deferred component batch in one preparation step.
                var deferred = pendingFill;
                pendingFill = new();
                try { scene.RenderSettings = ReadRenderSettings(SerializedFileData.Data(record), context); }
                finally { pendingFill = deferred; }
            }
            yield return 0;
        }
        // An early component can reference a later root. Stage every transform
        // first, or resolving that reference builds a hierarchy in one step.
        scene.Phase = "prepare.fill";
        foreach (var step in FillPrepared(scene)) yield return step;
        scene.Phase = "prepare.meshWarm";
        if (scene.PlacementArea) scene.Activation = new Lifecycle.PreparedActivation();
        KatamariReroll.Host.UsMode.PlacementOverrides.Apply(this, context);
        foreach (var step in KatamariReroll.Host.Render.MeshWarm.Prepare(scene.Roots))
        {
            if (scene.Awaited) { scene.WarmLater = true; break; }
            yield return step;
        }
        scene.Phase = "prepare.stageMeshes";
        foreach (var step in KatamariReroll.Host.Render.NativeRenderHost.StageMeshes(scene.Roots, scene.StagedMeshes))
            yield return step;
        scene.Phase = "prepare.pipelines";
        // Transition scenes only. A mission's next area is prepared during
        // play, where a private specialization draw would land in a play frame;
        // its props keep the MeshWarm and prop-preparation paths. The Home
        // Planet has its own surface warm-up and camera preparation below.
        if (!scene.PlacementArea && !scene.SkipScenePipelines && homePlanetActive == null &&
            (scene.Pipelines = KatamariReroll.Host.Render.NativeRenderHost.PreparedScenePipelines.Create(scene.Mission ? () => scene.Awaited : null)) != null)
            foreach (var step in scene.Pipelines.Queue(scene.Roots)) yield return step;
        scene.Phase = "prepare.reserveDraws";
        if (scene.PlacementArea)
            foreach (var step in Host.Render.NativeRenderHost.ReserveStagedDraws()) yield return step;
        scene.Phase = "prepare.homePlanet";
        if (homePlanetActive != null)
            foreach (var step in KatamariReroll.Host.Render.NativeRenderHost.PrepareHomePlanet(scene.Roots, homePlanetActive))
                yield return step;
        scene.Phase = "prepare.activation";
        var animator = Animator.backend as Host.Render.NativeAnimator;
        var pending = new Stack<(GameObject Object, bool Active)>();
        foreach (var root in scene.Roots)
        {
            var hierarchy = new SceneManager.PreparedRoot(scene.PlacementArea);
            scene.Hierarchies.Add(hierarchy);
            pending.Push((root, root.activeSelf));
            while (pending.TryPop(out var branch))
            {
                var (go, active) = branch;
                hierarchy.Add(go);
                // UI layout can invoke scripts after attachment. Such scenes
                // collect their final callback list after layout as usual.
                if (go.transform is RectTransform) scene.Activation = null;
                if (active && scene.PlacementArea)
                {
                    scene.Activation?.Add(go);
                    foreach (var component in go.components)
                    {
                        if (component is SkinnedMeshRenderer { enabled: true } skin)
                            Host.Render.SkinnedPalette.Prepare(skin);
                        else if (component is Animator { enabled: true } animation)
                            animator?.PrepareBinding(animation);
                    }
                }
                var children = go.transform.children;
                for (int i = children.Count - 1; i >= 0; i--)
                {
                    var child = children[i].gameObject;
                    pending.Push((child, active && child.activeSelf));
                }
                yield return 0;
            }
        }
        scene.Activation?.Reserve();
    }

    IEnumerable<int> FillPrepared(PreparedScene scene)
    {
        while (scene.Fill.Count != 0)
        {
            var batch = scene.Fill.ToArray();
            scene.Fill.Clear();
            foreach (var (target, data, owner) in batch)
            {
                // Bind the reflected Unity messages during the budgeted load.
                // Activation still invokes them in the scene's execution order.
                if (target is MonoBehaviour)
                {
                    var type = target.GetType();
                    MessageCache.For(type);
                    PlayerLoop.ExecutionOrder(type);
                }
                // A prop scene can reference its entire set of atlas textures
                // in this one field. Budget each material upload separately.
                if (target is PropMaterialController &&
                    data.TryGetProperty(nameof(PropMaterialController.atlasMaterial), out var materials) &&
                    materials.ValueKind == JsonValueKind.Array)
                    foreach (var material in materials.EnumerateArray())
                    {
                        Resolve(owner, material);
                        yield return 0;
                    }
                FillComponent(target, data, owner);
                if (target is PropMaterialController { areaNo: >= 0 }) scene.PlacementArea = true;
                if (target is Renderer renderer) Host.Render.MeshWarm.PrepareShader(renderer);
                // A shared asset discovered while filling must be complete
                // before live code can resolve that asset in the same frame.
                FlushFill();
                yield return 0;
            }
        }
    }

    internal static void ActivateScene(PreparedScene prepared, Scene scene)
    {
        scene.data.renderSettings = prepared.RenderSettings;
        scene.data.resourcesPrepared = !prepared.WarmLater;
        scene.data.placementAreaPrepared = prepared.PlacementArea;
        AttachScene(prepared.Roots, scene, prepared.Hierarchies, prepared.Activation);
    }

    /// Builds every root hierarchy of a scene file into `scene`, then runs
    /// Awake/OnEnable across the scene in script execution order.
    public void BuildScene(SerializedFileData file, Scene scene)
    {
        var context = new LoadContext(file, true) { Scene = scene };
        var roots = new List<GameObject>();
        foreach (var id in file.Order)
        {
            var record = file.RuntimeObjects[id];
            var type = SerializedFileData.Type(record);
            if (type is "Transform" or "RectTransform")
            {
                var data = SerializedFileData.Data(record);
                if (PPtr(data.GetProperty("m_Father")).pathId != 0) continue;
                // Resolving scene assets (including reflection cubes) can fill
                // references that lazily build a later root. It still belongs
                // to this scene and must receive attachment/Awake/OnEnable.
                roots.Add(context.Objects.TryGetValue(id,out var built) && built is Transform existing
                    ? existing.gameObject : BuildHierarchy(context, id, null));
            }
            else if (type == "RenderSettings") scene.data.renderSettings = ReadRenderSettings(SerializedFileData.Data(record), context);
        }
        FlushFill();
        KatamariReroll.Host.UsMode.PlacementOverrides.Apply(this, context);
        AttachScene(roots, scene);
    }

    static void AttachScene(List<GameObject> roots, Scene scene, List<SceneManager.PreparedRoot> prepared = null,
        Lifecycle.PreparedActivation activation = null)
    {
        FrameProfile.BeginMount(scene.name);
        if (scene == SceneManager.GetActiveScene()) scene.data.renderSettings?.Apply();
        for (int i = 0; i < roots.Count; i++)
        {
            var root = roots[i];
            long mark = FrameProfile.MountMark;
            if (prepared == null) SceneManager.AttachRoot(root, scene);
            else SceneManager.AttachRoot(prepared[i], scene);
            FrameProfile.MountSection("scene.attachRoots", mark);
            mark = FrameProfile.MountMark;
            if (activation == null)
            {
                if (root.transform is RectTransform rt) rt.Relayout();
                else RelayoutRects(root.transform);
            }
            FrameProfile.MountSection("scene.layout", mark);
        }
        scene.data.waking = true;
        Lifecycle.ActivateLoaded(roots, activation);
    }

    static void RelayoutRects(Transform t)
    {
        foreach (var child in t.children)
        {
            if (child is RectTransform rt) rt.Relayout();
            else RelayoutRects(child);
        }
    }

    // Per-scene lighting; SceneManager applies it when the scene is active.
    RenderSettings.SceneState ReadRenderSettings(JsonElement d, LoadContext context)
    {
        var state = new RenderSettings.SceneState
        {
            fog = FieldReader.Bool(d.GetProperty("m_Fog")),
            fogColor = FieldReader.C(d.GetProperty("m_FogColor")),
            fogMode = (FogMode)d.GetProperty("m_FogMode").GetInt32(),
            fogDensity = FieldReader.F(d, "m_FogDensity"),
            fogStartDistance = FieldReader.F(d, "m_LinearFogStart"),
            fogEndDistance = FieldReader.F(d, "m_LinearFogEnd"),
            ambientSkyColor = FieldReader.C(d.GetProperty("m_AmbientSkyColor")),
            ambientIntensity = d.TryGetProperty("m_AmbientIntensity", out var intensity) ? FieldReader.Float(intensity) : 1f,
            ambientMode = d.TryGetProperty("m_AmbientMode", out var ambientMode) ? ambientMode.GetInt32() : 0,
        };
        state.ambientLight = state.ambientSkyColor;
        if (d.TryGetProperty("m_AmbientProbe", out var probe))
            state.ambientProbe = KatamariReroll.Host.Render.StandardProbe.FromSerialized(probe);
        if (d.TryGetProperty("m_SkyboxMaterial", out var sky)) state.skybox = Resolve(context, sky) as Material;
        bool customReflectionMode=d.TryGetProperty("m_DefaultReflectionMode",out var reflectionMode) && reflectionMode.GetInt32()==1;
        if (customReflectionMode && d.TryGetProperty("m_CustomReflection",out var customReflection)) state.reflectionCube=Resolve(context,customReflection) as Cubemap;
        if (!customReflectionMode && d.TryGetProperty("m_GeneratedSkyboxReflection",out var generatedReflection)) state.reflectionCube=Resolve(context,generatedReflection) as Cubemap;
        state.reflectionIntensity=d.TryGetProperty("m_ReflectionIntensity",out var reflectionIntensity)?FieldReader.Float(reflectionIntensity):1;
        return state;
    }

    // ---------------------------------------------------------------- assets

    static readonly Dictionary<string, string> assetSections = new();
    static string AssetSection(string type)
    {
        if (!assetSections.TryGetValue(type, out var section)) assetSections[type] = section = "asset." + type;
        return section;
    }

    Object LoadAsset(LoadContext context, long pathId, JsonElement record, string type, JsonElement data)
    {
        Object asset;
        long profileMark = FrameProfile.Enabled && Godot.OS.GetThreadCallerId() == Godot.OS.GetMainThreadId() ? FrameProfile.Now : 0;
        try
        {
            asset = CreateAsset(context, pathId, record, type, data);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"Asset {type} {pathId} in {context.File.Name}: {e.Message}");
            asset = null;
        }
        if (profileMark != 0) FrameProfile.Section(AssetSection(type), profileMark);
        if (asset == null) return null;
        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("m_Name", out var name) && name.ValueKind == JsonValueKind.String && string.IsNullOrEmpty(asset.name))
            asset.name = name.GetString();
        context.Objects[pathId] = asset;
        FinishAsset(context, asset, record, type, data);
        if (asset is AnimationClip or RuntimeAnimatorController && Animator.backend is Host.Render.NativeAnimator animator)
            animator.UsePreparedAsset(context.File, pathId, asset);
        if (!context.IsScene && asset is TMPro.TMP_FontAsset) cachedFonts.Add((context.File.Name, pathId));
        if (!context.IsScene && asset is Texture2D or Cubemap or Font)
            cachedPictures.Add((context.File.Name, pathId));
        FlushFill();
        return asset;
    }
}
