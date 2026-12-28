#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The result of Taurus and Ursa Major, "keep the new one?": the name of the earlier cow or bear stays inside its
/// window, for each of them in all six languages (Chef's choice). Original REROLL writes all of them in size 38, and
/// long ones begin left of the window. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/old_star_name_contract.tscn -- --start-mission planet
/// In a window, KATAMARI_SHOTS=folder also saves pictures.
public partial class OldStarNameContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly string Shots = System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS");
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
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
            if (clock.Elapsed.TotalSeconds > 90) throw new Exception("never " + what);
    }

    static int[] Keys(string field) => ((IDictionary)typeof(SelectManager).GetField(field, Any).GetValue(null)).Keys.Cast<int>().ToArray();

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
            await Until(() => SceneManager.GetSceneByName("UI_MainMenu").isLoaded && !Work.isInitGameState, "the planet");
            await Frames(60);
            SceneManager.LoadScene("Result2");
            await Until(() => U.Object.FindObjectOfType<ResultController>() != null, "the result");
            await Frames(10);
            var result = U.Object.FindObjectOfType<ResultController>();
            if (typeof(ResultController).GetField("_fade2D", Any).GetValue(result) is U.Component fade) fade.gameObject.SetActive(false);
            var show = typeof(ResultController).GetMethod("DisplayOldStarWindow", Any);
            var window = (U.RectTransform)result.go_oldConstellationWindow.transform;
            var name = window.Find("Text_size").GetComponent<U.UI.Text>();
            foreach (var preset in new[] { "original", "chef" })
            {
                GameSettings.TrySet("preset", preset);
                int outside = 0, small = 0, names = 0;
                float farthest = 0;
                foreach (var (mission, things) in new[] { (GAMEINFO_MIS.GAMEINFO_MIS_17, Keys("bearDatas")), (GAMEINFO_MIS.GAMEINFO_MIS_19, Keys("cowDatas")) })
                    foreach (var language in new[] { LANGUAGE.JAPANESE, LANGUAGE.ENGLISH, LANGUAGE.FRENCH, LANGUAGE.ITALIAN, LANGUAGE.GERMAN, LANGUAGE.SPANISH })
                        foreach (int thing in things)
                        {
                            Work.playMission = mission; Work.language = language;
                            Work.siMission[(int)mission].u8Name_A = thing;
                            var opening = (IEnumerator)show.Invoke(result, null);
                            opening.MoveNext();
                            names++;
                            // Right-aligned, in the window's own units.
                            float right = window.InverseTransformPoint(name.transform.TransformPoint(new U.Vector3(name.rectTransform.rect.xMax, 0, 0))).x;
                            float past = window.rect.xMin - (right - name.preferredWidth);
                            farthest = Math.Max(farthest, past);
                            if (past > 0) { outside++; GD.Print($"    {preset} {language} {name.text}: {past:0} left of the window, size {name.fontSize}"); }
                            if (name.fontSize != 38) { small++; GD.Print($"    {preset} {language} {name.text}: size {name.fontSize}, {-past:0} inside the window"); }
                            if (name.fontSize < 38 && -past > 45) Check(false, $"{language} {name.text}: smaller than it need be");
                            if (preset == "chef" && language == LANGUAGE.SPANISH && thing == 856 && DisplayServer.GetName() != "headless" && !string.IsNullOrEmpty(Shots))
                            {
                                while (opening.MoveNext()) await Frames(1);
                                await Frames(5);
                                Callable.From(() => Callable.From(() => RenderingServer.ForceDraw()).CallDeferred()).CallDeferred();
                                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                                using var picture = GetViewport().GetTexture().GetImage();
                                picture.SavePng(Path.Combine(Shots, "old-star-name.png"));
                            }
                        }
                if (preset == "chef") Check(outside == 0 && names == 6 * (Keys("bearDatas").Length + Keys("cowDatas").Length), $"Chef's choice: {outside} of {names} names leave the window, by up to {farthest:0}; {small} are written smaller");
                else Check(outside > 0 && small == 0, $"Original REROLL: {outside} of {names} names leave the window, by up to {farthest:0}; {small} are written smaller");
            }
            if (failures == 0) GD.Print($"old-star-name-contract: PASS {checks}");
            else { GD.PrintErr($"old-star-name-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("old-star-name-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }
}
#else
namespace KatamariReroll.Tests;
public partial class OldStarNameContract : Godot.Node { }
#endif
