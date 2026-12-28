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
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The King's line about a cousin or a royal present, in Make a Star 1 with the game itself. Headless; HOME must be a
/// scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/waiting_line_contract.tscn -- --start-mission 1 --start-mission-direct
/// Rolled up while he says something else, or during a size change, its line comes when he is done (Chef's choice).
/// Original REROLL never says it. Other things' lines are lost as in REROLL, and nothing is said over a pause or a
/// size change, twice, or in the next level.
public partial class WaitingLineContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    readonly Rewired.TouchGamepad pad = new();
    readonly List<string> said = new();
    MsgSys talk;
    GlobalManager manager;
    AttachableProp cousin, coin;
    string cousinLine, coinLine;
    int checks, failures, saidAt, sinceEnd;
    bool talking, over;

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
            pad.SetButton(JoyButton.A, held.Contains(JoyButton.A));
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (talk != null) Listen();
        }
    }

    /// Notes each talk as it starts, by its script.
    void Listen()
    {
        bool now = talk.gYm_MessageCheckJob() != 0;
        sinceEnd++;
        if (now && !talking)
        {
            string script = (string)talk.GetType().GetField("pu16Data", Any).GetValue(talk);
            said.Add(script == cousinLine ? "cousin" : script == coinLine ? "coin" : "other");
            saidAt = sinceEnd;
            if (script == cousinLine) over |= Work.u8Pause != 0 || Work.u8SwMapChange != 0 || Work.player[0].u8SwChange != 0;
        }
        if (talking) sinceEnd = 0;
        talking = now;
    }

    async Task Until(Func<bool> done, string what, JoyButton? press = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > 90) throw new Exception($"never: {what} ({string.Join(", ", said)})");
            if (press is { } button && i % 20 < 3) await Frames(1, button); else await Frames(1);
        }
    }

    /// Until nothing has been said for a while.
    async Task Quiet() { for (int still = 0; still < 100; still = talking ? 0 : still + 1) await Frames(1); }

    async Task Fresh()
    {
        talk.gYm_MessageForceEnd();
        await Frames(120); // whatever still waits would come now
        talk.gYm_MessageForceEnd();
        Work.u8SwPersonalMsgComplete[cousin.s8MonoCommentNo] = Work.u8SwPersonalMsgComplete[coin.s8MonoCommentNo] = 0;
        await Frames(2);
        said.Clear();
    }
    string Said => said.Count == 0 ? "nothing" : string.Join(", ", said);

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
            // The cousin is there once the level and Make the Moon's first are cleared; asked as the props are made.
            bool Cleared() { if (Work?.siMission is { Length: > 10 } missions) missions[1].u16ClearCount = missions[10].u16ClearCount = 1; return true; }
            await Until(() => Cleared() && Work?.manGame != null && !Work.isInitGameState && Work.listProp != null && Work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY, "play", JoyButton.A);
            var king = Work.objMessage.GetComponent<MsgSys>();
            await Until(() => king.gYm_MessageCheckJob() == 0 && Work.u8SwFreeze == 0, "the end of the opening talk", JoyButton.A);
            manager = U.Object.FindObjectOfType<GlobalManager>();
            cousin = Work.monoCtrlIndex.First(p => p != null && p.u16MonoNameIdx is >= 1695 and <= 1717);
            coin = Work.monoCtrlIndex.First(p => p != null && p.s8MonoCommentNo >= 0 && p != cousin);
            cousinLine = king.GetMessage("@" + Work.msgMissionPropCatchA[cousin.s8MonoCommentNo]);
            coinLine = king.GetMessage("@" + Work.msgMissionPropCatchA[coin.s8MonoCommentNo]);
            foreach (var first in typeof(GlobalWork).GetFields(Any).Where(field => field.Name.StartsWith("u8Sw1st"))) first.SetValue(Work, Convert.ChangeType(1, first.FieldType)); // his first-time lines are over
            Work.u8SwReduceTime = Define.OFF; // the clock stands still
            talk = king;
            foreach (bool chef in new[] { true, false }) await Lines(chef);
            GameSettings.Set("preset", "chef");
            Pages();
            await Goal();
            if (failures == 0) GD.Print($"waiting-line-contract: PASS {checks}");
            else { GD.PrintErr($"waiting-line-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("waiting-line-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    async Task Lines(bool chef)
    {
        string mode = chef ? "Chef's choice" : "Original REROLL", then = chef ? "coin, cousin" : "coin";
        GameSettings.Set("preset", chef ? "chef" : "original");

        await Fresh();
        manager.sMessage(cousin.monoControlIndex);
        await Quiet();
        Check(Said == "cousin", $"{mode}: with nothing else to say, the King greets the cousin at once ({Said})");

        await Fresh();
        manager.sMessage(coin.monoControlIndex);
        await Frames(60);
        manager.sMessage(cousin.monoControlIndex);
        await Quiet();
        Check(Said == then, $"{mode}: the cousin, a second after a coin: {Said}");
        if (chef) Check(saidAt is > 10 and < 120, $"    after a breath of {saidAt} frames");
        manager.sMessage(cousin.monoControlIndex);
        await Quiet();
        Check(Said == then, $"    and only once ({Said})");

        await Fresh();
        manager.sMessage(cousin.monoControlIndex);
        await Frames(60);
        manager.sMessage(coin.monoControlIndex);
        await Quiet();
        Check(Said == "cousin", $"{mode}: a coin's line is lost as before ({Said})");

        await Fresh();
        talk.gYm_MessageDisableReq();
        manager.sMessage(cousin.monoControlIndex);
        await Frames(120);
        Check(Said == "nothing", $"{mode}: nothing is said while a size change keeps him quiet ({Said})");
        talk.gYm_MessageEnableReq();
        Work.u8Pause = Define.ON;
        await Frames(120);
        Check(Said == "nothing", $"{mode}: nor over a pause ({Said})");
        Work.u8Pause = Define.OFF;
        await Quiet();
        Check(Said == (chef ? "cousin" : "nothing"), $"{mode}: and after it: {Said}");

        if (!chef) return;
        await Fresh();
        manager.sMessage(coin.monoControlIndex);
        manager.sMessage(cousin.monoControlIndex);
        await Frames(30);
        GameSettings.Set("preset", "original");
        await Quiet();
        Check(Said == "coin", $"a line that waits goes when the player picks Original REROLL ({Said})");
        GameSettings.Set("preset", "chef");
        await Fresh();
        manager.sMessage(coin.monoControlIndex);
        manager.sMessage(cousin.monoControlIndex);
        talk.gYm_MessageForceEnd();
        Work.u8SwPersonalMsgComplete = (int[])Work.u8SwPersonalMsgComplete.Clone(); // as a new level begins
        await Quiet();
        Check(!said.Contains("cousin"), $"{mode}: a line that waited isn't said in the next level ({Said})");
    }

    /// Cousin Jungle's talk (Make a Star 4), laid out as MsgSys does: three pages, and the last one isn't said on the second.
    void Pages()
    {
        var language = Work.language;
        foreach (var each in new[] { LANGUAGE.ENGLISH, LANGUAGE.FRENCH, LANGUAGE.GERMAN, LANGUAGE.SPANISH })
        {
            Work.language = each;
            foreach (var name in new[] { "psCrtUnit", "u16LineCount" }) talk.GetType().GetField(name, Any).SetValue(talk, 0);
            talk.GetType().GetField("pu16Data", Any).SetValue(talk, talk.GetMessage("@GAME_M04_CATCH_A_09"));
            talk.sCreateData();
            var pages = string.Concat(talk.sMsgUnit.TakeWhile(u => u.u16Code != "@e").Select(u => u.u16Code switch { "@n" => "\n", "@w" => "", "" => " ", _ => u.u16Code }))
                .Split("$w").Select(page => page.Trim('\n', ' ')).ToArray();
            Check(pages.Length == 3 && pages.All(page => page != "") && !pages[1].EndsWith(pages[2]), $"{each}: cousin Jungle's {pages.Length} pages of {string.Join(", ", pages.Select(page => page.Split('\n').Length))} lines");
        }
        Work.language = language;
        talk.gYm_MessageForceEnd();
    }

    /// The real thing: the katamari reaches the goal, and the cousin is rolled up while it grows.
    async Task Goal()
    {
        await Fresh();
        over = false;
        SimulationNativeMethods.AddKatamariRadius(0, 10);
        await Until(() => Work.player[0].u8SwChange != 0 || Work.u8SwMapChange != 0, "the size change");
        bool quiet = talk.gYm_MessageCheckDisable() != 0;
        manager.sMessage(cousin.monoControlIndex);
        Check(quiet && Said == "nothing", $"at the goal size he is quiet for the change ({Said})");
        await Until(() => said.Contains("cousin") || Work.u8SwMapChange == 0 && Work.player[0].u8SwChange == 0 && sinceEnd > 300, "the cousin's line", JoyButton.A);
        Check(said.Count == 2 && said[^1] == "cousin" && said[0] == "other", $"the goal's talk first, then the cousin's ({Said})");
        Check(!over && Work.u8SwMapChange == 0 && Work.u8SwFreeze == 0 && Work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY, "in play again");
    }
}
#else
namespace KatamariReroll.Tests;
public partial class WaitingLineContract : Godot.Node { }
#endif
