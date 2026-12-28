using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Godot;
using KatamariReroll.Import;

namespace KatamariReroll.Tests;

/// Setup's sound stage with a damaged resources.resource, which holds all of REROLL's sound effects (headless, about
/// a minute: it decodes every other sound). Needs the REROLL copy at local/reroll, which it only reads: the scratch
/// copy links to its files and has a resources.resource of its own.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/damaged_sound_contract.tscn
public partial class DamagedSoundContract : Node
{
    int checks, failed;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failed++;
        GD.Print((condition ? "  ok " : "  FAIL ") + label);
    }

    const string Sounds = "resources.resource";

    public override void _Ready()
    {
        var reroll = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../local/reroll"));
        if (!File.Exists(Path.Combine(reroll, "katamari_Data", Sounds)))
        {
            GD.Print("damaged-sound-contract: SKIP, no REROLL copy at local/reroll");
            GetTree().Quit();
            return;
        }
        var scratch = Path.Combine(Path.GetTempPath(), "damaged sound " + Guid.NewGuid().ToString("N"));
        try
        {
            var copy = Path.Combine(scratch, "REROLL");
            var data = Directory.CreateDirectory(Path.Combine(copy, "katamari_Data")).FullName;
            foreach (var (from, to) in new[] { (reroll, copy), (Path.Combine(reroll, "katamari_Data"), data) })
                foreach (var entry in Directory.EnumerateFileSystemEntries(from))
                    if (Path.GetFileName(entry) is not ("katamari_Data" or Sounds)) File.CreateSymbolicLink(Path.Combine(to, Path.GetFileName(entry)), entry);
            var whole = File.ReadAllBytes(Path.Combine(reroll, "katamari_Data", Sounds));
            var sounds = Path.Combine(data, Sounds);

            // A few bytes, which nothing notices before the sound itself is read.
            void Damage(int at, int length) { var bytes = whole.ToArray(); Array.Clear(bytes, at, length); File.WriteAllBytes(sounds, bytes); }
            Damage(whole.AsSpan().IndexOf("FSB5"u8), 64);
            var error = Import(copy, Built(scratch, "small", copy));
            Check(error != null && error.Contains(Sounds) && error.Contains("Download REROLL again"), "a damaged sound stops the build, which names the file and says what to do: " + error);

            // A piece of 1 MiB that never came, and "Use it anyway".
            Damage(2 << 20, 1 << 20);
            var root = Built(scratch, "blank", copy);
            error = Import(copy, root);
            Check(error != null && error.Contains("long blank part"), "a long blank part is asked about: " + error);
            error = Import(copy, root, sounds);
            Check(error == null && GameImport.Complete(root, copy), "used anyway, the build finishes: " + (error ?? "it did"));
            if (error == null)
            {
                var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "reroll/audio/host_manifest.json")));
                var (clips, silent) = (manifest["clips"].AsObject(), manifest["unavailable"]?.AsArray());
                Check(silent is { Count: > 20 and < 200 } && silent.All(s => s["source"].GetValue<string>() == "resources.assets"), $"without the sounds that were there ({silent?.Count})");
                Check(clips.Count + (silent?.Count ?? 0) == 487, $"and with all the others ({clips.Count})");
                Check(clips.All(c => Bank(c.Value) is var (name, at) && (name != Sounds || at < 2 << 20 || at >= 3 << 20)), "none of which starts in the blank part");
            }
        }
        catch (Exception e) { failed++; GD.PrintErr(e); }
        finally { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); }
        GD.Print($"damaged-sound-contract: {(failed == 0 ? "PASS" : "FAIL")} {checks - failed}/{checks}");
        GetTree().Quit(failed == 0 ? 0 : 1);
    }

    /// The resource and the offset in a clip's locator (RerollAudio).
    static (string, long) Bank(JsonNode clip)
    {
        var parts = clip["file"].GetValue<string>().Split('|');
        return (Path.GetFileName(parts[1]), long.Parse(parts[2]));
    }

    static string Import(string reroll, string root, params string[] gapsAccepted)
    {
        try { new GameImport(reroll, root) { GapsAccepted = new(gapsAccepted), Log = _ => { } }.Run(); return null; }
        catch (Exception e) { return e.Message; }
    }

    /// Game data whose art and stages are done, so that only the sounds are left.
    static string Built(string scratch, string name, string reroll)
    {
        var root = Path.Combine(scratch, name);
        var sources = new JsonObject();
        foreach (var source in RerollCopy.UnitySources)
        {
            var group = source.Replace("/", "__");
            sources[source] = new JsonObject { ["group"] = group, ["files"] = new JsonArray("fixture"), ["failures"] = new JsonArray() };
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, "cs", group)).FullName, "fixture.json.zst"), "fixture");
        }
        File.WriteAllText(Path.Combine(root, "cs", "index.json"), new JsonObject { ["sources"] = sources }.ToJsonString());
        File.WriteAllText(Path.Combine(root, GameImport.RecordName), new JsonObject
        {
            ["version"] = GameImport.Version, ["gameCode"] = GameImport.GameCode(reroll), ["reroll"] = reroll, ["stages"] = new JsonArray("unity"),
        }.ToJsonString());
        return root;
    }
}
