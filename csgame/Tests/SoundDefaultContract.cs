using System;
using System.IO;
using System.Linq;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using KatamariReroll.Setup;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Players hear sound from the first start, in both presets; test runs never do.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/sound_default_contract.tscn
/// Every check runs and is listed; any failure fails the scene. Nothing here is heard: Dummy audio, and the
/// bus stays muted throughout.
/// - A new profile, set up with either preset, has sound, and setup saves no switch for it.
/// - Sound the player turned off stays off, whatever preset is picked afterwards.
/// - An off that setup saved with every other switch (2026-12-10 to 24) is nobody's choice: sound is on.
/// - Sound never makes a preset Custom.
/// - Setup says that sound is off only to a player who turned it off.
/// - Which launches may be heard at all (AudioOutput.Silence).
public partial class SoundDefaultContract : Node
{
    int checks, failed;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failed++;
        GD.Print((condition ? "  ok " : "  FAIL ") + label);
    }

    /// A profile of its own, with this settings.json (null: none yet).
    void Profile(string settings, Action<string> test)
    {
        var before = U.Application.UserRoot;
        var root = Path.Combine(Path.GetTempPath(), $"katamari-sound-{Guid.NewGuid():N}");
        U.Application.UserRoot = root;
        try
        {
            Directory.CreateDirectory(root);
            var file = Path.Combine(root, "settings.json");
            if (settings != null) File.WriteAllText(file, settings);
            test(file);
        }
        finally { U.Application.UserRoot = before; Directory.Delete(root, true); }
    }

    /// The same profile at the next start of the game.
    static void Restart()
    {
        U.Application.UserRoot = new string(U.Application.UserRoot);
        typeof(Platform.GameSettings).GetField("data", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).SetValue(null, null);
    }

    static OptionsPage.Row Row => OptionsPage.Play.Rows().Single(r => r.Label == OptionsPage.SoundLabel);

    static T Private<T>(SetupScreen screen, string name) =>
        (T)typeof(SetupScreen).GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(screen);
    static void Pick(SetupScreen screen, string preset)
    {
        var type = typeof(SetupScreen).GetNestedType("Preset", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        typeof(SetupScreen).GetMethod("ChoosePreset", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Invoke(screen, new[] { Enum.Parse(type, preset) });
    }

    /// What setup wrote on a first run before 2026-12-24: every switch, then the preset.
    static string OldSetup(string preset, bool sound)
    {
        var on = preset == "chef" ? "true" : "false";
        return "{\"language\":\"english\"," + string.Concat(new[] { "smoothMotion", "autosave", "autoload", "padSharing", "smoothGlobe", "tutorialEasyArt", "wideScreen", "pauseRetry" }
            .Select(key => $"\"{key}\":{on},")) + $"\"sound\":{(sound ? "true" : "false")},\"preset\":\"{preset}\"}}";
    }

    /// Which launches may be heard (null) and which never are.
    void Launches()
    {
        string Why(string line, bool app = true, string driver = "CoreAudio", params string[] environment) =>
            AudioOutput.Silence(line.Split(' ', StringSplitOptions.RemoveEmptyEntries), app, driver, environment.ToDictionary(name => name.Split('=')[0], name => name.Split('=')[1]), accountHome: "/home/me");
        void Heard(string line, bool app = true, params string[] environment) =>
            Check(Why(line, app, environment: environment) == null, $"Heard: {(app ? "the app" : "a development run")} {line} {string.Join(' ', environment)}");
        void Silent(string line, bool app = true, params string[] environment) =>
            Check(Why(line, app, environment: environment) != null, $"Silent: {(app ? "the app" : "a development run")} {line} {string.Join(' ', environment)}");
        Heard("");
        Heard("", environment: new[] { "HOME=/home/me", "KATAMARI_US_MODE=1" });
        Heard("", environment: new[] { "HOME=/home/me/", "CFFIXED_USER_HOME=/home/me" });
        Heard("", environment: new[] { "HOME=/home/me", "KATAMARI_SIM_DIR=/x" }); // exported for the build, as docs/public/build-from-source.md says
        Heard("--enable-audio", environment: new[] { "HOME=/tmp/x" });
        Silent("", environment: new[] { "HOME=/tmp/x" });
        Silent("", environment: new[] { "HOME=/home/me", "CFFIXED_USER_HOME=/tmp/x" });
        Heard("--debug-keys --depth-of-field off");
        const string play = "--enable-audio --debug-keys --tutorial-replay --tutorial-easy-art --fix-easy-tutorial-dash --dualsense-haptics --trace-scenes"; // the development play script
        Heard(play, app: false, "KATAMARI_DATA=x", "KATAMARI_IMPORT=x");
        Heard(play + " --unlock-through ALL --start-mission MIS_05 --exit-after-mission --record-sim-abi out", app: false, "KATAMARI_SIM_LIBRARY=x");
        foreach (var app in new[] { true, false })
        {
            Silent("--mute", app); Silent("--enable-audio --mute", app);
            Silent("--enable-audio", app, "KATAMARI_CAPTURE_NO_FOCUS=1");
            foreach (var test in new[] { "--qa-output x", "--capture-title x", "--frames 900", "--auto-roll", "--screen-capture x", "--dof-probe x" })
            {
                Silent(test, app); Silent("--enable-audio " + test, app);
            }
        }
        foreach (var line in new[] { "", "--start-mission MIS_01", "--debug-keys", "--trace-scenes" }) Silent(line, app: false);
        foreach (var line in new[] { "--start-mission MIS_01", "--trace-scenes", "--reroll-dir x", "--an-option-added-later" }) Silent(line);
        foreach (var name in new[] { "KATAMARI_DATA", "KATAMARI_GAME_DATA", "KATAMARI_REBUILD_FROM", "KATAMARI_RUN_IN_BACKGROUND" }) Silent("", true, name + "=x");
        Check(Why("--enable-audio --qa-output x --qa-sound mix", false, "Dummy") == null, "The harness can record the mix, with no output device");
        Check(Why("--qa-output x", false, "Dummy") != null, "And is muted when it doesn't ask for it");
    }

    /// What only the Mac's system knows: Godot's own options, and the account's home.
    void Engine()
    {
        string Why(string options, string driver = "CoreAudio", string game = "", string home = "/home/me") =>
            AudioOutput.Silence(game.Split(' ', StringSplitOptions.RemoveEmptyEntries), true, driver, new System.Collections.Hashtable { ["HOME"] = home }, options.Split(' ', StringSplitOptions.RemoveEmptyEntries), "/home/me");
        foreach (var line in new[] { "", "--fullscreen", "-f", "--rendering-method gl_compatibility", "--rendering-driver=opengl3 --verbose", "-psn_0_12345", "-NSDocumentRevisionsDebugMode YES" })
            Check(Why(line) == null, $"Heard: the app, Godot's {line}");
        foreach (var line in new[] { "--windowed --position 80,80 --quit-after 900", "--quit-after 900", "--position 80,80", "--resolution 640x360", "--audio-driver CoreAudio", "-w", "--headless", "--fullscreen --quit-after 9" })
        {
            Check(Why(line) != null, $"Silent: the app, Godot's {line}");
            Check(Why(line, game: "--enable-audio") == null, $"Heard: the same with --enable-audio");
        }
        Check(Why("--headless --audio-driver Dummy", "Dummy", home: "/tmp/x") == null, "With no device, a home and Godot's options mute nothing");
        Check(Why("", "Dummy", "--mute") != null && Why("", "Dummy", "--frames 9") != null, "A mute and a test option do");

        var none = new System.Collections.Hashtable();
        Check(AudioOutput.IsEmulator("sdk_gphone64_arm64") && AudioOutput.IsEmulator("Android SDK built for arm64") && !AudioOutput.IsEmulator("Pixel 10 Pro") && !AudioOutput.IsEmulator("Quest 3"), "An Android emulator is told from a phone and a headset");
        Check(AudioOutput.Silence(Array.Empty<string>(), true, "AudioTrack", none, emulator: true) != null && AudioOutput.Silence(new[] { "--enable-audio" }, true, "AudioTrack", none, emulator: true) == null, "And is silent unless asked");
        if (!OperatingSystem.IsMacOS()) return;
        var started = AudioOutput.EngineOptions();
        Check(started.Contains("--audio-driver") && started.Contains("Dummy") && !started.Contains("--mute"), $"This process's own options are read: {string.Join(' ', started)}");
        var home = AudioOutput.AccountHome();
        Check(Directory.Exists(home) && home != System.Environment.GetEnvironmentVariable("HOME"), $"And the account's home, which this test's HOME is not: {home}");
        Check(AudioOutput.Silence(Array.Empty<string>(), true, "CoreAudio", new System.Collections.Hashtable { ["HOME"] = home }, null, home) == null, "A start from that home is heard");
    }

    /// The options built into each exported app: a player's must be heard with them.
    void Presets()
    {
        string[] diagnostic = { "Android Native Probe" }; // a developer's, silent without --enable-audio
        using var presets = new ConfigFile();
        Check(presets.Load("res://export_presets.cfg") == Error.Ok, "The export presets are read");
        var names = presets.GetSections().Select(section => presets.GetValue(section, "name", "").AsString()).ToArray();
        Check(diagnostic.All(names.Contains), $"Every diagnostic preset named here exists: {string.Join(", ", diagnostic)}");
        int players = 0;
        foreach (var section in presets.GetSections().Where(name => !name.EndsWith(".options")))
        {
            var name = presets.GetValue(section, "name").AsString();
            var words = presets.GetValue(section + ".options", "command_line/extra_args", "").AsString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var why = AudioOutput.Silence(words.SkipWhile(word => word != "--").Skip(1).ToArray(), true, "a device", new System.Collections.Hashtable());
            why ??= AudioOutput.Silence(Array.Empty<string>(), true, "a device", new System.Collections.Hashtable(), name == "macOS" ? words : null);
            bool player = !diagnostic.Contains(name);
            if (player) players++;
            Check(why == null == player, $"Preset {name}: {(player ? "a player's app, heard" : "a diagnostic app, silent")} [{string.Join(' ', words)}] {why}");
        }
        Check(players == 5, $"Android, Android GLES, Quest, Windows and Mac are players' ({players})");
    }

    static bool SaysOff => WhereToChange.PanelLine(windows: false).Contains("Sound is off");

    public override void _Ready()
    {
        Check(AudioServer.IsBusMute(0), "The bus is muted until the game says otherwise");
        try
        {
            Launches();
            Engine();
            Presets();
            foreach (var preset in new[] { "Chef", "Original" })
                Profile(null, file =>
                {
                    Check(AudioOutput.Enabled, "A game with no settings has sound");
                    var screen = new SetupScreen(null);
                    WhereToChange.SoundOn = null;
                    SettingsOverlay.WireSetup(screen, () => { });
                    Check(!SaysOff, $"{preset}: setup doesn't say that sound is off");
                    Pick(screen, preset);
                    screen.Close();
                    Restart();
                    Check(File.Exists(file) && AudioOutput.Enabled && Row.Get() == 1 && screen.LoadSetting("sound") == true, $"{preset}: sound is on after setup, and both Sound rows say so");
                    Check(!Platform.GameSettings.Has("sound"), $"{preset}: setup saves no choice about sound");
                    Row.Set(0);
                    screen.LoadSaved();
                    Check(!AudioOutput.Enabled && !Private<bool>(screen, "IsCustom"), $"{preset}: turned off by the player, the preset isn't Custom");
                    Check(SaysOff, $"{preset}: and setup, run again, says so");
                    Restart();
                    Check(!AudioOutput.Enabled && Row.Get() == 0, $"{preset}: and it is off at the next start");
                    Pick(screen, preset == "Chef" ? "Original" : "Chef");
                    Restart();
                    Check(!AudioOutput.Enabled, $"{preset}: and after the other preset is picked");
                    Row.Set(1);
                    Restart();
                    Check(AudioOutput.Enabled, $"{preset}: and on again when the player turns it on");
                });

            foreach (var preset in new[] { "chef", "original" })
                Profile(OldSetup(preset, false), _ =>
                {
                    Check(AudioOutput.Enabled, $"An off that setup saved with every other switch ({preset}) is nobody's choice: sound is on");
                    Row.Set(0);
                    Restart();
                    Check(!AudioOutput.Enabled && Row.Get() == 0, $"Turned off by the player there ({preset}), it stays off");
                });
            Profile(OldSetup("chef", true), _ => Check(AudioOutput.Enabled, "An on that was saved stays on"));
            Profile("""{"smoothMotion":true,"padSharing":true,"wideScreen":true,"pauseRetry":true,"preset":"chef","sound":false}""",
                _ => Check(!AudioOutput.Enabled, "An off saved after the preset stays off: the switch saved it, or a preset picked in those days on an older profile, and nothing says which"));
            Profile("""{"language":"english","sound":false}""", _ => Check(!AudioOutput.Enabled, "So does one saved alone"));
            Profile("""{"pauseRetry":true,"sound":false,"smoothMotion":true,"padSharing":true,"wideScreen":true,"preset":"chef"}""",
                _ => Check(!AudioOutput.Enabled, "And one saved before a preset was picked"));
            Profile("""{"preset":"chef","sound":false}""", _ =>
            {
                AudioOutput.Configure(new[] { "--enable-audio" });
                Check(AudioOutput.Enabled && Row.Get() == 1, "--enable-audio turns on an off that may be nobody's choice");
                Row.Set(0);
                Restart();
                AudioOutput.Configure(new[] { "--enable-audio" });
                Check(!AudioOutput.Enabled && AudioServer.IsBusMute(0), "But not one the player chose");
            });
            Profile("""{"sound":true}""", _ =>
            {
                System.Environment.SetEnvironmentVariable("KATAMARI_CAPTURE_NO_FOCUS", null);
                AudioOutput.Configure(Array.Empty<string>());
                Check(AudioOutput.Enabled && AudioServer.IsBusMute(0), "A test that forgot to mute itself is silent, with sound saved as on");
                Row.Set(0); Row.Set(1);
                Check(AudioOutput.Enabled && AudioServer.IsBusMute(0), "And stays so when the switch is used");
            });
            Check(AudioServer.IsBusMute(0), "And none of it was heard");
        }
        catch (Exception e) { failed++; GD.PrintErr("sound-default-contract: FAIL " + e); }
        GD.Print($"sound-default-contract: {(failed == 0 ? "PASS" : "FAIL")} {checks - failed}/{checks}");
        GetTree().Quit(failed == 0 ? 0 : 1);
    }
}
