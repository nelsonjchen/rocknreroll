#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DefineEnum;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The look with the Prince's eyes (L1) takes the katamari out of the picture, with the glow of a cousin and the gold
/// stars of a trophy that are stuck to it, and they are back after it. In Original REROLL they stay in the empty air.
/// Make a Star 5 with its own trophy and cousin, reached with the debug actions. HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/look_effects_contract.tscn -- --start-mission MIS_05
/// In a window, KATAMARI_SHOTS=folder also saves pictures.
public partial class LookEffectsContract : Node
{
    static readonly string Shots = System.Environment.GetEnvironmentVariable("KATAMARI_SHOTS");
    static GlobalWork Work => SingletonMonoBehaviour<GlobalWork>.Instance;
    readonly Rewired.TouchGamepad pad = new();
    int checks, failures;

    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failures++;
        GD.Print((condition ? "  ok " : "  NOT ") + label);
    }

    async Task Frames(int count) { while (count-- > 0) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); pad.EndFrame(); } }

    /// The King's talk holds the katamari still.
    async Task Quiet()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int still = 0; still < 60; still++)
        {
            if (clock.Elapsed.TotalSeconds > 60) throw new Exception("the King never stops talking");
            var talk = Work.manGame.sMsgSys;
            if (!Play || talk.gYm_MessageCheckJob() != 0) { still = 0; typeof(MsgSys).GetField("isKeySkip", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic).SetValue(talk, true); }
            await Frames(1);
        }
    }

    async Task Until(Func<bool> done, string what, JoyButton? press = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > 90) throw new Exception($"never: {what} (state {Work?.u8State}, view {Work?.oujiViewMode[0]}, area {Work?.playArea})");
            if (press is { } button) pad.SetButton(button, i % 30 < 4);
            await Frames(1);
        }
        if (press is { } last) pad.SetButton(last, false);
        await Frames(2);
    }

    async Task Shot(string name)
    {
        if (DisplayServer.GetName() == "headless" || string.IsNullOrEmpty(Shots)) return;
        for (int i = 0; i < 2; i++)
        {
            Callable.From(() => Callable.From(() => RenderingServer.ForceDraw()).CallDeferred()).CallDeferred();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        }
        using var picture = GetViewport().GetTexture().GetImage();
        picture.SavePng(Path.Combine(Shots, name + ".png"));
    }

    static bool Play => Work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY;
    static AttachableProp Find(string name) => Work.listProp.FirstOrDefault(p => p && p.gameObject.activeInHierarchy && p.name.StartsWith(name) && !p.IsAttachedToKatamari);
    static U.ParticleSystemRenderer[] Glow(AttachableProp prop, string effect) => prop.GetComponentsInChildren<U.ParticleSystemRenderer>(true).Where(r => r.name == effect).ToArray();

    /// The area's floor is not to be left through (DebugSnapshot.Teleport): grown, the katamari comes to the next area.
    async Task Reach(string name)
    {
        bool There() => Play && Find(name) is { } prop && !(prop.transform.position.y < DebugSnapshot.WarpPlane(Work));
        for (int i = 0; !There(); i++)
        {
            if (i > 60) throw new Exception($"no way to {name} (area {Work.playArea}, {Work.katamariDiameterInt[0]} mm)");
            SimulationNativeMethods.AddKatamariRadius(0, 5);
            foreach (var axis in new[] { JoyAxis.LeftY, JoyAxis.RightY }) pad.SetAxis(axis, i % 2 == 0 ? -1 : 1);
            pad.SetButton(JoyButton.A, i % 2 == 0);
            await Frames(40);
        }
        pad.SetButton(JoyButton.A, false);
        await Quiet();
    }

    /// Rolls a thing up: the katamari is put on it, as large as it must be.
    async Task<AttachableProp> Catch(string name)
    {
        await Reach(name);
        var prop = Find(name) ?? throw new Exception($"no {name} in area {Work.playArea}");
        for (int i = 0; !prop.IsAttachedToKatamari; i++)
        {
            if (i > 40) throw new Exception($"{name} does not stick (katamari {Work.katamariDiameterInt[0]} mm, it wants {prop.s32KataCatchDiameter})");
            if (Work.katamariDiameterInt[0] < prop.s32KataCatchDiameter * 1.2f) SimulationNativeMethods.AddKatamariRadius(0, Math.Max(1, prop.s32KataCatchDiameter * .06f));
            // Beside it, further round each time, and rolled at it: the sticks count from the camera.
            float radius = Work.katamariDiameterInt[0] * .0005f, turn = i * 2.4f;
            var at = prop.transform.position + new U.Vector3(MathF.Cos(turn), 0, MathF.Sin(turn)) * radius * 1.3f;
            if (!DebugSnapshot.Teleport(at.x, prop.transform.position.y + radius * 1.1f, at.z, out var why)) throw new Exception(why);
            for (int n = 0; n < 40 && !prop.IsAttachedToKatamari; n++)
            {
                var way = Work.camGame[0].transform.InverseTransformDirection(prop.transform.position - Work.player[0].katamari.transform.position);
                float all = MathF.Sqrt(way.x * way.x + way.z * way.z) + 1e-6f;
                foreach (var (axis, value) in new[] { (JoyAxis.LeftX, way.x), (JoyAxis.RightX, way.x), (JoyAxis.LeftY, -way.z), (JoyAxis.RightY, -way.z) }) pad.SetAxis(axis, value / all);
                await Frames(1);
            }
        }
        foreach (var axis in new[] { JoyAxis.LeftX, JoyAxis.RightX, JoyAxis.LeftY, JoyAxis.RightY }) pad.SetAxis(axis, 0);
        await Quiet();
        GD.Print($"    {name} is on the katamari ({Work.katamariDiameterInt[0]} mm, area {Work.playArea})");
        return prop;
    }

    static U.Vector3 Seen(U.ParticleSystemRenderer[] glow) => Work.camGame[0].WorldToViewportPoint(glow[0].transform.position);

    /// The look is from above the katamari and hardly goes down: rolls until the effect is at the lower edge of the view a player can
    /// turn to. A trophy's star is larger than that is far.
    async Task Up(AttachableProp thing, U.ParticleSystemRenderer[] glow)
    {
        for (int i = 0; i < 25; i++)
        {
            // How far down it is from the Prince's eyes, about 1.35 of the katamari's radius above its middle.
            float Down()
            {
                var way = glow[0].transform.position - Work.player[0].katamari.transform.position;
                return MathF.Atan2(Work.katamariDiameterInt[0] * .0005f * 1.35f - way.y, MathF.Sqrt(way.x * way.x + way.z * way.z)) * 57.3f;
            }
            for (int n = 0; n < 200 && (n < 8 || Down() > 47); n++)
            {
                foreach (var axis in new[] { JoyAxis.LeftY, JoyAxis.RightY }) pad.SetAxis(axis, (i % 4 < 2 ? -1 : 1) * .6f);
                foreach (var axis in new[] { JoyAxis.LeftX, JoyAxis.RightX }) pad.SetAxis(axis, i % 2 * .5f);
                await Frames(1);
            }
            foreach (var axis in new[] { JoyAxis.LeftX, JoyAxis.RightX, JoyAxis.LeftY, JoyAxis.RightY }) pad.SetAxis(axis, 0);
            await Until(() => Work.oujiViewMode[0] == 2 && !Work.player[0].katamari.activeSelf, "the look", JoyButton.LeftShoulder);
            bool still = await Aim(glow);
            var at = Seen(glow);
            if (!thing.IsAttachedToKatamari) throw new Exception($"{thing.name} fell off");
            await Until(() => Work.oujiViewMode[0] == 0 && Work.player[0].katamari.activeSelf, "the look's end", JoyButton.LeftShoulder);
            await Frames(20);
            if (still && at.z > 0 && at.x is > .1f and < .9f && at.y > -.35f) return;
        }
        throw new Exception("never near the view");
    }

    /// Looks round until the effect is in the middle of the view, as a player can with the left stick.
    async Task<bool> Aim(U.ParticleSystemRenderer[] glow)
    {
        var camera = Work.camGame[0];
        for (int i = 0; i < 70; i++)
        {
            var at = camera.WorldToViewportPoint(glow[0].transform.position);
            float x = at.z < 0 ? 1 : at.x - .5f, y = at.z < 0 ? 0 : at.y - .5f;
            pad.SetAxis(JoyAxis.LeftX, MathF.Abs(x) < .06f ? 0 : MathF.Sign(x) * .7f);
            pad.SetAxis(JoyAxis.LeftY, MathF.Abs(y) < .06f ? 0 : -MathF.Sign(y) * .7f);
            await Frames(1);
        }
        foreach (var axis in new[] { JoyAxis.LeftX, JoyAxis.LeftY }) pad.SetAxis(axis, 0);
        await Frames(10);
        return Work.oujiViewMode[0] == 2;
    }

    async Task Look(string mode, bool goes, string what, U.ParticleSystemRenderer[] glow)
    {
        if (glow.Length == 0) throw new Exception($"{what}: no such effect");
        bool Drawn() => glow.Any(r => r.enabled && !r.forceRenderingOff && r.gameObject.activeInHierarchy && r.GetComponent<U.ParticleSystem>().particleCount > 0);
        if (!Drawn()) throw new Exception($"{what}: not drawn before the look: " + string.Join("; ", glow.Select(r => $"{r.enabled} {r.gameObject.activeInHierarchy} {r.GetComponent<U.ParticleSystem>().isPlaying} {r.GetComponent<U.ParticleSystem>().particleCount}")));
        string shot = what.Split(' ')[1];
        await Shot($"{shot}-{(goes ? "chef" : "original")}-1-before");
        await Until(() => Work.oujiViewMode[0] == 2 && !Work.player[0].katamari.activeSelf, "the look", JoyButton.LeftShoulder);
        await Frames(20);
        Check(Drawn() != goes, $"{mode}, in the look: {what} {(Drawn() ? "still drawn" : "not drawn")}");
        await Aim(glow);
        for (int i = 1; i <= 16 && Work.oujiViewMode[0] == 2; i++) { await Shot($"{shot}-{(goes ? "chef" : "original")}-2-look-{i:00}"); await Frames(2); }
        await Until(() => Work.oujiViewMode[0] == 0 && Work.player[0].katamari.activeSelf, "the look's end", JoyButton.LeftShoulder);
        await Frames(20);
        Check(Drawn(), "    and there after it");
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
            Rewired.ReInput.ConnectTestJoystick(pad, "Contract Pad");
            // The cousin comes back once Make the Moon and this level are cleared.
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += (_, _) => { if (Work?.siMission is { } missions) missions[5].u16ClearCount = missions[10].u16ClearCount = 1; };
            await Until(() => Work?.manGame != null && !Work.isInitGameState && Work.listProp != null && Play, "play", JoyButton.A);
            await Frames(60);
            Engine.MaxFps = 0;

            var trophy = await Catch("TROPHY01_C");
            await Frames(30);
            var open = Work.player[0].katamari.transform.position; // room for a look
            var stars = Glow(trophy, "Ef_Goldstar");
            // They last seven seconds: long enough here for both presets.
            foreach (var system in trophy.GetComponentsInChildren<U.ParticleSystem>(true)) { var main = system.main; main.loop = true; system.Play(); }
            await Frames(60);
            await Up(trophy, stars);
            foreach (bool chef in new[] { false, true })
            {
                GameSettings.TrySet("preset", chef ? "chef" : "original");
                await Look(chef ? "Chef's choice" : "Original REROLL", chef, "the trophy's gold stars", stars);
            }

            var cousin = await Catch("OUJI12B_D");
            if (!DebugSnapshot.Teleport(open.x, open.y + 1, open.z, out var why)) throw new Exception(why);
            await Frames(120);
            await Quiet();
            await Frames(120);
            foreach (bool chef in new[] { false, true })
            {
                GameSettings.TrySet("preset", chef ? "chef" : "original");
                await Look(chef ? "Chef's choice" : "Original REROLL", chef, "the cousin's glow", Glow(cousin, "Ef_Highlight"));
            }
            if (failures == 0) GD.Print($"look-effects-contract: PASS {checks}");
            else { GD.PrintErr($"look-effects-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("look-effects-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }
}
#else
namespace KatamariReroll.Tests;
public partial class LookEffectsContract : Godot.Node { }
#endif
