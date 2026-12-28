#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using DefineEnum;
using Godot;
using DumpSceneSource = KatamariReroll.Data.DumpSceneSource;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using UnityEngine.SceneManagement;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The end of a mission, with the game itself. Headless; HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/mission_exit_contract.tscn -- --start-mission 1 --start-mission-direct
/// - At the result, one press of Start ends one of the King's comments. Original REROLL's press also takes the next one
///   away once it is written.
/// - "Return to the Prince's planet?" Yes: the level stands still in the black until the planet is there, and the
///   next level runs (every preset), also when its data can't be read at first.
public partial class MissionExitContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static T Get<T>(object of, string name) => (T)of.GetType().GetField(name, Any).GetValue(of);
    readonly Rewired.TouchGamepad pad = new();
    int checks, failures;

    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    async Task Frames(int count, params JoyButton[] held)
    {
        while (count-- > 0)
        {
            pad.EndFrame();
            foreach (var button in new[] { JoyButton.A, JoyButton.B, JoyButton.Y, JoyButton.Start, JoyButton.Back, JoyButton.DpadLeft })
                pad.SetButton(button, held.Contains(button));
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    async Task Until(Func<bool> done, string what, JoyButton? press = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > 90) throw new Exception($"never: {what} (scene {SceneManager.GetActiveScene().name})");
            if (press is { } button && i % 20 < 3) await Frames(1, button); else await Frames(1);
        }
        await Frames(2);
    }

    /// Asks as SelectManager does at the result, and after MsgSys in the frame, as it does.
    sealed class Asker : U.MonoBehaviour
    {
        public MsgSys Talk;
        public string Next;
        public int Late; // the first step comes this many frames after the press
        public bool Took;
        bool pressed;
        void Update()
        {
            pressed |= SingletonMonoBehaviour<MyGame.InputController>.Instance.Pad().IsDown(MyGame.InputStatus.KeyMap.Start);
            if (Took || !pressed || Late-- > 0 || Talk.gYm_MessageCheckTerm() != 1 || !Talk._KEY_SKIP()) return;
            Took = true;
            Talk.gYm_MessageForceEnd();
            Talk.gYm_MessageRequest(Next);
        }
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
            AddChild(new UnityHost());
            U.Time.captureFramerate = 60;
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            await Until(() => Work?.manGame != null && !Work.isInitGameState && Work.listProp != null && Work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY, "play", JoyButton.A);
            var talk = Work.objMessage.GetComponent<MsgSys>();
            await Until(() => talk.gYm_MessageCheckJob() == 0, "the end of the opening talk", JoyButton.A);
            foreach (string preset in new[] { "chef", "original" })
                foreach (int late in new[] { 0, 1 })
                    await Comments(talk, preset, late);
            GameSettings.Set("preset", "chef");
            await ToPlanet();
            if (failures == 0) GD.Print($"mission-exit-contract: PASS {checks}");
            else { GD.PrintErr($"mission-exit-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("mission-exit-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    async Task Comments(MsgSys talk, string preset, int late)
    {
        GameSettings.Set("preset", preset);
        Work.u8SwPauseDisable = 1; // Start is for the King here, not for the pause
        string comment = "@" + Work.msgMissionResult[0];
        talk._KEY_SKIP();
        talk.gYm_MessageForceEnd();
        talk.gYm_MessageRequest(comment);
        if (talk.gYm_MessageCheckJob() == 0) throw new Exception("no talk of " + comment);
        await Until(() => talk.gYm_MessageCheckTerm() == 1, "the comment's end", JoyButton.A);
        var asker = new U.GameObject("asker").AddComponent<Asker>();
        (asker.Talk, asker.Next, asker.Late) = (talk, comment, late);
        await Frames(5);
        if (asker.Took) throw new Exception("the comment ended without a press");
        await Frames(3, JoyButton.Start);
        await Frames(5);
        Check(asker.Took && talk.gYm_MessageCheckTerm() == 0 && talk.gYm_MessageCheckJob() != 0, $"{preset}, asked {late} frames after the press: Start ends one comment and the next begins");
        await Until(() => talk.gYm_MessageCheckTerm() == 1, "the next comment's end", JoyButton.A);
        bool gone = talk._KEY_SKIP(), wanted = preset == "original" && late == 0;
        Check(gone == wanted, $"{preset}, asked {late} frames after the press: the next one, all written, {(gone ? "is taken away by the same press" : "waits for another press")}");
        U.Object.Destroy(asker.gameObject);
        talk.gYm_MessageForceEnd();
        await Frames(5);
        Work.u8SwPauseDisable = 0;
    }

    async Task ToPlanet()
    {
        var menu = U.Object.FindObjectOfType<PauseMenu>();
        await Until(() => Work.u8Pause == Define.ON, "the pause", JoyButton.Start);
        await Until(() => Get<bool>(menu, "isActiveDialogReturn"), "the question", JoyButton.Y);
        await Frames(2, JoyButton.DpadLeft);
        await Frames(2);
        Work.s32RemainTime = 60; // two seconds left
        var state = Work.u8State;
        await Frames(2, JoyButton.A);
        Check(Get<bool>(menu, "isGoToOujiStar"), "Yes leaves for the planet");
        var source = (DumpSceneSource)SceneManager.source;
        U.AsyncOperation load = null;
        for (int i = 0; i < 300 && load == null; i++)
        {
            await Frames(1);
            load = Get<U.AsyncOperation>(source, "homePlanetLoad");
        }
        if (load == null) throw new Exception("the planet was not asked for");
        load.allowSceneActivation = false; // a planet that takes three seconds to be built
        int least = Work.s32RemainTime;
        bool left = false, spoke = false, vibration = Work.isVibration[0];
        var king = Work.objMessage.GetComponent<MsgSys>();
        for (int i = 0; i < 180; i++)
        {
            // The player presses on: nothing pauses, asks or leaves again.
            await Frames(1, i % 40 < 3 ? new[] { JoyButton.Start } : i % 40 is >= 20 and < 23 ? new[] { JoyButton.A } : i is >= 10 and < 13 ? new[] { JoyButton.Back } : Array.Empty<JoyButton>());
            spoke |= king.gYm_MessageCheckJob() != 0;
            least = Math.Min(least, Work.s32RemainTime);
            left |= Work.u8State != state;
        }
        Check(!load.isDone && Work.u8Pause == 0, "the planet is still being built");
        Check(least >= 59 && !left, $"meanwhile the level stands still: its clock went from 60 to {least}, its state from {state} to {Work.u8State}");
        Check(Work.isVibration[0] == vibration && !spoke, $"Back, the planet's menu button, leaves Vibration as it was ({vibration}, now {Work.isVibration[0]}), and the King is silent");
        load.allowSceneActivation = true;
        await Until(() => SceneManager.GetActiveScene().name == "UI_MainMenu", "the planet");
        await Until(() => SceneManager.GetSceneByName("UI_OujiStar") is { } guide && guide.IsValid() && guide.isLoaded, "the Prince's planet");
        await Frames(120);
        Check(SceneManager.GetActiveScene().name == "UI_MainMenu" && Work.u8State == state, $"and the planet opens and stays ({SceneManager.GetActiveScene().name}, {Work.u8State})");

        // The next level is not held by the one that was left.
        Work.playMission = GAMEINFO_MIS.GAMEINFO_MIS_01;
        Work.LoadMissionData();
        // REROLL's drive is away for a moment just as it loads.
        var data = Work.monoData[1];
        Work.monoData[1] = null;
        int asked = 0;
        long back = System.Environment.TickCount64 + 1500;
        MissionData.Found(1, new U.TextAsset("m", () => { System.Threading.Interlocked.Increment(ref asked); return System.Environment.TickCount64 < back ? throw new IOException("away") : data; }));
        var manager = SingletonMonoBehaviour<GlobalManager>.Instance;
        manager.gYm_Game2dInit();
        bool loaded = false;
        System.Collections.IEnumerator Next() { yield return manager.StartCoroutine(manager.LoadSinglePlayerGame(true)); yield return SceneManager.UnloadSceneAsync("UI_MainMenu"); loaded = true; }
        manager.StartCoroutine(Next());
        await Until(() => loaded && Work.manGame != null && !Work.isInitGameState && Work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY, "the next level", JoyButton.A);
        Check(asked is > 1 and < 6, $"the next level loads once REROLL's drive is back ({asked} reads)");
        var talk = Work.objMessage.GetComponent<MsgSys>();
        await Until(() => talk.gYm_MessageCheckJob() == 0, "the end of its opening talk", JoyButton.A);
        int start = Work.s32RemainTime;
        await Frames(120);
        Check(start - Work.s32RemainTime is > 50 and < 70, $"the next level's clock runs: {start - Work.s32RemainTime} steps in 2 seconds");
    }
}
#else
namespace KatamariReroll.Tests;
public partial class MissionExitContract : Godot.Node { }
#endif
