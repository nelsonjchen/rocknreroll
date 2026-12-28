using MyGame.InputStatus;

namespace KatamariReroll.Host;

/// Start on the result screen, which steps 30 times a second, and the
/// game-over screen, which steps 60 (see StepPress).
internal static class StepStart
{
    static readonly StepPress start = new();

    public static bool Down => start.Down;

    /// Once per rendered frame, before the task's steps.
    public static void Poll(bool steps) =>
        start.Poll(steps, SingletonMonoBehaviour<MyGame.InputController>.Instance.Pad().IsDown(KeyMap.Start));
}
