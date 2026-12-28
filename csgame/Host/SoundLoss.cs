using Godot;

namespace KatamariReroll.Host;

/// How long a player has stood still because no sound output takes its sound. When the only output
/// goes away (a headset switched off, a monitor's speakers) Godot mixes nothing until there is one
/// again: its players still say they play, and go on where they were. Asked once a frame while the
/// player should be moving, with the position it is at.
/// (AudioServer.GetTimeSinceLastMix tells the same, but takes the audio thread's lock.)
struct SoundLoss
{
    // Longer frames aren't counted: the game itself stood still, and with it perhaps the output (sleep, a suspended app).
    const double LongestFrame = .25;

    readonly double after;
    double? at;
    double still;
    ulong asked;

    /// Seconds missed so far, all standstills together.
    public double Missed { get; private set; }

    /// `after`: seconds of standstill that count. Between two mixes every player stands still for some frames.
    public SoundLoss(double after) : this() => this.after = after;

    /// True on the frame the player moves on after such a standstill.
    public bool Back(double position)
    {
        ulong now = Time.GetTicksUsec();
        double frame = (now - asked) / 1e6;
        asked = now;
        if (position != at)
        {
            bool back = still > after;
            (at, still) = (position, 0);
            return back;
        }
        if (frame > LongestFrame) return false;
        bool counted = still > after;
        still += frame;
        if (still > after) Missed += counted ? frame : still;
        return false;
    }
}
