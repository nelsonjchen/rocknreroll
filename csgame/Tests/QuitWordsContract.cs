#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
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
using Slot = SaveManager2.Slot;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// "Quit Game?" on the Prince's planet, opened by REROLL's own code. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/quit_words_contract.tscn -- --start-mission planet
/// - Its sentence says that quitting saves exactly when it does: each time a change is left unsaved, the question is
///   read, and quitting then writes the change or not.
/// - REROLL's warning stays, letter for letter, with Autosave off, in Original REROLL, with three slots taken by other
///   games, after a save that failed, and on a disk that hangs.
/// - It follows Settings opened over the question, and a save that fails under it.
/// - In all six languages it fits its place, and nothing else on the screen differs.
/// In a window, KATAMARI_SHOTS=folder saves pictures of the question.
public partial class QuitWordsContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static readonly Slot[] All = { Slot.ONE, Slot.TWO, Slot.THREE };

    int checks, failures;
    void Check(bool right, string label) { checks++; if (!right) failures++; GD.Print((right ? "  ok " : "  NOT ") + label); }
    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }
    async Task Until(Func<bool> done, string what)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); !done(); await Frames(1))
            if (clock.Elapsed.TotalSeconds > 60) throw new Exception($"never: {what} (scene {SceneManager.GetActiveScene().name})");
        await Frames(2);
    }

    public override async void _Ready()
    {
        int code = 0;
        try
        {
            var user = Path.Combine(OS.GetUserDataDir(), "reroll");
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            File.WriteAllText(Path.Combine(user, "settings.json"), """{"preset":"chef","language":"english"}""");
            WindowService.AllowFullscreen = false;
            AutoloadTitle.Focused = () => true;
            SceneManager.sceneLoaded += (scene, _) => { if (scene.name == "Select") Work.siGame.firstOujiStar = 1; };
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            if (DisplayServer.GetName() == "headless") { Engine.MaxFps = 0; GetTree().Root.Size = new Vector2I(1280, 720); }
            await Until(() => U.Object.FindObjectOfType<OujiStarCharacter>() is { PortMenuReady: true }, "the planet");
            await Frames(60);

            await Cases();
            await Languages();
            await Pictures();
            await Yes();

            if (failures == 0) GD.Print($"quit-words-contract: PASS {checks}");
            else { GD.PrintErr($"quit-words-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("quit-words-contract: FAIL " + e); code = 1; }
        SaveFlow.BeforeWrite = null;
        GetTree().Quit(code);
    }

    // ---- The question

    static U.UI.Text Sentence() => SceneManager.GetSceneByName("GameEnd2").GetRootGameObjects()
        .SelectMany(root => root.GetComponentsInChildren<U.UI.Text>(true)).First(text => text.name == "TextExp");
    static string Warning => Work.localKingText.GetLocaliseText("UI_SYS_283", (int)Work.language);
    const string Promise = "Your progress is saved automatically when you quit.";

    /// The sentences the question has had so far, frame by frame.
    readonly HashSet<string> drawn = new();
    bool Note()
    {
        if (SceneManager.GetSceneByName("GameEnd2") is { isLoaded: true }) drawn.Add(Sentence().text);
        return true;
    }

    async Task Ask()
    {
        await Until(() => U.Object.FindObjectOfType<OujiStarCharacter>() is { PortMenuReady: true }, "the planet at rest");
        U.Object.FindObjectOfType<OujiStarCharacter>().ShowGameEnd();
        drawn.Clear();
        await Until(() => Note() && SceneManager.GetSceneByName("GameEnd2") is { isLoaded: true } && U.Object.FindObjectOfType<GameEndController>() != null, "the question");
        await Frames(5);
    }
    async Task No()
    {
        U.Object.FindObjectOfType<GameEndController>().OnClick(1); // "No" is lit from the start
        await Until(() => !SceneManager.GetSceneByName("GameEnd2").IsValid(), "the question's end");
        await Frames(10);
    }

    /// Settings over the question, as it is opened and closed there.
    async Task Autosave(bool on)
    {
        Setup.SettingsOverlay.Open("Saves");
        await Frames(3);
        GameSettings.Set("autosave", on);
        Setup.SettingsOverlay.Close();
        await Frames(5);
    }

    // ---- What quitting does

    static void Empty() { foreach (var slot in All) foreach (var end in new[] { "", ".bak" }) if (File.Exists(SafeSave.SlotPath(slot) + end)) File.Delete(SafeSave.SlotPath(slot) + end); }
    static string Volumes() => string.Join(" ", All.Select(slot =>
    {
        var data = new SaveManager2.SaveData();
        data.Init();
        return SaveManager2.Load(ref data, slot) ? data.bgmVolume.ToString("0.00") : "-";
    }));
    float volume = 0.1f;
    /// Something new to save. The planet itself looks for such changes only once the question is gone.
    float Change() => Work.bgmVolume = volume = volume > 0.9f ? 0.1f : volume + 0.05f;

    /// What the open question says, against what the answer Yes then does.
    void Quits(string label, bool saves)
    {
        var said = Sentence().text;
        var change = Change();
        SaveFlow.Leaving(Work);
        SaveFlow.FinishWrite(wait: true);
        bool saved = Volumes().Split(' ').Contains(change.ToString("0.00"));
        Check(saved == saves, $"{label}: quitting {(saved ? "saves" : "doesn't save")} ({Volumes()})");
        Check(said == (saves ? Promise : Warning), $"    \"{said.Replace("\r", "").Replace("\n", " ")}\"");
    }

    /// A game in the slot, loaded and played.
    static void Play(Slot slot)
    {
        if (!SaveFlow.TrySave(Work, slot)) throw new Exception("could not save");
        SaveFlow.Saved(slot);
    }
    /// The title, a new game, its first mission and back on the planet.
    static void NewGame()
    {
        SaveFlow.TitleOpened();
        SaveFlow.SceneOpened("GameMain");
        SaveFlow.SceneOpened("UI_MainMenu");
    }

    async Task Cases()
    {
        Empty(); Play(Slot.TWO);
        await Ask(); Quits("Chef's choice, m is played", true); await No();

        GameSettings.Set("preset", "original");
        await Ask(); Quits("Original REROLL", false); await No();
        GameSettings.Set("preset", "chef");

        GameSettings.Set("autosave", false);
        await Ask(); Quits("Autosave off", false);
        await Autosave(true);
        Quits("    turned on in Settings, over the question", true);
        await Autosave(false);
        Quits("    and off again", false);
        await No();

        Empty(); NewGame();
        await Ask(); Quits("a new game without a slot, Autosave off", false);
        await Autosave(true);
        Quits("    turned on: it takes the first empty slot", true);
        Check(SaveFlow.CurrentSlot == 0, "    na");
        await No();

        Empty(); foreach (var slot in All) SaveManager2.Save(Work, slot);
        NewGame();
        await Ask(); Quits("a new game, three other games in the slots", false);
        GameSettings.Set("autosave", false); SaveFlow.SettingsClosed(); await No();
        NewGame(); // its arrival isn't saved: it still waits for a slot when Autosave is on
        GameSettings.Set("autosave", true);
        await Ask(); Quits("    also when Autosave was off as it arrived", false); await No();

        Empty(); Play(Slot.TWO);
        var block = SafeSave.SlotPath(Slot.TWO) + ".tmp";
        Directory.CreateDirectory(block);
        await Ask();
        Change(); SaveFlow.Leaving(Work); SaveFlow.FinishWrite(wait: true);
        await Frames(3);
        Check(SaveFlow.AutosaveFailed, "a save that can't be written");
        Quits("    the last autosave failed", false);
        await No();
        await Ask(); Quits("    asked again", false);
        Directory.Delete(block);
        Change(); SaveFlow.Leaving(Work); SaveFlow.FinishWrite(wait: true);
        await Frames(3);
        Quits("    once a save has worked", true);

        // A save on its way as the question opens. It fails under it.
        using (var go = new System.Threading.ManualResetEventSlim())
        {
            SaveFlow.BeforeWrite = () => go.Wait();
            Change(); SaveFlow.Leaving(Work); await Frames(3);
            Check(SaveFlow.StillWriting() && Sentence().text == Promise, "a save is on its way: quitting waits for it");
            Directory.CreateDirectory(block);
            go.Set();
            await Until(() => !SaveFlow.StillWriting(), "the write's end");
            Check(SaveFlow.AutosaveFailed && Sentence().text == Warning, "    it failed: REROLL's warning is back");
            Directory.Delete(block);
            SaveFlow.BeforeWrite = null;
            Change(); SaveFlow.Leaving(Work); SaveFlow.FinishWrite(wait: true);
            await Frames(3);
        }
        // A disk that hangs.
        using (var go = new System.Threading.ManualResetEventSlim())
        {
            Check(Sentence().text == Promise, "saving works again");
            SaveFlow.GiveUpAfter = 300;
            SaveFlow.BeforeWrite = () => go.Wait();
            Change(); SaveFlow.Leaving(Work);
            System.Threading.Thread.Sleep(400);
            await Frames(3);
            Check(SaveFlow.Stuck, "a disk that hangs");
            Quits("    given up on", false);
            await Autosave(false);
            await Autosave(true);
            Check(!SaveFlow.AutosaveFailed && SaveFlow.Stuck, "    Autosave turned off and on again: the failure is forgotten, the disk still hangs");
            Check(Sentence().text == Warning, "    REROLL's warning stays");
            go.Set();
            SaveFlow.BeforeWrite = null;
            SaveFlow.GiveUpAfter = 10_000;
            await Until(() => !SaveFlow.Stuck, "the end of the hung write");
            Quits("    the disk answers again", true);
        }
        await No();

        // Where two players choose their cousins nothing is saved.
        var mushroom = SaveFlow.OnMushroom;
        SaveFlow.OnMushroom = () => true;
        await Ask(); Quits("on the Space Mushroom", false); await No();
        SaveFlow.OnMushroom = mushroom;

        // settings.json can't be read, as the game starts: Autosave is held off.
        var settings = Path.Combine(U.Application.persistentDataPath, "settings.json");
        var good = File.ReadAllText(settings);
        void Start(string text) { File.WriteAllText(settings, text); typeof(GameSettings).GetField("data", Any).SetValue(null, null); }
        Start("{ not json");
        Check(!GameSettings.Autosave && GameSettings.AutosaveHeld, "a settings.json that can't be read");
        await Ask(); Quits("    Autosave is held off", false); await No();
        Start("""{"autosaveHeld":true}""");
        Check(!GameSettings.Autosave && GameSettings.AutosaveHeld, "    the launch after it: the new file can be read, and has the mark");
        await Ask(); Quits("    still held off", false); await No();
        Start(good);
        await Ask(); Quits("    put right, and started again", true); await No();
    }

    /// The whole way out, by the question's own Yes: what was changed under the promise is in the slot at the goodbye.
    async Task Yes()
    {
        GameSettings.Set("autosave", true);
        Empty(); Play(Slot.TWO);
        await Ask();
        bool promised = Sentence().text == OptionsPage.Pick(AutosaveUi.QuitText, (int)Work.language);
        var change = Change();
        var question = U.Object.FindObjectOfType<GameEndController>();
        question.OnClick(0); // lights Yes
        question.OnClick(0);
        await Until(() => SceneManager.GetActiveScene().name == "GameEnd", "the goodbye");
        SaveFlow.FinishWrite(wait: true);
        Check(promised && Volumes() == $"- {change:0.00} -", $"Yes: promised, and saved at the goodbye ({Volumes()})");
    }

    // ---- What it looks like

    static string Look(U.UI.Text text)
    {
        var place = text.rectTransform;
        return $"{text.font?.name} {text.fontSize} {text.fontStyle} {text.lineSpacing} {text.alignment} {text.color} {place.anchoredPosition} {place.sizeDelta} {place.localScale} {text.enabled} {text.gameObject.activeInHierarchy}";
    }
    static List<string> Screen() => SceneManager.GetSceneByName("GameEnd2").GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<U.UI.Graphic>(true))
        .Select(part => part is U.UI.Text text ? $"{text.name} {Look(text)}" + (text.name == "TextExp" ? "" : " " + text.text) : $"{part.name} {part.color} {part.rectTransform.anchoredPosition} {part.rectTransform.sizeDelta} {part.gameObject.activeInHierarchy}").ToList();

    async Task Languages()
    {
        Empty(); Play(Slot.TWO);
        var first = Work.language;
        foreach (var language in new[] { LANGUAGE.JAPANESE, LANGUAGE.ENGLISH, LANGUAGE.FRENCH, LANGUAGE.GERMAN, LANGUAGE.ITALIAN, LANGUAGE.SPANISH })
        {
            Work.language = language;
            GameSettings.Set("autosave", false);
            await Ask();
            Check(Sentence().text == Warning, $"{language}, Autosave off: REROLL's own words");
            var before = Screen();
            await No();
            GameSettings.Set("autosave", true);
            await Ask();
            var text = Sentence();
            var box = text.rectTransform.rect;
            Check(text.text == OptionsPage.Pick(AutosaveUi.QuitText, (int)language) && text.text != Warning, $"    on: \"{text.text.Replace("\n", " ")}\"");
            Check(drawn.Count == 1, $"    from its first frame ({drawn.Count})");
            Check(before.SequenceEqual(Screen()), "    in the same font, size, color and place, and the rest is as it was");
            Check(text.preferredHeight <= box.height && text.preferredWidth <= box.width, $"    {text.preferredWidth:0} x {text.preferredHeight:0} in {box.width:0} x {box.height:0}");
            await No();
        }
        Work.language = first;
    }

    async Task Pictures()
    {
        if (DisplayServer.GetName() == "headless" || System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS") is not { Length: > 0 } folder) return;
        foreach (var (shape, size) in new[] { ("16x9", new Vector2I(1280, 720)), ("16x10", new Vector2I(1280, 800)) })
        {
            GetTree().Root.Size = size;
            await Frames(30);
            foreach (var language in new[] { LANGUAGE.ENGLISH, LANGUAGE.GERMAN, LANGUAGE.FRENCH })
                foreach (bool on in new[] { true, false })
                {
                    Work.language = language;
                    GameSettings.Set("autosave", on);
                    await Ask();
                    await Frames(30);
                    Callable.From(() => Callable.From(() => RenderingServer.ForceDraw()).CallDeferred()).CallDeferred();
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    using var picture = GetViewport().GetTexture().GetImage();
                    var name = $"{shape}-{language.ToString().ToLowerInvariant()}-autosave-{(on ? "on" : "off")}";
                    picture.SavePng(Path.Combine(folder, name + ".png"));
                    GD.Print($"    {name}: {picture.GetWidth()}x{picture.GetHeight()}, autosave slot {SaveFlow.AutosaveSlot + 1}");
                    await No();
                }
        }
    }
}
#else
namespace KatamariReroll.Tests;
public partial class QuitWordsContract : Godot.Node { }
#endif
