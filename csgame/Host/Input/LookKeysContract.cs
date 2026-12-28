using System;
using System.Reflection;
using DefineEnum;
using Godot;
using MyGame;
using MyGame.InputStatus;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Headless, no game data: the look-around view with the player's own keys (LookKeys). Key events go through the
/// host's keyboard, REROLL's key tables and pad buffer to a small copy of the game: a press of look opens and closes
/// the view, a press of jump opens the jump view from play, and the key table follows a frame later.
///   Godot --headless --audio-driver Dummy --path csgame res://Host/Input/look_keys_contract.tscn
public partial class LookKeysContract : Node
{
    const BindingFlags Inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); }

    readonly NativeInputBackend keys = new();
    InputController input;
    InputPadRewired pad;
    U.KeyCode[] table, defaults;
    GlobalWork work;
    GameManager mission;
    int late;
    int view { get => work.oujiViewMode[0]; set => work.oujiViewMode[0] = value; }
    bool paused { get => work.u8Pause != 0; set => work.u8Pause = value ? 1 : 0; } // REROLL's Define.ON and OFF, as literals: they keep Define out of the names-only stub
    // PauseMenu closes the view, and GameManager reads the player's own keys, only in play.
    bool playing => work.manGame != null && work.u8State == GAMEINFO_STATE.GAMEINFO_STATE_PLAY && !paused;

    void Send(Key key, bool pressed)
    {
        using var e = new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = pressed };
        keys.HandleEvent(e, 720);
    }

    void Frames(int count)
    {
        while (count-- > 0)
        {
            typeof(InputPadRewired).GetMethod("Tick").Invoke(pad, null);
            // The table changes before or after the view does, by the order of the game's scripts.
            if (late == 0) Script();
            typeof(InputController).GetProperty("KeyboradInputType").SetValue(input, playing && view != 2 ? InputController.eKeyboradInputType.Game : InputController.eKeyboradInputType.Default);
            if (late == 1) Script();
            typeof(InputPadBase).GetMethod("LateUpdate", Inside).Invoke(pad, null);
            keys.EndFrame();
        }
    }

    void Script()
    {
        if (!playing) return;
        if (view == 2) { if (pad.IsDown(KeyMap.L1) || pad.IsDown(KeyMap.B)) view = 0; }
        else if (pad.IsDown(KeyMap.L1)) view = 2;
        else if (pad.IsDown(KeyMap.R1)) view = 1;
    }

    void Press(Key key, int frames = 6) { Send(key, true); Frames(frames); Send(key, false); Frames(6); }
    void Is(int wanted, string label) => Check(view == wanted, $"{label}: view {view}, not {wanted}");
    void Reset() { foreach (var key in new[] { Key.Q, Key.E, Key.F, Key.W, Key.I, Key.J, Key.Left, Key.Escape }) Send(key, false); paused = false; work.u8State = GAMEINFO_STATE.GAMEINFO_STATE_PLAY; view = 0; Frames(20); view = 0; Frames(2); }
    void Own(U.KeyCode look, U.KeyCode jump) { defaults.CopyTo(table, 0); table[(int)KeyMap.L1] = look; table[(int)KeyMap.R1] = jump; Reset(); }

    public override void _Ready()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "katamari-look-keys-" + Guid.NewGuid().ToString("N"));
        try
        {
            System.IO.Directory.CreateDirectory(folder); U.Application.UserRoot = folder;
            U.Input.backend = keys;
            input = (InputController)Activator.CreateInstance(typeof(InputController), nonPublic: true);
            input.KeyboardInitialize();
            table = (U.KeyCode[])typeof(InputController).GetField("KeyMapKeybord", Inside).GetValue(input);
            defaults = (U.KeyCode[])table.Clone();
            typeof(SingletonMonoBehaviour<InputController>).GetField("instance", Inside).SetValue(null, input);
            pad = new U.GameObject("pad").AddComponent<InputPadRewired>();
            typeof(InputPadRewired).GetMethod("Start", Inside).Invoke(pad, null);
            ((InputPadBase[])typeof(InputController).GetField("gamePad", Inside).GetValue(input))[0] = pad;
            EscPause.Look = () => default;
            var game = new U.GameObject("game"); game.SetActive(false);
            work = game.AddComponent<GlobalWork>();
            typeof(SingletonMonoBehaviour<GlobalWork>).GetField("instance", Inside).SetValue(null, work);
            work.manGame = mission = game.AddComponent<GameManager>();

            for (late = 0; late < 2; late++) { Fixed(); Original(); }
            GD.Print($"LookKeysContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception e) { GD.PushError($"order {late}: {e}"); GetTree().Quit(1); }
        finally { System.IO.Directory.Delete(folder, true); }
    }

    void Fixed()
    {
        Platform.GameSettings.TrySet("preset", "chef");
        Own(U.KeyCode.Q, U.KeyCode.E);
        Press(Key.Q); Is(2, "Default keys: Q opens"); Press(Key.Q, 60); Is(0, "and closes, however long it is held");
        Press(Key.E); Is(1, "Default keys: E is the jump view");

        Own(U.KeyCode.E, U.KeyCode.Q);
        foreach (int held in new[] { 1, 6, 90 })
        {
            Press(Key.E, held); Is(2, $"Swapped: E opens, held {held}"); Press(Key.E, held); Is(0, $"Swapped: E closes, held {held}");
            Press(Key.E, held); Press(Key.Q, held); Is(0, $"Swapped: the default look key closes too, held {held}, and no jump view follows");
            Press(Key.Q); Is(1, "The next Q is the jump view"); view = 0; Frames(20);
        }
        Press(Key.E); Send(Key.W, true); Frames(3); Check(pad.IsPush(KeyMap.StickLeftUp), "W looks around"); Send(Key.W, false); Frames(3); Is(2, "and leaves the view on");
        Press(Key.Escape); Is(0, "Esc closes");

        Own(U.KeyCode.F, U.KeyCode.E);
        Press(Key.F); Is(2, "F opens"); Press(Key.F); Is(0, "F closes"); Press(Key.F); Press(Key.Q); Is(0, "Q still closes");
        Press(Key.F); paused = true; Frames(3); Send(Key.F, true); Frames(10); paused = false; Frames(10); Is(2, "A look key pressed under the pause does not close the view after it");
        Send(Key.F, false); Frames(3); Press(Key.F); Is(0, "the next press does");

        // Look on a key that looks around in the view: it goes on doing that.
        Own(U.KeyCode.W, U.KeyCode.E); table[(int)KeyMap.StickLeftUp] = U.KeyCode.Q;
        Press(Key.W); Is(2, "W opens"); Press(Key.W); Is(2, "W looks up"); Press(Key.Escape); Is(0, "Esc closes");

        // The arrows and I J K L do nothing in the view, so they close it like any other key.
        foreach (var (own, key) in new[] { (U.KeyCode.LeftArrow, Key.Left), (U.KeyCode.J, Key.J) })
        {
            Own(own, U.KeyCode.E);
            Press(key); Is(2, $"{key} opens"); Press(key); Is(0, $"{key} closes");
        }

        // The time runs out in the view. REROLL leaves the view mode as it is until the next mission: the menus
        // after it (Game Over, the Home Planet) still have REROLL's own keys.
        Own(U.KeyCode.E, U.KeyCode.Q);
        Send(Key.E, true); Frames(6); Is(2, "E opens before the time runs out");
        work.u8State = GAMEINFO_STATE.GAMEINFO_STATE_GAMEOVER; Frames(20);
        Check(!pad.IsPush(KeyMap.R1), "The E still held from the view is not a new press"); Send(Key.E, false); Frames(3);
        Send(Key.E, true); Frames(3); Check(pad.IsPush(KeyMap.R1) && !pad.IsPush(KeyMap.L1), "After the time, E is R1 again"); Send(Key.E, false); Frames(3);
        Send(Key.Q, true); Frames(3); Check(pad.IsPush(KeyMap.L1) && !pad.IsPush(KeyMap.R1), "and Q is L1"); Reset();

        // The first tutorial, replayed from the bird, ends in the view and still in play: only its GameManager goes.
        Press(Key.E); Is(2, "E opens before the tutorial ends"); work.manGame = null; Frames(20);
        Send(Key.E, true); Frames(3); Check(pad.IsPush(KeyMap.R1) && !pad.IsPush(KeyMap.L1), "On the planet after it, E is R1 again"); Send(Key.E, false); Frames(3);
        Send(Key.Q, true); Frames(3); Check(pad.IsPush(KeyMap.L1) && !pad.IsPush(KeyMap.R1), "and Q is L1"); work.manGame = mission; Reset();

        // A direction held while the view closes rolls the katamari.
        Own(U.KeyCode.F, U.KeyCode.E); table[(int)KeyMap.StickLeftUp] = U.KeyCode.I;
        Press(Key.F); Send(Key.I, true); Frames(3); Press(Key.F); Is(0, "F closes under a held direction");
        Check(pad.IsPush(KeyMap.StickLeftUp), "and the direction counts at once"); Reset();
    }

    void Original()
    {
        Platform.GameSettings.TrySet("preset", "original");
        Own(U.KeyCode.E, U.KeyCode.Q);
        Press(Key.E); Is(2, "Original REROLL: E opens"); Press(Key.E); Is(2, "Original REROLL: E does not close");
        Press(Key.Q); Is(1, "Original REROLL: Q ends in the jump view");
    }
}
