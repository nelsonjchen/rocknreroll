using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Platform;
using KatamariReroll.Setup;

namespace KatamariReroll.Tests;

/// Headless, no game data; HOME must be a scratch folder:
/// - The random songs of 2-player games and Eternal levels: all ten in Chef's choice, REROLL's first nine in
///   Original REROLL.
/// - Without the native library, an exported game (which has no project folder on disk) finds no film decoder
///   instead of failing on the search for it.
/// - Settings says which switches wait for the next start, and where WANDA WANDA plays.
public partial class MenuFixesContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    public override async void _Ready()
    {
        int code = 0;
        var user = Path.Combine(OS.GetUserDataDir(), "reroll");
        try
        {
            if (Directory.Exists(user)) throw new Exception($"{user} is a player's own folder: run this with HOME pointing at a scratch folder");
            Directory.CreateDirectory(user);
            UnityEngine.Application.UserRoot = user;

            var none = FilmDecoder.Candidates("").ToArray();
            Check(none.SequenceEqual(NativeCore.Candidates()), "in an exported game only the app's own places are searched for the film decoder");
            Check(FilmDecoder.Candidates(ProjectSettings.GlobalizePath("res://")).Count() >= none.Length, "a development checkout still finds its own");

            foreach (var (preset, songs) in new[] { ("original", 9), ("chef", 10) })
            {
                GameSettings.Set("preset", preset);
                var drawn = Enumerable.Range(0, 2000).Select(_ => MusicFixes.RandomSongIndex(10)).Distinct().Order().ToArray();
                Check(drawn.SequenceEqual(Enumerable.Range(0, songs)), $"{preset}: the random songs are the first {songs} of the ten ({string.Join(" ", drawn)})");
            }

            await Words();
            GD.Print($"menu-fixes-contract: PASS {checks}");
        }
        catch (Exception e) { GD.PrintErr("menu-fixes-contract: FAIL " + e); code = 1; }
        GetTree().Quit(code);
    }

    async Task Words()
    {
        await Frames(1); // the root is still adding this scene during _Ready
        const string next = "the next time the game starts";
        var play = await Tab("Play");
        Check(!play.Any(line => line.StartsWith("Most changes apply the next time")), "Settings doesn't send the player to a restart for switches that apply at once");
        Check(play.Any(line => line.StartsWith("Most changes apply at once") && line.Contains("Smooth motion, wide windows and the \"Over 10 cm\" signs apply " + next)), "and names the three that wait for one");
        Check(After(play, "Smooth 60 fps motion").Contains(next), "smooth motion says so itself");
        var presentation = await Tab("Presentation");
        Check(After(presentation, "Fill wide and tall windows").Contains(next), "wide windows too");
        Check(!presentation.Any(line => line.StartsWith("WANDA WANDA in the first tutorial")), "the song isn't in the first tutorial, which has the same one either way");
        Check(After(presentation, "WANDA WANDA in the first level").Contains("Make a Star 1"), "it is in the first level, and the row says when");
        Check(After(play, "Retry on the pause screen").Contains("first level"), "Retry's row says that a new game's first level has none");
        Check(After(play, "Retry on the pause screen").Contains("2-player"), "and that 2-player games have none");
        Check(WhereToChange.PagesLine(false).Contains("the first level's song"), "setup names that song as the first level's");
        var disc = await Tab("US disc extras");
        Check(After(disc, "\"Over 10 cm\" signs").Contains(next), "the signs too");
    }

    async Task Frames(int count) { while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    /// The words on a page of Settings, from the top.
    async Task<string[]> Tab(string name)
    {
        SettingsOverlay.Open(name);
        await Frames(1);
        var words = GetTree().Root.GetNode("RockAndRerollSettings").FindChildren("*", "", true, false)
            .Select(node => (node as RichTextLabel)?.Text ?? (node as Label)?.Text).Where(text => !string.IsNullOrEmpty(text)).ToArray();
        SettingsOverlay.Close();
        await Frames(1);
        return words;
    }

    /// The note under a row.
    static string After(string[] words, string row)
    {
        int at = Array.FindIndex(words, text => text.StartsWith(row));
        return at < 0 ? "" : string.Join(" ", words.Skip(at + 1).Take(2));
    }
}
