namespace KatamariReroll.Host;

/// REROLL's random music (VS, Eternal levels, the gameplay demo), put right in Chef's choice.
/// The PS2 picks from all ten songs of the pool; REROLL calls
/// Random.Range(0, 9), whose upper bound is exclusive, so the tenth song,
/// Que Sera Sera, never came up. In Original REROLL it still doesn't.
public static class MusicFixes
{
    /// One draw either way.
    public static int RandomSongIndex(int poolLength) => UnityEngine.Random.Range(0, RerollFixes.On ? poolLength : poolLength - 1);
}
