namespace KatamariReroll.Host;

/// The Switch build's rumble choices (traced), played as DualSense haptics
/// when the pad owns them (InputPadBase.SwitchRumble). PC REROLL leaves VibrationPlay empty and
/// drives plain motors from CallbackVibration.
public static class SwitchRumbleMap
{
    /// ParticleManager.VibrationPlay on the Switch build: the clip for each effect.
    public static void Effect(int vfxID, int playerNo)
    {
        if (playerNo < 0 || playerNo > 1) return;
        var pad = SingletonMonoBehaviour<MyGame.InputController>.Instance.Pad(playerNo);
        if (pad == null || !pad.SwitchRumble) return;
        switch (vfxID)
        {
            case 14: pad.SwitchClip(5); break;
            case 15: pad.SwitchClip(8); break;
            case 23: if (!pad.PlayVibration) PadRumble.Prince(playerNo, 1); break;
            case 40: pad.SwitchClip(6); break;
            case 41 or 42: pad.SwitchClip(7); break;
        }
    }

    /// SimulationNativeMethods.CallbackVibration on the Switch build: contact launch, VS hit (and
    /// the unused 1) play Vib007; a pickup batch is plain rumble in VS only; impacts (0) nothing.
    /// Returns false when the pad doesn't own Switch rumble, so REROLL's motors run as on PC.
    public static bool Callback(int playerNo, float time, int no, bool versus)
    {
        var pad = SingletonMonoBehaviour<MyGame.InputController>.Instance.Pad(playerNo);
        if (pad == null || !pad.SwitchRumble) return false;
        if (no is 1 or 3 or 4)
        {
            pad.SwitchClip(7);
        }
        else if (no == 2 && versus)
        {
            pad.MotorStrengthL = 30;
            pad.MotorStrengthS = 30;
            pad.Vibration(time / 30f);
        }
        return true;
    }
}
