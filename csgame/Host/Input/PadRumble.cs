using System.Collections;
using System.Collections.Generic;
using MyGame;
using Rewired;

namespace KatamariReroll.Host;

/// REROLL's pad (InputPadRewired) writes and zeroes motors only on its player's current pad list.
/// In the port that list can change while a pad shakes: Player 1 shares every pad until its own
/// pad comes back, and VS ends the sharing. A pad that left the list would then shake until the
/// game ends, so each pad object remembers the pads it set shaking and zeroes any of them that are
/// no longer its own (spec/rumble.qnt, noOrphan and stopQuiet).
public static class PadRumble
{
    /// REROLL's Vibration option is on for a player who plays with this pad. A new game turns it on for both
    /// players and the options for one, so the other's doesn't count; nor does the pad object's own IsVibration
    /// alone, which is on from the launch until a mission reads the option.
    public static bool VibrationOn(Joystick joystick)
    {
        if (!SingletonMonoBehaviour<InputController>.IsGenerated() || !SingletonMonoBehaviour<GlobalWork>.IsGenerated()) return false;
        // Null while the game quits.
        if (SingletonMonoBehaviour<InputController>.Instance is not { } input || SingletonMonoBehaviour<GlobalWork>.Instance is not { } work) return false;
        for (var i = 0; i < 2; i++)
            if (work.isVibration[i] && input.Pad(i) is { IsVibration: true } && Pads(ReInput.players.AllPlayersList[i]).Contains(joystick)) return true;
        return false;
    }

    /// The pads a player's rumble goes to: all they play with. In one-player play with pad sharing that is every pad,
    /// also when Player 1 has one of their own: the one in hand may be Player 2's.
    public static List<Joystick> Pads(Rewired.Player player) => player?.InputJoysticks;

    /// Remember a pad this pad object set shaking.
    public static void Track(List<Joystick> shaken, Joystick joystick)
    {
        if (!shaken.Contains(joystick)) shaken.Add(joystick);
    }

    /// Remember the DualSense whose coils play a clip for `pads`.
    public static void TrackCoils(List<Joystick> shaken, IList<Joystick> pads)
    {
        for (var i = 0; i < pads.Count; i++)
            if (DualSenseHaptics.Owns(pads[i])) Track(shaken, pads[i]);
    }

    /// Zero the remembered pads that are no longer in `pads`.
    public static void ZeroStale(List<Joystick> shaken, IList<Joystick> pads)
    {
        for (var i = shaken.Count - 1; i >= 0; i--)
        {
            if (pads != null && pads.Contains(shaken[i])) continue;
            shaken[i].vibrationLeftMotor = 0f;
            shaken[i].vibrationRightMotor = 0f;
            shaken.RemoveAt(i);
        }
    }

    /// Zero every remembered pad (after REROLL zeroed its current list).
    public static void ZeroAll(List<Joystick> shaken) => ZeroStale(shaken, null);

    /// InputPadSwitch.Vibration(VibrationData) on the Switch build (traced), for
    /// InputPadRewired: a new clip replaces the running one and plays once, start
    /// to end; PlayVibration holds until it ends. Like Vibration(time) on PC, no
    /// clip starts while the keyboard is in use, and a running clip stops when it
    /// is picked up (spec/rumble.qnt, keyboardQuiet).
    public static void PlayClip(InputPadRewired pad, VibrationData data)
    {
        if (data == null || data.Bytes == null || !pad.SwitchRumble || pad.PortKeyboardActive) return;
        pad.StopVibration();
        if (!pad.IsVibration) return;
        TrackCoils(pad.PortShaken, Pads(pad.PortPlayer));
        pad.PortClip = Clip(pad, data);
        pad.StartCoroutine(pad.PortClip);
    }

    // When play stands still the pad does too: nothing new begins (Prince), and what runs ends (GamePauses, GameStops).

    /// Player.Update: the Switch clip of the Prince's climb (0), spin start (9) or dash (10); and the water's (1), whose
    /// effect the simulation may still ask for (SwitchRumbleMap). A frozen simulation leaves
    /// the state that starts them as it was, so in a freeze (a size change, the King's talk, the end) they would begin
    /// again and again. The same when the level is left for the planet or a retry (u8SwSubTaskClr), which stops the
    /// simulation without a freeze.
    public static void Prince(int player, int clip)
    {
        if (SingletonMonoBehaviour<GlobalWork>.Instance is { u8SwFreeze: 0, u8SwSubTaskClr: 0 }) SingletonMonoBehaviour<InputController>.Instance.Pad(player).SwitchClip(clip);
    }

    /// PauseMenu.Pause and ShowDialog: the pause screen opens, or the North Star asks whether the size is right. PC
    /// REROLL's bumps are over in a moment, but a Switch clip runs for up to 13 seconds (water) and doesn't hear of a pause.
    public static void GamePauses() { if (DualSenseHaptics.ClipLeft > 0f) EndClip(); }

    /// GameManager.gYm_GameStop, Player.sAreaChange and MsgSys.gYm_GameMsg_1st: time is up, the mission is done, the next
    /// size is reached, or the King talks about the first photo.
    /// The water and the dash don't shake the pad under the King's speech; the bump of the last thing picked up,
    /// 2 seconds at most, plays out.
    public static void GameStops() { if (DualSenseHaptics.ClipLeft > 2f) EndClip(); }

    static void EndClip()
    {
        SettingsControls.StopRumble();
        DualSenseHaptics.SetMotors(0f, 0f);
    }

    static IEnumerator Clip(InputPadRewired pad, VibrationData data)
    {
        pad.PlayVibration = true;
        float end = UnityEngine.Time.unscaledTime + DualSenseHaptics.Play(data.Bytes);
        while (UnityEngine.Time.unscaledTime < end && pad.IsConnectPad && !pad.PortKeyboardActive)
        {
            ZeroStale(pad.PortShaken, Pads(pad.PortPlayer));
            yield return null;
        }
        if (pad.PortKeyboardActive)
        {
            // The keyboard was picked up: REROLL's motors and the clip's coils go quiet.
            if (pad.ConnectCount > 0)
            {
                var controllers = pad.PortPlayer.controllers;
                for (int index = 0; index < controllers.joystickCount; index++)
                {
                    controllers.Joysticks[index].vibrationLeftMotor = 0f;
                    controllers.Joysticks[index].vibrationRightMotor = 0f;
                }
            }
            ZeroAll(pad.PortShaken);
        }
        pad.PortClip = null;
        pad.PlayVibration = false;
    }
}
