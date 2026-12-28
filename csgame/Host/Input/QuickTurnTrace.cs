using System;
using System.Reflection;
using System.Text;
using Godot;
using DefineEnum;
using MyGame;
using MyGame.InputStatus;

namespace KatamariReroll.Host;

/// Opt-in (--trace-input) logcat/console trace of the quick-turn input path:
/// raw Godot joypad button events, every connected pad's stick-click and stick
/// state, REROLL's pad buffer (IsPush/IsDownPF) and the values Player 1 hands
/// to SetStickState. A line is printed whenever any of it changes.
public static class QuickTurnTrace
{
    public static bool Enabled;
    static string last;
    static readonly BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static readonly FieldInfo moveType = typeof(Player).GetField("inputMoveType", Fields),
        leftDown = typeof(Player).GetField("controllerLeftStickClickDown", Fields),
        rightDown = typeof(Player).GetField("controllerRightStickClickDown", Fields),
        leftHeld = typeof(Player).GetField("controllerLeftStickClickIsDown", Fields),
        rightHeld = typeof(Player).GetField("controllerRightStickClickIsDown", Fields);

    public static void Event(InputEvent input)
    {
        if (!Enabled) return;
        if (input is InputEventJoypadButton button)
            GD.Print($"[trace-input] frame {Engine.GetProcessFrames()} event device={button.Device} button={(int)button.ButtonIndex} pressed={button.Pressed}");
    }

    public static void Frame()
    {
        if (!Enabled) return;
        var text = new StringBuilder();
        foreach (var device in Render.EngineValues.ConnectedPads())
            text.Append($" pad{device}[{Godot.Input.GetJoyName(device)}] L3={Bit(Godot.Input.IsJoyButtonPressed(device, JoyButton.LeftStick))} R3={Bit(Godot.Input.IsJoyButtonPressed(device, JoyButton.RightStick))}"
                + $" ls={Godot.Input.GetJoyAxis(device, JoyAxis.LeftX):F2},{Godot.Input.GetJoyAxis(device, JoyAxis.LeftY):F2} rs={Godot.Input.GetJoyAxis(device, JoyAxis.RightX):F2},{Godot.Input.GetJoyAxis(device, JoyAxis.RightY):F2}");
        var rewired = Rewired.ReInput.players.GetPlayer(0);
        if (rewired != null) text.Append($" p1 L3={Bit(rewired.GetButton("L3"))} R3={Bit(rewired.GetButton("R3"))} joysticks={rewired.controllers.joystickCount}");
        var controller = SingletonMonoBehaviour<InputController>.Instance;
        if (controller != null)
        {
            var pad = controller.Pad(0);
            text.Append($" push={Bit(pad.IsPush(KeyMap.L3))}{Bit(pad.IsPush(KeyMap.R3))} downPF={Bit(pad.IsDownPF(KeyMap.L3))}{Bit(pad.IsDownPF(KeyMap.R3))} mode={pad.PadMode}");
        }
        var global = SingletonMonoBehaviour<GlobalWork>.Instance;
        var player = global?.player[0];
        if (player != null)
            text.Append($" move={moveType?.GetValue(player)} saved={global.moveType[0]} state={global.u8State} freeze={global.u8SwFreeze}"
                + $" stick({Bit(leftDown?.GetValue(player))}{Bit(rightDown?.GetValue(player))} held {Bit(leftHeld?.GetValue(player))}{Bit(rightHeld?.GetValue(player))})"
                + $" sticks={player.controllerLeftStickX:F2},{player.controllerLeftStickY:F2},{player.controllerRightStickX:F2},{player.controllerRightStickY:F2}"
                + $" ouji={(player.oujiState == null ? "-" : Convert.ToHexString(player.oujiState))}");
        var line = text.ToString();
        if (line == last) return;
        last = line;
        GD.Print($"[trace-input] frame {Engine.GetProcessFrames()}{line}");
    }

    static char Bit(object value) => value is true ? '1' : '0';
}
