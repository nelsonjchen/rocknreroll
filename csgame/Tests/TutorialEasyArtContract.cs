#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The first tutorial with the Simple control type: the picture of the fast turn names the trigger of the pad in use, as
/// the controller's picture beside it shows it, and follows a change of pad. The shift shows the left stick on every pad. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/tutorial_easy_art_contract.tscn -- --start-mission planet
/// In a window, KATAMARI_SHOTS=folder also saves a picture for each pad.
public partial class TutorialEasyArtContract : Node
{
    static readonly string Shots = System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS");
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    sealed record Pad(string Name, string Guid, string Trigger, int Slot) { public readonly Rewired.TouchGamepad Source = new(); }
    readonly Pad[] pads =
    {
        new("Xbox Wireless Controller", "", "LT", TutorialPads.Xbox),
        new("DualSense Wireless Controller", "030000004c050000e60c000000010000", "L2", TutorialPads.PlayStation),
        new("Nintendo Switch Pro Controller", "030000007e0500000920000000010000", "ZL", TutorialPads.SwitchPro),
    };
    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }
    async Task Until(Func<bool> done, string what, Rewired.TouchGamepad press = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > 100) throw new Exception($"never: {what} (scene {SceneManager.GetActiveScene().name})");
            press?.EndFrame();
            press?.SetButton(JoyButton.A, i % 30 < 4);
            await Frames(1);
        }
        press?.EndFrame();
        press?.SetButton(JoyButton.A, false);
        await Frames(2);
        press?.EndFrame();
    }

    async Task Shot(string name)
    {
        if (DisplayServer.GetName() == "headless" || string.IsNullOrEmpty(Shots)) return;
        Callable.From(() => Callable.From(() => RenderingServer.ForceDraw()).CallDeferred()).CallDeferred();
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var picture = GetViewport().GetTexture().GetImage();
        picture.SavePng(Path.Combine(Shots, name + ".png"));
    }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english","autosave":false}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            SceneManager.sceneLoaded += (scene, _) => { if (scene.name == "Select") Work.siGame.firstOujiStar = 1; };
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            if (DisplayServer.GetName() == "headless") { Engine.MaxFps = 0; GetTree().Root.Size = new Vector2I(1280, 720); }
            foreach (var pad in pads) Rewired.ReInput.ConnectTestJoystick(pad.Source, pad.Name, pad.Guid);
            await Until(() => U.Object.FindObjectOfType<OujiStarCharacter>() is { } prince && prince.PortMenuReady, "the planet");
            await Frames(60);
            await Tutorial();
            if (failures == 0) GD.Print($"tutorial-easy-art-contract: PASS {checks}");
            else { GD.PrintErr($"tutorial-easy-art-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("tutorial-easy-art-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    async Task Tutorial()
    {
        var manager = SingletonMonoBehaviour<GlobalManager>.Instance;
        Work.moveType[0] = 1; // Simple
        Work.playMission = GAMEINFO_MIS.GAMEINFO_MIS_TUTORIAL;
        Work.LoadMissionData();
        manager.gYm_Game2dInit();
        IEnumerator Load() { yield return manager.StartCoroutine(manager.LoadSinglePlayerGame(true)); yield return SceneManager.UnloadSceneAsync("UI_MainMenu"); }
        manager.StartCoroutine(Load());
        // The Easy pictures' boxes, once their page has faded in.
        static U.Transform Page() => U.Object.FindObjectOfType<TutorialUI>() is { } ui && OptionsPage.Field<U.GameObject[]>(ui, "objPage1") is { } pages && pages[1].activeInHierarchy ? pages[1].transform : null;
        static float Alpha(U.Transform t) { float alpha = 1; for (; t != null; t = t.parent) if (t.GetComponent<U.CanvasGroup>() is { } group) alpha *= group.alpha; return alpha; }
        await Until(() => Page() is { } page && Alpha(page) >= 1, "the Easy tutorial's first page", pads[0].Source);
        await Frames(30);
        foreach (var pad in pads.Concat(pads.Reverse()))
        {
            pad.Source.SetButton(JoyButton.X, true);
            await Frames(4);
            pad.Source.SetButton(JoyButton.X, false); pad.Source.EndFrame();
            await Frames(10);
            Check(TutorialPads.Slot(-1) == pad.Slot, $"{pad.Name}: it is the pad in use");
            string words = Page().Find("7/Text1").GetComponent<U.UI.Text>().text;
            Check(words == $"Fast turn\n{pad.Trigger} + R", $"    the fast turn: \"{words.Replace("\n", " / ")}\"");
            // The stick's click, L3, is the fast turn too: easy_keys and tutorial_lessons play both.
            string shift = string.Join(" ", Page().Find("8").GetComponentsInChildren<U.UI.Text>().Select(line => line.text));
            Check(shift.Split(' ').Contains("L") && !shift.Contains("L3"), $"    the shift: \"{shift}\", the left stick");
            await Shot(pad.Trigger);
        }
    }
}
#else
namespace KatamariReroll.Tests;
public partial class TutorialEasyArtContract : Godot.Node { }
#endif
