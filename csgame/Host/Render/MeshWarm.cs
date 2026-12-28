// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// Uploads a scene's meshes ahead of use. Unity uploads a scene's meshes when it
/// loads; the port built each Godot mesh the first time a renderer using it was
/// drawn, so props switching on as the katamari grows built 10-30 ms of meshes
/// in a single frame (Moon-sized areas). When a scene loads, every mesh its
/// renderers name is queued, and each frame builds queued meshes for at most
/// `BudgetMs`. A mesh drawn before its turn is still built on first use.
/// `--no-mesh-warm` (test only) keeps the first-use build alone, for A/B runs.
///
/// Collision meshes get the same treatment: the first ray against a mesh
/// collider built its query tree (MeshBvh) in that ray, 15-50 ms on every
/// mission's first play frame and again as areas load. Queued collider meshes
/// are decoded on the main thread within the same budget, and their trees
/// (with the ray kernel's native copy) are built on worker threads and
/// installed when done. A ray that comes first still builds its own tree;
/// both builds give the same tree. `--no-bvh-warm` (test only) turns this off.
///
/// A loaded scene's materials also compile their shader variants (MaterialBridge.Prewarm).
static class MeshWarm
{
    public static readonly bool BvhEnabled = Array.IndexOf(LaunchArgs.Get(), "--no-bvh-warm") < 0;
    static readonly Queue<(U.Mesh Mesh, bool Replacement)> colliderQueue = new();
    static readonly HashSet<U.Mesh> colliderQueued = new();
    static readonly HashSet<U.Mesh> replacementQueued = new();
    static readonly List<U.MeshCollider> colliders = new();
    static readonly List<(U.Mesh Mesh, System.Threading.Tasks.Task<KatamariReroll.HostPhysics.MeshBvh> Tree)> building = new();
    static readonly int ReplacementTreeWorkers = Math.Max(1, Environment.ProcessorCount / 2);
    /// Collision trees ready before a ray needed them, and ones a ray waited for.
    public static int TreesWarmed, TreesWaited;
    static bool reportPending;
    public static readonly bool Enabled = Array.IndexOf(LaunchArgs.Get(), "--no-mesh-warm") < 0;
    /// `--no-shader-warm` (test only): compile each material's shader variant on first draw only.
    public static readonly bool ShadersEnabled = Array.IndexOf(LaunchArgs.Get(), "--no-shader-warm") < 0;
    static readonly List<U.Renderer> renderers = new();
    static readonly List<ParticleManager> effectManagers = new();
    static readonly HashSet<U.Material> sceneMaterials = new(ReferenceEqualityComparer.Instance);
    static bool stencilSeen, holesWarmed;
    static readonly ConditionalWeakTable<U.Material, object> earlier = new();
    static readonly object warmMarker = new();
    const double BudgetMs = 2;
    static readonly Queue<U.Mesh> queue = new();
    static readonly HashSet<U.Mesh> queued = new();
    static readonly List<U.MeshFilter> filters = new();
    static readonly List<U.SkinnedMeshRenderer> skinned = new();
    static bool installed;
    static ulong lastMountFrame = ulong.MaxValue;
    internal static bool MountedThisFrame => lastMountFrame == Godot.Engine.GetProcessFrames();
    /// Meshes built ahead of use, and queued meshes a draw needed first.
    public static int Warmed, Missed;

    public static void Install()
    {
        if ((!Enabled && !BvhEnabled && !ShadersEnabled) || installed) return;
        installed = true;
        U.SceneManagement.SceneManager.sceneLoaded += (scene, _) => QueueScene(scene);
        // Props combine their meshes and assign the result to a collider at setup.
        // Start those trees at once: the first ray usually follows in the same frame,
        // and waits for the in-flight tree instead of building it again.
        if (BvhEnabled) { U.MeshCollider.hostMeshAssigned = StartTree; KatamariReroll.HostPhysics.QueryWorld.PendingTree = TakeTree; }
    }

    // Start compilation as soon as the detached renderer has its materials.
    // The mesh and particle pipeline passes bind them later in preparation.
    internal static void PrepareShader(U.Renderer renderer)
    {
        if (!ShadersEnabled) return;
        if (renderer is U.ParticleSystemRenderer particle && RenderPipelineWarm.Enabled)
            ParticleBridge.PrepareShader(particle);
        else if (renderer is U.MeshRenderer or U.SkinnedMeshRenderer)
            foreach (var material in renderer.m_Materials) MaterialBridge.Prewarm(material, false);
    }

    /// Staged hierarchies have no active renderers yet. Build the same meshes
    /// and shader variants the regular scene warm-up would queue at activation.
    public static IEnumerable<int> Prepare(IReadOnlyList<U.GameObject> roots)
    {
        if (!Enabled && !BvhEnabled && !ShadersEnabled) yield break;
        var branches = new Stack<U.Transform>();
        var materials = new HashSet<U.Material>(ReferenceEqualityComparer.Instance);
        var nice = SingletonMonoBehaviour<GlobalWork>.Instance;
        bool holes = holesWarmed;
        for (int i = roots.Count - 1; i >= 0; i--) branches.Push(roots[i].transform);
        while (branches.TryPop(out var branch))
        {
            foreach (var component in branch.gameObject.components)
            {
                if (ShadersEnabled && component is ParticleManager manager)
                    NativeRenderHost.QueueEffectPipelines(manager);
                // Result2's shooting-star effect lives in the scene hierarchy
                // itself. It never passes through a ParticleManager prefab.
                if (ShadersEnabled && component is U.Renderer effect && effect is U.ParticleSystemRenderer or U.TrailRenderer)
                    NativeRenderHost.QueueEffectPipeline(effect);
                var sourceMaterials = component switch
                {
                    U.MeshRenderer renderer => renderer.m_Materials,
                    U.SkinnedMeshRenderer renderer => renderer.m_Materials,
                    // Awake adds these atlas materials to the live prop
                    // table, even when no authored renderer points to them.
                    PropMaterialController controller when controller.areaNo != -1 => controller.atlasMaterial,
                    _ => null
                };
                if (ShadersEnabled && sourceMaterials != null)
                    foreach (var material in sourceMaterials)
                        if (material?.shader != null && materials.Add(material))
                        {
                            holes |= material.shader.name.StartsWith("Stencil/WriteStencil", StringComparison.Ordinal);
                            MaterialBridge.Prewarm(material, holesWarmed);
                            if (nice != null) WarmNiceTwin(material, nice);
                            yield return 0;
                        }
                U.Mesh mesh = component switch
                {
                    U.MeshFilter filter when Enabled => filter.sharedMesh,
                    U.SkinnedMeshRenderer skinnedRenderer when Enabled => skinnedRenderer.sharedMesh,
                    _ => null
                };
                if (mesh != null && mesh.godotMesh == null) { MeshBridge.Build(mesh, warm: true); Warmed++; yield return 0; }
                if (BvhEnabled && component is U.MeshCollider collider)
                    QueueTree(collider.sharedMesh);
                // Placement swaps a multi-mesh prop's first collider to its
                // rolling mesh. Its serialized MeshCollider points elsewhere.
                if (BvhEnabled && component is AttachableProp
                    { isMultiMesh: true, monoMesh: { Length: > 0 } meshes, mMeshColliders: { Length: > 0 } propColliders } &&
                    propColliders[0])
                    QueueTree(meshes[0], replacement: true);
            }
            foreach (var child in branch.children) branches.Push(child);
            yield return 0;
        }
        if (ShadersEnabled && holes && !holesWarmed)
        {
            foreach (var material in materials) { MaterialBridge.Prewarm(material, true); yield return 0; }
            foreach (var (material, _) in earlier) { MaterialBridge.Prewarm(material, true); yield return 0; }
        }
        foreach (var material in materials)
        {
            if (!holes) earlier.TryAdd(material, warmMarker);
            Sample(material);
            yield return 0;
        }
        if (holes && !holesWarmed) earlier.Clear();
        stencilSeen |= holes;
        holesWarmed |= holes;
    }

    static void QueueScene(U.SceneManagement.Scene scene)
    {
        if (!scene.IsValid()) return;
        if (scene.data.placementAreaPrepared) lastMountFrame = Godot.Engine.GetProcessFrames();
        if (scene.data.resourcesPrepared) return;
        if (MaterialBridge.TraceCompiles) Godot.GD.Print($"[hitch] warm-up queue {scene.name} frame {Godot.Engine.GetProcessFrames()}");
        foreach (var root in scene.GetRootGameObjects())
        {
            if (!root) continue;
            if (ShadersEnabled)
            {
                root.GetComponentsInChildren(true, effectManagers);
                foreach (var manager in effectManagers) NativeRenderHost.QueueEffectPipelines(manager);
                root.GetComponentsInChildren(true, renderers);
                foreach (var renderer in renderers)
                    if (renderer is U.MeshRenderer or U.SkinnedMeshRenderer)
                        foreach (var material in renderer.m_Materials)
                        {
                            if (material?.shader == null) continue;
                            if (material.shader.name.StartsWith("Stencil/WriteStencil", StringComparison.Ordinal)) { stencilSeen = true; PinHoleBridge.Prepare(renderer); }
                            sceneMaterials.Add(material);
                        }
            }
            if (Enabled)
            {
                root.GetComponentsInChildren(true, filters);
                foreach (var filter in filters) Queue(filter.sharedMesh);
                root.GetComponentsInChildren(true, skinned);
                foreach (var renderer in skinned) Queue(renderer.sharedMesh);
            }
            if (BvhEnabled)
            {
                root.GetComponentsInChildren(true, colliders);
                foreach (var collider in colliders)
                {
                    QueueTree(collider.sharedMesh);
                }
            }
        }
        filters.Clear(); skinned.Clear(); colliders.Clear(); renderers.Clear(); effectManagers.Clear();
        // Hole variants matter only where a pinhole (WriteStencil) can open; the first
        // stencil also warms the hole variants of materials from scenes loaded before it.
        bool firstStencil = stencilSeen && !holesWarmed;
        holesWarmed |= stencilSeen;
        var nice = SingletonMonoBehaviour<GlobalWork>.Instance;
        foreach (var material in sceneMaterials)
        {
            MaterialBridge.Prewarm(material, stencilSeen);
            if (!stencilSeen) earlier.TryAdd(material, warmMarker);
            if (nice != null) WarmNiceTwin(material, nice);
            Sample(material);
        }
        if (firstStencil)
        {
            foreach (var (material, _) in earlier) MaterialBridge.Prewarm(material, true);
            earlier.Clear();
        }
        sceneMaterials.Clear();
    }

    static readonly Dictionary<U.Mesh, System.Threading.Tasks.Task<KatamariReroll.HostPhysics.MeshBvh>> pending = new();
    static void StartTree(U.Mesh mesh)
    {
        if (mesh is null || mesh.physicsQueryGeometry != null || pending.ContainsKey(mesh) || replacementQueued.Contains(mesh)) return;
        var vertices = mesh.vertices; var indices = mesh.triangles;
        if (mesh.Unread) return;
        var tree = System.Threading.Tasks.Task.Run(() => new KatamariReroll.HostPhysics.MeshBvh(vertices, indices));
        pending[mesh] = tree; building.Add((mesh, tree));
    }
    /// A ray needs this mesh's tree now: wait for the one in flight, if any.
    static KatamariReroll.HostPhysics.MeshBvh TakeTree(U.Mesh mesh)
    {
        if (!pending.Remove(mesh, out var tree)) return null;
        if (tree.IsCompleted) TreesWarmed++; else TreesWaited++;
        try { return tree.Result; } catch { return null; }
    }
    static void QueueTree(U.Mesh mesh, bool replacement = false)
    {
        if (mesh is null || mesh.physicsQueryGeometry != null || pending.ContainsKey(mesh) || !colliderQueued.Add(mesh)) return;
        if (replacement) replacementQueued.Add(mesh);
        colliderQueue.Enqueue((mesh, replacement));
    }

    static void Queue(U.Mesh mesh)
    {
        if (mesh is null || mesh.godotMesh != null || !queued.Add(mesh)) return;
        queue.Enqueue(mesh);
    }

    /// Materials the game swaps in after load, warmed when they become reachable:
    /// - the mission's prop material table (GlobalWork.dicPropMaterial: the Transparent,
    ///   Hole, Get and Simple copies AttachableProp switches props to);
    /// - GlobalWork.SetNiceShader's collection twins: transparent or additive materials
    ///   copied onto NiceCollectionMonoTransparent(Add);
    /// - the TV screen: Resources TVMaterial showing the game camera's render texture.
    /// None of this creates a Unity object (that would shift later instance IDs).
    static readonly WeakReference<Dictionary<string, U.Material>> propMaterials = new(null);
    static int propMaterialCount;
    static U.Material[] runtimeMaterials = Array.Empty<U.Material>();
    static int runtimeMaterialIndex;
    static bool tvWarmed;
    static WeakReference<U.Material> standardSample;
    static void WarmRuntimeMaterials(long end)
    {
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (global == null) return;
        if (global.dicPropMaterial is { } table &&
            (!propMaterials.TryGetTarget(out var previousTable) || !ReferenceEquals(table, previousTable) || table.Count != propMaterialCount))
        {
            propMaterials.SetTarget(table);
            propMaterialCount = table.Count;
            runtimeMaterialIndex = 0;
            runtimeMaterials = new U.Material[propMaterialCount];
            table.Values.CopyTo(runtimeMaterials, 0);
        }
        while (runtimeMaterialIndex < runtimeMaterials.Length && Stopwatch.GetTimestamp() < end)
        {
            var material = runtimeMaterials[runtimeMaterialIndex++];
            MaterialBridge.Prewarm(material, holesWarmed);
            // Distance LOD can switch a crowd to its simplified materials on
            // the same tick. Build the shared Godot resources under this budget.
            // The live flush still refreshes uniforms if their inputs change.
            if (material?.shader?.name is "CustomStandardSimple" or "CustomStandardSimpleCutout" or "CustomStandardSimpleWithTransparent" &&
                material.godotMaterial == null && material.mainTexture is not U.RenderTexture)
                MaterialBridge.Material(material);
            WarmNiceTwin(material, global);
            Sample(material);
        }
        if (runtimeMaterialIndex == runtimeMaterials.Length)
        {
            runtimeMaterials = Array.Empty<U.Material>();
            runtimeMaterialIndex = 0;
        }
        // TVMaterial is a CustomStandard material; that family's variant depends only on the
        // shader name and the texture, so any CustomStandard material showing the game
        // camera's target gives the TV's variant (without loading TVMaterial early).
        if (!tvWarmed && standardSample?.TryGetTarget(out var sample) == true && sample != null &&
            global.camGame is { Length: > 0 } cameras && cameras[0] && cameras[0].targetTexture is { } target)
        {
            tvWarmed = true;
            standardSample = null;
            MaterialBridge.PrewarmAs(sample, null, target);
        }
    }
    static void Sample(U.Material material)
    {
        if (!tvWarmed && material?.shader?.name == "CustomStandard" &&
            (standardSample?.TryGetTarget(out var sample) != true || sample == null))
            standardSample = new(material);
    }
    static readonly ConditionalWeakTable<U.Material, object> twinned = new();
    static void WarmNiceTwin(U.Material material, GlobalWork global)
    {
        if (material?.shader == null || global.shaderNiceCollectionMonoTransparent == null || !twinned.TryAdd(material, warmMarker)) return;
        string name = material.shader.name;
        int mode = material.HasProperty("_Mode") ? (int)material.GetFloat("_Mode") : 0;
        bool add = name == "CustomParticleAdd" || name.StartsWith("Particles/Additive", StringComparison.Ordinal);
        if (mode != 3 && !name.Contains("Transparent", StringComparison.Ordinal) && !add) return;
        // The twin's variant follows the shader name alone (its _ZWrite/_Cutoff edits do not reach the key).
        MaterialBridge.PrewarmAs(material, add ? "NiceCollectionMonoTransparentAdd" : "NiceCollectionMonoTransparent", null);
    }

    /// Called once per frame after the draws are flushed.
    public static void Frame()
    {
        // The wall-clock budget cannot interrupt a mesh upload or shader
        // build once started. Let the live scene publish before optional work.
        if (MountedThisFrame) return;
        long end = Stopwatch.GetTimestamp() + (long)(BudgetMs * Stopwatch.Frequency / 1000);
        if (ShadersEnabled) WarmRuntimeMaterials(end);
        // Install finished trees (keeping one a ray already built).
        for (int i = building.Count - 1; i >= 0; i--)
        {
            var (mesh, tree) = building[i];
            if (!tree.IsCompleted) continue;
            building.RemoveAt(i);
            if (pending.TryGetValue(mesh, out var current) && current == tree) pending.Remove(mesh);
            if (tree.IsCompletedSuccessfully && mesh.physicsQueryGeometry == null) { mesh.physicsQueryGeometry = tree.Result; TreesWarmed++; }
        }
        if (queue.Count == 0 && colliderQueue.Count == 0)
        {
            if (reportPending && building.Count == 0 && MaterialBridge.TraceCompiles)
                Godot.GD.Print($"[hitch] warm-up done frame {Godot.Engine.GetProcessFrames()}: meshes {Warmed} (drawn first {Missed}), collision trees {TreesWarmed} ready, {TreesWaited} waited for, {KatamariReroll.HostPhysics.QueryWorld.TreesBuiltByRays} built by a ray");
            reportPending = building.Count != 0;
            if (holesWarmed && runtimeMaterials.Length == 0 && Stopwatch.GetTimestamp() < end)
                NativeRenderHost.PreparePinHoleFrame(end);
            return;
        }
        reportPending = true;
        // Collision first: a tree only needs its arrays read here.
        while (colliderQueue.TryPeek(out var job) && Stopwatch.GetTimestamp() < end)
        {
            if (job.Replacement && building.Count >= ReplacementTreeWorkers) break;
            var mesh = colliderQueue.Dequeue().Mesh;
            colliderQueued.Remove(mesh);
            if (job.Replacement) replacementQueued.Remove(mesh);
            if (mesh.physicsQueryGeometry != null) continue;
            if (!mesh) continue;
            var vertices = mesh.vertices; var indices = mesh.triangles;
            if (mesh.Unread) continue;
            var task = System.Threading.Tasks.Task.Run(() => new KatamariReroll.HostPhysics.MeshBvh(vertices, indices));
            pending[mesh] = task; building.Add((mesh, task));
        }
        while (queue.Count > 0 && Stopwatch.GetTimestamp() < end)
        {
            var mesh = queue.Dequeue();
            queued.Remove(mesh);
            if (mesh.godotMesh != null) { Missed++; continue; }
            if (!mesh) continue;
            MeshBridge.Build(mesh, warm: true);
            Warmed++;
        }
    }
}
