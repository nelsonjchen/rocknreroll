#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Host.Render;
using KatamariReroll.Platform;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The Anti-Aliasing, SSAO and Vignette rows of Display Settings are seen on the Home Planet, where that page is, and
/// the first also on the title's Earth: at once as a row is changed, and when the planet opens again. Original REROLL
/// draws the planet the same whatever they say. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/planet_picture_contract.tscn -- --start-mission planet
/// In a window, KATAMARI_SHOTS=folder also saves pictures.
public partial class PlanetPictureContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly string Shots = System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS");
    const int Smoothing = 4, Shade = 5, Corners = 7; // the rows
    int checks, failures;

    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    static T[] In<T>(string scene) where T : U.Component => SceneManager.GetSceneByName(scene).GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<T>(true)).ToArray();
    static U.Camera Planet => In<StartsMover>("UI_MainMenu").First()._cameraMain;
    static U.Camera Title => In<U.Camera>("Title3").First(c => c.isActiveAndEnabled && c.targetTexture == null);
    static U.PostProcessing.PostProcessingProfile Effects => Planet.GetComponent<U.PostProcessing.PostProcessingBehaviour>().profile;
    static Viewport.Msaa Samples(U.Camera camera) => (Viewport.Msaa)typeof(NativeRenderHost).GetMethod("CameraMsaa", Any).Invoke(null, new object[] { camera });

    /// Turns a row as the page does, until it shows this choice.
    static void Choose(int row, int choice)
    {
        var rows = (int[])typeof(QualitySetting).GetField("statusNo", Any).GetValue(QualitySetting.Instance);
        for (int i = 0; rows[row] != choice; i++) { if (i > 8) throw new Exception($"row {row} has no {choice}"); QualitySetting.Instance.ChangeIndex(row, 1); }
    }

    async Task Open(string scene)
    {
        SceneManager.LoadScene(scene);
        await Frames(5);
        for (int i = 0; !SceneManager.GetSceneByName(scene).isLoaded && i < 6000; i++) await Frames(1);
        if (!SceneManager.GetSceneByName(scene).isLoaded) throw new Exception($"never: {scene}");
        await Frames(120);
    }

    async Task Shot(string name)
    {
        if (DisplayServer.GetName() == "headless" || string.IsNullOrEmpty(Shots)) return;
        await Frames(20);
        for (int i = 0; i < 2; i++)
        {
            Callable.From(() => Callable.From(() => RenderingServer.ForceDraw()).CallDeferred()).CallDeferred();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        }
        using var picture = GetViewport().GetTexture().GetImage();
        picture.SavePng(Path.Combine(Shots, name + ".png"));
    }

    void Drawn(string when, Viewport.Msaa samples, bool corners, bool shade)
    {
        Check(Samples(Planet) == samples, $"{when}: the planet's edges have {Samples(Planet)} ({samples})");
        Check(Effects.vignette.enabled == corners, $"    dark corners {(Effects.vignette.enabled ? "on" : "off")}");
        Check(Effects.ambientOcclusion.enabled == shade, $"    shading {(Effects.ambientOcclusion.enabled ? "on" : "off")}");
        Check(CameraEffects.Processes(Planet), "    its colours are graded as ever");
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
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            Engine.MaxFps = 0;
            for (int i = 0; !SceneManager.GetSceneByName("UI_MainMenu").isLoaded && i < 6000; i++) await Frames(1);
            await Frames(120);
            if (SingletonMonoBehaviour<GlobalWork>.Instance.objMessage is { } talk) talk.SetActive(false);

            Drawn("Chef's choice", Viewport.Msaa.Msaa4X, true, true);
            await Shot("planet-on");
            foreach (var (choice, samples) in new[] { (0, Viewport.Msaa.Msaa8X), (2, Viewport.Msaa.Msaa2X) })
            {
                Choose(Smoothing, choice);
                Check(Samples(Planet) == samples, $"    Anti-Aliasing {QualitySetting.Instance.GetItemName(Smoothing)}: {Samples(Planet)} at once");
            }
            Choose(Corners, 0);
            Drawn("Vignette off", Viewport.Msaa.Msaa2X, false, true);
            Choose(Shade, 0);
            Drawn("SSAO off too", Viewport.Msaa.Msaa2X, false, false);
            await Shot("planet-off");
            Choose(Corners, 1);
            Drawn("Vignette on again", Viewport.Msaa.Msaa2X, true, false);
            Choose(Corners, 0);
            await Open("UI_MainMenu");
            Drawn("the planet opened again", Viewport.Msaa.Msaa2X, false, false);
            Choose(Smoothing, 1);
            await Open("Title3");
            Check(Samples(Title) == Viewport.Msaa.Msaa4X, $"the title's Earth has {Samples(Title)}");
            await Shot("title");

            GameSettings.TrySet("preset", "original");
            await Open("UI_MainMenu");
            Drawn("Original REROLL, both off", Viewport.Msaa.Disabled, true, true);
            Choose(Corners, 1); Choose(Corners, 0);
            Drawn("    and turned on and off there", Viewport.Msaa.Disabled, true, true);
            await Shot("planet-original");
            await Open("Title3");
            Check(Samples(Title) == Viewport.Msaa.Disabled, $"    the title's Earth has {Samples(Title)}");
            GameSettings.TrySet("preset", "chef");
            await Open("UI_MainMenu");
            Drawn("back in Chef's choice", Viewport.Msaa.Msaa4X, false, false);
            if (failures == 0) GD.Print($"planet-picture-contract: PASS {checks}");
            else { GD.PrintErr($"planet-picture-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("planet-picture-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }
}
#else
namespace KatamariReroll.Tests;
public partial class PlanetPictureContract : Godot.Node { }
#endif
