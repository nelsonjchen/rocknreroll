using System;
using System.IO;
using System.Linq;
using Godot;
using KatamariReroll.Host;
using GS = KatamariReroll.Platform.GameSettings;
using Slot = SaveManager2.Slot;

namespace KatamariReroll.Tests;

/// Saves that can't be opened or written (Host/SafeSave, Host/SaveTrouble). Headless, in a scratch folder:
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/save_trouble_contract.tscn
/// - A closed slot file, systemData or save folder is told from "no data", isn't written, never starts
///   a new game, and loads again once it opens, without a new title.
/// - A file that opens again damaged isn't loaded.
/// - A file locked in Finder isn't written, says so, and saves again once it is unlocked.
/// - A file that another program holds open (Windows) isn't replaced, says so, and saves again once it is let go.
/// - A folder that can't be written, or goes away while playing, loses nothing, and the reason is right.
/// - KATAMARI_IMPORT (default local/imported/cs): every word is in REROLL's font and fits its place.
/// The full disk itself: save_flow_contract --full-disk.
public partial class SaveTroubleContract : Node
{
    const UnixFileMode Open = UnixFileMode.UserRead | UnixFileMode.UserWrite, OpenFolder = Open | UnixFileMode.UserExecute;
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    string scratch, root, folder;
    static readonly Slot[] Slots = { Slot.ONE, Slot.TWO, Slot.THREE };

    public override void _Ready()
    {
        scratch = Path.Combine(Path.GetTempPath(), "rocknreroll-save-trouble-" + Guid.NewGuid().ToString("N"));
        var oldRoot = UnityEngine.Application.UserRoot;
        int code = 0;
        try
        {
            if (!OperatingSystem.IsWindows()) // by permissions; a Windows lock is another matter
            {
                Closed("saveDataONE");
                Closed("systemData");
                Closed(".");
                BackupClosed();
                OpensDamaged();
                ReadOnly();
            }
            if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
                foreach (var name in new[] { "saveDataONE", "saveDataONE.bak", "systemData", "systemData.bak" }) Locked(name);
            if (OperatingSystem.IsWindows())
                foreach (var name in new[] { "saveDataONE", "saveDataONE.bak", "systemData", "systemData.bak" }) Held(name);
            NotReplaced();
            Vanished();
            Reasons();
            Words();
            GD.Print($"save-trouble-contract: PASS {checks}");
        }
        catch (Exception e) { GD.PrintErr("save-trouble-contract: FAIL " + e); code = 1; }
        finally
        {
            UnityEngine.Application.UserRoot = oldRoot;
            try { Directory.Delete(scratch, true); } catch (Exception) { }
        }
        GetTree().Quit(code);
    }

    /// Games in slots 1 and 2, slot 3 never used.
    void Profile(string name)
    {
        root = Path.Combine(scratch, name);
        Directory.CreateDirectory(root);
        UnityEngine.Application.UserRoot = root;
        folder = Path.Combine(root, "Saved/SaveGames", KatamariReroll.Platform.StandaloneProfile.AccountId, "Save");
        GS.Set("autosave", true);
        SaveFlow.TrySave(Game(1), Slot.ONE);
        SaveFlow.TrySave(Game(2), Slot.TWO);
        SaveFlow.TitleOpened();
    }

    static GlobalWork Game(int clears)
    {
        var data = new SaveManager2.SaveData();
        data.Init();
        data.siMission[1].u16ClearCount = clears;
        return new()
        {
            siMission = data.siMission, siGame = data.siGame, isVibration = data.isVibration, moveType = data.s32MoveType,
            bgmVolume = data.bgmVolume, seVolume = data.seVolume, saveYMD = data.saveYMD, saveTime = data.saveTime,
        };
    }

    /// The clears in each slot, as a card shows it: "no data" is -, a game that can't be read now is x.
    static string Cards() => string.Join(" ", Slots.Select(slot =>
    {
        var data = new SaveManager2.SaveData();
        data.Init();
        return SafeSave.LoadSlot(ref data, slot, out _) ? data.siMission[1].u16ClearCount.ToString() : SafeSave.IsUnavailable(slot) ? "x" : "-";
    }));

    byte[] Bytes() => Directory.GetFiles(folder).Order().SelectMany(File.ReadAllBytes).ToArray();

    /// Title2Manager.Start: when the system data can't be read, every slot waits for the repair.
    static void Title()
    {
        bool finished = SafeSave.TryRepair();
        var system = new SystemSaveData();
        if (!finished && SaveManager2.ExistSystemData() && !SaveManager2.SystemLoad(ref system))
            foreach (var slot in Slots) SafeSave.MarkAwaitingRepair(slot);
    }

    void Closed(string name)
    {
        Profile("closed-" + checks);
        var before = Bytes();
        var path = Path.GetFullPath(Path.Combine(folder, name));
        var (open, shown) = name switch { "." => (OpenFolder, "x x x"), "systemData" => (Open, "x x -"), _ => (Open, "x 2 -") };
        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            Title();
            Check(Cards() == shown, $"{name} can't be opened: the cards say so ({Cards()})");
            Check(!SaveFlow.NoSaves(false, SafeSave.TryRepair()), "no new game starts by itself");
            Check(!SaveFlow.TrySave(Game(9), Slot.ONE) && !SafeSave.IsEmpty(Slot.ONE), "a save over slot 1 is refused, and it doesn't count as empty");
            Check(SaveTrouble.reason == SaveTrouble.FileText, "and the reason is that a file can't be opened");
            Check(!SafeSave.Recover(), "nothing to show yet");
        }
        finally { File.SetUnixFileMode(path, open); }
        Check(before.AsSpan().SequenceEqual(Bytes()), "every file is as it was");
        Check(SafeSave.Recover() && Cards() == "1 2 -", $"opened again: both games are back without a new title ({Cards()})");
        Check(!SafeSave.Recover(), "and it is over");
        Check(SaveFlow.TrySave(Game(9), Slot.ONE) && Cards() == "9 2 -", "slot 1 saves again");
    }

    /// Nobody needs slot 1's backup: its game comes back without it.
    void BackupClosed()
    {
        Profile("backup-closed");
        SaveFlow.TrySave(Game(3), Slot.ONE);
        var path = Path.Combine(folder, "saveDataONE");
        File.SetUnixFileMode(path + ".bak", UnixFileMode.None);
        File.SetUnixFileMode(path, UnixFileMode.None);
        Title();
        Check(Cards() == "x 2 -" && !SafeSave.Recover(), "slot 1 and its backup can't be opened");
        File.SetUnixFileMode(path, Open);
        Check(SafeSave.Recover() && Cards() == "3 2 -", $"slot 1 opens again, its backup doesn't: the game is back ({Cards()})");
    }

    /// Locked in Finder (Get Info), or read-only in Windows' Properties: it opens, but can't be replaced.
    void Locked(string name)
    {
        Profile("locked-" + name);
        SaveFlow.TrySave(Game(3), Slot.ONE);
        var before = Bytes();
        var path = Path.Combine(folder, name);
        Lock(path, true);
        try
        {
            Title();
            Check(Cards() == "3 2 -", $"{name} is locked: the games load");
            // Windows replaces a backup that is read-only: an older build's copy may have made it so.
            if (!OperatingSystem.IsWindows() || !name.EndsWith(".bak"))
            {
                Check(!SaveFlow.TrySave(Game(9), Slot.ONE) && !SaveFlow.TrySave(Game(9), Slot.ONE), "a save over slot 1 is refused");
                Check(SaveTrouble.reason == SaveTrouble.FileText, "and the reason is the file, not the folder");
                Check(before.AsSpan().SequenceEqual(Bytes()), "every file is as it was, and none is left over");
            }
            if (name.StartsWith("saveData")) Check(SaveFlow.TrySave(Game(4), Slot.TWO), "slot 2 saves");
        }
        finally { Lock(path, false); }
        foreach (var slot in Slots) Check(SaveFlow.TrySave(Game(5), slot), $"unlocked: slot {slot} saves");
        Check(Cards() == "5 5 5", "and holds the new game");

        // What an older build left behind: a locked copy of the locked file.
        if (!OperatingSystem.IsMacOS() || name.EndsWith(".bak")) return;
        File.WriteAllText(path + ".bak.tmp", "");
        Lock(path + ".bak.tmp", true);
        try { Check(SaveFlow.TrySave(Game(6), Slot.ONE) && Cards() == "6 5 5", "a locked leftover of an older build doesn't stop a save"); }
        finally { Lock(path + ".bak.tmp", false); }
    }

    /// Windows: another program reads the file. The game can read it too, but can't replace it.
    void Held(string name)
    {
        Profile("held-" + name);
        SaveFlow.TrySave(Game(3), Slot.ONE);
        using (new FileStream(Path.Combine(folder, name), FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite))
        {
            Title();
            Check(Cards() == "3 2 -", $"another program reads {name}: the games load");
            Check(!SaveFlow.TrySave(Game(9), Slot.ONE), "a save over slot 1 fails");
            Check(SaveTrouble.reason == SaveTrouble.FileText, "and the reason is the file, not the folder");
        }
        Title();
        Check(Cards() == "3 2 -", $"let go: the old game is still there ({Cards()})");
        Check(SaveFlow.TrySave(Game(9), Slot.ONE) && Cards() == "9 2 -", "and slot 1 saves again");
    }

    /// The same on every system: a folder in the backup's place stands in for the file that can't be replaced.
    void NotReplaced()
    {
        Profile("not-replaced");
        var backup = Path.Combine(folder, "saveDataONE.bak");
        File.Delete(backup);
        Directory.CreateDirectory(backup);
        Check(!SaveFlow.TrySave(Game(9), Slot.ONE) && Cards() == "1 2 -", "slot 1's backup can't be replaced: the save fails, and the old game is still there");
        Check(SaveTrouble.reason == SaveTrouble.FileText, "and the reason is a file, not the folder, which takes new files");
        SaveFlow.Saved(Slot.ONE);
        Check(!SaveFlow.AutosaveOnArrival(Game(9)) && SaveFlow.AutosaveFailed && SaveTrouble.reason == SaveTrouble.FileText, "autosave says the same");
        Directory.Delete(backup);
        Check(SaveFlow.AutosaveOnArrival(Game(9)) && !SaveFlow.AutosaveFailed && Cards() == "9 2 -", "out of the way: the next arrival saves");
        Check(Directory.GetFiles(folder, "*.tmp").Length == 0, "and nothing is left over");
    }

    static void Lock(string path, bool on)
    {
        if (OperatingSystem.IsWindows()) File.SetAttributes(path, on ? FileAttributes.ReadOnly : FileAttributes.Normal);
        else System.Diagnostics.Process.Start("/usr/bin/chflags", new[] { on ? "uchg" : "nouchg", path }).WaitForExit();
    }

    void OpensDamaged()
    {
        Profile("damaged");
        var path = Path.Combine(folder, "saveDataONE");
        File.SetUnixFileMode(path, UnixFileMode.None);
        Title();
        File.SetUnixFileMode(path, Open);
        var bytes = File.ReadAllBytes(path);
        bytes[8] ^= 0x40;
        File.WriteAllBytes(path, bytes);
        Check(SafeSave.Recover() && Cards() == "x 2 -", $"a file that opens again damaged isn't taken for the game ({Cards()})");
    }

    void ReadOnly()
    {
        Profile("read-only");
        var before = Bytes();
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Title();
            Check(Cards() == "1 2 -", "read-only folder: the games load");
            SaveFlow.Saved(Slot.ONE);
            Check(!SaveFlow.AutosaveOnArrival(Game(9)) && SaveFlow.AutosaveFailed && SaveTrouble.reason == SaveTrouble.FolderText, "autosave says the folder can't be written to");
            var system = new SystemSaveData { IsEula = true };
            SaveManager2.SystemSave(ref system);
            Check(before.AsSpan().SequenceEqual(Bytes()), "skipping the first tutorial goes on, and every file is as it was");
        }
        finally { File.SetUnixFileMode(folder, OpenFolder); }
        Check(SaveFlow.AutosaveOnArrival(Game(9)) && !SaveFlow.AutosaveFailed && Cards() == "9 2 -", "writable again: the next arrival saves");
    }

    void Vanished()
    {
        Profile("vanished");
        GS.Set("language", "french");
        SaveFlow.Saved(Slot.ONE);
        Directory.Delete(root, true);
        Check(SaveFlow.AutosaveOnArrival(Game(9)) && Cards() == "9 - -", "the whole folder goes away while playing: the game played is saved anew");
        SaveFlow.Saved(Slot.ONE);
        var text = File.ReadAllText(Path.Combine(root, "settings.json"));
        Check(text.Contains("french") && text.Contains("autosave") && text.Contains("lastSlot"), "and the settings are written back whole");
        Title();
        Check(Cards() == "9 - -", "the next launch has it");

        // Its drive is unplugged: the folder can't be made again until it is back.
        Directory.Delete(root, true);
        File.WriteAllText(root, "");
        Check(!SaveFlow.AutosaveOnArrival(Game(10)) && SaveTrouble.reason == SaveTrouble.FolderText, "it can't be made again: autosave says so, and the game goes on");
        SaveFlow.Saved(Slot.ONE);
        File.Delete(root);
        Check(SaveFlow.AutosaveOnArrival(Game(11)) && Cards() == "11 - -", "back again: the next arrival saves");
        SaveFlow.Saved(Slot.ONE);
        Check(File.ReadAllText(Path.Combine(root, "settings.json")).Contains("french"), "with the settings");
    }

    void Reasons()
    {
        Profile("reasons");
        int[] codes = OperatingSystem.IsWindows() ? new[] { unchecked((int)0x80070070), unchecked((int)0x80070027) } : new[] { 28 };
        foreach (int code in codes)
        {
            SaveTrouble.Failed(new IOException("", code), Slot.ONE);
            Check(SaveTrouble.reason == SaveTrouble.FullText, $"0x{code:X}: the disk is full");
        }
        SaveTrouble.Failed(new IOException("", 30), Slot.ONE);
        Check(SaveTrouble.reason == SaveTrouble.FolderText, "a read-only disk isn't a full one");
        Check(SaveTrouble.FirstSentence("Can't load {0}. It was reset.") == "Can't load {0}." && SaveTrouble.FirstSentence("{0}を。\n初期") == "{0}を。" && SaveTrouble.FirstSentence("No stop") == "No stop",
            "the first sentence of REROLL's dialog");
    }

    void Words()
    {
        var import = System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT")
            ?? Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../local/imported/cs"));
        var font = new FontFile();
        var path = Path.Combine(import, "resources.assets", "resources.assets.1175.ttf");
        if (font.LoadDynamicFont(path) != Error.Ok) throw new Exception($"can't load {path}");
        foreach (var (table, size, width) in SaveTrouble.PortText())
        {
            Check(table.Length == 6, $"six languages: {table[1]}");
            foreach (var line in table.SelectMany(text => text.Split('\n')))
            {
                var missing = line.Where(c => !char.IsWhiteSpace(c) && !font.HasChar(c)).ToArray();
                float used = font.GetStringSize(line, fontSize: size).X * 1.04f; // as in AutosaveContract
                Check(missing.Length == 0 && used <= width, $"{used:0} of {width:0}: {line}{new string(missing)}");
            }
        }
    }
}
