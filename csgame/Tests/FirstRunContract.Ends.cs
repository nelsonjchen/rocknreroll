using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Import;
using KatamariReroll.Setup;

namespace KatamariReroll.Tests;

/// How setup ends: a disc whose films are damaged, a build quit before its disc step, and setup run from the game.
public partial class FirstRunContract
{
    /// The fixture disc with a FILE_01.BIN that passes, and no FILE_00.BIN: an import that reaches the films, and
    /// fails there. The parts before them are left out; the test writes what they would have.
    string DiscWithoutFilms(out Action restore)
    {
        var iso = Disc(out var disc);
        var (parts, data) = (UsImport.Stages.ToArray(), UsImport.Expected["FILE_01.BIN"]);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var blank = new byte[1 << 20];
        for (int i = 0; i < 2048; i++) sha.AppendData(blank);
        UsImport.Expected["FILE_01.BIN"] = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        Array.Fill(UsImport.Stages, "films");
        restore = () => { parts.CopyTo(UsImport.Stages, 0); UsImport.Expected["FILE_01.BIN"] = data; disc(); };
        return iso;
    }

    async Task FilmsOnly()
    {
        var iso = DiscWithoutFilms(out var restore);
        var window = GetTree().Root;
        try
        {
            await With("films only", new[] { "unity", "audio" }, async (copy, root) =>
            {
                string manifest = Path.Combine(root, "us/voices/manifest.json"), films = Path.Combine(root, "us/films/films.json");
                File.Delete(manifest);
                File.Delete(films);
                // As a preset picked before there was a disc leaves them.
                foreach (var name in new[] { "usDub", "usVoices", "usSigns" }) Platform.GameSettings.Set(name, false);
                SettingsOverlay.Open("US disc extras");
                await Frames();
                var screen = InGame();
                Call(screen, "UseDiscFile", iso);
                await Frames();
                Check(UsSaved() == (false, false, false) && Shown(window).Contains("NEEDS DISC"), "a disc picked in the game turns nothing on before it is imported");
                async Task Build()
                {
                    Check(screen.Building, "the disc is being imported");
                    File.WriteAllText(manifest, "{}");
                    await Until(() => !screen.Building, 60);
                    await Frames();
                }
                Call(screen, "StartSetupAgain");
                Step(screen, 4);
                await Build();
                Check(Shown(window).Contains("Added the US voices") && Shown(window).Contains("without the dub"), "only the films failed, and the page says what was added");
                Check(!Shown(window).Contains("text") && !Platform.StandaloneSettings.UsLocalization, "which isn't the US text: the game doesn't show it");
                Check(UsSaved() == (true, true, true) && Platform.GameSettings.Get("usDisc", false), $"what was added is on ({UsSaved()})");
                screen.ShowSettings("US disc extras");
                await Frames();
                Check(Dub(window) == (false, false) && NeedDisc(window) == 1 && ButtonNamed(window, "Import in setup…") != null, $"the dub's switch is off and needs the disc, the others can be used, and the disc can still be imported ({Dub(window)}, {NeedDisc(window)} need it)");
                // The player's own choice from now on, also for the disc tried again.
                foreach (var key in new[] { "dub", "voices", "signs" }) { Switches(screen)[key] = false; screen.SaveSetting(key, false); }
                Check(screen.ShowUnfinishedBuild(), "the build page still has its result");
                await Frames();
                await Press(window, "Try the disc again");
                await Build();
                Check(Shown(window).Contains("Added the US voices") && UsSaved() == (false, false, false), $"tried again, switches turned off since stay off ({UsSaved()})");
                // What the page says to do: the same disc, added again in Settings. The switches stay the player's, and it is imported.
                screen.ShowSettings("US disc extras");
                await Frames();
                Switches(screen)["dub"] = true; screen.SaveSetting("dub", true);
                Call(screen, "UseDiscFile", iso);
                await Frames();
                Check(UsSaved() == (true, false, false) && ButtonNamed(window, "Import in setup…") != null, $"the disc added again in Settings changes no switch, and still waits ({UsSaved()})");
                await Press(window, "Import in setup…");
                Step(screen, 4);
                Check(!Shown(window).Contains("without the dub"), "its import doesn't show the last failure");
                await Build();
                Check(Shown(window).Contains("without the dub") && UsSaved() == (true, false, false), $"but its own, and leaves the switches alone ({UsSaved()})");
                // Both presets, with the films still missing: Chef's choice turns on what is there, Original REROLL nothing.
                var preset = typeof(SetupScreen).GetNestedType("Preset", System.Reflection.BindingFlags.NonPublic);
                Call(screen, "ChoosePreset", Enum.Parse(preset, "Chef"));
                Check(UsSaved() == (true, true, true), $"Chef's choice, picked now, turns them on ({UsSaved()})");
                Call(screen, "ChoosePreset", Enum.Parse(preset, "Original"));
                Check(screen.ShowUnfinishedBuild(), "the build page is still there");
                await Frames();
                await Press(window, "Try the disc again");
                await Build();
                Check(UsSaved() == (false, false, false), $"Original REROLL leaves them off, also after another try ({UsSaved()})");
                Call(screen, "ChoosePreset", Enum.Parse(preset, "Chef"));
                SettingsOverlay.Close();
                await Frames();

                // Later, or after a restart: the voices are there, the films still aren't.
                File.WriteAllText(Path.Combine(root, "us/voices/fixture.wav"), "fixture");
                bool OnThePlanet() => Host.OptionsPage.UsDisc.Rows().Any(row => row.Label[1].Contains("Dub"));
                SettingsOverlay.Open("US disc extras");
                await Frames();
                Check(Dub(window) == (false, false) && NeedDisc(window) == 1, $"opened again, the dub's switch is still off and needs the disc ({Dub(window)}, {NeedDisc(window)} need it)");
                Check(Host.OptionsPage.UsDisc.Shown() && !OnThePlanet(), "the planet's options screen has the page, without the dub");
                SettingsOverlay.Close();
                await Frames();
                File.WriteAllText(films, "{}");
                Imported(root);
                SettingsOverlay.Open("US disc extras");
                await Frames();
                Check(Dub(window) == (true, true) && NeedDisc(window) == 0 && OnThePlanet(), $"once a disc has brought the films, the dub is on without a word from the player ({Dub(window)}, {NeedDisc(window)} need it)");
                SettingsOverlay.Close();
                await Frames();
            });
        }
        finally { restore(); }
    }

    /// The dub's switch in Settings, and how many of the page's switches need the disc.
    static (bool On, bool Usable) Dub(Node page) => All<CheckButton>(page).First() is var dub ? (dub.ButtonPressed, !dub.Disabled) : default;
    static int NeedDisc(Node page) => Shown(page).Split("NEEDS DISC").Length - 1;

    /// The same in setup, before the game: there the switches are on as soon as a disc is picked.
    async Task FilmsOnlyInSetup()
    {
        var iso = DiscWithoutFilms(out var restore);
        try
        {
            await With("films only in setup", new[] { "unity", "audio" }, async (copy, root) =>
            {
                foreach (var made in new[] { "us/voices/manifest.json", "us/films/films.json" }) File.Delete(Path.Combine(root, made));
                var (host, screen) = await Open("--reroll-dir", copy);
                SettingsOverlay.WireSetup(screen, () => { });
                Step(screen, 2);
                Drop(iso);
                await Frames();
                screen.ShowSettings("US disc extras");
                await Frames();
                Check(Dub(host) == (true, true) && NeedDisc(host) == 0, $"setup: a disc that isn't imported yet has its switches on ({Dub(host)}, {NeedDisc(host)} need it)");
                Call(screen, "SettingsBack");
                Step(screen, 4);
                await Until(() => !screen.Building, 60);
                await Frames();
                Check(Shown(host).Contains("without the dub"), "setup: only the films failed");
                screen.ShowSettings("US disc extras");
                await Frames();
                Check(Dub(host) == (false, false) && NeedDisc(host) == 1, $"setup: then the dub's switch is off and needs the disc ({Dub(host)}, {NeedDisc(host)} need it)");
                host.QueueFree();
                await Frames();
            });
        }
        finally { restore(); }
    }

    /// A disc that couldn't be imported, and is taken out again: the build page no longer speaks of it.
    async Task RemovedAfterItFailed()
    {
        var iso = Disc(out var restore);
        try
        {
            await With("removed disc", new[] { "unity", "audio" }, async (copy, root) =>
            {
                File.Delete(Path.Combine(root, "us/voices/manifest.json"));
                var (host, screen) = await Open("--reroll-dir", copy);
                SettingsOverlay.WireSetup(screen, () => { });
                async Task Failed(string when)
                {
                    Step(screen, 2);
                    Drop(iso);
                    await Frames();
                    Step(screen, 4);
                    Check(screen.Building, $"{when} is imported");
                    await Until(() => !screen.Building, 60);
                    await Frames();
                    Check(Shown(host).Contains("Couldn't add") && ButtonNamed(host, "Try the disc again") != null, "    and fails");
                }
                void Gone(string when) => Check(Shown(host).Contains("Ready") && Shown(host).Contains("skipped: no disc") && !Shown(host).Contains("Couldn't add") && ButtonNamed(host, "Try the disc again") == null,
                    $"{when}: the build page has no failure of it, and no button to try it again");
                await Failed("a damaged disc");
                Step(screen, 2);
                await Press(host, "Remove");
                Step(screen, 4);
                Gone("removed on the disc page");
                await Failed("the same disc, added again,");
                screen.ShowSettings("US disc extras");
                await Frames();
                await Press(host, "Remove");
                Call(screen, "SettingsBack");
                Step(screen, 4);
                Gone("removed in Settings");
                Step(screen, 2);
                Drop(iso);
                await Frames();
                Step(screen, 4);
                Check(screen.Building, "a disc is being imported");
                Step(screen, 2);
                await Press(host, "Remove");
                Step(screen, 4);
                await Until(() => !screen.Building, 60);
                await Frames();
                Gone("removed while it was imported");
                await Failed("and added once more, it");
                host.QueueFree();
                await Frames();
            });
            // Over extras that an earlier disc brought: they play on, so the page doesn't say that they are missing.
            await With("second disc", new[] { "unity", "audio" }, async (copy, root) =>
            {
                File.WriteAllText(Path.Combine(root, "us/voices/fixture.wav"), "fixture");
                foreach (var name in new[] { "usDub", "usVoices", "usSigns" }) Platform.GameSettings.Set(name, name != "usVoices");
                SettingsOverlay.Open("US disc extras");
                await Frames();
                var (window, screen) = (GetTree().Root, InGame());
                Call(screen, "StartSetupAgain");
                Step(screen, 2);
                await Frames();
                Drop(iso);
                await Frames();
                Step(screen, 4);
                await Until(() => !screen.Building, 60);
                await Frames();
                Check(Shown(window).Contains("Couldn't add") && !Shown(window).Contains("ready without them"), "a second disc that fails: the page doesn't say that the game has no extras");
                Step(screen, 2);
                await Press(window, "Remove");
                Check(UsSaved() == (true, false, true) && ButtonNamed(window, "Continue") is { Disabled: false } && Platform.GameSettings.Get("usDisc", true), $"taken out again, the earlier ones play on ({UsSaved()})");
                screen.ShowSettings("US disc extras");
                await Frames();
                await Press(window, "Remove");
                Check(UsSaved() == (false, false, false) && !Platform.GameSettings.Get("usDisc", true), $"and Remove in Settings turns them off ({UsSaved()})");
                SettingsOverlay.Close();
                await Frames();
            });
        }
        finally { restore(); }
    }

    /// A build that is quit before the US disc was imported goes on with that disc: in setup, and once the rest is
    /// done in the game's Settings. The build page says so.
    async Task QuitBeforeTheDisc()
    {
        var iso = Disc(out var restore);
        try
        {
            await With("quit before the disc", new[] { "unity" }, async (copy, root) =>
            {
                File.Delete(Path.Combine(root, "us/voices/manifest.json"));
                async Task<(Control, SetupScreen)> Again(string reason)
                {
                    var (page, setup) = await Open("--reroll-dir", copy, "--reason", reason);
                    SettingsOverlay.WireSetup(setup, () => { });
                    Step(setup, 2);
                    await Frames();
                    return (page, setup);
                }
                async Task Leave(Control page) { page.QueueFree(); await Frames(); }

                var (host, screen) = await Again("first");
                Drop(iso);
                await Frames();
                // The player's own choice, made with the disc.
                Call(screen, "ChoosePreset", Enum.Parse(typeof(SetupScreen).GetNestedType("Preset", System.Reflection.BindingFlags.NonPublic), "Original"));
                foreach (var name in new[] { "usDub", "usVoices", "usSigns" }) Platform.GameSettings.Set(name, false);
                await PageFits(host, screen, 4, "the build page with a disc");
                var said = Shown(host);
                Check(said.Contains("Keep the US disc where it is until its step is done") && said.Contains("Settings → US disc extras"), "the build page says what a disc needs");
                await Until(() => !screen.Building, 60); // the fixture's sounds stop it, before the disc step
                await Leave(host);
                Check(Launcher.CheckGameData(root).Reason == "unfinished", "a build that stopped before the disc step is unfinished");

                (host, screen) = await Again("unfinished");
                Check(Shown(host).Contains(Path.GetFileName(iso)) && Shown(host).Contains("Known disc"), "setup, opened again, has the disc");
                Check(UsSaved() == (false, false, false), $"and leaves the switches as they were ({UsSaved()})");
                Step(screen, 4);
                await Frames();
                Check(!Shown(host).Contains("skipped: no disc"), "and builds with it");
                await Until(() => !screen.Building, 60);
                await Leave(host);

                // Not there now, as a drive that is off: no error, and the page asks as at first. Back again, it is taken.
                var away = iso + ".away";
                File.Move(iso, away);
                (host, screen) = await Again("unfinished");
                Check(Shown(host).Contains("No disc added") && !Shown(host).Contains("Couldn't read"), "a disc that is gone is not there, and no error");
                await Leave(host);
                File.Move(away, iso);

                // The rest is done and only the disc step was cut short: setup doesn't open for it.
                SettingsOverlay.Open("US disc extras");
                await Frames();
                Check(Shown(GetTree().Root).Contains(Path.GetFileName(iso)) && ButtonNamed(GetTree().Root, "Import in setup…") != null, "the game's Settings have the disc too");
                SettingsOverlay.Close();
                await Frames();

                (host, screen) = await Again("unfinished");
                await Press(host, "Remove");
                await Leave(host);
                (host, screen) = await Again("unfinished");
                Check(Shown(host).Contains("No disc added"), "a disc that was removed stays away");
                Drop(iso);
                await Frames();
                Step(screen, 4);
                await Until(() => !screen.Building, 60);
                Call(screen, "BackToGame");
                await Leave(host);
                (host, screen) = await Again("unfinished");
                Check(Shown(host).Contains("No disc added"), "and so does one left behind with \"Back to game\"");
                await Leave(host);
            });
            await With("the disc step over", new[] { "unity", "audio" }, async (copy, root) =>
            {
                File.Delete(Path.Combine(root, "us/voices/manifest.json"));
                var (host, screen) = await Open("--reroll-dir", copy);
                SettingsOverlay.WireSetup(screen, () => { });
                Step(screen, 2);
                Drop(iso);
                Step(screen, 4);
                await Until(() => !screen.Building, 60);
                await Frames();
                Check(Shown(host).Contains("Couldn't add the US disc extras"), "a disc that fails in its own step is reported");
                host.QueueFree();
                await Frames();
                (host, screen) = await Open("--reroll-dir", copy, "--reason", "option");
                SettingsOverlay.WireSetup(screen, () => { });
                Step(screen, 2);
                await Frames();
                Check(Shown(host).Contains("No disc added"), "and not tried again by itself");
                host.QueueFree();
                await Frames();

                // The app was updated while a disc waited. Its code is built without a click, and the disc comes along.
                GameImport.CodeInputs app = new() { SourcesJson = "sources", EditListJson = "edits", References = { AssemblyPath() } };
                Directory.CreateDirectory(Path.Combine(root, "code"));
                File.WriteAllText(Path.Combine(root, "code/Recovered.dll"), "fixture");
                var record = GameImport.ReadRecord(root);
                record["stages"] = new System.Text.Json.Nodes.JsonArray("code", "unity", "audio");
                record["codeKey"] = app.Key;
                File.WriteAllText(Path.Combine(root, GameImport.RecordName), record.ToJsonString());
                Platform.GameSettings.Set("usDiscWaiting", iso);
                (host, screen) = await Open("--reroll-dir", copy, "--reason", "code");
                bool played = false;
                SettingsOverlay.WireSetup(screen, () => played = true);
                screen.CodeInputs = () => app;
                screen.UpdateCode();
                await Until(() => played || !screen.Building, 60);
                await Frames();
                Check(!played && Shown(host).Contains("Couldn't add the US disc extras") && ButtonNamed(host, "Try the disc again") != null, "after an app update too: the game doesn't open over what went wrong with the disc");
                await Press(host, "Continue");
                Check((int)Field(screen, "step") == 5, "and it is one click from there");
                host.QueueFree();
                await Frames();
            });
            await With("a build without a disc", new[] { "unity" }, async (copy, root) =>
            {
                File.Delete(Path.Combine(root, "us/voices/manifest.json"));
                var (host, screen) = await Open("--reroll-dir", copy, "--reason", "first");
                SettingsOverlay.WireSetup(screen, () => { });
                Step(screen, 4);
                await Until(() => !screen.Building, 60);
                Check(Platform.GameSettings.IsFirstRun(), "a first build without a disc saves nothing: the next start is still a first run");
                host.QueueFree();
                await Frames();
            });
        }
        finally { restore(); }
    }

    /// Setup run from the game goes back to the game, and says so instead of what a start does.
    async Task ReadyOverTheGame()
    {
        await With("ready in game", new[] { "unity", "audio" }, async (copy, root) =>
        {
            var saves = Path.Combine(UnityEngine.Application.UserRoot, "Saved/SaveGames/local/Save");
            Directory.CreateDirectory(saves);
            File.WriteAllText(Path.Combine(saves, "saveDataTWO"), "fixture");
            Platform.GameSettings.Set("lastSlot", 1);
            bool closed = false;
            var host = new Control();
            GetTree().Root.AddChild(host);
            var screen = new SetupScreen(host) { Close = () => closed = true, OverGame = true };
            screen.Start(new[] { "--reroll-dir", copy }, standalone: false);
            SettingsOverlay.Wire(screen);
            await ReadyFits(host, screen);
            Check(!Shown(host).Contains("last game") && !Shown(host).Contains("Press Start") && !Shown(host).Contains("opening film"), "setup run from the game doesn't describe a start");
            Check(Shown(host).Contains("start it again"), "but says when what it built is used");
            Check(ButtonNamed(host, "Play") == null, "and has no Play");
            await Press(host, "Back to game");
            Check(closed, "but the way back to the game");
            host.QueueFree();
            await Frames();
        });
    }
}
