using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Godot;
using KatamariReroll.Host;
using MyGame;
using U = UnityEngine;
using Slot = SaveManager2.Slot;

namespace KatamariReroll.Tests;

/// LostPresents with synthetic saves, headless, in a scratch folder (KATAMARI_CONTRACT_DIR, else the temp folder):
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/lost_presents_contract.tscn -- [--saves DIR --items 2=14,3=6,...]
/// - A present marked as given that the Prince doesn't have is unmarked when the save is continued, and nothing else changes.
/// - The file as it was is kept once, byte for byte; if it can't be kept, nothing is repaired.
/// - After the next save there is nothing left to repair. Healthy saves are untouched, and so are clear counts.
/// - SaveManager2.SetSaveData, which continues every save, runs the repair with the game's own mission table.
/// - --saves: every saveData* file under DIR (.zst too) is read, copied one at a time to the scratch folder and
///   continued there with REROLL's own mission-to-present table (--items). Lists what the repair would change.
public partial class LostPresentsContract : Node
{
    int checks, failed;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failed++;
        GD.Print((condition ? "  ok " : "  FAIL ") + label);
    }

    readonly string[] args = OS.GetCmdlineUserArgs();
    string Arg(string name) { int at = Array.IndexOf(args, name); return at >= 0 && at + 1 < args.Length ? args[at + 1] : null; }

    string scratch;
    static string Folder => Path.Combine(UnityEngine.Application.UserRoot, "Saved", "SaveGames", Platform.StandaloneProfile.AccountId, "Save");
    static string One => Path.Combine(Folder, "saveDataONE");
    static string[] Copies => Directory.GetFiles(Folder, "*.before-present-repair-*");

    void Fresh(string name)
    {
        UnityEngine.Application.UserRoot = Path.Combine(scratch, name);
        Directory.CreateDirectory(Folder);
    }

    // Missions 2, 3 and 6 give presents 14, 6 and 5; 1 and 22 give none.
    static int Item(int mission) => mission switch { 2 => 14, 3 => 6, 6 => 5, _ => -1 };

    static SaveManager2.SaveData Load()
    {
        var data = new SaveManager2.SaveData();
        data.Init();
        if (!SaveManager2.Load(ref data, Slot.ONE)) throw new Exception("slot 1 did not load");
        return data;
    }

    static void Save(SaveManager2.SaveData data) => SaveManager2.Save(new GlobalWork
    {
        siMission = data.siMission, siGame = data.siGame, moveType = data.s32MoveType, isVibration = data.isVibration, isStereo = data.isStereo,
        bgmVolume = data.bgmVolume, seVolume = data.seVolume, u32MoonMaxSize = data.u32MoonMaxSize, u32KataMaxSize = data.u32KataMaxSize,
    }, Slot.ONE);

    static void Write(Action<SaveManager2.SaveData> edit)
    {
        var data = new SaveManager2.SaveData();
        data.Init();
        edit(data);
        Save(data);
    }

    /// Everything a present repair could touch, or must not.
    static int[] Progress(SaveManager2.SaveData data) => data.siMission.SelectMany(m => new[] { m.u16ClearCount, m.u32ClearSize, m.u32ClearTime, m.u8SwAppear, m.u8SwPresent })
        .Concat(data.siGame.u8SwItem).Concat(data.siGame.u8ItemList).Concat(data.siGame.oujiArray).Concat(data.siGame.u8SwMonoCatch).ToArray();

    public override void _Ready()
    {
        scratch = Path.Combine(OS.GetEnvironment("KATAMARI_CONTRACT_DIR") is { Length: > 0 } dir ? dir : Path.GetTempPath(), "lost-presents-" + Guid.NewGuid().ToString("N"));
        var oldRoot = UnityEngine.Application.UserRoot;
        try
        {
            Damaged();
            NoCopy();
            Healthy();
            Connected();
            if (Arg("--saves") is { } root) Existing(root);
        }
        catch (Exception e) { failed++; GD.PrintErr(e); }
        finally
        {
            UnityEngine.Application.UserRoot = oldRoot;
            try { Directory.Delete(scratch, true); } catch (Exception) { }
        }
        GD.Print($"lost-presents-contract: {(failed == 0 ? "PASS" : "FAIL")} {checks - failed}/{checks}");
        GetTree().Quit(failed == 0 ? 0 : 1);
    }

    void Damaged()
    {
        Fresh("damaged");
        // Mission 2's present was given; 3's was lost to Retry, which also counted clears.
        Write(data =>
        {
            data.siMission[2].u8SwPresent = 1; data.siGame.u8SwItem[14] = 1; data.siMission[2].u16ClearCount = 1; data.siMission[2].u32ClearSize = 200;
            data.siMission[3].u8SwPresent = 1; data.siMission[3].u16ClearCount = 2;
        });
        var before = File.ReadAllBytes(One);
        var data = Load();
        var expected = Progress(data);
        expected[3 * 5 + 4] = 0;
        Check(LostPresents.Restore(ref data, Item), "damaged: repaired when continued");
        Check(Progress(data).SequenceEqual(expected), "damaged: only mission 3's mark is gone; the given present and the clear counts stay");
        Check(Copies.Length == 1 && File.ReadAllBytes(Copies[0]).SequenceEqual(before), "damaged: the file as it was is kept");
        Check(File.ReadAllBytes(One).SequenceEqual(before), "damaged: the save itself waits for the next ordinary save");
        var again = Load();
        Check(LostPresents.Restore(ref again, Item) && Copies.Length == 1, "damaged: continued again without saving, one copy");
        Save(data);
        var kept = File.ReadAllBytes(One);
        var after = Load();
        Check(Progress(after).SequenceEqual(expected) && !LostPresents.Restore(ref after, Item) && Copies.Length == 1 && File.ReadAllBytes(One).SequenceEqual(kept),
            "damaged: once saved, nothing is left to repair");
        Check(SafeSave.TryRepair() && File.ReadAllBytes(One).SequenceEqual(kept) && File.ReadAllBytes(Copies[0]).SequenceEqual(before), "damaged: the title's own save repair leaves both files alone");
    }

    void NoCopy()
    {
        if (OperatingSystem.IsWindows()) return; // no Unix file modes
        Fresh("no-copy");
        Write(data => data.siMission[3].u8SwPresent = 1);
        var data = Load();
        File.SetUnixFileMode(Folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try { Check(!LostPresents.Restore(ref data, Item) && data.siMission[3].u8SwPresent == 1, "folder can't be written: nothing is repaired"); }
        finally { File.SetUnixFileMode(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        Check(Directory.GetFiles(Folder, "*.tmp").Length == 0, "folder can't be written: nothing left behind");
    }

    void Healthy()
    {
        void Untouched(string label, Action<SaveManager2.SaveData> edit)
        {
            Fresh("healthy");
            Write(edit);
            var before = File.ReadAllBytes(One);
            var data = Load();
            var progress = Progress(data);
            Check(!LostPresents.Restore(ref data, Item) && Progress(data).SequenceEqual(progress) && File.ReadAllBytes(One).SequenceEqual(before) && Copies.Length == 0, "untouched: " + label);
        }
        Untouched("a new save", _ => { });
        Untouched("every present given", data => { foreach (int mission in new[] { 2, 3, 6 }) { data.siMission[mission].u8SwPresent = 1; data.siGame.u8SwItem[Item(mission)] = 1; } });
        Untouched("presents owned without a mark (GameDebug)", data => Array.Fill(data.siGame.u8SwItem, 1));
        Untouched("a mark where the mission has no present", data => data.siMission[1].u8SwPresent = data.siMission[22].u8SwPresent = 1);
        Untouched("clears without a record", data => { foreach (var mission in data.siMission) mission.u16ClearCount = 1; });
        var empty = new SaveManager2.SaveData();
        empty.Init();
        empty.siMission[3].u8SwPresent = 1;
        Check(!LostPresents.Restore(ref empty, Item) && empty.siMission[3].u8SwPresent == 1, "untouched: data that is no slot's");
    }

    /// The hook in recovered.patch. Without it nothing in the game calls the repair.
    void Connected()
    {
        Fresh("connected");
        Write(data => data.siMission[3].u8SwPresent = 1);
        var data = Load();
        var oldSource = U.Resources.source;
        U.Resources.source = new MissionTable();
        // SetSaveData sets the volumes last, and there is no sound controller here.
        try { SaveManager2.SetSaveData(ref data, new GlobalWork()); }
        catch (NullReferenceException) { }
        finally { U.Resources.source = oldSource; }
        Check(data.siMission[3].u8SwPresent == 0 && Copies.Length == 1, "connected: continuing a save through SaveManager2.SetSaveData repairs it");
    }

    sealed class MissionTable : U.IAssetSource
    {
        public U.Object LoadResource(string path, Type type)
        {
            if (path != "mission") return null;
            var table = U.ScriptableObject.CreateInstance<Entity_mission>();
            table.list = Enumerable.Range(0, 25).Select(mission => new Entity_mission.Param { MISSION_ID = mission.ToString(), ITEM = Item(mission).ToString() }).ToList();
            return table;
        }
        public U.Object[] LoadAllResources(string path, Type type) => Array.Empty<U.Object>();
        public U.AssetBundle LoadBundle(string path) => null;
        public U.Object LoadFromBundle(U.AssetBundle bundle, string name, Type type) => null;
        public U.Object[] LoadAllFromBundle(U.AssetBundle bundle, Type type) => Array.Empty<U.Object>();
        public string[] BundleAssetNames(U.AssetBundle bundle) => Array.Empty<string>();
        public string[] BundleScenePaths(U.AssetBundle bundle) => Array.Empty<string>();
        public void UnloadBundle(U.AssetBundle bundle, bool unloadAllLoadedObjects) { }
    }

    void Existing(string root)
    {
        var items = Arg("--items").Split(',').Select(pair => pair.Split('=')).ToDictionary(pair => int.Parse(pair[0]), pair => int.Parse(pair[1]));
        int Table(int mission) => items.TryGetValue(mission, out int item) ? item : -1;
        var seen = new HashSet<uint>();
        int files = 0, marked = 0, wrong = 0;
        List<string> repaired = new(), unreadable = new();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(root, "saveData*", options))
        {
            byte[] bytes;
            if (file.EndsWith(".zst"))
            {
                using var zstd = Process.Start(new ProcessStartInfo("/usr/bin/env", new[] { "zstd", "-dcq", file }) { RedirectStandardOutput = true });
                var plain = new MemoryStream();
                zstd.StandardOutput.BaseStream.CopyTo(plain);
                bytes = plain.ToArray();
            }
            else bytes = File.ReadAllBytes(file);
            files++;
            if (bytes.Length != SaveManager2.SAVE_DATA_SIZE || !seen.Add(MyUtility.Crc32(bytes, 0, bytes.Length))) continue;
            Fresh("existing");
            foreach (var copy in Copies) File.Delete(copy);
            File.WriteAllBytes(One, bytes);
            SaveManager2.SaveData data;
            try { data = Load(); }
            catch (Exception) { unreadable.Add(Path.GetRelativePath(root, file)); continue; }
            if (data.siMission.Any(m => m.u8SwPresent == 1)) marked++;
            var progress = Progress(data);
            bool changed = LostPresents.Restore(ref data, Table);
            if (changed) repaired.Add(Path.GetRelativePath(root, file));
            bool same = Progress(data).SequenceEqual(progress);
            if (changed == same || !File.ReadAllBytes(One).SequenceEqual(bytes) || Copies.Length != (changed ? 1 : 0)) { wrong++; GD.Print("  wrong " + file); }
        }
        Check(files > 0 && wrong == 0, $"existing saves: {files} files, {seen.Count} different, {marked} with a present given, {unreadable.Count} not decodable, {repaired.Count} repaired");
        foreach (var name in repaired) GD.Print("  repaired " + name);
        foreach (var name in unreadable) GD.Print("  not decodable " + name);
    }
}
