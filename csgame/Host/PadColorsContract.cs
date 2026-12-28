using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Godot;
using MyGame.InputStatus;
using Rewired;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Headless, no game data: which button pictures PadColors paints for each pad, and which pixels.
///   Godot --headless --audio-driver Dummy --path csgame res://Host/pad_colors_contract.tscn
public partial class PadColorsContract : Node
{
    readonly List<string> failures = new();
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) failures.Add(label); }

    static readonly KeyMap[] Face = { KeyMap.Y, KeyMap.B, KeyMap.A, KeyMap.X };
    static readonly KeyMap[] Others = { KeyMap.L1, KeyMap.R1, KeyMap.L2, KeyMap.R2, KeyMap.L3, KeyMap.R3, KeyMap.Back, KeyMap.Start,
        KeyMap.Left, KeyMap.Right, KeyMap.Up, KeyMap.Down, KeyMap.StickLeftUp, KeyMap.StickRightLeft };

    public override async void _Ready()
    {
        // The switch is saved, so in a folder of the contract's own.
        var folder = Path.Combine(Path.GetTempPath(), "rocknreroll-pad-colors-" + Guid.NewGuid().ToString("N"));
        var saved = U.Application.UserRoot;
        try
        {
            Directory.CreateDirectory(folder);
            U.Application.UserRoot = folder;
            Pixels();
            await Pads();
            await Swaps();
            await Away();
            await Switch();
            foreach (var failure in failures) GD.PushError(failure);
            GD.Print(failures.Count == 0 ? $"PadColorsContract PASS {checks}" : $"PadColorsContract FAIL {failures.Count} of {checks}");
            GetTree().Quit(failures.Count == 0 ? 0 : 1);
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally { U.Application.UserRoot = saved; Directory.Delete(folder, true); }
    }

    const int Width = 320, Height = 160;

    // A stand-in for REROLL's cap: half-transparent black, a bright rim, and a white ring with one soft pixel each side.
    static byte[] Cap()
    {
        var rgba = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            float r = MathF.Sqrt((x + .5f - 160) * (x + .5f - 160) + (y + .5f - 80) * (y + .5f - 80));
            (byte light, byte alpha) = r switch
            {
                > 73 => ((byte)0, (byte)0),
                > 63 => ((byte)211, (byte)169),
                > 55 => ((byte)22, (byte)117),
                > 54 => ((byte)132, (byte)144),
                > 42 => ((byte)255, (byte)255),
                > 41 => ((byte)132, (byte)144),
                _ => ((byte)22, (byte)117),
            };
            int i = (y * Width + x) * 4;
            rgba[i] = rgba[i + 1] = rgba[i + 2] = light;
            rgba[i + 3] = alpha;
        }
        return rgba;
    }

    static U.Texture2D Icon()
    {
        var texture = U.Texture2D.FromGodot("icon", ImageTexture.CreateFromImage(Image.CreateFromData(Width, Height, false, Image.Format.Rgba8, Cap()))).WithSize(Width, Height);
        texture.Reduced = new(() => Image.CreateFromData(Width, Height, false, Image.Format.Rgba8, Cap()));
        return texture;
    }

    void Pixels()
    {
        var before = Cap();
        var after = Cap();
        PadColors.Paint(after, Width, Height, new U.Color32(72, 226, 165, 255));
        (int r, int g, int b, int a) At(byte[] rgba, int fromCenter) { int i = (80 * Width + 160 + fromCenter) * 4; return (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]); }
        Check(At(after, 48) == (72, 226, 165, 255), $"The symbol is the color, not {At(after, 48)}");
        var edge = At(after, 54);
        Check(edge.r < 132 && edge.g > edge.b && edge.b > edge.r, $"Its smooth edge is part color {edge}");
        bool grey = true, clear = true;
        for (int i = 0; i < before.Length; i += 4)
        {
            float x = i / 4 % Width + .5f - 160, y = i / 4 / Width + .5f - 80, r = MathF.Sqrt(x * x + y * y);
            if (r is < 39 or > 57) grey &= after[i] == before[i] && after[i + 1] == before[i + 1] && after[i + 2] == before[i + 2];
            if (before[i + 3] == 0) clear &= after[i + 3] == 0;
        }
        Check(grey, "The rim and the cap keep REROLL's greys");
        Check(clear, "Nothing is drawn outside the cap");
        Check(At(after, 0).a is > 200 and < 255, "The cap under a colored symbol is nearly solid");
    }

    // The pad in use is polled once a frame.
    async Task Frame() => await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

    async Task With((string name, string guid) pad, Action test)
    {
        var joystick = ReInput.ConnectTestJoystick(new TouchGamepad(), pad.name, pad.guid);
        try { await Frame(); test(); }
        finally { ReInput.DisconnectTestJoystick(joystick); }
    }

    static readonly (string, string)
        Ps4 = ("PS4 Controller", "030000004c050000cc09000000010000"), DualSense = ("DualSense Wireless Controller", "030000004c050000e60c000000010000"),
        Ps3 = ("PS3 Controller", "03007a2e4c0500006802000000016800"), Xbox = ("Xbox 360 Controller", "030000005e0400008e02000000010000"),
        SwitchPro = ("Nintendo Switch Pro Controller", "030000007e0500000920000000000000");

    // The icon set REROLL shows for the pad (InputPadRewired.IconType).
    static IconType Icons(bool sony) => sony ? IconType.PS4 : IconType.PC;

    async Task Pads()
    {
        var pads = new ((string name, string guid) pad, bool sony, bool colored)[]
        {
            (Ps4, true, true), (DualSense, true, true), (Ps3, true, true), (("Sony PLAYSTATION(R)3 Controller", ""), true, true),
            (Xbox, false, true), (("Xbox Series X Controller", "030000005e040000130b000000000000"), false, true),
            (("Logitech Gamepad F310", "030000006d0400001dc2000000000000"), false, true),
            (SwitchPro, false, false), (("Pro Controller", ""), false, false), (("Joy-Con (L/R)", "030000007e0500000e20000000000000"), false, false),
            (("PowerA Wireless Controller for Nintendo Switch", ""), false, false), ((PadPrompts.QuestTouchName, ""), false, false),
        };
        foreach (var (pad, sony, colored) in pads)
            await With(pad, () =>
            {
                var colors = new HashSet<U.Color32>();
                foreach (var key in Face)
                {
                    var icon = Icon();
                    var shown = PadPrompts.Apply(0, key, Icons(sony), icon);
                    Check(shown != icon == colored, $"{pad.name}: {key} is {(colored ? "white" : "colored")}");
                    if (shown == icon) continue;
                    Check(shown.width == Width && shown.height == Height && shown.Reduced != null, $"{pad.name}: {key} keeps its size and its smaller copies");
                    Check(PadPrompts.Apply(0, key, Icons(sony), icon) == shown, $"{pad.name}: {key} is painted once");
                    if (PadColors.Of(key, sony) is { } color) colors.Add(color);
                }
                Check(colors.Count == (colored ? 4 : 0), $"{pad.name}: {colors.Count} colors");
                foreach (var key in Others)
                {
                    // The touchpad, DualSense Options, PS3 labels and Quest grips are PadPrompts' own.
                    if (key is KeyMap.Back or KeyMap.Start && sony || key is KeyMap.L1 or KeyMap.R1 && pad.name == PadPrompts.QuestTouchName) continue;
                    var icon = Icon();
                    Check(PadPrompts.Apply(0, key, Icons(sony), icon) == icon, $"{pad.name}: {key} keeps REROLL's picture");
                }
                foreach (var key in Face)
                {
                    var icon = Icon();
                    Check(PadPrompts.Apply(0, key, IconType.Switch, icon) == icon, $"{pad.name}: REROLL's Switch {key} stays white");
                    Check(PadPrompts.Apply(0, key, IconType.Keybord, icon) == icon, $"{pad.name}: with the keyboard {key} is left alone");
                }
            });
    }

    // Two pads with REROLL's Xbox icons: the one in use decides, and prompts already on screen learn of it.
    async Task Swaps()
    {
        var icon = Icon();
        TouchGamepad xbox = new(), nintendo = new();
        var first = ReInput.ConnectTestJoystick(xbox, Xbox.Item1, Xbox.Item2);
        var second = ReInput.ConnectTestJoystick(nintendo, SwitchPro.Item1, SwitchPro.Item2);
        ReInput.SharePlayerOnePads = () => true;
        try
        {
            async Task<(int state, bool colored)> Press(TouchGamepad pad)
            {
                pad.SetButton(JoyButton.A, true);
                await Frame(); await Frame();
                var seen = (PadPrompts.StateThisFrame(0, DefineEnum.LANGUAGE.ENGLISH), PadPrompts.Apply(0, KeyMap.A, IconType.PC, icon) != icon);
                pad.ReleaseAll();
                return seen;
            }
            var before = await Press(xbox);
            var after = await Press(nintendo);
            var back = await Press(xbox);
            Check(before.colored && !after.colored && back.colored, $"Xbox, Switch Pro, Xbox: colored {before.colored}, {after.colored}, {back.colored}");
            Check(before.state != after.state && back.state == before.state, "Prompts on screen follow the swap");
        }
        finally
        {
            ReInput.SharePlayerOnePads = null;
            ReInput.DisconnectTestJoystick(first);
            ReInput.DisconnectTestJoystick(second);
        }
    }

    // REROLL's drive is away when a button is first shown.
    async Task Away()
    {
        await With(Ps4, () =>
        {
            U.Texture2D Shown(KeyMap key, U.Texture2D icon)
            {
                try { return PadPrompts.Apply(0, key, IconType.PS4, icon); }
                catch (Exception e) { Check(false, $"{key}: {e.GetType().Name}"); return null; }
            }
            var icon = Icon();
            icon.Reduced = new(() => throw new IOException("away"));
            Check(Shown(KeyMap.Y, icon) is { godotTexture: not null } colored && colored != icon, "A button whose file can't be read again is colored from the picture in memory");
            foreach (var key in new[] { KeyMap.Y, KeyMap.Back })
            {
                var late = Icon();
                var picture = late.godotTexture;
                late.godotTexture = null;
                Check(Shown(key, late) == late, $"{key} without its picture is not redrawn");
                late.godotTexture = picture;
                Check(Shown(key, late) is { } drawn && drawn != late && drawn.godotTexture != null, $"{key} is once the picture is there");
            }
        });
    }

    async Task Switch()
    {
        await With(Xbox, () =>
        {
            var icon = Icon();
            Check(Platform.GameSettings.PadColors, "On in Chef's choice");
            var colored = PadPrompts.Apply(0, KeyMap.A, IconType.PC, icon);
            Platform.GameSettings.Set("padColors", false);
            Check(PadPrompts.Apply(0, KeyMap.A, IconType.PC, icon) == icon && !PadColors.Shown(0, false), "Off shows REROLL's picture at once");
            Platform.GameSettings.Set("padColors", true);
            Check(PadPrompts.Apply(0, KeyMap.A, IconType.PC, icon) == colored && colored != icon, "On again shows the same colored picture");
        });
        var original = Path.Combine(U.Application.UserRoot, "original");
        Directory.CreateDirectory(original);
        File.WriteAllText(Path.Combine(original, "settings.json"), "{\"preset\":\"original\"}");
        U.Application.UserRoot = original;
        Check(!Platform.GameSettings.PadColors, "Off in Original REROLL");
    }
}
