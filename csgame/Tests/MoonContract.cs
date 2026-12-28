#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using UnityEngine.SceneManagement;
using MoviePlayer = CriMana.Player;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The Moon's film list and Sound Library, and the film after the tutorial. Headless, with the game itself;
/// HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/moon_contract.tscn
/// - Skipping a film makes one confirm click, in both presets. A film that ends by itself makes none.
/// - A song cancelled just after it was chosen does not start, and of two quick choices the second plays:
///   Chef's choice. Original REROLL starts the cancelled song and drops the second choice.
/// - Pressing confirm again and again on one song does not hold it back, and a cancel after that still stops it.
/// - Once X is pressed to go back to the Earth, neither page plays a film or a song or turns while the planet loads.
/// - Cancel before the first song: the Hoshino family stands still in Chef's choice, and sways without music in Original REROLL.
/// - The Japanese artist credit goes with a skipped film, at the title and before the tutorial.
public partial class MoonContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    const string Click = "common02";
    int checks, failures;
    readonly Rewired.TouchGamepad pad = new();
    readonly List<(string Channel, string Clip)> plays = new();
    int[] heard;
    string music; // music has one source, so its count stands still

    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }
    static void Preset(bool chef) => GameSettings.Set("preset", chef ? "chef" : "original");
    static T Get<T>(object of, string name) => (T)of.GetType().GetField(name, Any).GetValue(of);
    static T Find<T>() where T : U.Object => U.Object.FindObjectOfType<T>();

    /// A film of a few frames that ends by itself.
    sealed class ShortFilm : CriMana.IMovieBackend
    {
        int polls;
        MoviePlayer.Status state = MoviePlayer.Status.Stop;
        public void Load(MoviePlayer player, string path) => state = MoviePlayer.Status.Ready;
        public void Start(MoviePlayer player) { polls = 0; state = MoviePlayer.Status.Playing; }
        public void Stop(MoviePlayer player) => state = MoviePlayer.Status.Stop;
        public void Pause(MoviePlayer player, bool paused) { }
        public void SetVolume(MoviePlayer player, float volume) { }
        public long GetTime(MoviePlayer player) => -1;
        public MoviePlayer.Status Poll(MoviePlayer player) => state == MoviePlayer.Status.Playing && ++polls > 60 ? state = MoviePlayer.Status.PlayEnd : state;
    }

    /// A film's clock without a picture: from its last seconds to its end, a 60th of a second a frame.
    sealed class LastSeconds : CriMana.IMovieBackend
    {
        public long From, End, Step = 16667;
        ulong start;
        long at => From + (long)(Engine.GetProcessFrames() - start) * Step;
        MoviePlayer.Status state = MoviePlayer.Status.Stop;
        public void Load(MoviePlayer player, string path) => state = MoviePlayer.Status.Ready;
        public void Start(MoviePlayer player) { start = Engine.GetProcessFrames(); state = MoviePlayer.Status.Playing; }
        public void Stop(MoviePlayer player) => state = MoviePlayer.Status.Stop;
        public void Pause(MoviePlayer player, bool paused) { }
        public void SetVolume(MoviePlayer player, float volume) { }
        public long GetTime(MoviePlayer player) => at;
        public MoviePlayer.Status Poll(MoviePlayer player) => state == MoviePlayer.Status.Playing && at >= End ? state = MoviePlayer.Status.PlayEnd : state;
    }

    async Task Frames(int count, params JoyButton[] held)
    {
        while (count-- > 0)
        {
            pad.EndFrame();
            foreach (var button in new[] { JoyButton.A, JoyButton.B, JoyButton.X, JoyButton.Start, JoyButton.RightShoulder, JoyButton.LeftShoulder, JoyButton.DpadLeft, JoyButton.DpadRight })
                pad.SetButton(button, held.Contains(button));
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Listen();
        }
    }
    async Task Until(Func<bool> done, string what, JoyButton? press = null, double seconds = 60)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > seconds) throw new Exception("never: " + what);
            if (press is { } button && i % 20 < 4) await Frames(1, button); else await Frames(1);
        }
    }

    /// Every sound the game started since the last frame.
    void Listen()
    {
        if (Find<SoundController>() is not { } sound || Get<List<List<U.AudioSource>>>(sound, "audioSource") is not { } sources) return;
        var next = Get<int[]>(sound, "channelCountIndex");
        var sizes = Get<int[]>(sound, "channelCount");
        if (heard == null) { heard = (int[])next.Clone(); return; }
        for (int channel = 0; channel < next.Length; channel++)
            for (; heard[channel] != next[channel]; heard[channel] = (heard[channel] + 1) % sizes[channel])
                plays.Add((((SoundController.eChannel)channel).ToString(), sources[channel][heard[channel]].clip?.name));
        var now = sources[(int)SoundController.eChannel.BGM].FirstOrDefault(source => source.isPlaying)?.clip?.name;
        if (now != music && now != null) plays.Add(("music", now));
        music = now;
    }
    string[] Songs => plays.Where(p => p.Channel == "music").Select(p => p.Clip).ToArray();
    int Clicks => plays.Count(p => p.Clip == Click);

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english"}""");
            U.Application.UserRoot = user;
            AddChild(new UnityHost());
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            AutoloadTitle.Focused = () => true;
            await Until(() => SceneManager.GetActiveScene().name == "Title2", "Title2");
            U.Time.captureFramerate = 60;
            SceneManager.LoadScene("UI_Moon");
            await Until(() => Find<MoonMovieSelector>() is { } list && Get<bool>(list, "_start_end"), "the Moon");
            await Films();
            await Songbook();
            foreach (bool chef in new[] { true, false })
                foreach (var (press, songs) in new[] { (JoyButton.A, false), (JoyButton.RightShoulder, false), (JoyButton.DpadRight, false), (JoyButton.A, true), (JoyButton.LeftShoulder, true), (JoyButton.DpadRight, true), (JoyButton.X, true) })
                    await BackToEarth(chef, press, songs);
            Preset(true);
            await Credit<Title3Manager>("Title3", "_text_artist");
            await AfterTutorial();
            await Until(() => SceneManager.GetActiveScene().name != "GoTutorialB", "the scene after it");
            await Frames(60);
            await Credit<TutorialOpening>("TutorialOpening", "textArtist");
            if (failures == 0) GD.Print($"moon-contract: PASS {checks}");
            else { GD.PrintErr($"moon-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("moon-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    async Task Films()
    {
        var list = Find<MoonMovieSelector>();
        var film = Get<UIMoviePlayer>(list, "_uiMoviePlayer");
        async Task Choose()
        {
            await Frames(30);
            plays.Clear();
            await Frames(3, JoyButton.A);
            await Until(() => film.PlayingMovie(), "the film");
            await Frames(10);
            Check(Clicks == 1, "choosing a film clicks");
            plays.Clear();
        }
        foreach (bool chef in new[] { true, false })
        {
            Preset(chef);
            await Choose();
            await Until(() => film.IsSkiped(), "the skip", JoyButton.Start);
            await Until(() => !Get<bool>(list, "isPlay"), "the list again");
            Check(Clicks == 1, $"{(chef ? "Chef's choice" : "Original REROLL")}: skipping it clicks once ({Clicks})");
        }
        Preset(true);
        var films = MoviePlayer.backend;
        try
        {
            MoviePlayer.backend = new ShortFilm();
            await Choose();
            await Until(() => !Get<bool>(list, "isPlay"), "the film's own end");
            Check(!film.IsSkiped() && Clicks == 0, $"a film that ends by itself does not click ({Clicks})");
        }
        finally { MoviePlayer.backend = films; }
        await ToBeContinued(film);
    }

    /// The words at the end of the first family film stay as long as at the end of the next, and go before the film does.
    async Task ToBeContinued(UIMoviePlayer film)
    {
        var films = MoviePlayer.backend;
        try
        {
            foreach (bool chef in new[] { true, false })
                foreach (var stem in new[] { "03", "04" })
                {
                    Preset(chef);
                    MoviePlayer.backend = new LastSeconds { From = 22_500_000, End = 24_000_000 };
                    film.PlayMove(stem);
                    var words = Get<U.UI.Text>(film, "_text_last").gameObject;
                    int shown = 0;
                    double last = 0;
                    for (int i = 0; i < 200 && film.PlayingMovie(); i++)
                    {
                        await Frames(1);
                        if (words.activeSelf && film.PlayingMovie()) { shown++; last = 22.5 + i / 60.0; }
                    }
                    bool brief = !chef && stem == "03";
                    Check(brief ? shown is > 10 and < 25 : shown is > 50 and < 65, $"{(chef ? "Chef's choice" : "Original REROLL")}: film {stem}'s last words are up for {shown} frames");
                    if (stem == "03") Check(!words.activeSelf, $"    and gone with the film (last at {last:0.00} s)");
                    words.SetActive(false);
                    await Frames(5);
                }
        }
        finally { MoviePlayer.backend = films; Preset(true); }
        // At 120 and 30 frames a second, and on a Mac that stalls: the last frames may pass the words' own end.
        foreach (long step in new[] { 8333L, 33333L, 400_000L })
        {
            MoviePlayer.backend = new LastSeconds { From = 22_500_000, End = 24_000_000, Step = step };
            film.PlayMove("03");
            for (int i = 0; i < 300 && film.PlayingMovie(); i++) await Frames(1);
            await Frames(3);
            Check(!Get<U.UI.Text>(film, "_text_last").gameObject.activeSelf, $"    also with {step / 1000} ms a frame");
        }
        MoviePlayer.backend = films;
        // The film itself, to its own end: no words are left over the list.
        var label = Get<U.UI.Text>(film, "_text_last").gameObject;
        film.PlayMove("03");
        await Until(() => film.PlayingMovie() && label.activeInHierarchy, "film 03's last words");
        var up = System.Diagnostics.Stopwatch.StartNew();
        await Until(() => !label.activeInHierarchy || film.IsEnd(), "their end");
        double seconds = up.Elapsed.TotalSeconds;
        await Until(() => film.IsEnd(), "film 03's end");
        await Frames(5);
        Check(!label.activeInHierarchy && seconds > .8, $"film 03 itself: its words are up for {seconds:0.00} s, and not left at its end");
    }

    async Task Songbook()
    {
        await Frames(3, JoyButton.RightShoulder);
        await Until(() => Find<MoonMusicSelector>() is { } m && !Get<bool>(m, "_processingL1"), "the Sound Library");
        await Frames(60);
        var library = Find<MoonMusicSelector>();
        bool Selected() => Get<U.UI.Image>(library, "_image_Selected") != null;
        async Task Cancel() { await Frames(2, JoyButton.B); await Frames(30); plays.Clear(); }
        async Task<string> Song()
        {
            plays.Clear();
            await Frames(2, JoyButton.A);
            await Frames(30);
            Check(Songs.Length == 1, $"a chosen song starts ({string.Join(", ", Songs)})");
            var song = Songs.FirstOrDefault();
            await Cancel();
            return song;
        }
        async Task Move(JoyButton way) { await Frames(2, way); await Frames(30); }
        foreach (bool chef in new[] { true, false }) // before the first song, and Original REROLL's sway goes on until one
        {
            Preset(chef);
            var family = Get<U.Animator>(library, "_animator_hoshino");
            var brother = family.GetComponentsInChildren<U.Transform>(true).First(part => part.name == "brother");
            float Lean() => Math.Abs(U.Mathf.DeltaAngle(0, brother.localEulerAngles.z));
            float before = Lean(), most = 0;
            await Frames(2, JoyButton.B);
            for (int i = 0; i < 90; i++) { await Frames(1); most = Math.Max(most, Lean()); }
            Check(before == 0 && most > 1 == !chef, $"{(chef ? "Chef's choice" : "Original REROLL")}: after a cancel without a song the brother leans up to {most:F1} degrees (before: {before:F1})");
        }
        Preset(true);
        // A song dropped before it began takes the sway with it, a second cancel starts none, and the next song brings it back.
        {
            var brother = Get<U.Animator>(library, "_animator_hoshino").GetComponentsInChildren<U.Transform>(true).First(part => part.name == "brother");
            async Task<float> Sway(int frames)
            {
                float most = 0;
                for (int i = 0; i < frames; i++) { await Frames(1); most = Math.Max(most, Math.Abs(U.Mathf.DeltaAngle(0, brother.localEulerAngles.z))); }
                return most;
            }
            await Frames(1, JoyButton.A); await Frames(3); await Frames(1, JoyButton.B); await Frames(10);
            float dropped = await Sway(90);
            await Frames(2, JoyButton.B); await Frames(5);
            float again = await Sway(90);
            await Frames(2, JoyButton.A);
            float song = await Sway(90);
            Check(dropped == 0 && again == 0 && song > 1, $"a song cancelled before it began: he leans {dropped:F1} degrees, after a second cancel {again:F1}, with the next song {song:F1}");
            await Cancel();
        }
        var first = await Song();
        await Move(JoyButton.DpadRight);
        var second = await Song();
        await Move(JoyButton.DpadLeft);
        Check(first != null && second != null && first != second, $"two songs: {first}, {second}");

        foreach (bool chef in new[] { true, false })
        {
            Preset(chef);
            var name = chef ? "Chef's choice" : "Original REROLL";
            foreach (int wait in new[] { 2, 8 })
            {
                plays.Clear();
                await Frames(1, JoyButton.A);
                await Frames(wait - 1);
                await Frames(1, JoyButton.B);
                await Frames(40);
                Check(!Selected() && (chef ? Songs.Length == 0 : Songs.SequenceEqual(new[] { first })),
                    $"{name}: cancelled {wait} frames after choosing, {(chef ? "no song starts" : "the song starts")} ({string.Join(", ", Songs)})");
                await Cancel();
                Check(await Song() == first, "and the next choice plays");
            }
            await Frames(1, JoyButton.A);
            await Frames(1);
            await Frames(1, JoyButton.DpadRight);
            await Frames(2);
            await Frames(1, JoyButton.A);
            await Frames(40);
            Check(Selected() && Songs.SequenceEqual(new[] { chef ? second : first }), $"{name}: of two quick choices the {(chef ? "second" : "first")} plays ({string.Join(", ", Songs)})");
            await Cancel();
            await Move(JoyButton.DpadLeft);

            for (int press = 0; press < 5; press++) { await Frames(1, JoyButton.A); await Frames(7); }
            Check(Selected() && Songs.SequenceEqual(new[] { first }), $"{name}: a song pressed every 8 frames starts meanwhile ({string.Join(", ", Songs)})");
            await Frames(30);
            await Cancel();
            await Frames(1, JoyButton.A);
            await Frames(3);
            await Frames(1, JoyButton.A);
            await Frames(3);
            await Frames(1, JoyButton.B);
            await Frames(40);
            Check(!Selected() && (chef ? Songs.Length == 0 : Songs.SequenceEqual(new[] { first })),
                $"{name}: chosen twice and cancelled, {(chef ? "no song starts" : "the song starts")} ({string.Join(", ", Songs)})");
            await Cancel();
        }
        Preset(true);
    }

    /// X back to the Earth from the films or the songs, and another press while the planet still loads. X twice: a song
    /// chosen just before it.
    async Task BackToEarth(bool chef, JoyButton press, bool songs)
    {
        Preset(chef);
        SceneManager.LoadScene("UI_Moon");
        await Until(() => SceneManager.GetActiveScene().name == "UI_Moon" && Find<MoonMovieSelector>() is { } list && Get<bool>(list, "_start_end"), "the Moon again");
        var films = Find<MoonMovieSelector>();
        if (songs)
        {
            await Frames(2, JoyButton.RightShoulder);
            await Until(() => Find<MoonMusicSelector>() is { } m && m.isActiveAndEnabled && Get<MoonSelectable>(m, "_nowMoonSelectable") != null, "the songs");
        }
        var page = songs ? (U.MonoBehaviour)Find<MoonMusicSelector>() : films;
        var lit = Get<MoonSelectable>(page, "_nowMoonSelectable");
        var hold = new PlanetHold();
        if (press == JoyButton.X) { await Frames(1, JoyButton.A); await Frames(2); }
        await Frames(1, JoyButton.X);
        plays.Clear();
        string did = "";
        void Look()
        {
            if (page == null) return;
            if (!page.isActiveAndEnabled) did += " the other page";
            else if (Get<MoonSelectable>(page, "_nowMoonSelectable") != lit) did += " the cursor moves";
            else if (Get<bool>(page, songs ? "_processingL1" : "_processingR1")) did += " turns the page";
            else if (songs ? press == JoyButton.X ? Songs.Length > 0 : Get<U.UI.Image>(page, "_image_Selected") != null : Get<bool>(page, "isPlay")) did += songs ? " a song" : " a film";
        }
        bool Here() => SceneManager.GetActiveScene().name == "UI_Moon";
        int waited = 0;
        for (; Here(); waited++)
        {
            if (waited > 6000) throw new Exception("never: the Earth");
            if (waited == 60) hold.Dispose();
            if (waited is > 3 and < 7) await Frames(1, press); else await Frames(1);
            if (Here() && did == "") Look();
        }
        Check(did == "" && waited > 60, $"{(chef ? "Chef's choice" : "Original REROLL")}, the {(songs ? "songs" : "films")}: {(press == JoyButton.X ? "a song, X" : $"X, then {press}")} in the {waited} frames before the Earth:{(did == "" ? " nothing" : did)}");
        await Until(() => Find<StartsMover>() is { } mover && mover.PortCanTravel, "the Earth");
        Check(Find<StartsMover>().PortStarKind == StartsMover.STAR_KIND.EARCH, "    and the Earth it is");
        await Frames(30);
    }

    /// The film is skipped while the credit fades out, when nothing but the skip itself takes it away at once.
    async Task Credit<T>(string scene, string creditField) where T : U.Object
    {
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        var language = work.language;
        work.language = DefineEnum.LANGUAGE.JAPANESE;
        try
        {
            work.InitObjMessage();
            SceneManager.LoadScene(scene);
            await Until(() => SceneManager.GetActiveScene().name == scene && Find<T>() != null, scene);
            var owner = Find<T>();
            var film = Get<UIMoviePlayer>(owner, "_uiMoviePlayer");
            var credit = Get<U.UI.Text>(owner, creditField);
            await Until(() => credit.gameObject.activeSelf && credit.canvasRenderer.GetAlpha() == 1, scene + "'s credit");
            await Until(() => credit.canvasRenderer.GetAlpha() < 1, "the credit's fading");
            Check(film.PlayingMovie() && credit.gameObject.activeSelf, $"{scene}: the credit shows over the film");
            await Until(() => film.IsSkiped(), "the skip", JoyButton.Start, 1);
            Check(!credit.gameObject.activeSelf, $"{scene}: the credit goes in the frame of the skip");
            await Frames(10);
            Check(!film.PlayingMovie() && (credit == null || !credit.gameObject.activeSelf), $"{scene}: and stays away");
        }
        finally { work.language = language; }
    }

    async Task AfterTutorial()
    {
        SceneManager.LoadScene("GoTutorialB");
        await Until(() => SceneManager.GetActiveScene().name == "GoTutorialB", "GoTutorialB");
        UIMoviePlayer film = null;
        await Until(() => (film = Find<UIMoviePlayer>()) != null && film.PlayingMovie(), "the film after the tutorial");
        await Frames(10);
        plays.Clear();
        await Until(() => film.IsSkiped(), "its skip", JoyButton.Start);
        await Frames(5);
        Check(Clicks == 1, $"skipping the film after the tutorial clicks once ({Clicks})");
    }
}
#else
namespace KatamariReroll.Tests;
public partial class MoonContract : Godot.Node { }
#endif
