#if !RECOVERED_ALC // drives REROLL's own code, which the names-only stub leaves out
using System;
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

/// 2 players, Chef's choice: a player's own bumps, dust and splashes are as large as his katamari, and the stars of a
/// size step show in both halves, paused before or not. Original REROLL sizes them all by player 1's katamari and shows
/// the stars only after a pause. Vignette darkens the corners of both halves, or of none; Original REROLL's of player 1's only.
/// HOME must be a scratch folder.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/versus_effects_contract.tscn -- --start-mission VS_00
/// In a window, KATAMARI_SHOTS=folder also saves pictures of the stars.
public partial class VersusEffectsContract : Node
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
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

    async Task Until(Func<bool> done, string what, JoyButton press)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; !done(); i++)
        {
            if (clock.Elapsed.TotalSeconds > 120) throw new Exception($"never: {what} (state {Work?.u8State})");
            pad.SetButton(press, i % 30 < 4);
            await Frames(1);
        }
        pad.SetButton(press, false);
        await Frames(2);
    }

    async Task Shot(string name)
    {
        if (DisplayServer.GetName() == "headless" || string.IsNullOrEmpty(Shots)) return;
        // macOS holds back the draws of a covered window. The interface draws in a deferred call; this comes after it.
        Callable.From(() => Callable.From(() => RenderingServer.ForceDraw()).CallDeferred()).CallDeferred();
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var picture = GetViewport().GetTexture().GetImage();
        picture.SavePng(Path.Combine(Shots, name + ".png"));
    }

    /// The scale of a new effect, against its prefab's.
    static float Size(ParticleManager particles, int effect, int player, float given)
    {
        var parent = particles.transform;
        int before = parent.childCount;
        particles.PlayVisualFX(effect, 0, 0, 0, 0, 0, 1, given, -1, player);
        if (parent.childCount != before + 1) throw new Exception($"effect {effect} made {parent.childCount - before} objects");
        var made = parent.GetChild(before);
        float size = made.localScale.x / particles.GetVisualFX(effect).transform.localScale.x;
        U.Object.DestroyImmediate(made.gameObject);
        return size;
    }

    void Effects(bool chef)
    {
        string mode = chef ? "Chef's choice" : "Original REROLL";
        var particles = U.Object.FindObjectOfType<ParticleManager>();
        var real = Work.katamariDiameter.ToArray();
        (Work.katamariDiameter[0], Work.katamariDiameter[1]) = (30, 90);
        try
        {
            foreach (int effect in new[] { 11, 15, 24, 28, 29, 30, 40, 41, 42 })
                foreach (int player in new[] { 0, 1 })
                {
                    float size = Size(particles, effect, player, .01f), wanted = (player == 1 && chef ? 90 : 30) * .0082f;
                    Check(Math.Abs(size - wanted) < 1e-4f, $"{mode}, effect {effect} of player {player + 1}: {size:0.000} of its prefab ({wanted:0.000})");
                }
        }
        finally { (Work.katamariDiameter[0], Work.katamariDiameter[1]) = (real[0], real[1]); }
    }

    async Task Stars(bool shown, string when, string shot)
    {
        foreach (int player in new[] { 0, 1 })
        {
            typeof(Player).GetMethod("gYm_EffectScaleStarRequest", Any).Invoke(Work.player[player], null);
            var stars = Work.player[player].katamari.transform.Find("prefabEffectScal").gameObject;
            var drawn = stars.GetComponentsInChildren<U.ParticleSystemRenderer>(true).Where(r => r.enabled).ToArray();
            var halves = Work.camGame.Take(2).Select(c => drawn.Length > 0 && drawn.All(r => (c.cullingMask & 1 << r.gameObject.layer) != 0)).ToArray();
            Check(halves.All(h => h == shown), $"{when}, player {player + 1}'s stars: {(halves[0] ? "shown" : "not shown")} in the first half, {(halves[1] ? "shown" : "not shown")} in the second");
            if (shot != null && DisplayServer.GetName() != "headless")
            {
                int most = 0;
                for (int frame = 5; frame <= 60 && stars != null; frame += 5)
                {
                    await Frames(5);
                    if (stars != null) most = Math.Max(most, stars.GetComponentsInChildren<U.ParticleSystem>(true).Where(p => p.GetComponent<U.ParticleSystemRenderer>().enabled).Sum(p => p.particleCount));
                    await Shot($"{shot}-{player + 1}-{frame:00}");
                }
                GD.Print($"    {most} stars at most");
            }
            if (stars != null) U.Object.DestroyImmediate(stars);
            await Frames(2);
        }
    }

    /// REROLL switches the effect on as play begins, and reads the row as each camera starts.
    void Corners()
    {
        var cameras = Work.camGame.Take(2).ToArray();
        var effects = cameras.Select(c => c.GetComponent<U.PostProcessing.PostProcessingBehaviour>()).ToArray();
        bool[] Drawn() => cameras.Select(KatamariReroll.Host.Render.CameraEffects.Processes).ToArray();
        string Say(bool[] halves) => string.Join(" and ", halves.Select(on => on ? "dark" : "plain"));
        var now = Drawn();
        Check(now[0] && now[1], $"Chef's choice, the corners of the two halves: {Say(now)}");
        Check(!cameras.Any(KatamariReroll.Host.Render.AmbientOcclusion.Wanted), "    no ambient occlusion in either, as REROLL has it here");
        var (first, second) = (effects[0].profile.vignette.settings, effects[1].profile.vignette.settings);
        Check(first.intensity == second.intensity && first.smoothness == second.smoothness && first.roundness == second.roundness && first.color == second.color, "    equally dark");
        var rows = (int[])typeof(QualitySetting).GetField("statusNo", Any).GetValue(QualitySetting.Instance);
        void Row(int value)
        {
            rows[7] = value;
            foreach (var camera in cameras) typeof(PpsChange).GetMethod("Start", Any).Invoke(camera.GetComponent<PpsChange>(), null);
            foreach (var effect in effects) effect.profile.ambientOcclusion.enabled = effect.profile.depthOfField.enabled = false; // as the area's setup
        }
        Row(0);
        now = Drawn();
        Check(!now[0] && !now[1], $"    Vignette off: {Say(now)}");
        Row(1);
        effects[1].enabled = false; // as the scene has it
        GameSettings.TrySet("preset", "original");
        RerollFixes.BothVignettes(Work);
        now = Drawn();
        Check(now[0] && !now[1], $"Original REROLL: {Say(now)}");
        GameSettings.TrySet("preset", "chef");
        RerollFixes.BothVignettes(Work);
        now = Drawn();
        Check(now[0] && now[1], $"Chef's choice again: {Say(now)}");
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
            await Until(() => Work?.manGame != null && !Work.isInitGameState && Work.listProp != null && Work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY, "play", JoyButton.A);
            await Frames(60);
            Check(Work.u8GameInfoMode == GAMEINFO_MODE.GAMEINFO_MODE_VS, "a 2-player game");
            Corners();
            await Shot("corners");

            Effects(true);
            await Stars(true, "Chef's choice, no pause yet", "stars");
            GameSettings.TrySet("preset", "original");
            Effects(false);
            await Stars(false, "Original REROLL, no pause yet", null);
            GameSettings.TrySet("preset", "chef");
            await Until(() => Work.u8Pause == Define.ON, "the pause", JoyButton.Start);
            await Frames(20);
            await Until(() => Work.u8Pause == Define.OFF, "play again", JoyButton.Start);
            await Frames(20);
            await Stars(true, "Chef's choice, after a pause", "stars-after-a-pause");
            GameSettings.TrySet("preset", "original");
            await Stars(true, "Original REROLL, after a pause", null);

            // One player: the number in the player's place never counts.
            GameSettings.TrySet("preset", "chef");
            Work.u8GameInfoMode = GAMEINFO_MODE.GAMEINFO_MODE_1P;
            var particles = U.Object.FindObjectOfType<ParticleManager>();
            float first = Work.katamariDiameter[0] * .0082f;
            Work.katamariDiameter[1] = Work.katamariDiameter[0] * 3;
            Check(Math.Abs(Size(particles, 40, 1, .01f) - first) < 1e-4f, "1 player: by the only katamari");
            if (failures == 0) GD.Print($"versus-effects-contract: PASS {checks}");
            else { GD.PrintErr($"versus-effects-contract: FAIL {failures} of {checks}"); code = 1; }
        }
        catch (Exception e) { GD.PrintErr("versus-effects-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }
}
#else
namespace KatamariReroll.Tests;
public partial class VersusEffectsContract : Godot.Node { }
#endif
