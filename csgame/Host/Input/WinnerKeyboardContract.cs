using System;
using System.IO;
using System.Reflection;
using DefineEnum;
using Godot;
using MyGame;
using MyGame.InputStatus;
using Rewired;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Headless, no game data: a 2-player game with Player 1 on the keyboard, won by Player 2, whose pad then goes.
/// Only the winner can answer the King and Retry, so Player 1's keys must reach Player 2's pad as GameManager and
/// MsgSys read it, and at no other time. Keys go through the host's keyboard and REROLL's own key table and pads.
///   Godot --headless --audio-driver Dummy --path csgame res://Host/Input/winner_keyboard_contract.tscn
public partial class WinnerKeyboardContract : Node
{
    const BindingFlags Inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); }

    readonly NativeInputBackend keys = new();
    readonly InputPadBase[] pads = new InputPadBase[2];
    InputController input;
    GlobalWork work;

    void Send(Key key, bool pressed)
    {
        using var e = new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = pressed };
        keys.HandleEvent(e, 720);
    }

    void Read()
    {
        foreach (var pad in pads) { pad.Tick(); typeof(InputPadBase).GetMethod("LateUpdate", Inside).Invoke(pad, null); }
    }

    void Frame() { Read(); keys.EndFrame(); }

    /// What Player 1's keys do on a player's pad: Right chooses, Return confirms, and the stick moves.
    (bool Choose, bool Confirm, bool Moves) Press(int player)
    {
        Frame(); Frame();
        Send(Key.Right, true); Send(Key.Enter, true);
        Read();
        var read = (input.Pad(player).IsDown(KeyMap.Right), input.IsSelectDown(player, isMouse: false), input.Pad(player).GetAxis(StickMap.StickLeft) != U.Vector2.zero);
        Send(Key.Right, false); Send(Key.Enter, false);
        keys.EndFrame(); Frame();
        return read;
    }

    void Is(int player, bool answers, string label)
    {
        var read = Press(player);
        Check(read.Choose == answers && read.Confirm == answers && (answers || !read.Moves), $"{label}: Player {player + 1} {read}");
    }

    public override void _Ready()
    {
        var folder = Path.Combine(Path.GetTempPath(), "katamari-winner-keyboard-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder); U.Application.UserRoot = folder;
            U.Input.backend = keys;
            input = (InputController)Activator.CreateInstance(typeof(InputController), nonPublic: true);
            input.KeyboardInitialize();
            typeof(SingletonMonoBehaviour<InputController>).GetField("instance", Inside).SetValue(null, input);
            var holder = new U.GameObject("pads");
            for (int i = 0; i < 2; i++)
            {
                pads[i] = holder.AddComponent<InputPadRewired>();
                pads[i].ID = i;
                typeof(InputPadRewired).GetMethod("Start", Inside).Invoke(pads[i], null);
                ((InputPadBase[])typeof(InputController).GetField("gamePad", Inside).GetValue(input))[i] = pads[i];
            }
            var game = new U.GameObject("game"); game.SetActive(false);
            work = game.AddComponent<GlobalWork>();
            work.manGame = game.AddComponent<GameManager>();
            typeof(SingletonMonoBehaviour<GlobalWork>).GetField("instance", Inside).SetValue(null, work);
            PadSharing.Install();
            EscPause.Look = () => default;

            work.u8GameInfoMode = GAMEINFO_MODE.GAMEINFO_MODE_VS;
            work.manGame.u8VSWinner = -1;
            var their = ReInput.ConnectTestJoystick(new TouchGamepad(), "Xbox 360 Controller", "their");
            ReInput.players.GetPlayer(1).controllers.AddController(their, true);
            void Gone() => ReInput.DisconnectTestJoystick(their);

            Is(0, true, "In the game, the keyboard is Player 1's");
            Is(1, false, "and not Player 2's");
            work.manGame.u8VSWinner = 1;
            Is(1, false, "Player 2 won and has a pad");
            work.manGame.u8VSWinner = -1; Gone();
            Is(1, false, "Player 2's pad goes in the game: the keys never steer their katamari");
            work.manGame.u8VSWinner = 0;
            Is(0, true, "Player 1 won"); Is(1, false, "and answers alone");
            work.manGame.u8VSWinner = 1;
            Is(1, true, "Player 2 won and their pad is gone: Player 1's keyboard answers");
            Check(input.Pad(1) is InputPadRewired { PortKeyboardActive: false }, "Player 2 is not on the keyboard after it");
            Platform.GameSettings.TrySet("preset", "original");
            Is(1, false, "Original REROLL waits for the pad");
            Platform.GameSettings.TrySet("preset", "chef");
            Platform.GameSettings.TrySet("padSharing", false);
            Is(1, true, "'Every pad drives the Prince' off: the lost pad's pause was Player 1's, and so is the answer");
            Platform.GameSettings.TrySet("preset", "original");
            Is(1, false, "but not in Original REROLL");
            Platform.GameSettings.TrySet("preset", "chef"); Platform.GameSettings.TrySet("padSharing", true);
            their = ReInput.ConnectTestJoystick(new TouchGamepad(), "Xbox 360 Controller", "their");
            Check(ReInput.players.GetPlayer(1).controllers.ContainsController(ControllerType.Joystick, their.id), "the pad is back with Player 2");
            Is(1, false, "Player 2's pad is back: the answer is theirs again");
            Gone();
            work.u8GameInfoMode = default;
            Is(1, false, "Not a 2-player game");
            GD.Print($"WinnerKeyboardContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally { Directory.Delete(folder, true); }
    }
}
