using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using DefineEnum;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace KatamariReroll.Data;

/// Project settings from globalgamemanagers: build scenes, tags, layers,
/// timing, script execution order and the Resources table.
public sealed class GameSettings
{
    public string[] BuildScenes = Array.Empty<string>();
    public readonly List<(string path, int fileId, long pathId)> Resources = new();
    public List<JsonElement> InputAxes = new();

    public static GameSettings Load(DumpStore store, UnityLoader loader)
    {
        var settings = new GameSettings();
        var file = store.Load("globalgamemanagers");
        foreach (var id in file.Order)
        {
            var record = file.RuntimeObjects[id];
            var d = SerializedFileData.Data(record);
            switch (SerializedFileData.Type(record))
            {
                case "BuildSettings":
                    var scenes = new List<string>();
                    foreach (var s in d.GetProperty("scenes").EnumerateArray()) scenes.Add(s.GetString());
                    settings.BuildScenes = scenes.ToArray();
                    break;
                case "TagManager":
                    var tags = new List<string>();
                    foreach (var t in d.GetProperty("tags").EnumerateArray()) tags.Add(t.GetString());
                    loader.SetCustomTags(tags);
                    var layers = new List<string>();
                    foreach (var l in d.GetProperty("layers").EnumerateArray()) layers.Add(l.GetString());
                    LayerMask.SetLayerNames(layers.ToArray());
                    break;
                case "TimeManager":
                    Time.fixedDeltaTime = FieldReader.F(d, "Fixed Timestep");
                    Time.maximumDeltaTime = FieldReader.F(d, "Maximum Allowed Timestep");
                    Time.timeScale = FieldReader.F(d, "m_TimeScale");
                    break;
                case "PhysicsManager":
                    Physics.gravity = FieldReader.V3(d.GetProperty("m_Gravity"));
                    Physics.queriesHitTriggers = FieldReader.Bool(d.GetProperty("m_QueriesHitTriggers"));
                    Physics.queriesHitBackfaces = FieldReader.Bool(d.GetProperty("m_QueriesHitBackfaces"));
                    if (d.TryGetProperty("m_LayerCollisionMatrix", out var matrix))
                    {
                        int layer = 0;
                        foreach (var row in matrix.EnumerateArray())
                        {
                            uint bits = row.GetUInt32();
                            for (int other = layer; other < 32; other++)
                                Physics.IgnoreLayerCollision(layer, other, (bits & (1u << other)) == 0);
                            if (++layer == 32) break;
                        }
                    }
                    break;
                case "InputManager":
                    foreach (var axis in d.GetProperty("m_Axes").EnumerateArray()) settings.InputAxes.Add(axis.Clone());
                    break;
                case "ResourceManager":
                    foreach (var pair in d.GetProperty("m_Container").EnumerateArray())
                    {
                        var pptr = pair[1];
                        settings.Resources.Add((pair[0].GetString(), pptr.GetProperty("m_FileID").GetInt32(), pptr.GetProperty("m_PathID").GetInt64()));
                    }
                    break;
                case "MonoManager":
                    ExecutionOrder(store, file, d);
                    break;
            }
        }
        return settings;
    }

    // MonoScripts carry their execution order.
    static void ExecutionOrder(DumpStore store, SerializedFileData manager, JsonElement d)
    {
        var order = new Dictionary<string, int>();
        foreach (var script in d.GetProperty("m_Scripts").EnumerateArray())
        {
            var target = store.Target(manager, script.GetProperty("m_FileID").GetInt32());
            var file = target != null ? store.Load(target) : null;
            if (file == null || !file.RuntimeObjects.TryGetValue(script.GetProperty("m_PathID").GetInt64(), out var record)) continue;
            var s = SerializedFileData.Data(record);
            var value = s.GetProperty("m_ExecutionOrder").GetInt32();
            if (value == 0) continue;
            var ns = s.GetProperty("m_Namespace").GetString();
            var name = s.GetProperty("m_ClassName").GetString();
            order[string.IsNullOrEmpty(ns) ? name : ns + "." + name] = value;
        }
        PlayerLoop.SetExecutionOrder(order);
    }
}

/// Scenes: build-list levels first, then scenes inside loaded bundles.
public sealed class DumpSceneSource : ISceneSource
{
    readonly DumpStore store;
    readonly UnityLoader loader;
    readonly Dictionary<string, string> bundleScenes = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Preparation> preparing = new(StringComparer.OrdinalIgnoreCase);
    /// `preparing`'s keys, first asked first: a Dictionary refills its freed slots, so its own order drifts.
    readonly List<string> preparingOrder = new();
    Task destinationRead;
    readonly List<Task> reads = new();
    AsyncOperation homePlanetLoad;
    Scene endingPrelude;
    const double PreparationBudgetMs = 2;
    /// A mission load is waiting and the loading screen has little else to do:
    /// most of a frame, so spreading the work barely lengthens it: 12 ms of a
    /// 60 fps one, 24 where the machine shows 30.
    const double LoadShare = 0.72;
    bool loadedLastFrame;
    double usualFrameMs = ShortestFrameMs;
    const double ShortestFrameMs = 1000 / 60.0, LongestFrameMs = 40;

    /// The frame time while no load is worked on, so that the work never raises
    /// its own share. A single long frame barely moves it.
    internal void MeasureFrame(double seconds) =>
        usualFrameMs += (Math.Clamp(seconds * 1000, ShortestFrameMs, LongestFrameMs) - usualFrameMs) * 0.1;
    internal double LoadBudgetMs => usualFrameMs * LoadShare;
    const long LargeRetiredSceneBytes = 64L << 20;
    const string HomePlanetScene = "UI_MainMenu";

    sealed class Preparation : IDisposable
    {
        public GameManager Owner;
        public Scene? Origin;
        public bool HomePlanet;
        public string Companion;
        public bool Required;
        /// One of the scenes LoadSinglePlayerGame is loading now.
        public bool Loading;
        /// Read its files now, but build it only when it is Loading.
        public bool ReadOnly;
        /// Serialized scene that loads before this one. Once it is neither
        /// being prepared nor open, the player went elsewhere: retire.
        public string After;
        public bool PrepareCameraPasses;
        public string DeferredBundle;
        public Action PrepareScripts;
        public Task<(SerializedFileData File, DumpAssetSource.BundleInfo Bundle)> Read;
        public DumpAssetSource.BundleInfo Bundle;
        public readonly UnityLoader.PreparedScene Scene = new();
        public IEnumerator<int> Steps;
        public Host.Render.NativeRenderHost.PreparedCameraPasses CameraPasses;
        public bool Ready;
        public bool IsLive() => Origin is { } origin && origin.IsValid();
        public void Dispose()
        {
            Origin = null;
            Steps?.Dispose();
            CameraPasses?.Dispose();
            Scene.Pipelines?.Dispose();
            Host.Render.NativeRenderHost.DiscardStagedMeshes(Scene.StagedMeshes);
            if (Read is { IsCompleted: false })
                _ = Read.ContinueWith(_ => Scene.Fonts.Dispose(), TaskScheduler.Default);
            else Scene.Fonts.Dispose();
        }
    }

    public DumpSceneSource(DumpStore store, UnityLoader loader)
    {
        this.store = store;
        this.loader = loader;
        // The player always opens build scene 0 first; read it ahead while
        // the host finishes starting up.
        ScenePrefetch.Start(store, "level0");
    }

    public void RegisterBundleScene(string scenePath, string serializedName)
    {
        bundleScenes[scenePath] = serializedName;
        bundleScenes[Path.GetFileNameWithoutExtension(scenePath)] = serializedName;
    }

    public bool Resolves(string nameOrPath) => bundleScenes.ContainsKey(nameOrPath);

    string SerializedName(string scenePath, int buildIndex)
    {
        if (buildIndex >= 0 && store.Has("level" + buildIndex)) return "level" + buildIndex;
        return bundleScenes.GetValueOrDefault(scenePath);
    }

    public static void PrepareNextArea(GameManager owner, GlobalWork work)
    {
        if (work.u8SwMapChange != 0) owner.StartCoroutine(HostPhysics.QueryWorld.WarmBounds(() => work.u8SwMapChange != 0));
        if (SceneManager.source is not DumpSceneSource source || work.mission == null ||
            work.mission.COMBINE_NAME.Length != 0 || work.u8GameInfoMode != GAMEINFO_MODE.GAMEINFO_MODE_1P) return;
        int next = work.startAreaNo + work.playArea + 1;
        if ((uint)next < (uint)work.missionPropSceneName.Length)
            source.PrepareArea(owner, work.missionPropSceneName[next]);
    }

    public static AsyncOperation LoadNextArea(GameManager owner, string name)
    {
        if (SceneManager.source is DumpSceneSource source && source.PrepareArea(owner, name))
            return SceneManager.LoadSceneAsync(name, LoadSceneMode.Additive,
                () => AssetBundleSimulator.Instance.GetAssetBundle(name));
        AssetBundleSimulator.Instance.GetAssetBundle(name);
        return SceneManager.LoadSceneAsync(name, LoadSceneMode.Additive);
    }

    internal DumpAssetSource.BundleInfo PreparedBundle(string group)
    {
        foreach (var state in preparing.Values)
            if (state.Bundle is { } bundle && string.Equals(bundle.Group, group, StringComparison.OrdinalIgnoreCase))
                return bundle;
        return null;
    }

    bool PrepareArea(GameManager owner, string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        var serialized = "BuildPlayer-" + name;
        var group = "bundle__" + name.ToLowerInvariant();
        if (!store.Has(serialized) || store.FilesOfGroup(group).Count == 0) return false;
        RegisterBundleScene(name, serialized);
        Prepare(serialized, group, owner);
        return true;
    }

    /// The King's talk before a mission: read and build the scenes that
    /// GlobalManager.LoadSinglePlayerGame will ask for. The loading screen
    /// stood still for about two seconds in the largest missions.
    public static void PrepareMission(Scene origin, GlobalWork work)
    {
        if (SceneManager.source is not DumpSceneSource source || work.mission == null) return;
        var names = SinglePlayerScenes(work);
        source.PrepareBundles(origin, names);
        foreach (var name in names)
            if (name != null && source.preparing.TryGetValue(source.BundleSceneFile(name), out var state)) state.Scene.Mission = true;
        Host.MissionData.ReadAhead(work);
    }

    // Another VS round draws its mission after this (GlobalWork.SetRandomMission):
    // only what all of them share is known.
    static string[] RetryScenes(GlobalWork work) => work.u8GameInfoMode == GAMEINFO_MODE.GAMEINFO_MODE_VS
        ? new[] { "st" + work.stageID, "UI_Pause", "GameMain", "UI_HUD_VS" } : SinglePlayerScenes(work);

    static string[] SinglePlayerScenes(GlobalWork work) => new[] { "st" + work.stageID,
        work.mission.COMBINE_NAME.Length != 0 ? work.mission.COMBINE_NAME
            : Array.Find(work.missionPropSceneName, name => !string.IsNullOrEmpty(name)),
        "UI_Pause", "GameMain", "UI_HUD" };

    /// Retry has no talk to work behind: read the mission's files again while the
    /// pause screen fades out. They are built once the old mission is gone.
    public static void PrepareRetry(Scene keep, GlobalWork work)
    {
        if (SceneManager.source is not DumpSceneSource source || work.mission == null) return;
        var names = RetryScenes(work);
        source.PrepareBundles(keep, names);
        foreach (var name in names)
            if (name != null && source.preparing.TryGetValue(source.BundleSceneFile(name), out var state)) state.ReadOnly = true;
    }

    /// GlobalManager.LoadSinglePlayerGame, scene `index` of the mission's list.
    /// Its first call queues the whole list, so a Retry, a VS game and a talk cut
    /// short build their scenes over the loading screen's frames, and the files
    /// of the next scene are read while the current one is built.
    public static AsyncOperation LoadMissionScene(List<string> names, int index)
    {
        string name = names[index];
        if (index == 0) Host.MissionGoal.Restore();
        if (SceneManager.source is DumpSceneSource source)
        {
            if (index == 0) source.PrepareLoad(SceneManager.GetActiveScene(), names);
            string file = source.BundleSceneFile(name);
            if (source.preparing.TryGetValue(file, out var state) && state.Loading)
            {
                // Opening the bundle parses its files: leave that to the reader.
                source.RegisterBundleScene(name, file);
                return SceneManager.LoadSceneAsync(name, LoadSceneMode.Additive,
                    () => AssetBundleSimulator.Instance.GetAssetBundle(name));
            }
        }
        AssetBundleSimulator.Instance.GetAssetBundle(name);
        return SceneManager.LoadSceneAsync(name, LoadSceneMode.Additive);
    }

    void PrepareLoad(Scene origin, List<string> names)
    {
        PrepareBundles(origin, names.ToArray());
        foreach (var name in names)
            if (preparing.TryGetValue(BundleSceneFile(name), out var state)) state.Required = state.Loading = state.Scene.Mission = state.Scene.Awaited = true;
        // Retry read a scene that this load does not use: it goes with this one.
        foreach (var state in preparing.Values)
            if (state.ReadOnly && !state.Loading) state.Origin = origin;
    }

    /// GameManager.Start: single-player missions end on Select and Result2; VS never does.
    public static void PrepareResult(GameManager owner, GlobalWork work)
    {
        if (work.u8GameInfoMode == GAMEINFO_MODE.GAMEINFO_MODE_1P) PrepareResult(owner);
    }

    public static void PrepareResult(GameManager owner)
    {
        var select = PrepareTransition(owner, "Select", ScenePrefetch.PrepareMissionScripts);
        // Select replaces GameMain before it requests Result2, so Result2
        // can't be owned by GameManager. It lives as long as Select's
        // preparation or scene; a quit or game over retires both.
        if (select != null && PrepareTransition(null, "Result2") is { } result)
            result.state.After = select.Value.serialized;
    }

    public static void PrepareGameOver(GameManager owner) =>
        PrepareTransition(owner, "GameOver", ScenePrefetch.PrepareGameOverScripts, prepareCameraPasses: true);

    public static void PrepareHomePlanet(Scene origin, StartsMover.STAR_KIND? planet = null)
    {
        if (SceneManager.source is DumpSceneSource source)
            source.PrepareHomePlanetReturn(origin, planet ?? StartsMover.firstStarKind);
    }

    /// LoadHomePlanet was called and the planet is not there yet. REROLL's load took the next frame; until ours is
    /// ready the screen that was left still runs, and must take no more input.
    public static bool GoingHome => SceneManager.source is DumpSceneSource { homePlanetLoad: { isDone: false } };

    public static AsyncOperation LoadHomePlanet(Scene origin)
    {
        if (SceneManager.source is not DumpSceneSource source)
            return SceneManager.LoadSceneAsync(HomePlanetScene);
        // A second confirm while the same return is pending would otherwise
        // consume the preparation on one load and cold-build the next one.
        if (source.homePlanetLoad is { isDone: false } pending) return pending;
        if (source.PrepareHomePlanetReturn(origin, StartsMover.firstStarKind) is { } menu)
        {
            menu.Required = true;
            if (menu.Companion is { } file && source.preparing.TryGetValue(file, out var guide))
                guide.Required = true;
        }
        return source.homePlanetLoad = SceneManager.LoadSceneAsync(HomePlanetScene);
    }

    Preparation PrepareHomePlanetReturn(Scene origin, StartsMover.STAR_KIND planet)
    {
        if (SceneFile(HomePlanetScene) is not { } menu) return null;
        // Prepare the initial planet's guide before submitting the planet's
        // render warm-up. The original callbacks still request the add-ons.
        string guide = planet switch
        {
            StartsMover.STAR_KIND.EARCH => null,
            StartsMover.STAR_KIND.KINOKO => SceneFile("UI_Kinoko"),
            _ => SceneFile("UI_OujiStar"),
        };
        if (guide != null) Prepare(guide, null, null, prepareCameraPasses: true, origin: origin).Scene.SkipScenePipelines = true;
        var state = Prepare(menu, null, null, ScenePrefetch.PrepareHubScripts, homePlanet: true, origin: origin);
        state.Companion = guide;
        return state;
    }

    public static void PrepareMenuReturn(Scene origin, string destination)
    {
        if (SceneManager.source is DumpSceneSource source && source.SceneFile(destination) is { } file)
            source.Prepare(file, null, null, prepareCameraPasses: true, origin: origin);
    }

    public static AsyncOperation LoadMenuReturn(Scene origin, string destination)
    {
        if (SceneManager.source is DumpSceneSource source && source.SceneFile(destination) is { } file)
            source.Prepare(file, null, null, prepareCameraPasses: true, origin: origin).Required = true;
        return SceneManager.LoadSceneAsync(destination);
    }

    static (string serialized, Preparation state)? PrepareTransition(GameManager owner, string name, Action prepareScripts = null,
        bool prepareCameraPasses = false)
    {
        if (SceneManager.source is DumpSceneSource source && SceneManager.Resolve(name, out var path, out var index) &&
            source.SerializedName(path, index) is { } serialized)
            return (serialized, source.Prepare(serialized, null, owner, prepareScripts, prepareCameraPasses: prepareCameraPasses));
        return null;
    }

    Preparation Prepare(string serialized, string bundleGroup, GameManager owner, Action prepareScripts = null,
        bool homePlanet = false, bool prepareCameraPasses = false, Scene? origin = null)
    {
        if (preparing.TryGetValue(serialized, out var existing))
        {
            existing.Owner = owner;
            if (origin.HasValue) existing.Origin = origin;
            return existing;
        }
        var state = new Preparation
        {
            Owner = owner,
            Origin = origin,
            HomePlanet = homePlanet,
            PrepareCameraPasses = prepareCameraPasses,
            PrepareScripts = prepareScripts,
        };
        // Speculative destinations have no pending load to satisfy. Wait
        // until the outgoing scene's draws are gone before reading them.
        if (!origin.HasValue) BeginRead(serialized, state, bundleGroup);
        Add(serialized, state);
        return state;
    }

    void BeginRead(string serialized, Preparation state, string bundleGroup)
    {
        loader.CopyCachedFonts(state.Scene.Fonts);
        state.Read = ScenePrefetch.Prepare(store, serialized, bundleGroup, state.PrepareScripts, state.Scene.Fonts,
            readTextures: state.HomePlanet || state.DeferredBundle != null ||
                (state.Origin.HasValue && state.PrepareCameraPasses));
        state.PrepareScripts = null;
        if (state.Origin.HasValue) destinationRead = state.Read;
        reads.RemoveAll(read => read.IsCompleted);
        reads.Add(state.Read);
    }

    /// The game is closing: wait for the scene reads still running (pausing starts the Home
    /// Planet's). Their workers create textures, which must not outlive the engine. One that takes a
    /// picture's pixels (WideArt) waits for this thread to answer the renderer.
    public static void FinishReads()
    {
        if (SceneManager.source is not DumpSceneSource source) return;
        ScenePrefetch.Closing = true;
        foreach (var read in source.reads)
            while (!((IAsyncResult)read).AsyncWaitHandle.WaitOne(10)) Godot.RenderingServer.ForceSync();
        source.reads.Clear();
    }

    // Use Result2's animation as lead time for its likely destination.
    // A replay or a different outcome may discard this advisory work.
    void PrepareDestination(Scene target)
    {
        if (target.name == "Result2")
        {
            if (!SingletonMonoBehaviour<GlobalWork>.IsGenerated()) return;
            var work = SingletonMonoBehaviour<GlobalWork>.Instance;
            if (work.siMission == null || work.siGame == null) return;
            bool firstMoon = work.playMission == GAMEINFO_MIS.GAMEINFO_MIS_10 &&
                work.siMission[(int)work.playMission].u16ClearCount == 1;
            if (firstMoon || (work.siGame.u8SwAllClear == 0 && GlobalManager.IsAllClear(work)))
                PrepareFrom("UI_Star", target);
            else
                PrepareHomePlanetReturn(target, StartsMover.firstStarKind);
        }
        else if (target.name == "UI_Star" && StarSky.endingMode)
        {
            // Ending2 starts the ending mission just after the star ceremony.
            // Build its detached scenes here; the original loader registers the
            // bundles, attaches their roots and runs scripts on the usual frames.
            endingPrelude = target;
            PrepareFrom("Ending", target);
            PrepareBundles(target, "stEND", "m_29_A", "GameDebug", "GameMain", "UI_Ending");
        }
        else if (target.name == "Ending")
        {
            // The Single load has just unloaded UI_Star. Keep its additive
            // preparations alive until the ending requests them or closes.
            foreach (var state in preparing.Values)
                if (state.Origin == endingPrelude) state.Origin = target;
        }
    }

    void PrepareBundles(Scene origin, params string[] names)
    {
        foreach (var name in names)
        {
            if (name == null) continue;
            string group = "bundle__" + name.ToLowerInvariant();
            string file = BundleSceneFile(name);
            if (!store.Has(file) || store.FilesOfGroup(group).Count == 0) continue;
            if (!preparing.TryGetValue(file, out var state))
                Add(file, state = new Preparation { DeferredBundle = group });
            state.Origin = origin;
        }
    }

    void Add(string serialized, Preparation state)
    {
        preparing.Add(serialized, state);
        preparingOrder.Remove(serialized);
        preparingOrder.Add(serialized);
    }

    string BundleSceneFile(string name) => SceneFile(name) ?? "BuildPlayer-" + name;

    string SceneFile(string name) =>
        SceneManager.Resolve(name, out var path, out var index) ? SerializedName(path, index) : null;

    void PrepareFrom(string name, Scene origin)
    {
        if (SceneFile(name) is not { } file) return;
        Prepare(file, null, null, origin: origin);
    }

    public bool CanActivate(string scenePath, int buildIndex)
    {
        if (SerializedName(scenePath, buildIndex) is not { } file || !preparing.TryGetValue(file, out var state))
            return true;
        if (!state.Required) return state.Origin.HasValue || state.Ready;
        return ReadyToMount(state) &&
            (state.Companion == null || !preparing.TryGetValue(state.Companion, out var guide) || ReadyToMount(guide)) &&
            (!state.HomePlanet || Host.Render.NativeRenderHost.HomePlanetRenderReady());
    }

    static bool ReadyToMount(Preparation state) => state.Ready &&
        Host.Render.NativeRenderHost.CameraPreparationReady(state.CameraPasses);

    public void PrepareFrame()
    {
        bool retiredDraws = Host.Render.NativeRenderHost.HasRetiredDraws;
        bool retiring = SceneManager.HasPendingOperations || retiredDraws;
        if (Host.ManagedGc.SceneTransitionActive && !retiring && !HasStagedTransition())
            Host.ManagedGc.EndSceneTransition();
        if (!retiring)
        {
            Host.ManagedGc.CollectRetired(ReleaseMission);
            Host.ManagedGc.CollectLoad(SideFiles.Forget);
        }
        if (builtFiles.Count > 0) DropBuiltFiles();
        UnloadWhenQuiet(retiring);
        if (!loadedLastFrame) MeasureFrame(Time.unscaledDeltaTime);
        loadedLastFrame = false;
        if (preparing.Count == 0) return;
        long mark = Stopwatch.GetTimestamp();
        bool preparingBundle = false, loading = false;
        if (destinationRead is { IsCompleted: true }) destinationRead = null;
        foreach (var serialized in preparingOrder)
            if (preparing.TryGetValue(serialized, out var state) && (state.Loading || state.ReadOnly))
            {
                loading |= state.Loading;
                // The next scene's files are read while this one is built.
                if (state.Read == null && destinationRead == null) BeginRead(serialized, state, state.DeferredBundle);
            }
        loadedLastFrame = loading;
        long end = mark + (long)((loading ? LoadBudgetMs : PreparationBudgetMs) * Stopwatch.Frequency / 1000);
        for (int i = 0; i < preparingOrder.Count; i++)
        {
            string serialized = preparingOrder[i];
            if (!preparing.TryGetValue(serialized, out var state)) { preparingOrder.RemoveAt(i--); continue; }
            if ((state.Owner is not null && !state.Owner) || (state.Origin is { } origin && !origin.IsValid()) ||
                (state.After != null && !preparing.ContainsKey(state.After) && !StillOpen(state.After)))
            {
                if (state.Read is { IsCompleted: false }) continue;
                state.Dispose();
                preparing.Remove(serialized);
                store.Forget(serialized);
                continue;
            }
            if (state.Ready || (state.ReadOnly && !state.Loading)) continue;
            // A requested transition remains pending while its preparation
            // runs. Only speculative preparation yields to pending loads.
            if (state.Origin.HasValue && !state.Loading && (retiredDraws || (!state.Required && retiring))) continue;
            if (state.DeferredBundle != null)
            {
                // The ceremony gives all five bundles ample lead time. Parse
                // and build one at a time to bound peak side data and GC work.
                if (preparingBundle) continue;
                preparingBundle = true;
            }
            if (state.Read == null)
            {
                // Only one speculative reader at a time. It may allocate
                // decompression buffers, indexes and side-file payloads.
                if (destinationRead is { IsCompleted: false }) continue;
                BeginRead(serialized, state, state.DeferredBundle);
            }
            if (!state.Read.IsCompleted) continue;
            try
            {
                if (state.Steps == null)
                {
                    long begin = FrameProfile.Enabled ? FrameProfile.Now : 0;
                    var (file, bundle) = state.Read.GetAwaiter().GetResult();
                    state.Bundle = bundle;
                    state.Steps = loader.PrepareScene(file, state.Scene, state.HomePlanet ? state.IsLive : null).GetEnumerator();
                    if (begin != 0) FrameProfile.Section("prepare.begin", begin);
                }
                while (Stopwatch.GetTimestamp() < end)
                {
                    if (loader.PrepareStep(state.Scene, state.Steps)) continue;
                    long finish = FrameProfile.Enabled ? FrameProfile.Now : 0;
                    if (state.PrepareCameraPasses)
                        state.CameraPasses = Host.Render.NativeRenderHost.PrepareCameraPasses(state.Scene.Roots);
                    if (finish != 0) { FrameProfile.Section("prepare.cameraPasses", finish); finish = FrameProfile.Now; }
                    state.Scene.Fonts.Dispose();
                    if (finish != 0) FrameProfile.Section("prepare.release", finish);
                    state.Ready = true;
                    state.Steps.Dispose();
                    state.Steps = null;
                    if (KatamariReroll.Host.Render.MaterialBridge.TraceCompiles)
                        Godot.GD.Print($"[hitch] scene prepared {serialized} frame {Godot.Engine.GetProcessFrames()}");
                    break;
                }
            }
            catch (Exception e)
            {
                state.Dispose();
                preparing.Remove(serialized);
                UnityEngine.Debug.LogWarning($"Preparing {serialized}: {e.Message}");
            }
            if (Stopwatch.GetTimestamp() >= end) break;
        }
        if (FrameProfile.Enabled) FrameProfile.Section("scene.prepare", mark);
    }

    public bool Build(string scenePath, int buildIndex, Scene target)
    {
        var serialized = SerializedName(scenePath, buildIndex);
        if (serialized == null) return false;
        long retiredBytes = ForgetClosedScenes(serialized);
        if (retiredBytes >= LargeRetiredSceneBytes && HasStagedTransition(opening: serialized))
            Host.ManagedGc.BeginSceneTransition();
        PrepareDestination(target);
        if (preparing.Remove(serialized, out var prepared))
        {
            using var releaseUnused = prepared;
            if (prepared.Companion is { } guideFile && preparing.TryGetValue(guideFile, out var companion))
                companion.Origin = target;
            if (prepared.Ready)
            {
                long activate = FrameProfile.Enabled ? FrameProfile.Now : 0;
                UnityLoader.ActivateScene(prepared.Scene, target);
                prepared.CameraPasses?.Activate();
                prepared.Scene.Pipelines?.Activate();
                if (activate != 0) FrameProfile.Section("scene.activate", activate);
                Built(serialized, target);
                return true;
            }
        }
        ScenePrefetch.Start(store, serialized);
        long mark = UnityEngine.FrameProfile.Enabled ? UnityEngine.FrameProfile.Now : 0;
        var file = store.Load(serialized);
        if (mark != 0) { UnityEngine.FrameProfile.Section("scene.read", mark); mark = UnityEngine.FrameProfile.Now; }
        if (file == null) return false;
        loader.BuildScene(file, target);
        if (mark != 0) UnityEngine.FrameProfile.Section("scene.build", mark);
        Built(serialized, target);
        return true;
    }

    // Scene files built into a Scene. Unity frees a scene's data when the
    // scene unloads; drop the parsed dump (up to ~190 MiB for a stage) of a
    // scene that has closed so visited stages do not stay resident. A revisit
    // re-reads it from disk, as Unity does.
    readonly List<(string file, Scene scene)> builtScenes = new();

    // A scene's own file is read once, to build it. Its parsed text and index
    // (194 MB for the biggest mission) are dropped as soon as no read-ahead
    // worker is still walking them; the shared assets beside it stay, since a
    // prop can still ask for one during play. The size counts as retired when
    // the scene closes.
    readonly List<string> builtFiles = new();
    readonly Dictionary<string, int> droppedBytes = new(StringComparer.OrdinalIgnoreCase);

    void Built(string serialized, Scene target)
    {
        if (target.name == HomePlanetScene) Host.ManagedGc.HomePlanetBuilt();
        if (target.name is "UI_HUD" or "UI_HUD_vs") Host.ManagedGc.MissionBuilt(); // a mission's last scene
        builtScenes.Add((serialized, target));
        builtFiles.Add(serialized);
    }

    /// The assets of a mission that was left. One in use stays the same object; the rest are read again when needed.
    void ReleaseMission() =>
        loader.ReleaseAssets(file => DumpAssetSource.MissionScene(file) is { } scene && !InUse("BuildPlayer-" + scene));

    void DropBuiltFiles()
    {
        for (int i = builtFiles.Count - 1; i >= 0; i--)
        {
            string file = builtFiles[i];
            if (ScenePrefetch.IsRunning(file) || preparing.ContainsKey(file)) continue;
            builtFiles.RemoveAt(i);
            int bytes = store.ReleaseIndex(file);
            if (bytes > 0) droppedBytes[file] = bytes;
            letGo += bytes;
        }
    }

    // A load leaves its files parsed, about 200 MB in every mission, for the few records something may
    // still ask for. Once nothing has been read or built for a while, only their packed form stays.
    // What the load left dead is collected when its last pictures and meshes have been given up too.
    const long QuietMs = 1500, CollectMs = 15_000;
    int parsedBlocks;
    long quietSince, unloadedAt, letGo;
    Task packing;

    void UnloadWhenQuiet(bool retiring)
    {
        int parsed = DumpRecords.ParsedBlocks;
        if (parsed == 0 && letGo == 0) return;
        long now = Environment.TickCount64;
        if (parsed != parsedBlocks || retiring || !Settled())
        {
            parsedBlocks = parsed;
            quietSince = now;
            packing = null;
            return;
        }
        if (now - quietSince < QuietMs) return;
        if (parsed != 0)
        {
            packing ??= store.Pack();
            if (!packing.IsCompleted) return;
            packing = null;
            DumpRecords.Unloaded(parsed);
            parsedBlocks = 0;
            letGo += store.Unload();
            unloadedAt = now;
        }
        else if (!SideFiles.Holding || now - unloadedAt > CollectMs)
        {
            Host.ManagedGc.LoadSettled(letGo);
            letGo = 0;
        }
    }

    bool Settled()
    {
        foreach (var state in preparing.Values) if (!state.Ready) return false;
        foreach (var read in reads) if (!read.IsCompleted) return false;
        return !ScenePrefetch.AnyRunning && !Host.ManagedGc.SceneTransitionActive;
    }

    internal bool IsPreparing(string serialized) => preparing.ContainsKey(serialized);

    /// Tests: the order scenes are prepared in, and how far one has come.
    internal IEnumerable<string> Preparing => preparingOrder.FindAll(preparing.ContainsKey);
    internal bool HasRead(string serialized) => preparing.TryGetValue(serialized, out var state) && state.Read is { IsCompleted: true };
    internal bool IsBuilding(string serialized) => preparing.TryGetValue(serialized, out var state) && state.Steps != null;

    internal bool HasStagedTransition(string opening = null)
    {
        // Per-area preparations have an owning GameManager and can wait for
        // the player for the rest of a mission. They don't extend a handoff.
        // Result2 waits on Select's preparation, which GameManager owns, so
        // it joins the handoff only once Select is open; `opening` is the
        // scene being built now, whose preparation Build hasn't retired yet.
        foreach (var p in preparing.Values)
            if (p.Owner is null && (p.After == null || p.After == opening || !preparing.ContainsKey(p.After))) return true;
        return false;
    }

    long ForgetClosedScenes(string next)
    {
        long releasedBytes = 0;
        for (var i = builtScenes.Count - 1; i >= 0; i--)
        {
            var (name, scene) = builtScenes[i];
            // Wait for a read-ahead that may not have reached its Load yet.
            if (scene.IsValid() || ScenePrefetch.IsRunning(name) || preparing.ContainsKey(name)) continue;
            builtScenes.RemoveAt(i);
            if (string.Equals(name, next, StringComparison.OrdinalIgnoreCase) || StillOpen(name)) continue;
            releasedBytes += loader.ReleaseSource(name);
            if (droppedBytes.Remove(name, out int dropped)) releasedBytes += dropped;
            if (ScenePrefetch.Companion(name) is string companion) releasedBytes += loader.ReleaseSource(companion);
        }
        return releasedBytes;
    }

    internal bool InUse(string serialized) => IsPreparing(serialized) || StillOpen(serialized);

    bool StillOpen(string name)
    {
        foreach (var (other, scene) in builtScenes)
            if (scene.IsValid() && string.Equals(other, name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

/// Resources and AssetBundles over the dumped files.
public sealed class DumpAssetSource : IAssetSource
{
    readonly DumpStore store;
    readonly UnityLoader loader;
    readonly GameSettings settings;
    readonly DumpSceneSource scenes;
    readonly Dictionary<AssetBundle, BundleInfo> bundles = new();
    readonly Dictionary<string, AssetBundle> bundlesByName = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> closedGroups = new(StringComparer.OrdinalIgnoreCase);

    internal sealed class BundleInfo
    {
        public string Group;
        public string Main;
        public readonly List<(string path, JsonElement pptr)> Container = new();
        public readonly List<string> Scenes = new();
    }

    public DumpAssetSource(DumpStore store, UnityLoader loader, GameSettings settings, DumpSceneSource scenes)
    {
        this.store = store;
        this.loader = loader;
        this.settings = settings;
        this.scenes = scenes;
        // The first scene's scripts call Resources.Load during their Awake;
        // parse the Resources table's files while the host finishes starting.
        var manager = store.Load("globalgamemanagers");
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, fileId, _) in settings.Resources)
            if (store.Target(manager, fileId) is { } target) targets.Add(target);
        store.Prefetch(targets);
    }

    static bool Matches(Object o, Type type) => o != null && type.IsInstanceOfType(o);

    public Object LoadResource(string path, Type type)
    {
        var key = path.ToLowerInvariant();
        var resources = loader.AssetContext("globalgamemanagers");
        foreach (var (p, fileId, pathId) in settings.Resources)
        {
            if (p != key) continue;
            var target = store.Target(resources.File, fileId);
            var context = target != null ? loader.AssetContext(target) : null;
            if (context == null) continue;
            var o = loader.Get(context, pathId);
            if (Matches(o, type)) return o;
        }
        return null;
    }

    public Object[] LoadAllResources(string path, Type type)
    {
        var key = path.ToLowerInvariant().TrimEnd('/');
        var resources = loader.AssetContext("globalgamemanagers");
        var found = new List<Object>();
        foreach (var (p, fileId, pathId) in settings.Resources)
        {
            if (key.Length > 0 && p != key && !p.StartsWith(key + "/", StringComparison.Ordinal)) continue;
            var target = store.Target(resources.File, fileId);
            var context = target != null ? loader.AssetContext(target) : null;
            if (context == null) continue;
            var o = loader.Get(context, pathId);
            if (Matches(o, type)) found.Add(o);
        }
        return found.ToArray();
    }

    public AssetBundle LoadBundle(string path)
    {
        var name = Path.GetFileName(path);
        if (bundlesByName.TryGetValue(name, out var existing) && existing) return existing;
        var group = "bundle__" + name.ToLowerInvariant();
        var files = store.FilesOfGroup(group);
        if (files.Count == 0)
        {
            Debug.LogError($"AssetBundle not found: {path}");
            return null;
        }
        var info = scenes.PreparedBundle(group);
        if (info == null)
        {
            // Parse the bundle's files side by side; the scan below stays in order.
            if (files.Count > 1) store.Prefetch(files);
            info = ReadBundleInfo(store, group, files);
        }
        foreach (var scenePath in info.Scenes)
        {
            var sceneName = Path.GetFileNameWithoutExtension(scenePath);
            var serialized = "BuildPlayer-" + sceneName;
            if (store.Has(serialized)) scenes.RegisterBundleScene(scenePath, serialized);
        }
        var bundle = new AssetBundle { name = name, path = path };
        bundles[bundle] = info;
        bundlesByName[name] = bundle;
        closedGroups.Remove(group);
        return bundle;
    }

    const int AssetBundleClass = 142;

    internal static BundleInfo ReadBundleInfo(DumpStore store, string group, IReadOnlyList<string> files)
    {
        var info = new BundleInfo { Group = group };
        foreach (var fileName in files)
        {
            var file = store.Load(fileName);
            foreach (var id in file.Order)
            {
                if (file.RuntimeObjects.ClassId(id) != AssetBundleClass) continue;
                var record = file.RuntimeObjects[id];
                info.Main = file.Name;
                var d = SerializedFileData.Data(record);
                var isScenes = FieldReader.Bool(d.GetProperty("m_IsStreamedSceneAssetBundle"));
                foreach (var entry in d.GetProperty("m_Container").EnumerateArray())
                {
                    var assetPath = entry[0].GetString();
                    if (isScenes) info.Scenes.Add(assetPath);
                    else info.Container.Add((assetPath, entry[1].GetProperty("asset").Clone()));
                }
            }
        }
        info.Main ??= files[0];
        return info;
    }

    BundleInfo Info(AssetBundle bundle) => bundles.TryGetValue(bundle, out var info) ? info : null;

    public Object LoadFromBundle(AssetBundle bundle, string name, Type type)
    {
        var info = Info(bundle);
        if (info == null) return null;
        var context = loader.AssetContext(info.Main);
        foreach (var (path, pptr) in info.Container)
        {
            if (!string.Equals(path, name, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(Path.GetFileNameWithoutExtension(path), name, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase)) continue;
            var o = loader.Resolve(context, pptr);
            if (Matches(o, type)) return o;
        }
        // Manifest bundles name their single asset by object name.
        var file = context.File;
        foreach (var id in file.Order)
        {
            var record = file.RuntimeObjects[id];
            var d = SerializedFileData.Data(record);
            if (d.ValueKind != JsonValueKind.Object || !d.TryGetProperty("m_Name", out var objectName) || objectName.ValueKind != JsonValueKind.String) continue;
            if (!string.Equals(objectName.GetString(), name, StringComparison.OrdinalIgnoreCase)) continue;
            var o = loader.Get(context, id);
            if (Matches(o, type)) return o;
        }
        return null;
    }

    public Object[] LoadAllFromBundle(AssetBundle bundle, Type type)
    {
        var info = Info(bundle);
        if (info == null) return Array.Empty<Object>();
        var context = loader.AssetContext(info.Main);
        var found = new List<Object>();
        foreach (var (_, pptr) in info.Container)
        {
            var o = loader.Resolve(context, pptr);
            if (Matches(o, type) && !found.Contains(o)) found.Add(o);
        }
        return found.ToArray();
    }

    public string[] BundleAssetNames(AssetBundle bundle)
    {
        var info = Info(bundle);
        return info == null ? Array.Empty<string>() : info.Container.ConvertAll(c => c.path).ToArray();
    }

    public string[] BundleScenePaths(AssetBundle bundle) => Info(bundle)?.Scenes.ToArray() ?? Array.Empty<string>();

    // Loaded objects stay valid; Unity keeps them alive after Unload(false).
    public void UnloadBundle(AssetBundle bundle, bool unloadAllLoadedObjects)
    {
        if (bundles.Remove(bundle, out var info)) closedGroups.Add(info.Group);
        bundlesByName.Remove(bundle.name);
    }

    // REROLL closes bundles before its unused-assets sweep. Reopened groups
    // stay warm. A retained object can still resolve new dependencies by ID.
    public void UnloadUnusedAssets()
    {
        // The recovered loader sweeps unused assets under its loading fade
        // and then requests its own background full collection.
        Host.ManagedGc.EndSceneTransition();
        Host.Render.NativeRenderHost.ReleaseUnusedTargets();
        foreach (var group in closedGroups)
            foreach (var file in store.FilesOfGroup(group))
                loader.ReleaseSource(file);
        closedGroups.Clear();
        if (SingletonMonoBehaviour<GlobalWork>.IsGenerated() && SingletonMonoBehaviour<GlobalWork>.Instance is { mission: not null } work)
            loader.ReleaseAssets(file => MissionScene(file) is { } scene && !UsedBy(work, scene) && !scenes.InUse("BuildPlayer-" + scene));
    }

    // Each stage and prop area has a file of its own meshes, textures and
    // materials. Every one visited stayed loaded, about 100 MB a mission. The
    // menus' and the HUD's assets come back after every mission, so they stay.
    const string ScenePrefix = "BuildPlayer-", AssetSuffix = ".sharedAssets";
    internal static string MissionScene(string file) =>
        file.EndsWith(AssetSuffix, StringComparison.OrdinalIgnoreCase) &&
        (file.StartsWith(ScenePrefix + "st", StringComparison.OrdinalIgnoreCase) || file.StartsWith(ScenePrefix + "m_", StringComparison.OrdinalIgnoreCase))
            ? file[ScenePrefix.Length..^AssetSuffix.Length] : null;

    /// Whether the mission being played or loaded has `scene` as its stage or as one of its areas.
    static bool UsedBy(GlobalWork work, string scene) =>
        string.Equals(scene, "st" + work.stageID, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(scene, work.mission.COMBINE_NAME, StringComparison.OrdinalIgnoreCase) ||
        Array.Exists(work.missionPropSceneName, area => string.Equals(area, scene, StringComparison.OrdinalIgnoreCase));
}
