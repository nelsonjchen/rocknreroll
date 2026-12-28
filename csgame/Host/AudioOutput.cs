using System;
using System.Collections;
using System.Linq;
using System.Runtime.InteropServices;
using Godot;

namespace KatamariReroll.Host;

/// The game's sound output; the original SoundController still owns its volumes.
/// On from the first start; the player's Sound switch (Settings → Play → Sound, GameSettings.Sound) turns it off and on.
/// The bus starts muted (default_bus_layout.tres), and only Apply here ever unmutes it, in a launch that
/// may be heard: the player's own app, or one started with `--enable-audio` (Silence).
public static class AudioOutput
{
    public const string SoundSetting = Platform.GameSettings.SoundKey;
    static bool argument, argumentOn;
    static string silence = "the game hasn't started";

    public static void Configure(string[] args)
    {
        argument = args.Contains("--enable-audio");
        argumentOn = argument && !Platform.GameSettings.SoundChosenOff;
        Platform.GameSettings.FoundLate -= FoundLate;
        Platform.GameSettings.FoundLate += FoundLate;
        savedOn = false;
        if (SavedOptIn != null)
        {
            using var settings = new ConfigFile();
            settings.Load(SavedOptIn);
            savedOn = settings.GetValue("audio", "enabled", false).AsBool();
        }
        string Why(string driver) => Silence(args, OS.HasFeature("template"), driver, System.Environment.GetEnvironmentVariables(),
            EngineOptions(), AccountHome(), OS.HasFeature("android") && !savedOn && IsEmulator(OS.GetModelName()));
        silence = Why(AudioServer.GetDriverName());
        Apply();
        GD.Print($"[audio] {(silence != null ? "muted: " + silence : !Enabled ? "off in Settings" : "on" + (Why("a device") is { } heard ? $" to no device; one would be muted: {heard}" : ""))}");
    }

    /// Options a player may start the app with. Any other is a test's or a developer's.
    static readonly string[] PlayerOptions =
    {
        "--enable-audio", "--debug-keys", "--tutorial-replay", "--tutorial-easy-art", "--fix-easy-tutorial-dash", "--dualsense-haptics",
        "--touch-controls", "--no-touch-controls", "--depth-of-field", "--ps2-see-through", "--ps2-house-camera",
        "--spacewarp", "--no-spacewarp", "--no-stereo", "--full-effects", "--quest-effects",
    };

    /// Godot's own options a player may start the Mac app with, for a display or graphics problem.
    static readonly string[] PlayerEngineOptions = { "--fullscreen", "-f", "--rendering-method", "--rendering-driver", "--screen", "--verbose", "-v" };

    /// Variables a player may have set: the two game modes, and what a build from the source is told (build-from-source.md:
    /// the app is opened from that Terminal and gets it too). The game doesn't read the last. Any other is a test's.
    static readonly string[] PlayerVariables = { "KATAMARI_US_MODE", "KATAMARI_FAITHFUL_MODE", "KATAMARI_SIM_DIR" };

    /// Options only an unattended run has: `--enable-audio` doesn't make these heard.
    static bool IsHarness(string option) =>
        option.StartsWith("--qa-") || option.StartsWith("--screen-capture") || option.StartsWith("--stereo-capture") || option.Contains("-probe")
        || option is "--capture-title" or "--returning-title-fixture" or "--frames" or "--quit-after-ready" or "--auto-roll" or "--auto-grow" or "--auto-look" or "--screenshot";

    /// Why this launch must not be heard whatever the Sound switch says, or null when it may be.
    /// Tests mute themselves (KATAMARI_CAPTURE_NO_FOCUS=1 or `--mute`); one that forgot is
    /// silent too, as only a launch that looks like a player's is heard without `--enable-audio`.
    /// `engineOptions` and `accountHome` are the Mac's (empty and null elsewhere).
    internal static string Silence(string[] args, bool exportedApp, string driver, IDictionary environment,
        string[] engineOptions = null, string accountHome = null, bool emulator = false)
    {
        if (environment["KATAMARI_CAPTURE_NO_FOCUS"] as string == "1") return "a capture run";
        if (args.Contains("--mute")) return "--mute";
        bool asked = args.Contains("--enable-audio");
        // Dummy has no output: the harness records the game's mix there (--qa-sound).
        if (asked && driver == "Dummy") return null;
        if (args.FirstOrDefault(IsHarness) is { } harness) return $"a test run ({harness})";
        if (asked) return null;
        if (!exportedApp) return "a development run without --enable-audio";
        if (args.FirstOrDefault(arg => arg.StartsWith("--") && !PlayerOptions.Contains(arg)) is { } option) return $"started with {option}, without --enable-audio";
        foreach (string name in environment.Keys)
            if (name.StartsWith("KATAMARI_") && !PlayerVariables.Contains(name)) return $"{name} is set, without --enable-audio";
        if (emulator) return "an Android emulator, which plays through the computer, without --enable-audio";
        if (driver == "Dummy") return null; // tools/first_start_check.py: a player's start but for its home and the engine's options
        // Tests give the app a home of its own. A player's is the account's.
        if (accountHome != null)
            foreach (var name in new[] { "HOME", "CFFIXED_USER_HOME" })
                if (environment[name] is string { Length: > 0 } home && home.TrimEnd('/') != accountHome.TrimEnd('/')) return $"{name} isn't this account's home, without --enable-audio";
        // One dash and a word (-psn_, -NSSomething) is macOS's own.
        if (engineOptions?.FirstOrDefault(option => (option.StartsWith("--") || option.Length == 2 && option[0] == '-') && !PlayerEngineOptions.Contains(option.Split('=')[0])) is { } engineOption)
            return $"started with {engineOption}, without --enable-audio";
        return null;
    }

    internal static bool IsEmulator(string model) => model.StartsWith("sdk_") || model.Contains("SDK built for");

    /// What this process was started with, before the `--` that the game's own options follow. From the
    /// system: OS.GetCmdlineArgs leaves out every option that Godot knows (--position, --quit-after).
    internal static string[] EngineOptions()
    {
        if (!OperatingSystem.IsMacOS()) return Array.Empty<string>();
        int count = Marshal.ReadInt32(_NSGetArgc());
        var words = Marshal.ReadIntPtr(_NSGetArgv());
        return Enumerable.Range(1, Math.Max(count - 1, 0)).Select(i => Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(words, i * IntPtr.Size)))
            .TakeWhile(word => word is not (null or "--" or "++")).ToArray();
    }

    /// The home the system has on record for this account, whatever HOME says; null when there is none, or not on a Mac.
    internal static string AccountHome()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        var account = getpwuid(getuid());
        return account == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(account, 48)); // struct passwd's pw_dir
    }

    [DllImport("libSystem.B.dylib")] static extern IntPtr _NSGetArgc();
    [DllImport("libSystem.B.dylib")] static extern IntPtr _NSGetArgv();
    [DllImport("libSystem.B.dylib")] static extern uint getuid();
    [DllImport("libSystem.B.dylib")] static extern IntPtr getpwuid(uint user);

    /// An Android install made with sound on writes it to the phone; it stays there.
    internal static string SavedOptIn = OS.HasFeature("android") ? "user://audio.cfg" : null;
    static bool savedOn;

    /// Whether the Sound switch is on (a launch that must be silent is muted all the same).
    public static bool Enabled => argumentOn || savedOn || Platform.GameSettings.Sound;

    /// The player's Sound switch, saved and applied at once. Settings also saves every switch
    /// when a preset is picked: sound that is as it was stays unsaved, as nobody chose it.
    public static void Choose(bool on)
    {
        if (on == Enabled) return;
        if (savedOn)
        {
            using var settings = new ConfigFile();
            settings.Load(SavedOptIn);
            settings.SetValue("audio", "enabled", false);
            if (settings.Save(SavedOptIn) is not Error.Ok and var error) GD.PushWarning($"[audio] {SavedOptIn} not saved: {error}");
        }
        argument = argumentOn = savedOn = false;
        Platform.GameSettings.ChooseSound(on);
        Apply();
    }

    /// The player's settings couldn't be read when the sound was set up.
    static void FoundLate()
    {
        argumentOn = argument && !Platform.GameSettings.SoundChosenOff;
        Apply();
    }

    static void Apply() => AudioServer.SetBusMute(0, silence != null || !Enabled);
}
