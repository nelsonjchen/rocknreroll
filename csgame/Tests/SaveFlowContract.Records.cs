using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using KatamariReroll.Host;
using GS = KatamariReroll.Platform.GameSettings;
using Slot = SaveManager2.Slot;

namespace KatamariReroll.Tests;

/// What systemData records of a slot once it was repaired, or came from a PC: the date of its save and its backup.
public partial class SaveFlowContract
{
    static readonly string[] rerollKeys = { "eula", "crcSlot1", "crcSlot2", "crcSlot3", "version_day" };

    /// A systemData without the port's own keys, as REROLL writes it.
    static byte[] AsReroll(byte[] system)
    {
        var (written, plain) = (new SystemSaveData(), new SystemSaveData());
        SafeSave.Parse(written, system);
        foreach (var key in rerollKeys) plain.SetData(key, written.GetData(key));
        return plain.GetBytes();
    }

    static byte[] Flipped(byte[] save) { var changed = (byte[])save.Clone(); changed[1_000_000] ^= 0x40; return changed; }
    static bool Holds(int slot, byte[] save) => File.Exists(SlotPath(slot)) && File.ReadAllBytes(SlotPath(slot)).AsSpan().SequenceEqual(save);
    static string Recorded(string key) { var system = new SystemSaveData(); return SafeSave.Parse(system, File.ReadAllBytes(SystemPath)) ? system.GetData(key) : null; }
    static void Garbage(string path) { var bytes = new byte[400]; new Random(5).NextBytes(bytes); File.WriteAllBytes(path, bytes); }

    void Records()
    {
        Fresh("records-pc");
        SaveFlow.TrySave(Game(40), Slot.ONE);
        SaveFlow.TrySave(Game(50), Slot.TWO);
        var (pcOne, pcTwo, pcSystem) = (File.ReadAllBytes(SlotPath(0)), File.ReadAllBytes(SlotPath(1)), AsReroll(File.ReadAllBytes(SystemPath)));
        // OnDay needs slot 3's place.
        var (older, newer, newest) = (OnDay(pcTwo, "2030/01/01"), OnDay(pcTwo, "2031/01/02"), OnDay(pcTwo, "2032/01/02"));
        BackupStaysKnown(pcTwo, pcSystem);
        WholeFolder(pcOne, pcTwo, new[] { newer, newest }, pcSystem);
        LaterSlotHeld(older, pcSystem);
        OverTheirOwn(pcOne, pcTwo, newer, newest, pcSystem);
        RenamedBackup();
        IntoAnEmptiedSlot(newer);
        SettingsAfterAnAutosave();
    }

    /// systemData was repaired once. The slot's backup is still known for its own, however long ago that was (DOOR68).
    void BackupStaysKnown(byte[] pcTwo, byte[] pcSystem)
    {
        var routes = new (string Name, int Backup, Action Repaired)[]
        {
            ("a PC's systemData over the port's, slot 3 saved last", 1, () =>
            {
                SaveFlow.TrySave(Game(1), Slot.ONE); SaveFlow.TrySave(Game(2), Slot.ONE); SaveFlow.TrySave(Game(9), Slot.THREE);
                File.WriteAllBytes(SlotPath(1), pcTwo); File.WriteAllBytes(SystemPath, pcSystem);
            }),
            ("the same, slot 1 saved last and slot 3 after the repair", 1, () =>
            {
                SaveFlow.TrySave(Game(1), Slot.ONE); SaveFlow.TrySave(Game(2), Slot.ONE);
                File.WriteAllBytes(SlotPath(1), pcTwo); File.WriteAllBytes(SystemPath, pcSystem);
                Title(); SaveFlow.TrySave(Game(9), Slot.THREE);
            }),
            ("a PC's systemData that has the port's own save", 1, () =>
            {
                SaveFlow.TrySave(Game(1), Slot.ONE); SaveFlow.TrySave(Game(2), Slot.ONE); SaveFlow.TrySave(Game(9), Slot.THREE);
                File.WriteAllBytes(SystemPath, AsReroll(File.ReadAllBytes(SystemPath)));
                Title(); SaveFlow.TrySave(Game(9), Slot.THREE);
            }),
            ("the same, slot 1 saved last", 1, () =>
            {
                SaveFlow.TrySave(Game(9), Slot.THREE); SaveFlow.TrySave(Game(1), Slot.ONE); SaveFlow.TrySave(Game(2), Slot.ONE);
                File.WriteAllBytes(SystemPath, AsReroll(File.ReadAllBytes(SystemPath)));
                Title(); SaveFlow.TrySave(Game(9), Slot.THREE);
            }),
            ("systemData damaged, slot 3 saved after the repair", 2, () =>
            {
                for (int progress = 1; progress <= 3; progress++) SaveFlow.TrySave(Game(progress), Slot.ONE);
                Garbage(SystemPath); Title(); SaveFlow.TrySave(Game(9), Slot.THREE);
            }),
            ("systemData and its backup damaged", 2, () =>
            {
                for (int progress = 1; progress <= 3; progress++) SaveFlow.TrySave(Game(progress), Slot.ONE);
                Garbage(SystemPath); Garbage(SystemPath + ".bak");
            }),
            ("the same, slot 3 saved after the repair", 2, () =>
            {
                for (int progress = 1; progress <= 3; progress++) SaveFlow.TrySave(Game(progress), Slot.ONE);
                Garbage(SystemPath); Garbage(SystemPath + ".bak"); Title(); SaveFlow.TrySave(Game(9), Slot.THREE);
            }),
        };
        foreach (var (name, backup, repaired) in routes)
            foreach (bool damaged in new[] { true, false })
            {
                Fresh($"known-{checks}");
                repaired();
                int resets = Title().Count;
                Check(resets == 0 && Read(0) == backup + 1, $"{name}: slot 1 keeps its newest save ({Read(0)}, {resets} reset)");
                if (damaged) File.WriteAllBytes(SlotPath(0), Flipped(File.ReadAllBytes(SlotPath(0)))); else File.Delete(SlotPath(0));
                resets = Title().Count;
                Check(resets == 0 && Read(0) == backup, $"  {(damaged ? "damaged" : "its file removed")} later: its backup comes back ({Read(0)?.ToString() ?? "nothing"}, {resets} reset)");
            }

        // A backup that doesn't belong to the save: a slot was reset, its .bak is the damaged file.
        Fresh("known-reset");
        SaveFlow.TrySave(Game(1), Slot.ONE);
        var flipped = Flipped(File.ReadAllBytes(SlotPath(0)));
        File.WriteAllBytes(SlotPath(0), flipped);
        Check(Title().Count == 1 && File.ReadAllBytes(SlotPath(0) + ".bak").AsSpan().SequenceEqual(flipped), "a damaged save without a backup: the slot is reset, and .bak has the damaged file");
        SaveFlow.TrySave(Game(9), Slot.THREE);
        Title();
        File.Delete(SlotPath(0));
        Title();
        Check(Read(0) == null, "that one doesn't come back as a save");
    }

    /// The PC's whole folder was copied in, and later newer saves of single slots (DOOR33).
    void WholeFolder(byte[] pcOne, byte[] pcTwo, byte[][] newer, byte[] pcSystem)
    {
        foreach (var between in new[] { "nothing", "a save to slot 1", "a PC's again over the port's own" })
        {
            Fresh("folder-" + checks);
            if (between.StartsWith("a PC")) { SaveFlow.TrySave(Game(1), Slot.THREE); SaveFlow.TrySave(Game(2), Slot.THREE); }
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(SlotPath(0), pcOne);
            File.WriteAllBytes(SlotPath(1), pcTwo);
            File.WriteAllBytes(SystemPath, pcSystem);
            int resets = Title().Count;
            Check(resets == 0 && Read(0) == 40 && Read(1) == 50, $"a PC's whole Save folder loads ({Read(0)} {Read(1)}, {resets} reset)");
            if (between.StartsWith("a save")) SaveFlow.TrySave(Game(1), Slot.ONE);
            for (int time = 1; time <= 2; time++)
            {
                var next = newer[time - 1];
                File.WriteAllBytes(SlotPath(1), next);
                resets = Title().Count;
                Check(resets == 0 && Holds(1, next) && Kept(next) == 0, $"  after {between}, newer slot 2 number {time} copied over loads too ({Read(1)?.ToString() ?? "nothing"}, {resets} reset)");
            }
            var accepted = File.Exists(SlotPath(1)) ? File.ReadAllBytes(SlotPath(1)) : null;
            File.WriteAllBytes(SlotPath(1), Flipped(accepted));
            resets = Title().Count;
            Check(resets == 1 && Read(1) == null && Kept(Flipped(accepted)) == 1, $"  the last one with one bit wrong is damaged ({resets} reset)");
        }

        // systemData can't be written now (the player locked it, or its place is taken): the slots load as before.
        Fresh("folder-locked");
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(SlotPath(0), pcOne);
        File.WriteAllBytes(SlotPath(1), pcTwo);
        File.WriteAllBytes(SystemPath, pcSystem);
        Directory.CreateDirectory(SystemPath + ".repair.tmp");
        bool repaired = SafeSave.TryRepair();
        Check(repaired && Title().Count == 0 && Read(0) == 40 && Read(1) == 50 && !SafeSave.IsUnavailable(Slot.ONE), $"a PC's folder whose systemData can't be written: both slots load ({Read(0)} {Read(1)})");
        Check(File.ReadAllBytes(SystemPath).AsSpan().SequenceEqual(pcSystem), "and it stays as it was");
    }

    /// Beside a PC's systemData, slot 1 is settled and a later slot can't be opened yet: nothing the repair notes of
    /// slot 1 makes the PC's word on that slot the port's.
    void LaterSlotHeld(byte[] pcOne, byte[] pcSystem)
    {
        foreach (var held in new[] { "the slot", "its backup", "systemData's backup" })
            for (int saves = 1; saves <= 2; saves++)
            {
                Fresh("later-held-" + checks);
                SaveFlow.TrySave(Game(9), Slot.THREE);
                for (int progress = 1; progress <= saves; progress++) SaveFlow.TrySave(Game(progress), Slot.TWO);
                SaveFlow.TrySave(Game(8), Slot.THREE);
                var system = new SystemSaveData();
                SafeSave.Parse(system, pcSystem);
                system.SetData("crcSlot1", MyGame.MyUtility.Crc32(pcOne, 0, pcOne.Length).ToString());
                File.WriteAllBytes(SlotPath(0), pcOne);
                File.WriteAllBytes(SystemPath, system.GetBytes());
                var shut = held == "the slot" ? SlotPath(1) : held == "its backup" ? SlotPath(1) + ".bak" : SystemPath + ".bak";
                int resets;
                if (!File.Exists(shut)) continue;
                using (new Unavailable(shut)) resets = Title().Count;
                resets += Title().Count;
                Check(resets == 0 && Holds(0, pcOne) && Read(1) == saves && Read(2) == 8, $"{held} held at first, slot 2 saved {saves} times, beside a PC's systemData and slot 1: all keep their newest ({Read(0)} {Read(1)} {Read(2)}, {resets} reset)");
                if (saves == 1) continue;
                File.WriteAllBytes(SlotPath(1), Flipped(File.ReadAllBytes(SlotPath(1))));
                resets = Title().Count;
                Check(resets == 0 && Read(1) == 1, $"  and slot 2 damaged after that comes back from its backup ({Read(1)}, {resets} reset)");
            }

        // Every slot is the PC's own, and only systemData's backup is held: the port's word in it isn't lost for that.
        Fresh("later-held-vouched");
        SaveFlow.TrySave(Game(1), Slot.ONE); SaveFlow.TrySave(Game(2), Slot.ONE); SaveFlow.TrySave(Game(9), Slot.THREE);
        File.WriteAllBytes(SystemPath, AsReroll(File.ReadAllBytes(SystemPath)));
        using (new Unavailable(SystemPath + ".bak")) Title();
        File.WriteAllBytes(SlotPath(0), Flipped(File.ReadAllBytes(SlotPath(0))));
        Check(Title().Count == 0 && Read(0) == 1, $"systemData's backup held while every slot matches: the backup of slot 1 is still known ({Read(0)?.ToString() ?? "nothing"})");
        Fresh("later-held-own-backup");
        SaveFlow.TrySave(Game(9), Slot.THREE); SaveFlow.TrySave(Game(1), Slot.ONE); SaveFlow.TrySave(Game(2), Slot.ONE);
        File.WriteAllBytes(SystemPath, AsReroll(File.ReadAllBytes(SystemPath)));
        using (new Unavailable(SlotPath(0) + ".bak")) Check(Title().Count == 0 && Read(0) == 2 && !SafeSave.IsUnavailable(Slot.ONE), "slot 1's backup held while every slot matches: slot 1 loads");
        Title();
        SaveFlow.TrySave(Game(9), Slot.THREE);
        File.WriteAllBytes(SlotPath(0), Flipped(File.ReadAllBytes(SlotPath(0))));
        Check(Title().Count == 0 && Read(0) == 1, $"  and that backup is known once it opens ({Read(0)?.ToString() ?? "nothing"})");
    }

    /// The port had saved to slot 2 itself before the PC's save came into it: its backup is an older game of the port's.
    /// A newer PC save copied over later is one more save from there, and a damaged one still leads back to that backup.
    void OverTheirOwn(byte[] pcOne, byte[] pcTwo, byte[] newer, byte[] newest, byte[] pcSystem)
    {
        foreach (var way in new[] { "slot 2 saved last", "slot 3 saved last", "no systemData" })
            foreach (bool between in new[] { false, true })
            {
                Fresh("over-own-" + checks);
                for (int progress = 1; progress <= 3; progress++) SaveFlow.TrySave(Game(progress), Slot.TWO);
                if (way.StartsWith("slot 3")) SaveFlow.TrySave(Game(9), Slot.THREE);
                File.WriteAllBytes(SlotPath(0), pcOne);
                File.WriteAllBytes(SlotPath(1), pcTwo);
                if (way == "no systemData") { File.Delete(SystemPath); File.Delete(SystemPath + ".bak"); }
                else File.WriteAllBytes(SystemPath, pcSystem);
                int resets = Title().Count;
                Check(resets == 0 && Read(0) == 40 && Read(1) == 50, $"{way}: a PC's saves over slot 2 of the port's load ({Read(0)} {Read(1)}, {resets} reset)");
                if (between)
                {
                    var system = new SystemSaveData();
                    SaveManager2.SystemLoad(ref system);
                    SaveManager2.SystemSave(ref system); // as the first tutorial does
                    SaveFlow.TrySave(Game(8), Slot.THREE);
                }
                foreach (var next in new[] { newer, newest })
                {
                    File.WriteAllBytes(SlotPath(1), next);
                    resets = Title().Count;
                    Check(resets == 0 && Holds(1, next) && Kept(next) == 0, $"  {(between ? "slot 3 saved since: " : "")}a newer one copied over it loads too ({Read(1)?.ToString() ?? "nothing"}, {resets} reset)");
                }
                File.WriteAllBytes(SlotPath(1), Flipped(newest));
                resets = Title().Count;
                Check(resets == 0 && Read(1) == 2 && Kept(Flipped(newest)) == 1, $"  that one damaged: the backup beside it comes back, and the file is kept ({Read(1)?.ToString() ?? "nothing"}, {resets} reset)");
                SaveFlow.TrySave(Game(60), Slot.TWO);
                SaveFlow.TrySave(Game(61), Slot.TWO);
                File.WriteAllBytes(SlotPath(1), newer);
                resets = Title().Count;
                Check(resets == 0 && Read(1) == 60 && Kept(newer) == 1, $"  once the port saved there again, its backup comes back and the file is kept ({Read(1)?.ToString() ?? "nothing"}, {resets} reset)");
            }
    }

    /// The backup renamed to be the slot's file, saved in the same minute as the save after it (DOOR69).
    void RenamedBackup()
    {
        foreach (bool flipped in new[] { false, true })
        {
            Fresh("renamed-" + flipped);
            // Both saves in one clock minute.
            while (DateTime.Now.Second > 55) System.Threading.Thread.Sleep(500);
            SaveFlow.TrySave(Game(1), Slot.ONE);
            SaveFlow.TrySave(Game(2), Slot.ONE);
            SaveFlow.TrySave(Game(9), Slot.TWO);
            File.Move(SlotPath(0) + ".bak", SlotPath(0), true);
            if (flipped) File.WriteAllBytes(SlotPath(0), Flipped(File.ReadAllBytes(SlotPath(0))));
            int resets = Title().Count;
            if (flipped) Check(resets == 1 && Read(0) == null, $"the same with one bit wrong is damaged ({resets} reset)");
            else Check(resets == 0 && Read(0) == 1 && Title().Count == 0 && Read(0) == 1, $"slot 1's backup renamed to be its file loads ({Read(0)?.ToString() ?? "nothing"}, {resets} reset)");
        }
        // Copied, not renamed, or changed places: as before, the save systemData names comes back and the other is kept.
        Fresh("swapped");
        SaveFlow.TrySave(Game(1), Slot.ONE); SaveFlow.TrySave(Game(2), Slot.ONE); SaveFlow.TrySave(Game(9), Slot.TWO);
        var (main, backup) = (File.ReadAllBytes(SlotPath(0)), File.ReadAllBytes(SlotPath(0) + ".bak"));
        File.WriteAllBytes(SlotPath(0), backup);
        File.WriteAllBytes(SlotPath(0) + ".bak", main);
        Check(Title().Count == 0 && Read(0) == 2 && Kept(backup) == 1, $"the two files changed places: the newest is loaded, and the other kept ({Read(0)})");
    }

    /// The setup help says how to empty a slot, and that a REROLL save can go into it then (DOOR47).
    void IntoAnEmptiedSlot(byte[] pcSave)
    {
        foreach (bool startedEmpty in new[] { false, true })
            foreach (bool another in new[] { false, true })
            {
                Fresh("emptied-pc-" + checks);
                for (int progress = 1; progress <= 3; progress++) SaveFlow.TrySave(Game(progress), Slot.TWO);
                if (another) SaveFlow.TrySave(Game(9), Slot.ONE);
                Title();
                foreach (var end in new[] { "", ".bak" }) File.Delete(SlotPath(1) + end);
                if (startedEmpty) Title();
                File.WriteAllBytes(SlotPath(1), pcSave);
                int resets = Title().Count;
                Check(resets == 0 && Holds(1, pcSave) && Directory.GetFiles(Folder, "*.kept-*").Length == 0,
                    $"a PC save copied into slot 2, emptied{(startedEmpty ? ", started once" : "")}{(another ? ", slot 1 saved last" : "")}: it loads ({Read(1)?.ToString() ?? "nothing"}, {resets} reset)");
            }
    }

    /// settings.json refused the slot that was loaded, and there is room again when the autosave works (DOOR67).
    void SettingsAfterAnAutosave()
    {
        foreach (bool onArrival in new[] { true, false })
        {
            Fresh("settings-room-" + onArrival);
            var settings = Path.Combine(UnityEngine.Application.UserRoot, "settings.json");
            File.WriteAllText(settings, "{\"autosave\": true, \"lastSlot\": 0}");
            SaveFlow.TitleOpened();
            var game = Game(3);
            SaveFlow.TrySave(game, Slot.TWO);
            Directory.CreateDirectory(settings + ".tmp");
            SaveFlow.Saved(Slot.TWO);
            GS.TrySet("smoothGlobe", false);
            Check(SaveFlow.CurrentSlot == 1 && File.ReadAllText(settings).Contains("\"lastSlot\": 0"), "settings.json refuses the slot that is played now");
            Directory.Delete(settings + ".tmp");
            game.siMission[1].u16ClearCount = 4;
            if (onArrival) SaveFlow.AutosaveOnArrival(game);
            else for (int i = 0; i < 3; i++) { SaveFlow.PlanetTick(false, 10 + 2 * i, game); SaveFlow.PlanetTick(true, 11 + 2 * i, game); SaveFlow.FinishWrite(wait: true); }
            var text = File.ReadAllText(settings);
            Check(Read(1) == 4 && text.Contains("\"lastSlot\": 1") && text.Contains("\"smoothGlobe\": false"), $"an autosave {(onArrival ? "on arrival" : "on the planet")} works again ({Read(1)}): settings.json has what it refused");
        }
        SaveFlow.TitleOpened();
        SaveFlow.PlanetTick(false, 100, null);
    }
}
