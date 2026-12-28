// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;

namespace UnityEngine.SceneManagement
{
    public enum LoadSceneMode { Single, Additive }

    public enum UnloadSceneOptions { None, UnloadAllEmbeddedSceneObjects }

    public struct Scene : IEquatable<Scene>
    {
        internal readonly int handle;

        internal Scene(int handle) { this.handle = handle; }

        internal SceneManager.SceneData data => SceneManager.Data(handle);

        public string name => data?.name;
        public string path => data?.path;
        public int buildIndex => data?.buildIndex ?? -1;
        public bool isLoaded => data?.loaded ?? false;
        public bool isDirty => false;
        public int rootCount => data?.roots.Count ?? 0;
        public bool IsValid() => data != null;

        public GameObject[] GetRootGameObjects() => data?.roots.ToArray() ?? Array.Empty<GameObject>();

        public void GetRootGameObjects(List<GameObject> rootGameObjects)
        {
            rootGameObjects.Clear();
            if (data != null) rootGameObjects.AddRange(data.roots);
        }

        public static bool operator ==(Scene lhs, Scene rhs) => lhs.handle == rhs.handle;
        public static bool operator !=(Scene lhs, Scene rhs) => lhs.handle != rhs.handle;
        public bool Equals(Scene other) => handle == other.handle;
        public override bool Equals(object other) => other is Scene s && Equals(s);
        public override int GetHashCode() => handle;
    }

    /// Builds a loaded scene's objects. The host installs one that reads the
    /// dumped retail scenes; it returns false for unknown scenes.
    public interface ISceneSource
    {
        bool Build(string scenePath, int buildIndex, Scene target);
        /// Scenes outside the build list, available from loaded bundles.
        bool Resolves(string nameOrPath);
        void PrepareFrame() { }
        bool CanActivate(string scenePath, int buildIndex) => true;
    }

    public static class SceneManager
    {
        internal sealed class SceneData
        {
            public string name, path;
            public int buildIndex;
            public bool loaded, resourcesPrepared, placementAreaPrepared;
            /// The host began waking this scene's components.
            public bool waking;
            public readonly List<GameObject> roots = new();
            /// This scene's RenderSettings; live only while it is active.
            public RenderSettings.SceneState renderSettings;
        }

        static readonly Dictionary<int, SceneData> scenes = new();
        static readonly List<int> loadOrder = new();
        static int nextHandle = 1;
        static Scene active;
        static Scene dontDestroyOnLoad;
        static string[] buildScenes = Array.Empty<string>();
        static readonly List<(AsyncOperation op, Action run, Func<bool> ready)> pending = new();
        readonly record struct QueryCandidate(Object Target, GameObject Owner);
        static readonly Dictionary<Type, QueryCandidate[]> objectQueries = new();
        static int unloadDepth;
        internal static bool IsUnloading => unloadDepth != 0;
        internal static bool HasPendingOperations => pending.Count != 0;

        // Topology changes invalidate the ordered candidate lists. Activity is
        // checked at query time, including changes made by lifecycle callbacks.
        internal static void InvalidateObjectQueries() => objectQueries.Clear();

        // Adding/removing a component cannot change other types' membership
        // or hierarchy order. In particular, transient effects must not make
        // camera/canvas/light queries walk the entire stage again.
        internal static void InvalidateComponentQueries(Component component)
        {
            QueryEpoch++;
            List<Type> affected = null;
            foreach (var type in objectQueries.Keys)
                if (type.IsInstanceOfType(component)) (affected ??= new()).Add(type);
            if (affected != null) foreach (var type in affected) objectQueries.Remove(type);
        }

        // Moving or adding a branch only changes the filtered order of types
        // present in that branch. Inspect the branch itself, rather than the
        // cached candidates, as it may be entering from an unloaded prefab.
        /// Bumped whenever cached object queries may have changed membership.
        internal static int QueryEpoch;
        internal static void InvalidateHierarchyQueries(GameObject branch)
        {
            QueryEpoch++;
            List<Type> affected = null;
            foreach (var type in objectQueries.Keys)
                if (BranchContainsQueryType(branch, type)) (affected ??= new()).Add(type);
            if (affected != null) foreach (var type in affected) objectQueries.Remove(type);
        }

        static bool BranchContainsQueryType(GameObject branch, Type type)
        {
            if (branch.destroyed) return false;
            if (type == typeof(GameObject)) return true;
            foreach (var component in branch.components)
                if (!component.destroyed && type.IsInstanceOfType(component)) return true;
            foreach (var child in branch.transform.children)
                if (BranchContainsQueryType(child.gameObject, type)) return true;
            return false;
        }

        // A destroyed branch only removes candidates; the remaining candidates
        // keep their relative order. Run after destruction callbacks as they
        // can query the partially destroyed tree and repopulate these caches.
        internal static void InvalidateDestroyedObjectQueries()
        {
            QueryEpoch++;
            // Scene teardown destroys many roots. Drop cached arrays after
            // each root instead of sweeping every candidate for every root.
            // Queries in destruction callbacks still see the live hierarchy.
            if (unloadDepth != 0)
            {
                InvalidateObjectQueries();
                return;
            }
            List<Type> affected = null;
            foreach (var entry in objectQueries)
                foreach (var candidate in entry.Value)
                    if (candidate.Target.destroyed || QueryOwnerDestroyed(candidate.Owner))
                    {
                        (affected ??= new()).Add(entry.Key);
                        break;
                    }
            if (affected != null) foreach (var type in affected) objectQueries.Remove(type);
        }

        static bool QueryOwnerDestroyed(GameObject owner)
        {
            // OnDestroy can add a component or child after DestroyTree took
            // its snapshots. Those new objects can survive beneath a removed
            // branch, so test ancestors too, using CLR null for destroyed transforms.
            for (var transform = owner.transform; transform is not null; transform = transform.parentInternal)
                if (transform.gameObject.destroyed) return true;
            return false;
        }

        public static ISceneSource source;

        public static event Action<Scene, LoadSceneMode> sceneLoaded;
        public static event Action<Scene> sceneUnloaded;
        public static event Action<Scene, Scene> activeSceneChanged;

        static SceneManager()
        {
            active = Create("Untitled", "", -1);
            Data(active.handle).loaded = true;
        }

        /// Every loaded scene's root objects, DontDestroyOnLoad's too.
        internal static IEnumerable<GameObject> AllRoots()
        {
            foreach (var scene in scenes.Values)
                foreach (var root in scene.roots) yield return root;
        }

        internal static SceneData Data(int handle) => scenes.TryGetValue(handle, out var d) ? d : null;

        /// Build settings scene paths, in build index order.
        public static void SetBuildScenes(string[] scenePaths) => buildScenes = scenePaths ?? Array.Empty<string>();

        public static int sceneCount => loadOrder.Count;
        public static int sceneCountInBuildSettings => buildScenes.Length;

        static Scene Create(string name, string path, int buildIndex)
        {
            var handle = nextHandle++;
            scenes[handle] = new SceneData { name = name, path = path, buildIndex = buildIndex };
            loadOrder.Add(handle);
            return new Scene(handle);
        }

        public static Scene GetActiveScene() => active;

        public static bool SetActiveScene(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded) return false;
            var previous = active;
            active = scene;
            if (previous != scene)
            {
                // Runtime changes stay with the scene that owned them.
                if (previous.data is { renderSettings: not null } before) before.renderSettings = RenderSettings.SceneState.Capture();
                scene.data.renderSettings?.Apply();
                activeSceneChanged?.Invoke(previous, scene);
            }
            return true;
        }

        public static Scene GetSceneAt(int index) => new Scene(loadOrder[index]);

        public static Scene GetSceneByName(string name)
        {
            foreach (var handle in loadOrder)
            {
                var d = scenes[handle];
                if (SceneNameEquals(d.name, name) || SceneNameEquals(d.path, name)) return new Scene(handle);
            }
            return default;
        }

        public static Scene GetSceneByPath(string scenePath) => GetSceneByName(scenePath);

        static bool SceneNameEquals(string candidate, string requested) =>
            string.Equals(candidate, requested, StringComparison.OrdinalIgnoreCase) ||
            candidate != null && candidate.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(candidate.Substring(0, candidate.Length - 6), requested, StringComparison.OrdinalIgnoreCase);

        public static Scene GetSceneByBuildIndex(int buildIndex)
        {
            foreach (var handle in loadOrder)
                if (scenes[handle].buildIndex == buildIndex) return new Scene(handle);
            return default;
        }

        internal static bool Resolve(string nameOrPath, out string path, out int buildIndex)
        {
            for (var i = 0; i < buildScenes.Length; i++)
            {
                var candidate = buildScenes[i];
                if (SceneNameEquals(candidate, nameOrPath) || SceneNameEquals(Path.GetFileNameWithoutExtension(candidate), nameOrPath))
                {
                    path = candidate;
                    buildIndex = i;
                    return true;
                }
            }
            buildIndex = -1;
            if (source != null && source.Resolves(nameOrPath))
            {
                path = nameOrPath;
                return true;
            }
            path = null;
            return false;
        }

        public static void LoadScene(string sceneName) => LoadScene(sceneName, LoadSceneMode.Single);
        public static void LoadScene(int sceneBuildIndex) => LoadScene(sceneBuildIndex, LoadSceneMode.Single);
        public static void LoadScene(int sceneBuildIndex, LoadSceneMode mode) => LoadScene(buildScenes[sceneBuildIndex], mode);

        // Unity completes a synchronous load at the start of the next frame.
        public static void LoadScene(string sceneName, LoadSceneMode mode) => Queue(sceneName, mode, false);

        public static AsyncOperation LoadSceneAsync(string sceneName) => Queue(sceneName, LoadSceneMode.Single, true);
        public static AsyncOperation LoadSceneAsync(string sceneName, LoadSceneMode mode) => Queue(sceneName, mode, true);
        public static AsyncOperation LoadSceneAsync(int sceneBuildIndex) => Queue(buildScenes[sceneBuildIndex], LoadSceneMode.Single, true);
        public static AsyncOperation LoadSceneAsync(int sceneBuildIndex, LoadSceneMode mode) => Queue(buildScenes[sceneBuildIndex], mode, true);

        internal static AsyncOperation LoadSceneAsync(string sceneName, LoadSceneMode mode, Action beforeLoad) =>
            Queue(sceneName, mode, true, beforeLoad);

        static AsyncOperation Queue(string sceneName, LoadSceneMode mode, bool async, Action beforeLoad = null)
        {
            if (!Resolve(sceneName, out var path, out var buildIndex))
            {
                Debug.LogError($"Scene '{sceneName}' couldn't be loaded because it has not been added to the build settings");
                return null;
            }
            var op = new AsyncOperation { progressValue = 0.9f };
            // Loading scenes already have stable handles. Original Title3
            // caches GetSceneByName immediately, then polls that Scene.isLoaded.
            var scene = Create(Path.GetFileNameWithoutExtension(path), path, buildIndex);
            pending.Add((op, () =>
            {
                if (!scene.IsValid()) return;
                if (beforeLoad != null)
                {
                    long mark = FrameProfile.Enabled ? FrameProfile.Now : 0;
                    // A bundle that fails to open still loads its scene, like a
                    // failed build: a skipped Load would leave the reservation
                    // unloaded for good, first in GetSceneByName.
                    try { beforeLoad(); }
                    catch (Exception e) { Debug.LogException(e); }
                    if (mark != 0) FrameProfile.Section("scene.bundle", mark);
                }
                Load(scene, mode);
            }, async ? () => !scene.IsValid() || source?.CanActivate(path, buildIndex) != false : null));
            return op;
        }

        static void Load(Scene scene, LoadSceneMode mode)
        {
            var target = scene.data;
            if (target == null) return; // A queued unload may have removed it.
            if (mode == LoadSceneMode.Single)
            {
                foreach (var handle in loadOrder.ToArray())
                    if (handle != dontDestroyOnLoad.handle && handle != scene.handle &&
                        scenes.TryGetValue(handle, out var existing) && existing.loaded)
                        Unload(new Scene(handle));
            }
            if (!scene.IsValid()) return;
            bool built = false;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    built = source != null && source.Build(target.path, target.buildIndex, scene);
                }
                catch (Exception e)
                {
                    // A failed read or build publishes what it made, like missing
                    // data, rather than stranding the load and the frame's batch.
                    Debug.LogException(e);
                    // Before anything woke, a part-attached hierarchy can be
                    // dropped whole. Left in place, one that queries can't walk
                    // fails every later frame and the mission never starts.
                    if (attempt == 0 && !target.waking && scene.IsValid())
                    {
                        target.roots.Clear();
                        target.renderSettings = null;
                        target.resourcesPrepared = target.placementAreaPrepared = false;
                        InvalidateObjectQueries();
                        QueryEpoch++;
                        Debug.LogError($"Building '{target.path}' again after a failed attempt");
                        continue;
                    }
                }
                break;
            }
            if (!built) Debug.LogError($"No scene data for '{target.path}'");
            // A scene callback may unload this target during construction.
            // Finish the queued operation without publishing a loaded scene.
            if (!scene.IsValid()) return;
            target.loaded = true;
            if (mode == LoadSceneMode.Single || !active.IsValid() || !active.isLoaded) SetActiveScene(scene);
            PlayerLoop.MarkLevelLoaded();
            // One failing subscriber must not hide the load from the others.
            if (sceneLoaded is { } loadedHandlers)
                foreach (Action<Scene, LoadSceneMode> handler in loadedHandlers.GetInvocationList())
                {
                    try { handler(scene, mode); }
                    catch (Exception e) { Debug.LogException(e); }
                }
        }

        /// Runs queued loads; called at the start of each frame.
        internal static void ProcessPending()
        {
            source?.PrepareFrame();
            if (pending.Count == 0) return;
            var batch = pending.ToArray();
            pending.Clear();
            foreach (var (op, run, ready) in batch)
            {
                if (!op.allowSceneActivation || ready?.Invoke() == false)
                {
                    pending.Add((op, run, ready));
                    continue;
                }
                // Complete the operation and keep the batch going even if this
                // item throws; otherwise awaiting code waits on it forever.
                try { run(); }
                catch (Exception e) { Debug.LogException(e); }
                try { op.Complete(); }
                catch (Exception e) { Debug.LogException(e); }
                Coroutines.ResumeAwaiting(op);
            }
        }

        public static AsyncOperation UnloadSceneAsync(string sceneName) => UnloadAsync(GetSceneByName(sceneName));
        public static AsyncOperation UnloadSceneAsync(int sceneBuildIndex) => UnloadAsync(GetSceneByBuildIndex(sceneBuildIndex));
        public static AsyncOperation UnloadSceneAsync(Scene scene) => UnloadAsync(scene);

        [Obsolete] public static bool UnloadScene(string sceneName) => UnloadNow(GetSceneByName(sceneName));
        [Obsolete] public static bool UnloadScene(int sceneBuildIndex) => UnloadNow(GetSceneByBuildIndex(sceneBuildIndex));
        [Obsolete] public static bool UnloadScene(Scene scene) => UnloadNow(scene);

        static AsyncOperation UnloadAsync(Scene scene)
        {
            if (!scene.IsValid()) return null;
            var op = new AsyncOperation();
            pending.Add((op, () => Unload(scene), null));
            return op;
        }

        static bool UnloadNow(Scene scene)
        {
            if (!scene.IsValid()) return false;
            Unload(scene);
            return true;
        }

        static void Unload(Scene scene)
        {
            var d = scene.data;
            if (d == null) return;
            long mark = FrameProfile.Enabled ? FrameProfile.Now : 0;
            unloadDepth++;
            try
            {
                foreach (var root in d.roots.ToArray()) if (root) root.DestroyNow();
            }
            finally { unloadDepth--; }
            d.loaded = false;
            scenes.Remove(scene.handle);
            loadOrder.Remove(scene.handle);
            InvalidateObjectQueries();
            if (active == scene)
            {
                active = default;
                foreach (var handle in loadOrder)
                {
                    if (handle == dontDestroyOnLoad.handle) continue;
                    SetActiveScene(new Scene(handle));
                    break;
                }
            }
            // A failing subscriber must not stop a Single load half way,
            // with earlier scenes still loaded and the new one never built.
            if (sceneUnloaded is { } unloadedHandlers)
                foreach (Action<Scene> handler in unloadedHandlers.GetInvocationList())
                {
                    try { handler(scene); }
                    catch (Exception e) { Debug.LogException(e); }
                }
            if (mark != 0) FrameProfile.Section("scene.unload", mark);
        }

        public static Scene CreateScene(string sceneName)
        {
            var scene = Create(sceneName, "", -1);
            Data(scene.handle).loaded = true;
            return scene;
        }

        public static void MoveGameObjectToScene(GameObject go, Scene scene)
        {
            if (go.transform.parent != null) throw new ArgumentException("Gameobject is not a root in a scene");
            DetachRoot(go);
            AttachRoot(go, scene);
        }

        public static void MergeScenes(Scene sourceScene, Scene destinationScene)
        {
            foreach (var root in sourceScene.GetRootGameObjects()) MoveGameObjectToScene(root, destinationScene);
            Unload(sourceScene);
        }

        internal static void MoveToDontDestroyOnLoad(GameObject root)
        {
            if (!dontDestroyOnLoad.IsValid())
            {
                dontDestroyOnLoad = Create("DontDestroyOnLoad", "", -1);
                Data(dontDestroyOnLoad.handle).loaded = true;
            }
            DetachRoot(root);
            AttachRoot(root, dontDestroyOnLoad);
        }

        internal static void AttachRoot(GameObject go, Scene scene)
        {
            var d = scene.data ?? active.data;
            if (d == null) return;
            if (!d.roots.Contains(go))
            {
                go.transform.siblingIndex = d.roots.Count;
                d.roots.Add(go);
            }
            SetSceneRecursive(go, scene.IsValid() ? scene : active);
        }

        // Built while a scene is detached. Publishing the flat hierarchy keeps
        // the root visible at the same point without a recursive search for
        // each cached query type.
        internal sealed class PreparedRoot
        {
            readonly bool stageAnimators;
            internal readonly List<GameObject> Objects = new();
            internal readonly HashSet<Type> ComponentTypes = new();
            internal List<Animator> Animators;

            internal PreparedRoot(bool stageAnimators = true) => this.stageAnimators = stageAnimators;

            internal void Add(GameObject go)
            {
                Objects.Add(go);
                foreach (var component in go.components)
                    if (!component.destroyed)
                    {
                        ComponentTypes.Add(component.GetType());
                        if (stageAnimators && component is Animator animator) (Animators ??= new()).Add(animator);
                    }
            }
        }

        internal static void AttachRoot(PreparedRoot prepared, Scene scene)
        {
            var root = prepared.Objects[0];
            if (scene.data is not { } data)
            {
                AttachRoot(root, scene);
                return;
            }
            bool appendedAnimators = false;
            if (!data.roots.Contains(root))
            {
                root.transform.siblingIndex = data.roots.Count;
                data.roots.Add(root);
                // Prepared roots and their animators are in hierarchy order.
                // The first root of the last scene extends the cached query.
                // Subsequent roots invalidate it once rather than recopying
                // the array for every root in a multi-root scene.
                if (data.roots.Count == 1 && loadOrder[^1] == scene.handle && prepared.Animators is { } incoming &&
                    objectQueries.TryGetValue(typeof(Animator), out var previous))
                {
                    var candidates = new QueryCandidate[previous.Length + incoming.Count];
                    previous.CopyTo(candidates, 0);
                    for (int i = 0; i < incoming.Count; i++)
                    {
                        var animator = incoming[i];
                        candidates[previous.Length + i] = new QueryCandidate(animator, animator.gameObject);
                    }
                    objectQueries[typeof(Animator)] = candidates;
                    appendedAnimators = true;
                }
            }
            QueryEpoch++;
            List<Type> affected = null;
            foreach (var type in objectQueries.Keys)
            {
                if (appendedAnimators && type == typeof(Animator)) continue;
                if (type == typeof(GameObject) || prepared.ComponentTypes.Contains(type))
                {
                    (affected ??= new()).Add(type);
                    continue;
                }
                foreach (var actual in prepared.ComponentTypes)
                    if (type.IsAssignableFrom(actual))
                    {
                        (affected ??= new()).Add(type);
                        break;
                    }
            }
            if (affected != null)
                foreach (var type in affected) objectQueries.Remove(type);
            foreach (var go in prepared.Objects) go.sceneRef = scene;
        }

        internal static void DetachRoot(GameObject go)
        {
            go.sceneRef.data?.roots.Remove(go);
            InvalidateHierarchyQueries(go);
        }

        internal static void SetSceneRecursive(GameObject go, Scene scene)
        {
            InvalidateHierarchyQueries(go);
            AssignSceneRecursive(go, scene);
        }

        static void AssignSceneRecursive(GameObject go, Scene scene)
        {
            go.sceneRef = scene;
            foreach (var child in go.transform.children) AssignSceneRecursive(child.gameObject, scene);
        }

        internal static int RootIndex(GameObject go)
        {
            var roots = go.sceneRef.data?.roots;
            if (roots == null) return 0;
            if (go.destroyed) return roots.IndexOf(go);
            int index = go.transform.siblingIndex;
            if ((uint)index < (uint)roots.Count && ReferenceEquals(roots[index], go)) return index;
            go.transform.siblingIndex = -1;
            for (int i = 0; i < roots.Count; i++) roots[i].transform.siblingIndex = i;
            return go.transform.siblingIndex;
        }

        internal static void SetRootIndex(GameObject go, int index)
        {
            var roots = go.sceneRef.data?.roots;
            if (roots == null) return;
            roots.Remove(go);
            roots.Insert(Mathf.Clamp(index, 0, roots.Count), go);
            InvalidateHierarchyQueries(go);
        }

        internal static IEnumerable<GameObject> EnumerateActiveGameObjects()
        {
            foreach (var handle in loadOrder.ToArray())
            {
                if (!scenes.TryGetValue(handle, out var d)) continue;
                foreach (var root in d.roots.ToArray())
                    foreach (var go in Walk(root, false)) yield return go;
            }
        }

        static IEnumerable<GameObject> Walk(GameObject go, bool includeInactive)
        {
            if (go.destroyed || (!includeInactive && !go.activeSelf)) yield break;
            yield return go;
            foreach (var child in go.transform.children.ToArray())
                foreach (var nested in Walk(child.gameObject, includeInactive)) yield return nested;
        }

        // Most per-frame queries want a few cameras/canvases/animators from
        // thousands of props. Traverse the hierarchy only after membership or
        // ordering changes; retain inactive candidates so activation needs no
        // rebuild. Public results still have independent array ownership.
        static QueryCandidate[] QueryCandidates(Type type)
        {
            if (objectQueries.TryGetValue(type, out var candidates)) return candidates;
            var found = new List<QueryCandidate>();
            foreach (var handle in loadOrder)
                if (scenes.TryGetValue(handle, out var scene))
                    foreach (var root in scene.roots) CollectQueryCandidates(root, type, found);
            return objectQueries[type] = found.ToArray();
        }

        static void CollectQueryCandidates(GameObject go, Type type, List<QueryCandidate> found)
        {
            if (go.destroyed) return;
            if (type == typeof(GameObject)) found.Add(new QueryCandidate(go, go));
            else foreach (var component in go.components)
                if (!component.destroyed && type.IsInstanceOfType(component)) found.Add(new QueryCandidate(component, go));
            foreach (var child in go.transform.children) CollectQueryCandidates(child.gameObject, type, found);
        }

        static bool QueryActive(QueryCandidate candidate) => !candidate.Target.destroyed && candidate.Owner.activeInHierarchy;

        internal static T[] FindLoadedObjectArray<T>(Type type) where T : Object
        {
            var candidates = QueryCandidates(type);
            int count = 0;
            foreach (var candidate in candidates) if (QueryActive(candidate)) count++;
            if (count == 0) return Array.Empty<T>();
            var found = new T[count];
            int index = 0;
            foreach (var candidate in candidates)
                if (QueryActive(candidate)) found[index++] = (T)candidate.Target;
            return found;
        }

        internal static T FindLoadedObjects<T>(Type type, List<T> results) where T : Object
        {
            foreach (var candidate in QueryCandidates(type))
            {
                if (!QueryActive(candidate)) continue;
                if (results == null) return (T)candidate.Target;
                results.Add((T)candidate.Target);
            }
            return null;
        }

        internal static GameObject FindActiveGameObject(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (name.Contains('/'))
            {
                bool absolute=name[0]=='/';
                var trimmed=name.TrimStart('/');
                var slash=trimmed.IndexOf('/');
                var first=slash<0?trimmed:trimmed.Substring(0,slash);
                var rest=slash<0?null:trimmed.Substring(slash+1);
                GameObject Match(GameObject candidate)
                {
                    if(candidate.name!=first || !candidate.activeInHierarchy)return null;
                    if(rest==null)return candidate;
                    var found=candidate.transform.Find(rest);
                    return found!=null && found.gameObject.activeInHierarchy?found.gameObject:null;
                }
                if(absolute)
                {
                    foreach(var handle in loadOrder)
                        foreach(var root in scenes[handle].roots)
                            if(Match(root) is {} found)return found;
                }
                else
                    foreach(var candidate in EnumerateActiveGameObjects())
                        if(Match(candidate) is {} found)return found;
                return null;
            }
            foreach (var go in EnumerateActiveGameObjects())
                if (go.name == name) return go;
            return null;
        }
    }
}
