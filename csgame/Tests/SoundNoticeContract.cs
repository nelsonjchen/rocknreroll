using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Setup;

namespace KatamariReroll.Tests;

/// To a player who turned the sound off, setup says where it is turned on before Play
/// is pressed (headless; run it with an isolated HOME):
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/sound_notice_contract.tscn
/// The preset page and the last page say it on a Mac and on Windows, and still fit
/// setup's own window without scrolling, with every language's in-game names.
/// To anyone else they don't say it is off: read through the real wiring (SettingsOverlay.WireSetup) too.
/// The welcome page says what setup does with the game's files, and fits as well; the
/// build page's steps don't say otherwise.
public partial class SoundNoticeContract : Node
{
    int checks, failed;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failed++;
        GD.Print((condition ? "  ok " : "  FAIL ") + label);
    }

    static IEnumerable<T> All<T>(Node root) where T : Node
    {
        foreach (var child in root.GetChildren())
        {
            if (child.IsQueuedForDeletion()) continue;
            if (child is T t) yield return t;
            foreach (var deeper in All<T>(child)) yield return deeper;
        }
    }

    /// SetupScreen keeps its fonts for the session: without this the Windows pages would be
    /// measured in the Mac's. (On a Mac without Segoe UI they are measured in Arial.)
    static void ForgetFonts()
    {
        const BindingFlags kept = BindingFlags.Static | BindingFlags.NonPublic;
        ((System.Collections.IDictionary)typeof(SetupScreen).GetField("fonts", kept).GetValue(null)).Clear();
        typeof(SetupScreen).GetField("monospace", kept).SetValue(null, null);
    }

    /// The words of one of setup's pages. KeyText draws each word as its own label.
    async Task<string> Words(Control host, SetupScreen screen, int step)
    {
        const BindingFlags inside = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(SetupScreen).GetField("step", inside).SetValue(screen, step);
        typeof(SetupScreen).GetMethod("Render", inside).Invoke(screen, null);
        for (int i = 0; i < 4; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        return string.Join(" ", All<Label>(host).Select(l => l.Text));
    }

    /// The build page as after a build, so that showing it starts none.
    static void Built(SetupScreen screen)
    {
        foreach (var name in new[] { "built", "buildSimulated" })
            typeof(SetupScreen).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(screen, true);
    }

    /// Setup run again by a player whose sound is on, who then turns it off: nothing here says it but settings.json.
    async Task Wired()
    {
        var root = UnityEngine.Application.UserRoot;
        var folder = Path.Combine(Path.GetTempPath(), "sound-notice-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "settings.json"), "{\"language\":\"english\",\"sound\":true}");
        UnityEngine.Application.UserRoot = folder;
        var host = new Control();
        GetTree().Root.AddChild(host);
        host.Size = new Vector2(680, 470);
        try
        {
            var screen = new SetupScreen(host);
            screen.Start(Array.Empty<string>(), standalone: false);
            SettingsOverlay.WireSetup(screen, () => { });
            foreach (bool on in new[] { true, false })
            {
                Platform.GameSettings.Set(Host.AudioOutput.SoundSetting, on);
                foreach (var (step, page) in new[] { (3, "the preset page"), (5, "the last page") })
                    Check((await Words(host, screen, step)).Contains("Sound is off") != on, $"{page}, sound {(on ? "on" : "off")} in settings.json: {(on ? "doesn't say" : "says")} that sound is off");
            }
        }
        finally
        {
            host.QueueFree();
            UnityEngine.Application.UserRoot = root;
            Directory.Delete(folder, true);
        }
    }

    public override async void _Ready()
    {
        bool windows = RerollSearch.Windows;
        var language = WhereToChange.Language;
        var soundOn = WhereToChange.SoundOn;
        try
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            foreach (bool pc in new[] { false, true })
            foreach (bool on in new[] { false, true })
            foreach (var name in new[] { "english", "japanese", "french", "german", "italian", "spanish" })
            {
                if (RerollSearch.Windows != pc) ForgetFonts();
                RerollSearch.Windows = pc;
                WhereToChange.SoundOn = () => on;
                WhereToChange.Language = () => name;
                var host = new Control();
                GetTree().Root.AddChild(host);
                host.Size = new Vector2(680, 470); // setup's own size (Launcher)
                var screen = new SetupScreen(host) { Close = () => { } };
                screen.Start(Array.Empty<string>(), standalone: false);
                foreach (var (step, page) in new[] { (0, "the welcome page"), (3, "the preset page"), (4, "the build page"), (5, "the last page") })
                {
                    if (step is 0 or 4 && (on || name != "english")) continue; // the same on every pass
                    var where = $"{page}, {(pc ? "Windows" : "Mac")}, sound {(on ? "on" : "off")}, {name}";
                    if (step == 4) Built(screen);
                    var words = await Words(host, screen, step);
                    if (step == 4) Check(words.Contains("Read the game code") && words.Contains("Check and add US PS2 disc extras") && !words.Contains("Convert"), $"{where}: no step says that it converts the art or sound");
                    else if (step == 0) Check(!words.Contains("art, sound and movies") && words.Contains("Don't delete your copy: the game plays its art, sound and films from there."), $"{where}: the art, sound and films stay in REROLL's folder");
                    else if (on) Check(!words.Contains("Sound is off") && words.Contains("Change the preset, Smooth 60 fps motion and saving later in Settings ("), $"{where}: doesn't say that sound is off, and still says where to change the rest");
                    else Check(words.Contains("Sound is off until you turn it on in Settings (") && words.Contains("→ Play"), $"{where}: says that sound is off, and where it is turned on");
                    // A picture of a pad's button is no help to a player at the keyboard: the way in is named by its words.
                    if (step is 3 or 5) Check(!words.Contains('□') && words.Contains("Rock and Reroll, or Settings") && words.Contains("on the pause screen."), $"{where}: names the pause screen's Settings, without a pad's button");
                    var scroll = All<ScrollContainer>(host).First();
                    double high = scroll.GetVScrollBar().MaxValue;
                    Check(high > 200 && high <= scroll.Size.Y, $"{where}: fits without scrolling ({high} of {scroll.Size.Y} high)");
                }
                host.QueueFree();
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            WhereToChange.SoundOn = soundOn;
            await Wired();
        }
        catch (Exception e) { failed++; GD.PrintErr(e.ToString()); }
        if (RerollSearch.Windows != windows) ForgetFonts();
        RerollSearch.Windows = windows;
        WhereToChange.Language = language;
        WhereToChange.SoundOn = soundOn;
        GD.Print($"SoundNoticeContract {(failed == 0 ? "PASS" : "FAIL")} checks={checks} failed={failed}");
        GetTree().Quit(failed == 0 ? 0 : 1);
    }
}
