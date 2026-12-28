using System;
using System.Reflection;
using System.Text.Json;
using Godot;
using KatamariReroll.Data;
using U = UnityEngine;
using MoviePlayer = CriMana.Player;

namespace KatamariReroll.Tests;

/// Lifecycle/serialized-binding checks; explicitly headless Dummy only.
public partial class MovieContract : Node
{
    sealed class Backend : CriMana.IMovieBackend
    {
        public MoviePlayer.Status State;
        public U.UI.RawImage Target;
        public bool Paused;
        public float Volume;
        public int Stops;
        public void Load(MoviePlayer p, string path) { State = path == "missing" ? MoviePlayer.Status.Error : MoviePlayer.Status.Ready; Target = p.Target; }
        public void Start(MoviePlayer p) { if (State != MoviePlayer.Status.Error) State = MoviePlayer.Status.Playing; }
        public void Stop(MoviePlayer p) { State = MoviePlayer.Status.Stop; Stops++; }
        public void Pause(MoviePlayer p, bool paused) => Paused = paused;
        public void SetVolume(MoviePlayer p, float volume) => Volume = volume;
        public long GetTime(MoviePlayer p) => State == MoviePlayer.Status.Playing ? 1234567 : -1;
        public MoviePlayer.Status Poll(MoviePlayer p) => State;
    }
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); }
    /// A film in a deep folder opens on a PC that does not allow long paths.
    void LongWindowsPaths()
    {
        static string At(string start, int length) => start + new string('x', length - start.Length);
        string drive = @"C:\Games\", share = @"\\server\share\";
        Check(Host.FilmDecoder.LongPath(At(drive, 259)) == At(drive, 259), "259 characters: as it is");
        Check(Host.FilmDecoder.LongPath(At(drive, 260)) == @"\\?\" + At(drive, 260), "260 characters: the long form");
        Check(Host.FilmDecoder.LongPath(At(share, 272)) == @"\\?\UNC\" + At(share, 272)[2..], "a network folder: its own long form");
        Check(Host.FilmDecoder.LongPath(At(@"\\?\C:\", 272)) == At(@"\\?\C:\", 272), "already long");
    }
    public override void _Ready()
    {
        try
        {
            var backend = new Backend(); MoviePlayer.backend = backend;
            var controllerObject = new U.GameObject("controller");
            controllerObject.SetActive(false);
            var targetObject = new U.GameObject("separate-target", true);
            targetObject.transform.SetParent(controllerObject.transform, false);
            var target = targetObject.AddComponent<U.UI.RawImage>();
            var controller = controllerObject.AddComponent<CriManaMovieControllerForUI>();
            // Exact retail backing names must remain visible to the loader.
            using var fileData = JsonDocument.Parse("""{"externals":[],"objects":[]}""");
            var context = new LoadContext(new SerializedFileData("movie-contract", "", fileData), false);
            context.Objects[42] = target;
            using var data = JsonDocument.Parse("""{"_moviePath":"Movies/03.usm","_loop":true,"playOnStart":false,"target":{"m_FileID":0,"m_PathID":42}}""");
            new UnityLoader(null).Fields.Fill(controller, data.RootElement, context);
            Check(controller.moviePath == "Movies/03.usm" && controller.loop, "retail movie path and loop deserialize");
            Check(controller.player.SetFile(null, controller.moviePath), "valid load accepted");
            Check(ReferenceEquals(backend.Target, target), "serialized remote RawImage is playback target");
            Check(controller.GetComponent<U.UI.RawImage>() == null, "no fabricated controller-local RawImage");
            Check(controller.player.status == MoviePlayer.Status.Ready, "load ready status");
            controller.Play();
            Check(controller.player.status == MoviePlayer.Status.Playing && controller.player.GetTime() == 1234567, "playing microsecond clock");
            controller.Pause(true); Check(backend.Paused && controller.player.isPaused, "pause forwarded");
            controller.Pause(false); Check(!backend.Paused && !controller.player.isPaused, "resume forwarded");
            controller.player.SetVolume(.25f); Check(backend.Volume == .25f, "volume forwarded without changing master mute");
            backend.State = MoviePlayer.Status.PlayEnd; Check(controller.player.status == MoviePlayer.Status.PlayEnd, "natural end preserved");
            controller.Stop(); Check(controller.player.status == MoviePlayer.Status.Stop && backend.Stops == 1, "stop released backend");
            // A film stopped while it plays still counts as playing for the rest of that frame: REROLL's skip click asks.
            controller.player.SetFile(null, controller.moviePath); controller.Play(); controller.Stop();
            Check(backend.State == MoviePlayer.Status.Stop && controller.player.status == MoviePlayer.Status.StopProcessing, "a skip stops the backend at once, and the film is stopping");
            controller.Stop();
            Check(controller.player.status == MoviePlayer.Status.StopProcessing, "a second stop in that frame changes nothing");
            U.PlayerLoop.frameCount++;
            Check(controller.player.status == MoviePlayer.Status.Stop, "stopped from the next frame");
            controller.Stop(); Check(controller.player.status == MoviePlayer.Status.Stop, "stopping a stopped film is no skip");
            controller.player.SetFile(null, controller.moviePath); controller.Play(); controller.Stop(); controller.player.SetFile(null, controller.moviePath);
            Check(controller.player.status == MoviePlayer.Status.Ready, "another film in the same frame is ready");
            controller.Play(); backend.State = MoviePlayer.Status.PlayEnd;
            Check(controller.player.status == MoviePlayer.Status.PlayEnd, "and ends by itself");
            controller.Stop(); Check(controller.player.status == MoviePlayer.Status.Stop, "a film that ended is no skip");
            Check(!controller.player.SetFile(null, "missing") && controller.player.status == MoviePlayer.Status.Error, "missing file stays error");
            controller.Play(); Check(controller.player.status == MoviePlayer.Status.Error, "start cannot disguise decoder failure");
            var clone = U.Object.Instantiate(controllerObject);
            var clonedController = clone.GetComponent<CriManaMovieControllerForUI>();
            Check(!ReferenceEquals(clonedController.player, controller.player), "clone owns its playback state");
            Check(clonedController.target != target && clonedController.target.transform.IsChildOf(clone.transform), "clone remaps remote target within hierarchy");
            controllerObject.SetActive(true);
            controllerObject.SetActive(false);
            Check(backend.Paused, "controller disable pauses decoder");
            controllerObject.SetActive(true);
            Check(!backend.Paused, "controller enable resumes decoder");
            int stops = backend.Stops;
            U.Object.DestroyImmediate(controllerObject);
            Check(backend.Stops == stops + 1, "controller destruction releases decoder");
            MoviePlayer.backend = null;
            Check(!new MoviePlayer().SetFile(null, "Movies/03.usm"), "absent backend fails explicitly");
            U.Object.DestroyImmediate(clone);
            MoonReplayFilms();
            LongWindowsPaths();
            FilmsAreReadAhead();
            GD.Print($"movie-contract: PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PrintErr(e); GetTree().Quit(1); }
        finally { MoviePlayer.backend = null; }
    }

    /// The film read ahead for a Moon made again is the one ResultController then asks for.
    void MoonReplayFilms()
    {
        string Film(int clears = 2, bool dust = false, int caught = 4, int rolledUp = 0, int moonMax = 600000,
            DefineEnum.GI_CLEVEL level = DefineEnum.GI_CLEVEL.GI_CLEVEL_B, int before = 400000, int now = 450000)
        {
            var work = (GlobalWork)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(GlobalWork));
            work.siMission = new SI_MISSION[30]; work.siMission[10] = new SI_MISSION { u16ClearCount = clears, u32ClearSize = before };
            work.siGame = new SI_GAME(); work.siGame.u8SwMonoCatch = new int[2048];
            work.dicCollectedProps = new() { new() { [1] = 3 } };
            work.u32MoonMaxSize = moonMax; work.u8CurrentClearLevel = level; work.katamariDiameterInt = new[] { now, 0 };
            int[] cousins = { 563, 580, 590, 592 };
            for (int i = 0; i < 4; i++) if (i < caught) work.siGame.u8SwMonoCatch[cousins[i]] = 1; else if (i < caught + rolledUp) work.dicCollectedProps[0][cousins[i]] = 1;
            return KatamariReroll.Host.NativeMovieBackend.MoonReplayFilm(work, dust);
        }
        Check(Film(clears: 1) == null, "the first Moon's film is the ending's");
        Check(Film(dust: true) == "30" && Film(dust: true, caught: 0) == "30", "stardust");
        Check(Film(caught: 2) == "26" && Film(caught: 2, moonMax: 400000) == "25", "cousins still missing, by the largest Moon");
        Check(Film(caught: 3, rolledUp: 1) == "28", "a cousin rolled up in this very mission counts");
        Check(Film(level: DefineEnum.GI_CLEVEL.GI_CLEVEL_D) == "29", "best rating");
        Check(Film(now: 400000) == "28" && Film(now: 399999) == "27", "as large as the last Moon, and smaller");
    }

    /// The recovered code's own calls: the result reads its film ahead as it is set up, and the
    /// Moon's film list reads the chosen film and waits, without playing, until it is there.
    void FilmsAreReadAhead()
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        static object Bare(Type type) => System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
        static void Set(object target, string field, object value) => target.GetType().GetField(field, Any).SetValue(target, value);
        var workInstance = typeof(SingletonMonoBehaviour<GlobalWork>).GetField("instance", Any);
        var soundInstance = typeof(SingletonMonoBehaviour<SoundController>).GetField("instance", Any);
        var scratch = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rocknreroll-movie-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(scratch); // no films: the reads end at once and hold nothing
        using var films = new KatamariReroll.Host.NativeMovieBackend(this, scratch, scratch);
        string Reading()
        {
            var read = typeof(KatamariReroll.Host.NativeMovieBackend).GetField("resultFilm", Any).GetValue(films);
            return (string)read?.GetType().GetProperty("Stem").GetValue(read);
        }
        // Every pool thread is held, so a read that was asked for stays unfinished until the release.
        System.Threading.ThreadPool.GetMinThreads(out int minWorkers, out int minPorts);
        System.Threading.ThreadPool.GetMaxThreads(out int maxWorkers, out int maxPorts);
        int held = Math.Max(minWorkers, System.Environment.ProcessorCount);
        using var release = new System.Threading.ManualResetEventSlim();
        int credits = 0;
        void Refused(string message, string trace, U.LogType type) { if (message.StartsWith("Coroutine couldn't be started")) credits++; }
        U.Application.logMessageReceived += Refused;
        using var holding = new System.Threading.CountdownEvent(held);
        try
        {
            MoviePlayer.backend = films;
            var work = (GlobalWork)Bare(typeof(GlobalWork));
            work.siMission = new SI_MISSION[30]; work.siMission[10] = new SI_MISSION();
            workInstance.SetValue(null, work);

            var result = Bare(typeof(ResultController)); Set(result, "_gWork", work);
            var updaterType = typeof(ResultController).GetNestedType("MoviePlayerUpdater", Any);
            var updater = Bare(updaterType); Set(updater, "result", result);
            void SetUpResult(DefineEnum.GAMEINFO_MIS mission) { work.playMission = mission; updaterType.GetMethod("SetupBefore", Any).Invoke(updater, null); }
            SetUpResult(DefineEnum.GAMEINFO_MIS.GAMEINFO_MIS_02);
            Check(Reading() == "03", "setting up a result reads its film ahead");
            work.siMission[10].u16ClearCount = 2; ResultController.choseToCreateAStarDust = true;
            SetUpResult(DefineEnum.GAMEINFO_MIS.GAMEINFO_MIS_10);
            Check(Reading() == "30", "and a Moon made again its own");

            var sound = Bare(typeof(SoundController)); Set(sound, "channelCount", new int[16]);
            soundInstance.SetValue(null, sound);
            var list = Bare(typeof(MoonMovieSelector));
            Set(list, "_gWork", work); Set(list, "_selector", Bare(typeof(Selector))); Set(list, "_uiMoviePlayer", Bare(typeof(UIMoviePlayer)));
            var choice = (MoonSelectable)Bare(typeof(MoonSelectable)); choice.isClear = true; choice.fileName = "5"; Set(list, "_nowMoonSelectable", choice);
            Check(System.Threading.ThreadPool.SetMaxThreads(held, maxPorts), "the pool is limited");
            for (int i = 0; i < held; i++) System.Threading.ThreadPool.UnsafeQueueUserWorkItem(_ => { holding.Signal(); release.Wait(); }, null);
            Check(holding.Wait(20000), "every pool thread is held");
            // Without the wait the list goes straight on to the bare player, which throws.
            var playing = (System.Collections.IEnumerator)typeof(MoonMovieSelector).GetMethod("CheckMovie", Any).Invoke(list, null);
            for (int frame = 0; frame < 3; frame++) Check(playing.MoveNext() && playing.Current == null, "the film list waits while the film is read");
            Check(Reading() == "05", "the film list reads the chosen film ahead");
            // The opening's artist credit (Japanese) runs on a clock of its own: it starts with the film, not with the read.
            // (The bare list can't run it, and says so once for each try.)
            Set(list, "isPlay", false); choice.fileName = "op_movie_katamari"; work.language = DefineEnum.LANGUAGE.JAPANESE;
            var opening = (System.Collections.IEnumerator)typeof(MoonMovieSelector).GetMethod("CheckMovie", Any).Invoke(list, null);
            Check(opening.MoveNext() && opening.MoveNext() && credits == 0, "the credit waits for the opening's read with the film list");
            Check(Reading() == "op_movie_katamari", "the film list reads the opening ahead");
            Check(!KatamariReroll.Host.NativeMovieBackend.PrepareFilm("05"), "the first film again");
            release.Set();
            Check(System.Threading.SpinWait.SpinUntil(() => KatamariReroll.Host.NativeMovieBackend.PrepareFilm("05"), 20000), "the read ends");
            bool played = false;
            try { playing.MoveNext(); } catch (NullReferenceException e) { played = e.StackTrace.Contains("PlayMove"); }
            Check(played, "then the list plays the film");
            Check(System.Threading.SpinWait.SpinUntil(() => KatamariReroll.Host.NativeMovieBackend.PrepareFilm("op_movie_katamari"), 20000), "the opening's read ends");
            played = false;
            try { opening.MoveNext(); } catch (NullReferenceException e) { played = e.StackTrace.Contains("PlayMove"); }
            Check(played && credits == 1, "then the opening plays, with its credit");
        }
        finally
        {
            release.Set();
            U.Application.logMessageReceived -= Refused;
            System.Threading.ThreadPool.SetMaxThreads(maxWorkers, maxPorts);
            workInstance.SetValue(null, null); soundInstance.SetValue(null, null);
            ResultController.choseToCreateAStarDust = false; MoviePlayer.backend = null;
            System.IO.Directory.Delete(scratch, true);
        }
    }
}
