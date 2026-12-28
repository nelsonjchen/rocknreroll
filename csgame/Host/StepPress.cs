namespace KatamariReroll.Host;

/// A button press for REROLL tasks that run in fixed steps. IsDown is true for
/// one rendered frame only, so a press between two steps was lost (every other
/// one for a 30 Hz task at 60 fps, three in four at 120). Like MsgSys, keep
/// the press until the next step has seen it.
internal sealed class StepPress
{
    bool down, seen;
    int polled = -1;

    /// True while a step runs if the button was pressed since the step before it.
    public bool Down => down;

    /// Once per rendered frame, before the task's steps.
    public void Poll(bool steps, bool pressed)
    {
        int frame = UnityEngine.Time.frameCount;
        if (seen || frame != polled + 1) down = false;
        polled = frame;
        seen = steps;
        down |= pressed;
    }
}
