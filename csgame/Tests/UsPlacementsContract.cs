using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Godot;
using KatamariReroll.Import;

namespace KatamariReroll.Tests;

/// A REROLL whose mission data was modified loses the US prop edits of that mission only: the
/// other US extras are still imported. So does one with a modified sign texture: only that sign stays as it is. Needs KATAMARI_US_DISC (the US PS2 disc's .iso),
/// KATAMARI_DATA (REROLL's katamari_Data), KATAMARI_IMPORT and a scratch KATAMARI_CONTRACT_DIR.
public partial class UsPlacementsContract : Node
{
    int passed, failed;
    void Check(bool ok, string what) { if (ok) passed++; else { failed++; GD.PrintErr("FAIL " + what); } }

    static string Env(string name) => System.Environment.GetEnvironmentVariable(name) ?? throw new Exception(name + " is required");

    public override void _Ready()
    {
        try { Run(); }
        catch (Exception e) { failed++; GD.PrintErr("FAIL " + e); }
        GD.Print($"UsPlacementsContract {(failed == 0 ? "PASS" : "FAIL")} {passed}, {failed} failed");
        GetTree().Quit(failed == 0 ? 0 : 1);
    }

    void Run()
    {
        var root = Path.Combine(Env("KATAMARI_CONTRACT_DIR"), "us");
        using var disc = new UsDisc(Env("KATAMARI_US_DISC"));
        var import = new UsImport(disc, Env("KATAMARI_IMPORT"), root)
        {
            Log = GD.Print, RerollData = Env("KATAMARI_DATA"), RerollMovies = Path.Combine(Env("KATAMARI_DATA"), "StreamingAssets", "Movies"),
        };
        string[] Bundles() => ((JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(root, "placements", "manifest.json")))["bundles"]).Select(b => b.Key).ToArray();

        string[] LeftOut(string from, string part) => JsonNode.Parse(File.ReadAllText(Path.Combine(from, part, "manifest.json")))["left_out"]?.AsArray().Select(key => key.GetValue<string>()).ToArray();
        import.RunStage("placements");
        Check(LeftOut(root, "placements") == null, "and the list names nothing that was left out");
        Check(Bundles().SequenceEqual(new[] { "m_08_abcd", "m_23_abcd" }) && !import.PlacementsSkipped, "REROLL's own mission data gets both missions' edits");

        // A hash that M_23.mono does not have stands in for a modified M_23.mono.
        var missions = (Array)typeof(UsPlacements).GetField("Missions", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        var known = ((string, int, string, string))missions.GetValue(1);
        missions.SetValue((known.Item1, known.Item2, known.Item3, new string('0', 64)), 1);
        try { import.Run(UsImport.Stages.Where(s => s != "films")); }
        finally { missions.SetValue(known, 1); }
        Check(Bundles().SequenceEqual(new[] { "m_08_abcd" }) && import.PlacementsSkipped, "modified data loses its own mission's edits, and says so");
        Check(LeftOut(root, "placements") is { Length: 1 } && LeftOut(root, "textures") == null, "and its list names what was left out, for the day the files are REROLL's own again");
        foreach (var stage in new[] { "text", "textures", "voices" })
            Check(File.Exists(Path.Combine(root, stage, "manifest.json")), $"the {stage} stage still runs");

        // The same import, with two signs of m_02_a changed: one blank, one stored in another format (BC7).
        const string Group = "bundle__m_02_a", Signs = "BuildPlayer-m_02_A.sharedAssets";
        string dump = Env("KATAMARI_IMPORT"), modded = Path.Combine(Env("KATAMARI_CONTRACT_DIR"), "modded"), file = Path.Combine(Group, Signs + ".json.zst");
        Directory.CreateDirectory(Path.Combine(modded, Group));
        foreach (var entry in Directory.GetFileSystemEntries(dump).Where(e => Path.GetFileName(e) != Group)) File.CreateSymbolicLink(Path.Combine(modded, Path.GetFileName(entry)), entry);
        foreach (var entry in Directory.GetFiles(Path.Combine(dump, Group)).Where(e => Path.GetFileName(e) != Path.GetFileName(file))) File.CreateSymbolicLink(Path.Combine(modded, Group, Path.GetFileName(entry)), entry);
        JsonNode data;
        using (var whole = UsData.ReadDump(Path.Combine(dump, file))) data = JsonNode.Parse(whole.RootElement.GetRawText());
        JsonObject Side(string id) => (JsonObject)data["objects"].AsArray().Single(o => o["id"].GetValue<string>() == id)["side"];
        File.WriteAllBytes(Path.Combine(modded, Group, "blank"), new byte[Side("21")["width"].GetValue<int>() * Side("21")["height"].GetValue<int>() * 4]);
        Side("21").Remove("ref");
        Side("21")["data"] = "blank";
        Side("22")["format"] = 25;
        using (var packer = new ZstdSharp.Compressor()) File.WriteAllBytes(Path.Combine(modded, file), packer.Wrap(System.Text.Encoding.UTF8.GetBytes(data.ToJsonString())).ToArray());
        string[] Edited(string from) => ((JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(from, "textures", "manifest.json")))["textures"]).Select(t => t.Key).ToArray();
        var signs = Path.Combine(Env("KATAMARI_CONTRACT_DIR"), "us modded");
        string stopped = null;
        try { new UsImport(disc, modded, signs) { Log = GD.Print, RerollData = Env("KATAMARI_DATA") }.RunStage("textures"); }
        catch (Exception e) { stopped = e.Message; }
        Check(stopped == null, "signs that a mod changed don't stop the import: " + stopped);
        if (stopped == null) Check(LeftOut(signs, "textures") is { } left && left.Order().SequenceEqual(new[] { Signs + ":21", Signs + ":22" }), "and their list names them");
        if (stopped == null) Check(Edited(root).Except(Edited(signs)).Order().SequenceEqual(new[] { Signs + ":21", Signs + ":22" }) && Edited(signs).Length == Edited(root).Length - 2, $"only those two stay as they are ({string.Join(", ", Edited(root).Except(Edited(signs)))})");
    }
}
