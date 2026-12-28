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
using KatamariReroll.Host.Render;
using KatamariReroll.Platform;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// What REROLL counts in drawn frames, in a real mission that is told how long its frames are. HOME must be a
/// scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/frame_rate_contract.tscn -- --start-mission MIS_05
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/frame_rate_vs_contract.tscn -- --start-mission VS_00
/// - Chef's choice: each takes as long at 30, 120 and 240 frames a second as at 60, and at an even 60 every frame
///   is the same as Original REROLL's, but for a pause, which also stops the sparkle. The mission clock never leaves the simulation behind.
/// - Original REROLL: as many frames as ever, whatever their length.
/// MIS: the clock, the combo effect, the sparkle on the caught count, the fall at Game Over, the pause's fade.
/// VS: the clock, the washtub, the dash glow, the shot's wait, the line between the pictures, the turning object of
/// the pause's size comparison, and that VS_00 has one from the start.
/// Both, in every preset: the round mark on a katamari under water is drawn where the ball is.
public partial class FrameRateContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static FieldInfo Field(object o, string name) => o.GetType().GetField(name, Any) ?? throw new MissingFieldException(o.GetType().Name, name);
    static T Get<T>(object o, string name) => (T)Field(o, name).GetValue(o);
    static void Put(object o, string name, object value) => Field(o, name).SetValue(o, value);

    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    static HUDManager Hud => Work.manHUD;
    static bool Versus => Work.u8GameInfoMode == GAMEINFO_MODE.GAMEINFO_MODE_VS;

    int checks, failures;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    async Task Frame() => await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    async Task Frames(int count) { while (count-- > 0) await Frame(); }

    static void Preset(bool chef) => GameSettings.Set("preset", chef ? "chef" : "original");
    static void Rate(float rate) => U.Time.captureFramerate = rate;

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
            Steps();
            Rate(60);
            Engine.MaxFps = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (Work == null || Work.manGame == null || Work.isInitGameState || Work.u8State != GAMEINFO_STATE.GAMEINFO_STATE_PLAY)
            {
                if (clock.Elapsed.TotalSeconds > 120) throw new Exception("the mission never began");
                if (Work?.manGame?.sMsgSys is { } talk) Put(talk, "isKeySkip", true);
                await Frame();
            }
            await Frames(240);
            Engine.MaxFps = 0;
            GD.Print($"[frame-rate] {Work.playMission} type={Work.u8GameType}");

            await Mark();
            await Clock();
            if (Versus)
            {
                await Split();
                await Compared();
                await SmallLead();
                await Compare("the washtub, until it hits", Tub, 46);
                await Compare("the dash glow's fade", Glow, 30);
                await Compare("the shot's wait", Shoot, 5);
            }
            else
            {
                await Compare("the combo effect", Combo, 80);
                await Compare("the sparkle on the count", Sparkle, 60);
                await SparklePaused();
                await Compare("the fall at Game Over", Fall, 120);
                await Compare("the fade after Quit", Fade, 39);
            }
            if (failures == 0) GD.Print($"frame-rate-contract: PASS {checks}");
            else { GD.PrintErr($"frame-rate-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("frame-rate-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    /// The helper alone.
    void Steps()
    {
        string Count(float[] frames, int count)
        {
            var steps = default(FrameSteps);
            return string.Concat(Enumerable.Range(0, count).Select(i => steps.Take(frames[i % frames.Length])));
        }
        foreach (float rate in new[] { 59.94f, 60f, 60.3f })
            Check(Count([1 / rate], 5000).All(c => c == '1'), $"steps: one a frame at a steady {rate}");
        Check(Count([.015f, 1 / 30f - .015f], 5000).All(c => c == '1'), "steps: one a frame at an uneven 60");
        Check(Count([.01f, 1 / 30f - .01f], 5000).All(c => c == '1'), "steps: one a frame when they take 10 and 23 ms in turn");
        Check(Count([1 / 60f, 0, 0], 3) == "100", "steps: none while time stands still");
        foreach (float rate in new[] { 24f, 30f, 75f, 144f, 240f, 1000f })
            Check(Math.Abs(Count([1 / rate], (int)rate * 10).Sum(c => c - '0') - 600) <= 1, $"steps: 600 in ten seconds at {rate}");
        Check(Count([.3f, 1 / 60f], 2) == "41", "steps: a stall is not made up for");
        Preset(false);
        Check(Count([.3f, .001f, 1 / 60f], 6) == "111111", "steps: Original REROLL counts frames");
        Preset(true);
    }

    // ---- The mission clock against the simulation

    async Task<(int Clock, int Ticks, int Lead, int Most)> Run(int frames, float then = 0)
    {
        int remain = Work.s32RemainTime, ticks = RenderInterpolation.Ticks, last = remain, lead = 0, most = 0;
        for (int i = 0; i < frames; i++)
        {
            await Frame();
            if (then > 0) Rate(then);
            most = Math.Max(most, last - Work.s32RemainTime);
            last = Work.s32RemainTime;
            lead = Math.Max(lead, remain - last - (RenderInterpolation.Ticks - ticks));
        }
        return (remain - last, RenderInterpolation.Ticks - ticks, lead, most);
    }

    async Task Clock()
    {
        foreach (bool chef in new[] { false, true })
        {
            string who = chef ? "Chef's choice" : "Original REROLL";
            Preset(chef);
            foreach (int rate in new[] { 25, 28, 30, 60, 240 })
            {
                Rate(60);
                await Frames(60);
                Work.s32RemainTime = Work.s32StartRemainTime;
                Rate(rate);
                await Frames(4);
                var (clock, ticks, lead, most) = await Run(rate * 20);
                bool slow = rate < 30, together = Math.Abs(clock - ticks) <= 1;
                Check(chef || !slow ? together : clock >= 599 && ticks <= rate * 20, $"clock, {who}, {rate} fps: {clock} of the clock's steps and {ticks} of the simulation's in 20 s");
                if (!slow) Check(Math.Abs(clock - 600) <= 1, "    in real time");
                if (rate == 60 && !chef) Check(most == 1, "    never two in a frame, so one a frame at most changes nothing");
            }
            Rate(60);
            await Frames(60);
            Rate(5);
            var hitch = await Run(60, 60);
            Check(chef ? hitch.Lead <= 1 && Math.Abs(hitch.Clock - hitch.Ticks) <= 1 : hitch.Lead >= 3,
                $"clock, {who}, one frame of 200 ms: ahead of the simulation by {hitch.Lead} at most ({hitch.Clock} and {hitch.Ticks} in that second)");
        }
        Rate(60);
        await Frames(30);
    }

    // ---- The mark on a katamari under water

    /// The ball falls from half a metre while its player is told it is under water: Smooth motion draws it between
    /// two ticks, and the mark must be there too. REROLL has one for player 1 only.
    async Task Mark()
    {
        if (!RenderInterpolation.Enabled) throw new Exception("Smooth motion is off here");
        var ball = Work.player[0].KatamariTransform;
        var mark = U.Object.FindObjectsOfType<KatamriMarkBillboard>().First(m => Get<int>(m, "playerNo") == 0);
        var shape = mark.GetComponent<U.MeshRenderer>();
        var dunk = new U.GameObject("under water").AddComponent<Dunk>();
        foreach (bool chef in new[] { false, true })
        {
            Preset(chef);
            Rate(240);
            var from = ball.position;
            if (!DebugSnapshot.Teleport(from.x, from.y + .5f, from.z, out var why)) throw new Exception(why);
            await Frames(24);
            int between = 0;
            float off = 0, behind = 0;
            for (int i = 0; i < 120; i++)
            {
                await Frame();
                if (!shape.enabled) continue;
                RenderInterpolation.Drawn(ball, out var centre, out _);
                RenderInterpolation.Drawn(mark.transform, out var place, out _);
                float gap = (centre - ball.position).magnitude;
                if (gap < 1e-4f) continue;
                between++;
                behind = Math.Max(behind, gap);
                off = Math.Max(off, (place - centre).magnitude);
            }
            Check(between > 20 && off < 1e-4f, $"the mark under water, {(chef ? "Chef's choice" : "Original REROLL")}: {off:0.0000} off the drawn ball at most, which is {behind:0.0000} behind the simulation's ({between} frames)");
        }
        U.Object.Destroy(dunk.gameObject);
        Rate(60);
        await Frames(120);
    }

    /// After the player has read the simulation's state, and before the mark does.
    public sealed class Dunk : U.MonoBehaviour
    {
        void Update() => Work.player[0].oujiState[11] = 1;
    }

    // ---- 2 players: the line between the pictures and the pause's size comparison

    /// The line slides from the middle. Its last part never quite ends, so this times the first half of the way.
    async Task Split()
    {
        var slides = new List<string>[2];
        foreach (bool chef in new[] { false, true })
        {
            Preset(chef);
            foreach (int rate in new[] { 60, 30, 144, 240 })
            {
                Rate(rate);
                Work.manGame.gYm_SepaRequest(0, 0);
                await Frames(rate * 2);
                float left() => Work.camGame[0].rect.width;
                float right() => Work.camGame[1].rect.width;
                float start = left();
                Work.manGame.gYm_SepaRequest(.5f, 0);
                var trace = new List<string>();
                int half = 0;
                for (int i = 0; i < rate * 2; i++)
                {
                    await Frame();
                    // From the first frame that moves it.
                    if (left() == start && trace.Count == 0) continue;
                    trace.Add($"{left():0.00000} {right():0.00000} {Work.camGame[1].rect.x:0.00000}");
                    if (half == 0 && left() >= (start + .748f) / 2) half = trace.Count;
                }
                if (rate == 60) slides[chef ? 1 : 0] = trace;
                float seconds = (float)half / rate;
                string label = $"the line between the pictures, {(chef ? "Chef's choice" : "Original REROLL")}, {rate} fps: half-way after {half} frames, {seconds:0.000} s";
                int rerolls = rate switch { 30 => 6, 60 => 9, 144 => 14, _ => 18 };
                Check(chef ? Math.Abs(seconds - .15f) <= .018f : Math.Abs(half - rerolls) <= 1, label);
                Check(Math.Abs(left() - .748f) < 1e-4f && Math.Abs(right() - .248f) < 1e-4f, "    and it ends at the same place");
            }
        }
        Check(slides[0].SequenceEqual(slides[1]), "the line between the pictures: at 60 fps each frame is Original REROLL's");
        Rate(60);
        // As a round's end asks for it, 20 frames ahead.
        foreach (bool chef in new[] { false, true })
        {
            Preset(chef);
            Work.manGame.gYm_SepaRequest(0, 0);
            await Frames(120);
            Work.manGame.gYm_SepaRequest(-.5f, 20);
            var trace = slides[chef ? 1 : 0] = new List<string>();
            for (int i = 0; i < 120; i++)
            {
                await Frame();
                trace.Add($"{Work.camGame[0].rect.width:0.00000} {Work.camGame[1].rect.width:0.00000} {Work.camGame[1].rect.x:0.00000}");
            }
        }
        Check(slides[0].SequenceEqual(slides[1]) && Math.Abs(Work.camGame[0].rect.width - .248f) < 1e-4f, "    and so it is after a round's end, with its wait");
        Work.manGame.gYm_SepaRequest(0, 0);
        await Frames(120);
    }

    /// One player ahead, in the first area of VS_00, and the pause that says by how much.
    async Task Compared()
    {
        var menu = U.Object.FindObjectOfType<PauseMenu>() ?? throw new Exception("no pause menu");
        void Call(string name, params object[] with) => typeof(PauseMenu).GetMethod(name, Any).Invoke(menu, with);
        var global = Get<GlobalManager>(Work.manGame, "gMan");
        SimulationNativeMethods.AddKatamariRadius(0, 2);
        await Frames(60);
        if (Work.playArea != 0) throw new Exception($"no longer in the first area: {Work.playArea}");
        async Task Open()
        {
            menu.Pause();
            Work.u8Pause = Define.ON;
            Call("sInit", 0);
            Work.playArea = 0;
            await Frames(4);
            if (U.Time.timeScale != 0) throw new Exception("not paused");
        }
        async Task Close()
        {
            Rate(60);
            menu.Pause();
            Call("sContinue");
            await Frames(10);
        }
        foreach (bool chef in new[] { false, true })
        {
            Preset(chef);
            string who = chef ? "Chef's choice" : "Original REROLL";
            // With and without what is marked to go in a later area, which Original REROLL leaves out.
            foreach (bool usual in new[] { true, false })
            {
                foreach (int rate in usual ? new[] { 60 } : new[] { 30, 60, 144 })
                {
                    Work.su16CompareIdx = 0; Work.sf32CompareCount = 0;
                    if (!usual) Work.playArea = 9;
                    Rate(rate);
                    await Open();
                    var thing = global.mCollectedPropClone;
                    string name = thing ? thing.name : "nothing";
                    if (usual) Check(chef == (thing != null), $"VS_00's first area, one ahead, {who}: the pause shows {name}, {Work.sf32CompareCount:0.0} times");
                    else if (!thing) Check(false, $"the pause shows nothing to turn, {who}, {rate} fps");
                    else
                    {
                        float turned = 0, before = thing.transform.eulerAngles.y;
                        for (int i = 0; i < rate; i++)
                        {
                            await Frame();
                            float now = thing.transform.eulerAngles.y;
                            turned += Mathf.PosMod(now - before, 360);
                            before = now;
                        }
                        Check(Math.Abs(turned - (chef ? 120 : 4 * rate)) < 3, $"the pause's turning {name}, {who}, {rate} fps: {turned:0} degrees in a second");
                    }
                    await Close();
                    if (!usual) continue;

                    // The other one has nearly caught up: nothing here is as small as what is left.
                    Work.katamariVolume[0] = Work.katamariVolume[1] + 1e-5f;
                    await Open();
                    Check(!global.mCollectedPropClone, $"    and with a lead smaller than anything there: {(global.mCollectedPropClone ? global.mCollectedPropClone.name : "nothing")}, {Work.sf32CompareCount:0.0} times");
                    await Close();

                    // What the result shows, asked for as the King's talk does.
                    Work.manGame.gYm_VsDispRequestVolumeDiff(0, 0, 0);
                    await Frames(10);
                    Check(chef == Work.objVsMsgArrowResult.activeSelf && chef == (bool)global.mCollectedPropClone, $"    and the result: {(global.mCollectedPropClone ? global.mCollectedPropClone.name : "nothing")}");
                    Work.manGame.sVolumeDiff_End();
                    Work.objVsMsgArrowResult.SetActive(false);
                }
            }
        }
    }

    /// "Who leads" during play, asked for with a lead smaller than anything there: it ends, and the next one shows.
    /// Original REROLL shows the object of the last comparison.
    async Task SmallLead()
    {
        var game = Work.manGame;
        var global = Get<GlobalManager>(game, "gMan");
        foreach (bool chef in new[] { false, true })
        {
            Preset(chef);
            string who = chef ? "Chef's choice" : "Original REROLL";
            Rate(60);
            game.sVolumeDiff_End();
            Work.s32RemainTime = Work.s32StartRemainTime;
            Work.su16CompareIdx = Array.FindIndex(Work.objMono, thing => thing != null);
            await Frames(10);
            async Task<(bool Shown, int Frames)> Message(float lead, int leader = 0)
            {
                Work.katamariVolume[leader] = Work.katamariVolume[1 - leader] + lead;
                game.gYm_VsDispRequestVolumeDiff(1, 1, 1);
                bool shown = false;
                for (int i = 1; i <= 900; i++)
                {
                    await Frame();
                    shown |= Work.objVsMsgArrow[leader].activeSelf && global.mCollectedPropClone;
                    if (Work.su8SwTelop == 0) return (shown, i);
                }
                return (shown, 0);
            }
            var small = await Message(1e-5f);
            Check(small.Frames > 0 && small.Shown == !chef, $"\"who leads\" by next to nothing, {who}: {(small.Shown ? "shown" : "not shown")}, {(small.Frames > 0 ? $"over after {small.Frames} frames" : "never over")}");
            small = await Message(1e-5f, 1);
            Check(small.Frames > 0 && small.Shown == !chef, $"    and with player 2 ahead: {(small.Shown ? "shown" : "not shown")}, {(small.Frames > 0 ? $"over after {small.Frames} frames" : "never over")}");
            var clear = await Message(Work.monoVolume.Where(v => v > 0).Min() * 1e4f);
            Check(clear.Frames > 0 && clear.Shown, $"    and then by a lot: {(clear.Shown ? "shown" : "not shown")}, {(clear.Frames > 0 ? $"over after {clear.Frames} frames" : "never over")}");
        }
        game.sVolumeDiff_End();
        await Frames(10);
    }

    // ---- What counts frames

    /// A measure plays its effect once and gives what each drawn frame shows, to the last.
    async Task Compare(string name, Func<Task<List<string>>> measure, int frames)
    {
        var at60 = new List<string>[2];
        float usual = 0;
        foreach (bool chef in new[] { false, true })
        {
            Preset(chef);
            foreach (int rate in new[] { 60, 30, 120, 240 })
            {
                Rate(rate);
                await Frames(8);
                var trace = await measure();
                float seconds = (float)trace.Count / rate;
                if (rate == 60) { at60[chef ? 1 : 0] = trace; usual = seconds; }
                string label = $"{name}, {(chef ? "Chef's choice" : "Original REROLL")}, {rate} fps: {trace.Count} frames, {seconds:0.000} s";
                Check(chef ? Math.Abs(seconds - usual) <= .034f : Math.Abs(trace.Count - frames) <= 1, label);
            }
        }
        int differs = at60[0].Zip(at60[1]).TakeWhile(p => p.First == p.Second).Count();
        bool same = at60[0].SequenceEqual(at60[1]);
        Check(same, $"{name}: at 60 fps each frame is Original REROLL's" + (same ? "" : $", but not frame {differs}: {at60[0].ElementAtOrDefault(differs)} and {at60[1].ElementAtOrDefault(differs)}"));
        Rate(60);
        await Frames(30);
    }

    /// Frame by frame until `done`, `show` of each.
    async Task<List<string>> Watch(Func<bool> done, Func<string> show)
    {
        var trace = new List<string>();
        do
        {
            await Frame();
            trace.Add(show());
            if (trace.Count > 2000) throw new Exception("never ends: " + show());
        } while (!done());
        return trace;
    }

    async Task<List<string>> Combo()
    {
        Work.conboEffectCount[0] = 80;
        return await Watch(() => Work.conboEffectCount[0] <= 0, () => $"{Work.conboEffectCount[0]}");
    }

    async Task<List<string>> Sparkle()
    {
        var type = Work.u8GameType;
        var star = await BeginSparkle();
        var trace = await Watch(() => !star.activeSelf, () => $"{Get<int>(Hud, "objKiraCount")} {star.activeSelf}");
        Work.u8GameType = type;
        return trace;
    }

    /// The one difference at 60 fps: a pause stops the sparkle, where REROLL's count runs on behind the pause screen.
    async Task SparklePaused()
    {
        var menu = U.Object.FindObjectOfType<PauseMenu>() ?? throw new Exception("no pause menu");
        void Call(string name, params object[] with) => typeof(PauseMenu).GetMethod(name, Any).Invoke(menu, with);
        var type = Work.u8GameType;
        foreach (bool chef in new[] { false, true })
        {
            Preset(chef);
            var star = await BeginSparkle();
            // The picture of the caught thing around it, which this mission does not show.
            var around = star.transform.parent.gameObject;
            bool aroundOn = around.activeSelf;
            around.SetActive(true);
            var drawn = star.GetComponentsInChildren<U.CanvasRenderer>(true);
            bool Shown() => star.activeInHierarchy && drawn.Any(d => d.GetAlpha() > 0);
            await Frames(10);
            Check(drawn.Length > 0 && Shown(), "the sparkle shows before the pause");
            // As PauseMenu.Update does for the pause button.
            menu.Pause();
            Work.u8Pause = Define.ON;
            Call("sInit", 0);
            await Frames(2);
            int before = Get<int>(Hud, "objKiraCount");
            bool hidden = true;
            for (int i = 0; i < 90; i++) { await Frame(); hidden &= !Shown(); }
            int after = Get<int>(Hud, "objKiraCount");
            menu.Pause();
            Call("sContinue");
            await Frames(3);
            string label = $"the sparkle in a pause of 90 frames, {(chef ? "Chef's choice" : "Original REROLL")}: {before} before, {after} after";
            Check(hidden, label + ", not on the pause screen");
            Check(chef ? after == before && before > 0 && Shown() : after == 0 && !Shown(), chef ? "    the rest shows after it" : "    gone after it");
            await Watch(() => !star.activeSelf, () => $"{Get<int>(Hud, "objKiraCount")}");
            around.SetActive(aroundOn);
            Work.u8GameType = type;
            await Frames(30);
        }
    }

    async Task<U.GameObject> BeginSparkle()
    {
        // Only the missions that count one kind of thing have it.
        var star = Get<U.GameObject>(Hud, "objKira") ?? throw new Exception("this HUD has no sparkle");
        if (Get<object>(Hud, "mKatamariMaxSizeText") == null) throw new Exception("this HUD has no count");
        Work.u8GameType = GI_GAMETYPE.GI_GAMETYPE_B;
        var old = Field(Hud, "u16CatchCountBOld");
        old.SetValue(Hud, Convert.ChangeType(Work.u16CatchCountB + 1, old.FieldType));
        await Frame();
        if (!star.activeSelf) await Frame();
        if (!star.activeSelf) throw new Exception("no sparkle");
        return star;
    }

    async Task<List<string>> Fall()
    {
        var prince = Hud.mCharacterClone[0].transform;
        var (position, rotation) = (prince.localPosition, prince.rotation);
        Put(Hud, "stepGameOver", 0);
        Hud.isGameOver = true;
        // REROLL starts the hanging animation in the frame that begins with the counter at 119.
        int step = 0, hangs = 0;
        var trace = await Watch(() => Get<int>(Hud, "stepGameOver") >= 120, () =>
        {
            if (step == 119) hangs++;
            step = Get<int>(Hud, "stepGameOver");
            var p = prince.localPosition;
            return $"{step} {p.x:0.000} {p.y:0.000} {p.z:0.000} {prince.rotation.eulerAngles.y:0.000}";
        });
        var end = prince.localPosition;
        var last = U.Vector3.Lerp(position, new U.Vector3(81f, -370f, 400f), 119 / 120f);
        if (hangs != 1 || (end - last).magnitude > .01f) Check(false, $"the fall: {hangs} hanging animations begun, ends at {end}, not {last}");
        Hud.isGameOver = false;
        WideScreen.PrinceFalls(0);
        (prince.localPosition, prince.rotation) = (position, rotation);
        return trace;
    }

    async Task<List<string>> Fade()
    {
        // The pause stops time, and fades the picture after Quit. Stopped here, at 39 steps of 41, before it leaves the mission.
        var menu = U.Object.FindObjectOfType<PauseMenu>() ?? throw new Exception("no pause menu");
        var image = Get<GlobalManager>(menu, "gMan").objFade.GetComponent<U.UI.Image>();
        U.Time.timeScale = 0;
        var fade = menu.StartCoroutine((IEnumerator)typeof(PauseMenu).GetMethod("GoToOujiStar", Any).Invoke(menu, [false]));
        var trace = new List<string> { $"{image.canvasRenderer.GetAlpha():0.0000}" };
        trace.AddRange(await Watch(() => image.canvasRenderer.GetAlpha() >= .974f, () => $"{image.canvasRenderer.GetAlpha():0.0000}"));
        menu.StopCoroutine(fade);
        U.Time.timeScale = 1;
        image.canvasRenderer.SetAlpha(0);
        image.gameObject.SetActive(false);
        return trace;
    }

    async Task<List<string>> Tub()
    {
        var tub = U.Object.Instantiate(Get<U.GameObject>(Work.manGame, "prefabTarai"));
        var fall = tub.GetComponent<TaraiController>();
        fall.target = 1;
        tub.transform.SetParent(Hud.mCharacterClone[1].transform.parent, false);
        var trace = await Watch(() => Get<bool>(fall, "isRefrect"), () => $"{tub.transform.localPosition.y:0.0000}");
        // The way it bounces off is a matter of luck, its height is not.
        for (int i = 0; i < 10; i++) { await Frame(); if (U.Time.captureFramerate == 60) after.Add($"{tub.transform.localPosition.y:0.0000}"); }
        if (after.Count == 20) { Check(after.Take(10).SequenceEqual(after.Skip(10)), "the washtub: at 60 fps it bounces as in Original REROLL"); after.Clear(); }
        Check(Get<bool>(fall, "isRefrect"), "    it hit");
        await Watch(() => tub == null, () => "");
        return trace;
    }
    readonly List<string> after = new();

    async Task<List<string>> Glow()
    {
        var player = Work.player[0];
        // As Player makes it when a dash begins, already at its brightest. No one dashes, so it fades.
        var glow = U.Object.Instantiate(Get<ParticleManager>(player, "mParticleManager").vsEffectObject).GetComponent<U.ParticleSystem>();
        Put(player, "effectDashVSMaterial", glow.gameObject.GetComponent<U.ParticleSystemRenderer>().material);
        Put(player, "effectDashVSPropertyID", U.Shader.PropertyToID("_Color"));
        Put(player, "effectDashVSAlpha", 1f);
        Put(player, "effectDashVS", glow);
        return await Watch(() => Get<float>(player, "effectDashVSAlpha") <= 0, () => $"{Get<float>(player, "effectDashVSAlpha"):0.0000}");
    }

    async Task<List<string>> Shoot()
    {
        var player = Work.player[0];
        var shot = U.Object.Instantiate(Get<ParticleManager>(player, "mParticleManager").GetVisualFX(21));
        Put(player, "effectVSShoot", shot.GetComponent<U.ParticleSystem>());
        Put(player, "effectVSShootKillWait", 5);
        var trace = await Watch(() => Get<int>(player, "effectVSShootKillWait") <= 0, () => $"{Get<int>(player, "effectVSShootKillWait")}");
        Put(player, "effectVSShoot", null);
        U.Object.Destroy(shot);
        return trace;
    }
}
#else
namespace KatamariReroll.Tests;
public partial class FrameRateContract : Godot.Node { }
#endif
