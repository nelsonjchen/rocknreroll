using MyGame.InputStatus;

namespace KatamariReroll.Host;

/// The skip presses GameManager reads in its 30 Hz main task: Start or confirm
/// on the opening demo's title, and the winner's Start on the VS result.
internal static class GameSkip
{
    static readonly StepPress skip = new();

    public static bool Down => skip.Down;

    /// Once per rendered frame, before the main task. winnerPad is -1 on the title.
    public static void Poll(bool steps, int winnerPad)
    {
        var input = SingletonMonoBehaviour<MyGame.InputController>.Instance;
        skip.Poll(steps, winnerPad < 0 ? input.Pad().IsDown(KeyMap.Start) || input.IsSelectDown() : input.Pad(winnerPad).IsDown(KeyMap.Start));
    }
}
