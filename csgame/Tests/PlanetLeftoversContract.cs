#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Host.Render;
using KatamariReroll.Platform;
using MyGame;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// On the Home Planet with the game itself. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/planet_leftovers_contract.tscn -- --start-mission planet
/// - The flower of the autosave sign and the save card has a pixel for every pixel it covers on a Retina or 1440p screen.
/// - The bird's options show the whole name of a controller too long for its row, in every language's letter size.
/// - Closing the window with the bird's options or Display Settings open keeps what was changed there (Chef's choice;
///   Original REROLL loses it, as REROLL does), and writes neither file when they aren't open.
public partial class PlanetLeftoversContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static T Get<T>(object of, string name) => (T)of.GetType().GetField(name, Any).GetValue(of);

    readonly Rewired.TouchGamepad pad = new();
    int checks, failures;
    UnityHost host;
    Rewired.Joystick joystick;
    void Check(bool right, string label) { checks++; if (!right) failures++; GD.Print((right ? "  ok " : "  NOT ") + label); }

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
            AddChild(host = new UnityHost());
            U.Time.captureFramerate = 60;
            if (DisplayServer.GetName() == "headless") { Engine.MaxFps = 0; GetTree().Root.Size = new Vector2I(2560, 1440); }
            joystick = Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            await Until(() => U.Object.FindObjectOfType<OujiStarCharacter>() is { } prince && prince.PortMenuReady, "the planet");
            await Frames(60);

            // In a window the game has set its own saved size by now.
            if (DisplayServer.GetName() != "headless") { GetTree().Root.Size = new Vector2I(2560, 1440); await Frames(20); }
            await Flower();
            await PadName();
            await Closing();

            if (failures == 0) GD.Print($"planet-leftovers-contract: PASS {checks}");
            else { GD.PrintErr($"planet-leftovers-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("planet-leftovers-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    async Task Until(Func<bool> done, string what)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > 60) throw new Exception($"never: {what} (scene {SceneManager.GetActiveScene().name})");
            await Frames(1);
        }
        await Frames(2);
    }

    async Task Open(string scene)
    {
        var load = SceneManager.LoadSceneAsync(scene, LoadSceneMode.Additive);
        await Until(() => load.isDone, scene);
        await Frames(30);
    }

    async Task Close(string scene)
    {
        SceneManager.UnloadSceneAsync(scene);
        await Until(() => !SceneManager.GetSceneByName(scene).IsValid(), scene + "'s end");
    }

    /// In a window, KATAMARI_SHOTS=folder saves a picture of the sign.
    async Task Shot(string name)
    {
        if (DisplayServer.GetName() == "headless" || System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS") is not { Length: > 0 } folder) return;
        Callable.From(() => Callable.From(() => RenderingServer.ForceDraw()).CallDeferred()).CallDeferred();
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var picture = GetViewport().GetTexture().GetImage();
        picture.SavePng(Path.Combine(folder, name + ".png"));
    }

    // ---- What is checked

    async Task Flower()
    {
        float stretch = GetViewport().GetStretchTransform().X.Length();
        Check(stretch == 2 && U.Screen.height == 720, $"a window of {GetTree().Root.Size}: {stretch} pixels for each of {U.Screen.height} lines");
        AutosaveUi.Report();
        U.UI.Image Sign() => U.Object.FindObjectsOfType<U.UI.Image>().FirstOrDefault(image => image.name == "Image_flower");
        await Until(() => Sign() != null, "the sign");
        await Frames(5);
        // The canvas itself has chosen a copy (made as it is first drawn), not only this test below.
        var drawnFrom = Get<Texture2D[]>(Sign().sprite.texture.Reduced, "copies")?.Where(copy => copy != null).Select(copy => copy.GetWidth()).ToArray() ?? Array.Empty<int>();
        Check(drawnFrom.Contains(80), $"the canvas drew the sign's flower from a copy (made: {string.Join(", ", drawnFrom)} wide)");
        await Shot("flower");
        var parent = Sign().transform.parent;
        typeof(AutosaveUi).GetMethod("AddFlower", Any).Invoke(null, new object[] { parent, U.Vector2.zero, 52f });
        foreach (var flower in parent.GetComponentsInChildren<U.UI.Image>(true).Where(image => image.name == "Image_flower"))
        {
            float drawn = flower.rectTransform.sizeDelta.x * U.Screen.height / 1080f * stretch;
            var sprite = flower.sprite;
            // What the canvas draws: a smaller copy of a picture shown whole and small, else the picture (NativeCanvas.ArtFor).
            bool whole = sprite.rect.width == sprite.texture.width && sprite.rect.height == sprite.texture.height;
            float has = sprite.rect.width;
            if (whole && sprite.texture.Reduced is { } smaller) has = smaller.For(sprite.texture.godotTexture, has / drawn).GetWidth();
            Check(has >= drawn, $"the {flower.rectTransform.sizeDelta.x:0} wide flower covers {drawn:0} pixels, and has {has:0}");
            Check(has <= drawn * 1.75f, "    and not so many that its edges are jagged");
        }
    }

    async Task PadName()
    {
        // Godot's own name for a pad, 22 letters and a little too wide; one of wide letters, too long as well;
        // and one that fits in English letters but not in the larger Japanese ones, which the row has before it is told its language.
        foreach (var (name, shown) in new[] { ("Amazon Luna Controller", "Amazon Luna Controller"), ("ZEROPLUS PS WIRED GAMEPAD", "ZEROPLUS PS WIRED G..."), ("Google Stadia Controller", "Google Stadia Contr...") })
        foreach (var language in new[] { LANGUAGE.ENGLISH, LANGUAGE.JAPANESE })
        {
            Rewired.ReInput.DisconnectTestJoystick(joystick);
            joystick = Rewired.ReInput.ConnectTestJoystick(pad, name);
            await Frames(10);
            var before = Work.language;
            Work.language = language;
            await Open("Option");
            var bird = U.Object.FindObjectOfType<KatamariPauseController>();
            var row = Get<UguiUtility>(bird, "mainUguiUtility").UIObjectGet("TextItemExp3").GetComponent<U.UI.Text>();
            foreach (float scale in new[] { 1f, 2 / 3f, 4 / 3f })
            {
                var box = row.rectTransform.rect;
                using var layout = new NativeTextLayout(new(row.text, row.font.godotFont, (int)(row.fontSize * scale), (int)row.alignment, new Vector2(box.width, box.height) * scale,
                    row.horizontalOverflow == U.UI.HorizontalWrapMode.Wrap, row.verticalOverflow == U.UI.VerticalWrapMode.Truncate, row.lineSpacing, row.supportRichText,
                    row.resizeTextForBestFit, (int)(row.resizeTextMinSize * scale), (int)(row.resizeTextMaxSize * scale), NativeTextLayout.LineRatio(row.font), scale, null, row.fontSize, row.alignByGeometry));
                Check(row.text == shown && layout.VisibleLines == 1 && layout.Paragraph.GetLineCount() == 1,
                    $"{language}, scale {scale:0.00}: \"{row.text}\" shows {layout.VisibleLines} of {layout.Paragraph.GetLineCount()} lines, at size {layout.FontSize} of {row.fontSize}");
            }
            if (name.StartsWith("Google"))
                Check(row.resizeTextForBestFit == (language == LANGUAGE.JAPANESE) && row.fontSize == (language == LANGUAGE.JAPANESE ? 36 : 32),
                    $"{language}: \"{row.text}\" is {(row.resizeTextForBestFit ? "drawn smaller than" : "drawn at")} size {row.fontSize}");
            // The row is drawn again with every change on the screen.
            bool smaller = row.resizeTextForBestFit;
            for (int again = 0; again < 2; again++) TutorialReplay.MatchRowColor(Get<UguiUtility>(bird, "mainUguiUtility"));
            Check(row.resizeTextForBestFit == smaller && row.resizeTextMaxSize == row.fontSize, $"{language}: and stays so when the row is drawn again");
            // A name that fits keeps REROLL's size.
            row.text = "Xbox Controller";
            TutorialReplay.MatchRowColor(Get<UguiUtility>(bird, "mainUguiUtility"));
            Check(!row.resizeTextForBestFit, $"{language}: a name that fits is drawn as REROLL draws it");
            await Close("Option");
            Work.language = before;
        }
    }

    async Task Closing()
    {
        var input = SingletonMonoBehaviour<InputController>.Instance;
        var keys = Get<U.KeyCode[]>(input, "KeyMapKeybord");
        const int control = 0, vsync = 2;
        string setting = Path.Combine(FileManager.SaveTemporaryPath, "Setting"), inputFile = Path.Combine(setting, "input.setting"), qualityFile = Path.Combine(setting, "quality.setting");
        void CloseWindow() => host.Notification((int)Node.NotificationWMCloseRequest);
        Directory.CreateDirectory(setting);
        foreach (var file in new[] { inputFile, qualityFile }) File.Delete(file);

        CloseWindow();
        Check(!File.Exists(inputFile) && !File.Exists(qualityFile), "closing on the planet writes no keys and no display settings");

        var quality = QualitySetting.Instance;
        foreach (string preset in new[] { "original", "chef" })
        {
            GameSettings.Set("preset", preset);
            bool kept = preset == "chef";
            await Open("Option");
            input.SaveSetting();
            var old = (U.KeyCode[])keys.Clone();
            input.SetKeyboardMap(control, U.KeyCode.F12);
            CloseWindow();
            old.CopyTo(keys, 0);
            input.LoadSetting(); // the next start
            Check(keys[control] == (kept ? U.KeyCode.F12 : old[control]), $"{preset}: a key changed on the bird's options is {keys[control]} after closing the window there (was {old[control]})");
            old.CopyTo(keys, 0);

            await Open("Quality");
            quality.Save();
            string was = quality.GetItemName(vsync);
            quality.ChangeIndex(vsync, 1);
            string chosen = quality.GetItemName(vsync);
            CloseWindow();
            quality.ChangeIndex(vsync, 1);
            quality.Load();
            Check(chosen != was && quality.GetItemName(vsync) == (kept ? chosen : was), $"{preset}: V Sync, changed from {was} to {chosen}, is {quality.GetItemName(vsync)} after closing the window on Display Settings");
            await Close("Quality");
            await Close("Option");
        }
    }
}
#else
namespace KatamariReroll.Tests;
public partial class PlanetLeftoversContract : Godot.Node { }
#endif
