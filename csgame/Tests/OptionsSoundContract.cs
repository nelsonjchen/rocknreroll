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
using MyGame;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The bird's options screen: the port's page, opened by a click on its row and closed again, leaves no cursor sound
/// behind it, wherever the cursor was. REROLL's own Key Assignment row is quiet too. And a pad's tap within one frame reaches the screen. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/options_sound_contract.tscn
public partial class OptionsSoundContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static T Get<T>(object of, string name) => (T)of.GetType().GetField(name, Any).GetValue(of);
    static T Find<T>() where T : U.Object => U.Object.FindObjectOfType<T>() ?? throw new Exception("no " + typeof(T).Name);
    static U.UI.Button Named(U.Component near, string name) =>
        near.gameObject.scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<U.UI.Button>(true)).First(button => button.name == name);

    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }
    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }
    async Task Until(Func<bool> done, string what)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !done(); await Frames(1))
            if (clock.Elapsed.TotalSeconds > 60) throw new Exception("never " + what);
    }
    async Task Click(U.UI.Button button)
    {
        var area = (U.RectTransform)button.transform;
        var canvas = button.GetComponentInParent<U.Canvas>().rootCanvas;
        var point = U.RectTransformUtility.WorldToScreenPoint(canvas.renderMode == U.RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera, area.TransformPoint(area.rect.center));
        var size = GetViewport().GetVisibleRect().Size;
        var at = GetViewport().GetFinalTransform() * new Vector2(point.x / U.Screen.width * size.X, size.Y - point.y / U.Screen.height * size.Y);
        foreach (InputEventMouse step in new InputEventMouse[] { new InputEventMouseMotion(), new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true }, new InputEventMouseButton { ButtonIndex = MouseButton.Left } })
        {
            using (step) { step.Position = step.GlobalPosition = at; Input.ParseInputEvent(step); }
            await Frames(3);
        }
    }

    /// Which of REROLL's common sounds started since the last call: 1 confirm, 2 the cursor, 3 cancel.
    int next;
    List<int> Heard()
    {
        var sound = SingletonMonoBehaviour<SoundController>.Instance; int se = (int)SoundController.eChannel.SE;
        var sources = Get<List<List<U.AudioSource>>>(sound, "audioSource")[se]; int now = Get<int[]>(sound, "channelCountIndex")[se], all = Get<int[]>(sound, "channelCount")[se];
        var heard = new List<int>();
        for (; next != now; next = (next + 1) % all)
            heard.Add(Enumerable.Range(0, 8).FirstOrDefault(i => sources[next].clip != null && sources[next].clip == Get<SoundData>(sound, "soundData").GetClip(SoundData.eClipGroup.CommonBank, i), -1));
        return heard;
    }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english","autosave":false,"autoload":false}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            Engine.MaxFps = 60;
            AddChild(new UnityHost());
            await Until(() => SceneManager.GetActiveScene().name == "Title2" && EventSystem.current != null, "reached the title");
            await Frames(30);
            foreach (string preset in new[] { "chef", "original" })
                foreach (bool there in new[] { true, false })
                    await Page(preset, there);
            await Tap();
            GD.Print($"options-sound-contract: {(failures == 0 ? "PASS" : "FAIL")} {checks - failures} of {checks}");
            code = failures == 0 ? 0 : 1;
        }
        catch (Exception e) { GD.PrintErr("options-sound-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    /// On the options screen that is still up: a pad's button pressed and let go within one frame moves the cursor.
    async Task Tap()
    {
        const int Device = 15;
        Rewired.ReInput.Connect(Device, "", "Xbox One Controller"); await Frames(10);
        var bird = Find<KatamariPauseController>(); int before = Get<int>(bird, "cursorLine");
        foreach (bool pressed in new[] { true, false })
            using (var e = new InputEventJoypadButton { Device = Device, ButtonIndex = JoyButton.DpadUp, Pressed = pressed }) Input.ParseInputEvent(e);
        Input.FlushBufferedEvents();
        bool up = !Input.IsJoyButtonPressed(Device, JoyButton.DpadUp);
        await Frames(10);
        Check(up && Get<int>(bird, "cursorLine") == before - 1, $"a pad's tap within one frame moves the cursor by one row (from {before} to {Get<int>(bird, "cursorLine")})");
        Rewired.ReInput.Disconnect(Device);
    }

    /// `there`: the cursor is on the row before the click, as after moving to it with keys.
    async Task Page(string preset, bool there)
    {
        GameSettings.Set("preset", preset);
        SceneManager.LoadScene("Option");
        await Until(() => SceneManager.GetActiveScene().name == "Option" && EventSystem.current != null, "opened the options");
        await Frames(60);
        var bird = Find<KatamariPauseController>();
        // The port's row is the last one, below the Tutorial's where that shows.
        int row = TutorialReplay.Row + (TutorialReplay.Enabled ? 1 : 0);
        if (there) { Get<UguiUtility>(bird, "mainUguiUtility").SetFocus(row); await Frames(10); }
        if (Get<int>(bird, "cursorLine") != (there ? row : 0)) throw new Exception($"the cursor is on {Get<int>(bird, "cursorLine")}");
        Heard();
        await Click(Named(bird, $"Button{row}L"));
        await Until(() => SceneManager.GetSceneByName(OptionsPage.SceneName) is { isLoaded: true }, "opened the page");
        await Frames(30);
        var opened = Heard();
        await Click(Named(Find<OptionsPageView>(), "Image_icon"));
        await Until(() => !OptionsPage.Active, "closed the page");
        await Frames(30);
        var closed = Heard();
        string label = $"{preset}, the cursor {(there ? "on the row" : "on another row")}: ";
        Check(opened.SequenceEqual(new[] { 1 }), label + $"the click confirms ({string.Join(" ", opened)})");
        Check(!closed.Contains(2), label + $"nothing moves when the page closes ({string.Join(" ", closed)})");
        Check(Get<int>(bird, "cursorLine") == row, label + $"the cursor is on row {row} ({Get<int>(bird, "cursorLine")})");
    }
}
#else
namespace KatamariReroll.Tests;
public partial class OptionsSoundContract : Godot.Node { }
#endif
