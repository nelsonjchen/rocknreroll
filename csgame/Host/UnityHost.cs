using System;
using System.IO;
using Godot;
using KatamariReroll.Data;
using UnityEngine.SceneManagement;

namespace KatamariReroll.Host;

/// Boots the recovered game: installs data sources and engine backends,
/// loads build scene 0 (AppStart) and drives Unity's player loop.
///
/// User args (after `--`): `--frames N` quits after N frames, and
/// `--trace-scenes` logs scene loads and unloads.
public partial class UnityHost : Node
{
    public readonly record struct FrameMeasurement(int Frame, double PlayerLoopMs, double RenderFlushMs, double EndOfFrameMs, long AllocatedBytes)
    {
        public bool HasThreadCpuTime { get; init; }
        public double PlayerLoopCpuMs { get; init; }
        public double RenderFlushCpuMs { get; init; }
        public double EndOfFrameCpuMs { get; init; }
    }
    /// Opt-in test hook. Normal frames perform no clock/allocation sampling.
    public static Action<FrameMeasurement> DebugFrameMeasurement;
    int frameLimit = -1;
    int frames;
    Render.NativeRenderHost renderer;
    Render.CaptureProbe capture;
    NativeInputBackend input;
    NativeMovieBackend movies;
    NativeAudioBackend audio;
    MobilePresentation mobile;
    public Viewport GameViewport => mobile?.GameViewport ?? GetViewport();
    public Node RenderRoot => mobile?.GameViewport ?? (Node)this;

    public static UnityHost Instance { get; private set; }
    public DumpStore Store { get; private set; }
    public UnityLoader Loader { get; private set; }
    public GameSettings Settings { get; private set; }
    static readonly SimulationNativeMethods.myCallbackPrintDelegate NativeProbePrint = text => GD.Print($"[native-probe] callback: {text}");

    public override void _Ready()
    {
        Instance = this;
        WindowsFullScreen.Install(GetTree().Root);
        EngineQuit.Install(GetTree().Root);
        Setup.SettingsOverlay.InstallShortcut(GetTree().Root);
        SaveFlow.Install();
        var args = LaunchArgs.Get();
        UnityEngine.Application.runInBackground = BackgroundPause.RunsInBackground(args);
        BackgroundPause.Started(GetTree());
        SimulationLibrary.TraceBindings = Array.IndexOf(args, "--trace-native") >= 0;
        if (Array.IndexOf(args, "--android-native-probe") >= 0)
        {
            SetProcess(false);
            SimulationLibrary.TraceBindings = true;
            SimulationLibrary.Install();
            GD.Print("[native-probe] before SetGravity");
            SimulationNativeMethods.SetGravity(0, -9.8f, 0);
            GD.Print("[native-probe] after SetGravity; before callback");
            SimulationNativeMethods.TakesCallbackPrint(NativeProbePrint, "Android callback roundtrip");
            GD.Print($"[native-probe] PASS ABI/state allocation/callback; uninitialized radius={SimulationNativeMethods.GetKatamariRadius(0)}");
            var monoFileIndex = Array.IndexOf(args, "--native-mono-file");
            if (monoFileIndex >= 0 && monoFileIndex + 1 < args.Length)
            {
                var bytes = File.ReadAllBytes(args[monoFileIndex + 1]);
                var pinned = System.Runtime.InteropServices.GCHandle.Alloc(bytes, System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    GD.Print($"[native-probe] before tutorial MonoInitStart bytes={bytes.Length} sha256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))}");
                    SimulationNativeMethods.MonoInitWithUnityPlacements(pinned.AddrOfPinnedObject(), 28, 0, 12, 0, 0, 0);
                    GD.Print("[native-probe] after tutorial MonoInitStart; before Init");
                    SimulationNativeMethods.Init(0, 0, 28);
                    GD.Print($"[native-probe] PASS tutorial initialization; radius={SimulationNativeMethods.GetKatamariRadius(0)}");
                }
                finally { pinned.Free(); }
            }
            return;
        }
        CollisionDebugView.Configure(args);
        try { DebugMission.Configure(args); DebugProgress.Configure(args); }
        catch (Exception error) { GD.PushError("[start-mission] " + error.Message); GetTree().Quit(2); SetProcess(false); return; }
        var traceScenes = false;
        string captureDirectory = null;
        bool returningTitle = false;
        string dofProbe = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--frames" && i + 1 < args.Length) frameLimit = int.Parse(args[++i]);
            else if (args[i] == "--trace-scenes") { traceScenes = true; NativeMovieBackend.Trace = true; NativeAudioBackend.Trace = true; }
            else if (args[i] == "--trace-hitches") { traceScenes = true; TraceHitches(); }
            else if (args[i] == "--capture-title" && i + 1 < args.Length) captureDirectory = args[++i];
            else if (args[i] == "--screen-capture" && i + 1 < args.Length) screenCapture = args[++i];
            else if (args[i] == "--screen-capture-every" && i + 1 < args.Length) screenCaptureEvery = Math.Max(1, int.Parse(args[++i]));
            else if (args[i] == "--returning-title-fixture") returningTitle = true;
            else if (args[i] == "--debug-keys") debugKeys = true;
            else if (args[i] == "--tutorial-replay") TutorialReplay.Enabled = true;
            else if (args[i] == "--tutorial-easy-art") TutorialFixes.EasyArt = TutorialFixes.EasyArtFlag = true;
            else if (args[i] == "--fix-easy-tutorial-dash") TutorialFixes.EasyDash = true;
            else if (args[i] == "--trace-input") QuickTurnTrace.Enabled = true;
            else if (args[i] == "--depth-of-field" && i + 1 < args.Length) Render.DepthOfField.Override = args[++i] != "off";
            else if (args[i] == "--ps2-see-through") Render.SeeThrough.Enabled = true;
            else if (args[i] == "--ps2-house-camera") Ps2HouseCamera.Enabled = true;
            else if (args[i] == "--dof-probe" && i + 1 < args.Length) dofProbe = args[++i];
        }
        // Android strips launcher arguments; adb can create this opt-in file instead.
        if (Godot.FileAccess.FileExists("user://trace-input")) QuickTurnTrace.Enabled = true;
        if (Godot.FileAccess.FileExists("user://ps2-see-through")) Render.SeeThrough.Enabled = true;
        if (Godot.FileAccess.FileExists("user://ps2-house-camera")) Ps2HouseCamera.Enabled = true;

        if (!DebugProgress.Enabled) RenamedUserData.Migrate();

        audio = new NativeAudioBackend(this);
        UnityEngine.AudioSource.backend = audio;

        var repo = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), ".."));
        var androidData = Platform.GameDataFolder.AndroidData;
        // Desktop without a development checkout: the setup build's game-data
        // (Platform/GameDataFolder), complete for the REROLL copy it recorded.
        string builtReroll = null;
        if (!OS.HasFeature("android") && !Directory.Exists(Path.Combine(repo, "local/imported/cs"))
            && Import.GameImport.ReadRecord(Platform.GameDataFolder.Root)?["reroll"]?.GetValue<string>() is { } recorded
#if RECOVERED_ALC
            && Import.GameImport.Complete(Platform.GameDataFolder.Root, recorded, withCode: true))
#else
            && Import.GameImport.Complete(Platform.GameDataFolder.Root, recorded))
#endif
            builtReroll = recorded;
        UnityEngine.Application.DataRoot = System.Environment.GetEnvironmentVariable("KATAMARI_DATA")
            ?? (OS.HasFeature("android") ? Path.Combine(androidData, "retail")
                : builtReroll != null ? Path.Combine(builtReroll, "katamari_Data") : Path.Combine(repo, "local/reroll/katamari_Data"));
        // A setup build decodes sound from REROLL's banks: read the Vorbis setup
        // headers now, off the main thread, so the first sound doesn't wait.
        if (builtReroll != null)
        {
            var rerollData = UnityEngine.Application.DataRoot;
            System.Threading.Tasks.Task.Run(() => { try { Import.RerollAudio.SetupHeaders(rerollData); } catch (Exception) { } });
        }
        UnityEngine.Application.UserRoot = Path.Combine(OS.GetUserDataDir(), "reroll");
        DebugProgress.SelectProfile(repo);
        Directory.CreateDirectory(UnityEngine.Application.UserRoot);
        // The player's Sound switch (in the settings just found); test runs are always muted.
        AudioOutput.Configure(args);
        TutorialFixes.ReadSwitch();
        var importRoot = System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT") ?? (OS.HasFeature("android") ? Path.Combine(androidData, "cs")
            : builtReroll != null ? Path.Combine(Platform.GameDataFolder.Root, "cs") : Path.Combine(repo, "local/imported/cs"));
        // Readers that resolve the import on their own (Host/UsMode's game-data/us,
        // MaterialBridge) find it through KATAMARI_IMPORT; launch already checked it.
        if (builtReroll != null && System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT") == null)
            System.Environment.SetEnvironmentVariable("KATAMARI_IMPORT", importRoot);
        UsMode.VoiceReplacements.Prewarm();
        if (builtReroll != null) GD.Print($"[game-data] {Platform.GameDataFolder.Root} (REROLL at {builtReroll})");
        if (OS.HasFeature("android")) GD.Print($"[android-data] {androidData}");

        if (captureDirectory != null) capture = new Render.CaptureProbe(this, captureDirectory, returningTitle);
        SimulationLibrary.Install();
        if (!SimulationLibrary.Probe(out var simulationError))
        {
            GD.PushError($"[simulation] {simulationError}");
            if (DisplayServer.GetName() != "headless")
            {
                // Test windows (--qa-output) must not wait on a modal alert; they exit with the error logged.
                if (Array.IndexOf(args, "--qa-output") < 0 && !OS.HasFeature("android"))
                    OS.Alert($"The game's simulation library could not be loaded.\n\n{simulationError}", "Rock and Reroll");
                SetProcess(false);
                GetTree().Quit(1);
                return;
            }
        }
        var movieRoot = System.Environment.GetEnvironmentVariable("KATAMARI_MOVIES")
            ?? Path.GetFullPath(Path.Combine(importRoot, "../reroll/movies"));
        // The player's own .usm films play directly; KATAMARI_MOVIES forces the
        // imported Theora films (data without .usm files, comparisons).
        var usmRoot = System.Environment.GetEnvironmentVariable("KATAMARI_MOVIES") != null ? null
            : Path.Combine(UnityEngine.Application.DataRoot, "StreamingAssets", "Movies");
        movies = new NativeMovieBackend(this, movieRoot, usmRoot);
        CriMana.Player.backend = movies;
        AndroidPadMapping.Install();
        Rewired.ReInput.Initialize();
        if ((OS.HasFeature("android") || Array.IndexOf(args, "--touch-controls") >= 0) && Array.IndexOf(args, "--no-touch-controls") < 0)
        {
            mobile = new MobilePresentation { ProcessPriority = -100 }; AddChild(mobile);
        }
        // Android Back and focus loss reach the game as REROLL's own pad input.
        if (SystemPause.TryCreate() is { } systemPause) AddChild(systemPause);
        renderer = new Render.NativeRenderHost(this);
        UnityEngine.RenderHost.Current = renderer;
        current = this;
        GetTree().Root.SizeChanged += WindowChanged;
        Platform.DisplayDensity.Changed += WindowChanged;
        var animator = new Render.NativeAnimator();
        UnityEngine.Animator.backend = animator;
        UnityEngine.PlayerLoop.BeforeLateUpdate = animator.Tick;
        // Wide screens (desktop setting, default on): fill windows from 4:3 to 32:9.
        WideScreen.Install(this, () => (renderer.ScreenWidth, renderer.ScreenHeight));
        UnityEngine.PlayerLoop.BeforeStarts = () => Render.NativeCanvas.PrepareRoots(renderer.ScreenWidth, renderer.ScreenHeight);
        Store = new DumpStore(importRoot);
        Loader = new UnityLoader(Store);
        Settings = GameSettings.Load(Store, Loader);
        input = new NativeInputBackend();
        UnityEngine.Input.backend = input;
        var scenes = new DumpSceneSource(Store, Loader);
        SceneManager.SetBuildScenes(Settings.BuildScenes);
        SceneManager.source = scenes;
        UnityEngine.Resources.source = new DumpAssetSource(Store, Loader, Settings, scenes);
        Rewired.ReInput.Initialize();
        if (OS.HasFeature("android"))
            foreach (var id in Render.EngineValues.ConnectedPads())
                GD.Print($"[android-controller] id={id} name={Godot.Input.GetJoyName(id)} guid={Godot.Input.GetJoyGuid(id)} mapped={Godot.Input.IsJoyKnown(id)}");
        PadSharing.Install();
        DepthOfFieldOption.Install();
        SavedResolution.Install();
        EdgeSmoothing.Install();
        PlanetPicture.Install();
        MacFullScreen.Install(this);
        MacKeyboard.Install(this);
        DualSenseHaptics.Install(this);
        MacMenu.Install(this);
        WindowsQuit.Install();
        MacMenu.AddGameItems(Platform.StandaloneSettings.GameLanguage);
        Platform.Region.SortFor(Platform.StandaloneSettings.GameLanguage);
        OptionsPage.Install();
        UnityEngine.Physics.backend = new HostPhysics.QueryWorld();

        if (traceScenes)
        {
            SceneManager.sceneLoaded += (scene, mode) =>
                GD.Print($"[scene] loaded {scene.name} ({mode}) frame {UnityEngine.Time.frameCount} roots {scene.rootCount} ms {Time.GetTicksMsec()}");
            SceneManager.sceneUnloaded += scene => GD.Print($"[scene] unloaded {scene.name} frame {UnityEngine.Time.frameCount} ms {Time.GetTicksMsec()}");
        }

        if (debugKeys) { debugOverlay = new DebugOverlay(); AddChild(debugOverlay); }
        if (Array.IndexOf(args, "--auto-roll") >= 0) AddChild(new AutoRoll());
        if (dofProbe != null) AddChild(new DepthOfFieldProbe(dofProbe, Array.IndexOf(args, "--dof-probe-quality") >= 0));
        var orbitProbe = Array.IndexOf(args, "--batch-orbit-probe");
        if (orbitProbe >= 0 && orbitProbe + 2 < args.Length) AddChild(new Render.BatchOrbitProbe(args[orbitProbe + 1], args[orbitProbe + 2]));
        var seeThroughProbe = Array.IndexOf(args, "--see-through-probe");
        if (seeThroughProbe >= 0 && seeThroughProbe + 2 < args.Length) AddChild(new SeeThroughProbe(args[seeThroughProbe + 1], args[seeThroughProbe + 2]));
        profileWindows = Array.IndexOf(args, "--profile-frames") >= 0;
        FrameSpikeRecorder spikes; SimPerf simPerf;
        try { spikes = FrameSpikeRecorder.FromArgs(args); simPerf = SimPerf.FromArgs(args); }
        catch (ArgumentException error) { GD.PushError(error.Message); GetTree().Quit(2); SetProcess(false); return; }
        UnityEngine.FrameProfile.Enabled = profileWindows || spikes != null;
        UnityEngine.FrameProfile.Draws = UnityEngine.FrameProfile.Enabled && Array.IndexOf(args, "--profile-draws") >= 0;
        if (UnityEngine.FrameProfile.Enabled) { Timeline = new FrameTimeline { Spikes = spikes, ProfileWindows = profileWindows }; AddChild(Timeline); }
        if (simPerf != null) AddChild(simPerf);
        SceneManager.LoadScene(0);
    }

    public override void _ExitTree()
    {
        GetTree().Root.SizeChanged -= WindowChanged;
        Platform.DisplayDensity.Changed -= WindowChanged;
        WindowsQuit.Remove();
        SaveFlow.FinishWrite(wait: true);
        DualSenseHaptics.Shutdown();
        Platform.LocalAchievements.FinishPendingWrites();
        ManagedGc.EndSceneTransition();
        Data.DumpSceneSource.FinishReads();
        TutorialPadPictures.FinishReads();
        if (ReferenceEquals(UnityEngine.Input.backend, input)) UnityEngine.Input.backend = null;
        movies?.Dispose();
        audio?.Dispose();
        if (ReferenceEquals(UnityEngine.AudioSource.backend, audio)) UnityEngine.AudioSource.backend = null;
        if (ReferenceEquals(CriMana.Player.backend, movies)) CriMana.Player.backend = null;
        renderer?.Dispose();
        CollisionDebugView.Dispose();
        UnityEngine.RenderHost.Current = null;
        UnityEngine.Animator.backend = null;
        UnityEngine.PlayerLoop.BeforeLateUpdate = null;
        UnityEngine.PlayerLoop.BeforeStarts = null;
    }

    /// Something else changed the still picture's shape or view, a moment after the window did (MacFullScreen).
    internal static void RedrawStill() { if (IsInstanceValid(current)) current.WindowChanged(); }
    static UnityHost current;
    bool redraw;
    /// The window changed under a game that is stopped (Settings, another app in front). Its picture has lost what
    /// was drawn in it (MobileRenderLayout) and is laid out for the old shape, and no frame comes to put that right.
    void WindowChanged()
    {
        if (redraw || !GetTree().Paused) return;
        redraw = true;
        Callable.From(() =>
        {
            redraw = false;
            if (!IsInsideTree() || !GetTree().Paused) return;
            WideScreen.ProcessStill();
            PlanetQuickMenu.Still();
            Render.ParticleBridge.Still = true;
            try { renderer.Flush(); }
            finally { Render.ParticleBridge.Still = false; }
        }).CallDeferred();
    }

    public override void _Process(double delta)
    {
        WideScreen.Process();
        DualSenseHaptics.Tick();
        Data.UnreadFiles.Tick();
        long total = UnityEngine.FrameProfile.Enabled ? UnityEngine.FrameProfile.Now : 0;
        if (DebugFrameMeasurement is { } measure) ProcessMeasured(delta, measure);
        else ProcessFrame(delta);
        if (total != 0) { UnityEngine.FrameProfile.Section("hostTotal", total); if (profileWindows) ProfileReport(); }
        if (frameLimit >= 0 && ++frames >= frameLimit) GetTree().Quit();
    }

    void ProcessFrame(double delta)
    {
        bool profile = UnityEngine.FrameProfile.Enabled;
        long mark = profile ? UnityEngine.FrameProfile.Now : 0;
        audio.Tick(delta);
        if (profile) { UnityEngine.FrameProfile.Section("audio", mark); mark = UnityEngine.FrameProfile.Now; }
        UnityEngine.PlayerLoop.Frame((float)delta);
        DebugMission.AfterFrame();
        QuickTurnTrace.Frame();
        if (debugKeys || DebugSnapshot.CameraOverride != null) DebugSnapshot.AfterScripts();
        if (profile) mark = UnityEngine.FrameProfile.Now;
        renderer.Flush();
        if (profile) UnityEngine.FrameProfile.Section("renderFlush", mark);
        capture?.Frame();
        if (screenCapture != null) ScreenCapture();
        hitchTrace?.Invoke();
        UnityEngine.PlayerLoop.EndOfFrame();
        input.EndFrame();
        mobile?.Controls.EndFrame();
    }

    // Opt-in test evidence (`--screen-capture DIR`, `--screen-capture-every N`,
    // default 120): the game window's frame, for runs without the stereo preview.
    string screenCapture; int screenCaptureEvery = 120, screenCaptureFrame;
    void ScreenCapture()
    {
        if (++screenCaptureFrame % screenCaptureEvery != 0) return;
        DirAccess.MakeDirRecursiveAbsolute(screenCapture);
        renderer.CaptureScreen()?.SavePng($"{screenCapture}/screen-{screenCaptureFrame:00000}.png");
    }
    // Opt-in (--profile-frames): every 120 frames, log where main-thread time
    // went (ms per frame), with Godot's own process/render times alongside.
    bool profileWindows;
    int profileFrames, profileGc0, profileGc2;
    readonly System.Collections.Generic.HashSet<string> profileChildren = new();
    long profileWindowStart = System.Diagnostics.Stopwatch.GetTimestamp();
    void ProfileReport()
    {
        if (++profileFrames < 120) return;
        double frameMs = 1000.0 / Math.Max(Engine.GetFramesPerSecond(), 1);
        // Godot's own render cost per viewport (CPU submit and GPU), measured
        // from the next frame on for viewports seen here the first time.
        var viewports = new System.Text.StringBuilder();
        double cpuTotal = 0, gpuTotal = 0; int measured = 0;
        void Measure(Viewport viewport)
        {
            var rid = viewport.GetViewportRid();
            RenderingServer.ViewportSetMeasureRenderTime(rid, true);
            double cpu = RenderingServer.ViewportGetMeasuredRenderTimeCpu(rid), gpu = RenderingServer.ViewportGetMeasuredRenderTimeGpu(rid);
            cpuTotal += cpu; gpuTotal += gpu;
            measured++;
            if (cpu > 1 && profileChildren.Add(viewport.Name))
                GD.Print($"[frame-profile] viewport {viewport.Name} parent={viewport.GetParent()?.Name} children={string.Join(",", System.Linq.Enumerable.Select(viewport.GetChildren(), n => n.Name + ":" + n.GetClass()))}");
            if (cpu + gpu > .05)
            {
                long objects = RenderingServer.ViewportGetRenderInfo(rid, RenderingServer.ViewportRenderInfoType.Visible, RenderingServer.ViewportRenderInfo.ObjectsInFrame);
                long draws = RenderingServer.ViewportGetRenderInfo(rid, RenderingServer.ViewportRenderInfoType.Visible, RenderingServer.ViewportRenderInfo.DrawCallsInFrame);
                viewports.Append($" {(viewport.Name.ToString().StartsWith("@") ? viewport.GetParent()?.Name + "/" : "")}{viewport.Name}{(viewport is SubViewport sized ? $"[{sized.Size.X}x{sized.Size.Y}]" : "")}={cpu:0.00}/{gpu:0.0}{(objects + draws > 0 ? $"({objects}o/{draws}d)" : "")}");
            }
        }
        Measure(GetTree().Root);
        foreach (var node in GetTree().Root.FindChildren("*", "SubViewport", true, false)) if (node is SubViewport { RenderTargetUpdateMode: not SubViewport.UpdateMode.Disabled } sub) Measure(sub);
        int gcNow = GC.CollectionCount(0);
        GD.Print($"[frame-profile] raycasts/frame={HostPhysics.QueryWorld.ProfileRays / (double)profileFrames:0.0} candidates={HostPhysics.QueryWorld.ProfileCandidates / (double)profileFrames:0} exact={HostPhysics.QueryWorld.ProfileExact / (double)profileFrames:0} boundsRebuilds={HostPhysics.QueryWorld.ProfileRebuilds / (double)profileFrames:0} verifiedRays={HostPhysics.QueryWorld.VerifiedRays}");
        HostPhysics.QueryWorld.ProfileRays = HostPhysics.QueryWorld.ProfileCandidates = HostPhysics.QueryWorld.ProfileExact = HostPhysics.QueryWorld.ProfileRebuilds = 0;
        if (renderer is Render.NativeRenderHost native)
            {
            var schedule = native.Schedule;
            GD.Print($"[frame-profile] drawVisits/frame={schedule.VisitsTotal / (double)profileFrames:0} wakeAllFrames={schedule.WakeAllFrames} texturePolls={schedule.EpochPolls} watchedMaterials={schedule.Materials} skip={Render.DrawSchedule.Enabled}");
            schedule.VisitsTotal = schedule.WakeAllFrames = schedule.EpochPolls = 0;
            GD.Print($"[frame-profile] batchedProps={Render.PropBatcher.BatchedProps} batches={Render.PropBatcher.DrawingBatches}");
            double tickMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency / profileFrames;
            GD.Print($"[frame-profile] palettes/frame calls={Render.SkinnedPalette.ProfileCalls / (double)profileFrames:0.0} bonesComputed={Render.SkinnedPalette.ProfileComputed / (double)profileFrames:0.0} bonesSet={Render.SkinnedPalette.ProfileSet / (double)profileFrames:0.0} poseChecks={Render.SkinnedPalette.PoseChecks} poseMismatches={Render.SkinnedPalette.PoseMismatches} find={Render.SkinnedPalette.ProfileFindTicks * tickMs:0.00}ms publish={Render.SkinnedPalette.ProfilePublishTicks * tickMs:0.00}ms");
            Render.SkinnedPalette.ProfileCalls = Render.SkinnedPalette.ProfileComputed = Render.SkinnedPalette.ProfileSet = Render.SkinnedPalette.ProfileFindTicks = Render.SkinnedPalette.ProfilePublishTicks = 0;
            GD.Print($"[frame-profile] skippedTargets/frame={Render.TargetSkip.Skipped / (double)profileFrames:0.0}");
            Render.TargetSkip.Skipped = 0;
            GD.Print($"[frame-profile] mergedViews/frame={Render.ViewMerge.Merged / (double)profileFrames:0.0} merge={Render.ViewMerge.Enabled}");
            Render.ViewMerge.Merged = 0;
            GD.Print($"[frame-profile] texts/frame redrawn={Render.CanvasTextCommands.Redrawn / (double)profileFrames:0.0} kept={Render.CanvasTextCommands.Kept / (double)profileFrames:0.0} maskUniforms/frame set={Render.NativeCanvas.MaskSetsPerReport() / (double)profileFrames:0.0} of {Render.NativeCanvas.MaskCallsPerReport() / (double)profileFrames:0.0} retain={Render.CanvasTextCommands.Enabled} cache={Render.NativeCanvas.Cache} layoutHits={Render.NativeCanvas.SharedTextLayoutHits()}");
            Render.CanvasTextCommands.Redrawn = Render.CanvasTextCommands.Kept = 0;
        }
        GD.Print($"[frame-profile] gc0={gcNow - profileGc0} gc2={GC.CollectionCount(2) - profileGc2} nodes={Performance.GetMonitor(Performance.Monitor.ObjectNodeCount):0} physics={Performance.GetMonitor(Performance.Monitor.TimePhysicsProcess) * 1000:0.0}ms interval={(System.Diagnostics.Stopwatch.GetTimestamp() - profileWindowStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / profileFrames:0.0}ms");
        profileGc0 = gcNow; profileGc2 = GC.CollectionCount(2); profileWindowStart = System.Diagnostics.Stopwatch.GetTimestamp();
        GD.Print($"[frame-profile] render cpu/gpu total={cpuTotal:0.0}/{gpuTotal:0.0}ms viewports={measured} setup={RenderingServer.GetFrameSetupTimeCpu():0.0}ms |{viewports}");
        Timeline?.BeforeProfileReset();
        GD.Print($"[frame-profile] frame={frameMs:0.0}ms fps={Engine.GetFramesPerSecond():0} godotProcess={Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000:0.0}ms"
            + $" objects={Performance.GetMonitor(Performance.Monitor.RenderTotalObjectsInFrame):0} draws={Performance.GetMonitor(Performance.Monitor.RenderTotalDrawCallsInFrame):0}"
            + $" | {UnityEngine.FrameProfile.Report(profileFrames)}");
        Timeline?.Report();
        profileFrames = 0;
    }
    /// Opt-in (`--profile-frames`): per-frame main-thread timeline.
    internal static FrameTimeline Timeline;

    // Opt-in (--trace-hitches): logs one-off events that can stall a frame,
    // with process frame numbers to line up against frame-time outliers.
    Action hitchTrace;
    void TraceHitches()
    {
        Render.MaterialBridge.TraceCompiles = true;
        UnityEngine.FrameProfile.TraceMounts = true;
        HostPhysics.QueryWorld.TraceBuilds = true;
        int gen2 = GC.CollectionCount(2);
        ulong lastFrameMs = Time.GetTicksMsec();
        hitchTrace = () =>
        {
            // Frames over 50 ms, with the clock, to time loading against startup.
            ulong nowMs = Time.GetTicksMsec();
            if (nowMs - lastFrameMs > 50) GD.Print($"[hitch] slow frame {Engine.GetProcessFrames()} took {nowMs - lastFrameMs} ms at {nowMs}");
            lastFrameMs = nowMs;
            int now = GC.CollectionCount(2);
            if (now == gen2) return;
            gen2 = now;
            GD.Print($"[hitch] gen2 GC frame {Engine.GetProcessFrames()} count {now}");
        };
    }

    void ProcessMeasured(double delta, Action<FrameMeasurement> measure)
    {
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long begin = System.Diagnostics.Stopwatch.GetTimestamp();
        ulong cpuBegin = ThreadCpuClock.Nanoseconds();
        audio.Tick(delta);
        UnityEngine.PlayerLoop.Frame((float)delta);
        DebugMission.AfterFrame();
        if (debugKeys || DebugSnapshot.CameraOverride != null) DebugSnapshot.AfterScripts();
        ulong cpuLoopEnd = ThreadCpuClock.Nanoseconds();
        long loopEnd = System.Diagnostics.Stopwatch.GetTimestamp();
        renderer.Flush();
        ulong cpuRenderEnd = ThreadCpuClock.Nanoseconds();
        long renderEnd = System.Diagnostics.Stopwatch.GetTimestamp();
        capture?.Frame();
        UnityEngine.PlayerLoop.EndOfFrame();
        input.EndFrame();
        mobile?.Controls.EndFrame();
        ulong cpuEnd = ThreadCpuClock.Nanoseconds();
        long end = System.Diagnostics.Stopwatch.GetTimestamp();
        double ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        measure(new FrameMeasurement(UnityEngine.Time.frameCount, (loopEnd - begin) * ms,
            (renderEnd - loopEnd) * ms, (end - renderEnd) * ms, GC.GetAllocatedBytesForCurrentThread() - bytes)
        {
            HasThreadCpuTime=ThreadCpuClock.Valid(cpuBegin,cpuLoopEnd) && ThreadCpuClock.Valid(cpuLoopEnd,cpuRenderEnd) && ThreadCpuClock.Valid(cpuRenderEnd,cpuEnd),
            PlayerLoopCpuMs=ThreadCpuClock.Milliseconds(cpuBegin,cpuLoopEnd),
            RenderFlushCpuMs=ThreadCpuClock.Milliseconds(cpuLoopEnd,cpuRenderEnd),
            EndOfFrameCpuMs=ThreadCpuClock.Milliseconds(cpuRenderEnd,cpuEnd)
        });
    }

    public override void _Input(InputEvent @event)
    {
        QuickTurnTrace.Event(@event);
        if (mobile != null && mobile.Controls.HandleEvent(@event)) { GetViewport().SetInputAsHandled(); return; }
        if (debugKeys && @event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.F8 }) { debugOverlay?.Toggle(); return; }
        if (debugKeys && @event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.F9 }) { DebugSnapshot.Write(GetViewport()); return; }
        if (debugKeys && @event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.F12 }) { CollisionDebugView.Toggle(); return; }
        if (debugKeys && @event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.F10 }) { GD.Print($"[debug-keys] F10 detached {DebugSnapshot.DetachProps()} props"); return; }
        if (debugKeys && @event is InputEventKey { Pressed: true, Echo: false } key && DebugKey(key.Keycode)) return;
        TrackCursorDevice(@event);
        if (mobile != null && @event is InputEventMouse mouse)
        {
            using var mapped = (InputEventMouse)mouse.Duplicate();
            mapped.Position -= mobile.GameRect.Position;
            mapped.GlobalPosition = mapped.Position;
            input?.HandleEvent(mapped, mobile.GameRect.Size.Y);
        }
        else input?.HandleEvent(@event, GameViewport.GetVisibleRect().Size.Y);
    }

    // Opt-in (--debug-keys) testing shortcuts: the original GameDebug menu's
    // actions, whose on-screen menu the retail build cannot open. Growing the
    // katamari drives the game's own area changes, so later areas are quick to reach.
    bool debugKeys;
    DebugOverlay debugOverlay;
    static bool DebugKey(Key key)
    {
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (global == null || global.u8State != DefineEnum.GAMEINFO_STATE.GAMEINFO_STATE_PLAY) return false;
        switch (key)
        {
            case Key.F1: SimulationNativeMethods.AddKatamariRadius(0, 1f); break;
            case Key.F2: SimulationNativeMethods.AddKatamariRadius(0, 10f); break;
            case Key.F3: SimulationNativeMethods.AddKatamariRadius(0, 100f); break;
            case Key.F4: SimulationNativeMethods.AddKatamariRadius(0, 1000f); break;
            case Key.F5: global.s32RemainTime += 54000; break; // 30 min of 30 Hz ticks
            case Key.F6: global.s32RemainTime = 90; break; // 3 s
            case Key.F7: global.u16CatchCountB = 999; break;
            default: return false;
        }
        GD.Print($"[debug-keys] {key} diameter {global.katamariDiameterInt[0]} mm, remaining {global.s32RemainTime / 30} s");
        return true;
    }

    // Port convenience: hide the pointer while a controller is in use and show
    // it again when the mouse moves (the original leaves the cursor alone).
    static void TrackCursorDevice(InputEvent @event)
    {
        bool pad = @event is InputEventJoypadButton { Pressed: true } || @event is InputEventJoypadMotion motion && Mathf.Abs(motion.AxisValue) > 0.5f;
        if (pad && Godot.Input.MouseMode == Godot.Input.MouseModeEnum.Visible) Godot.Input.MouseMode = Godot.Input.MouseModeEnum.Hidden;
        else if (@event is InputEventMouseMotion && Godot.Input.MouseMode == Godot.Input.MouseModeEnum.Hidden) Godot.Input.MouseMode = Godot.Input.MouseModeEnum.Visible;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest) SaveFlow.Closing();
        else if (what == NotificationWMWindowFocusOut) { input?.ReleaseAll(); BackgroundPause.WindowFocus(GetTree(), front: false); }
        else if (what == NotificationWMWindowFocusIn) BackgroundPause.WindowFocus(GetTree(), front: true);
        else if (what == NotificationApplicationFocusOut || what == NotificationApplicationFocusIn) BackgroundPause.Focus(GetTree(), what == NotificationApplicationFocusIn);
        // The tree pauses for the Settings panel, which opens on a confirm press, and a paused
        // host gets no _Input: let go of everything held so no key, button or finger stays down.
        else if (what == NotificationPaused) { input?.Pause(); mobile?.Controls.ReleaseAll(); SettingsControls.StopRumble(); AutoloadTitle.Paused();
            // Its last frame stays behind the panel: without a key that was lit in it.
            if (TutorialKeyboard.Paused()) Callable.From(() => renderer?.Flush()).CallDeferred(); }
        else if (what == NotificationUnpaused) { AutoloadTitle.Resumed(); AutosaveUi.Resumed(); }
    }
}
