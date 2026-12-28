using System;
using System.Linq;
using System.Text;
using Godot;
using KatamariReroll.Host.Render;

namespace KatamariReroll.Host;

/// Opt-in (--debug-keys) location readout, shown by default in debug-key
/// sessions and toggled with F8. A screenshot carries enough state (mission,
/// area, katamari position and size, camera, nearby moving props) to revisit
/// the same spot in a harness.
sealed partial class DebugOverlay : CanvasLayer
{
    readonly Label label = new();
    readonly StringBuilder text = new();
    string build;
    int frame;

    public override void _Ready()
    {
        Layer = 128;
        var panel = new PanelContainer { Position = new Vector2(8, 8), MouseFilter = Control.MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride(EngineValues.Keep("panel"), new StyleBoxFlat { BgColor = new Color(0, 0, 0, .55f), ContentMarginLeft = 6, ContentMarginRight = 6, ContentMarginTop = 4, ContentMarginBottom = 4 });
        label.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), 12);
        label.AddThemeFontOverride(EngineValues.Keep("font"), new SystemFont { FontNames = new[] { "Menlo", "Monaco", "monospace" } });
        label.MouseFilter = Control.MouseFilterEnum.Ignore;
        panel.AddChild(label);
        AddChild(panel);
        var repo = ProjectSettings.GlobalizePath("res://..");
        build = EngineValues.Execute("git", ["-C", repo, "rev-parse", "--short", "HEAD"], out var commit) == 0 ? commit.Trim() : "?";
    }

    public void Toggle() => Visible = !Visible;

    public override void _Process(double delta)
    {
        if (!Visible || ++frame % 10 != 1) return;
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        text.Clear();
        text.Append($"debug F8 hide F9 snapshot F10 drop props F12 collision | build {build} | frame {Engine.GetProcessFrames()} | {Engine.GetFramesPerSecond():0} fps\n");
        text.Append($"scene {UnityEngine.SceneManagement.SceneManager.GetActiveScene().name}");
        if (global == null) { label.Text = text.ToString(); return; }
        text.Append($" | {global.playMission} area {global.playArea} | {global.u8State}\n");
        var player = global.player[0];
        var ball = player ? player.katamari : null;
        if (!ball) { label.Text = text.ToString(); return; }
        var kat = ball.transform.position;
        int remain = Math.Max(0, global.s32RemainTime / 30); // 30 Hz game ticks
        text.Append($"P1 kat ({kat.x:0.00}, {kat.y:0.00}, {kat.z:0.00}) diam {global.katamariDiameterInt[0]} mm | time {remain / 60}:{remain % 60:00} | catch {global.u16GetCount[0]} theme {global.u16CatchCountB}\n");
        if (global.camGame[0] is { } camera && camera)
        {
            var p = camera.transform.position;
            var e = camera.transform.rotation.eulerAngles;
            text.Append($"P1 cam ({p.x:0.00}, {p.y:0.00}, {p.z:0.00}) rot ({e.x:0}, {e.y:0}, {e.z:0})\n");
        }
        if (global.listProp is { } props)
        {
            var near = props.Where(prop => prop && prop.s16MonoMoveTypeNo > 0 && !prop.IsAttachedToKatamari && prop.gameObject.activeInHierarchy)
                .Select(prop => (prop, distance: UnityEngine.Vector3.Distance(prop.transform.position, kat)))
                .OrderBy(entry => entry.distance).Take(3);
            text.Append("near");
            foreach (var (prop, distance) in near) text.Append($" {prop.name} m{prop.s16MonoMoveTypeNo} {distance:0.0}m;");
        }
        label.Text = text.ToString();
    }
}
