using System;
using System.IO;
using Godot;
using MyGame;

namespace KatamariReroll.Host;

/// Synthetic contract for crash-safe saves; run headless:
///   Godot --headless --audio-driver Dummy --path csgame res://Host/safe_save_contract.tscn
/// Drives REROLL's own SaveManager2 file functions in a temporary user folder
/// through interrupted saves, interrupted recovery and corrupted primaries.
public partial class SafeSaveContract : Node
{
    int checks;
    void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        checks++;
    }

    static uint Crc(byte[] bytes) => MyUtility.Crc32(bytes, 0, bytes.Length);

    public override void _Ready()
    {
        string root = Path.Combine(Path.GetTempPath(), "katamari-safe-save-" + Guid.NewGuid());
        string oldRoot = UnityEngine.Application.persistentDataPath;
        try
        {
            UnityEngine.Application.UserRoot = root;
            string folder = Path.Combine(root, "Saved", "SaveGames", Platform.StandaloneProfile.AccountId, "Save");
            Directory.CreateDirectory(folder);
            string slotPath = Path.Combine(folder, "saveDataTWO");
            string systemPath = Path.Combine(folder, "systemData");
            var random = new Random(7);
            byte[] older = new byte[SaveManager2.SAVE_DATA_SIZE], newer = new byte[SaveManager2.SAVE_DATA_SIZE];
            random.NextBytes(older);
            random.NextBytes(newer);

            // A consistent save: slot written, checksum recorded.
            SafeSave.Write(slotPath, older);
            var system = new SystemSaveData();
            system.SetData("crcSlot2", Crc(older).ToString());
            SafeSave.Write(systemPath, system.GetBytes());
            Check(!File.Exists(slotPath + ".tmp"), "no temporary file left behind");
            Check(SaveManager2.LoadBytes(out var loaded, SaveManager2.Slot.TWO) && Crc(loaded) == Crc(older), "slot reads back");

            // REROLL's Save order: the new checksum first...
            system.SetData("crcSlot2", Crc(newer).ToString());
            SafeSave.Write(systemPath, system.GetBytes());
            Check(File.Exists(systemPath + ".bak"), "previous systemData kept as .bak");
            // ...then a crash before the slot file is written.
            var check = new SystemSaveData();
            SaveManager2.SystemLoad(ref check);
            Check(check.GetData("crcSlot2") != Crc(older).ToString(), "crash leaves a checksum mismatch REROLL would wipe");

            // A second interruption after publishing the repair's temp file.
            var validMetadata = File.ReadAllBytes(systemPath + ".bak");
            var mismatchedMetadata = File.ReadAllBytes(systemPath);
            File.WriteAllBytes(systemPath + ".repair.tmp", validMetadata);
            SafeSave.Repair();
            check = new SystemSaveData();
            SaveManager2.SystemLoad(ref check);
            Check(check.GetData("crcSlot2") == Crc(older).ToString(), "repair matches the checksum to the intact previous save");
            Check(File.ReadAllBytes(systemPath + ".bak").AsSpan().SequenceEqual(validMetadata),
                "repair keeps the only authenticating backup through metadata publication");

            // A profile interrupted by the old writer has no committed copy
            // of the repaired checksum. Its temp can still authenticate the slot.
            File.WriteAllBytes(systemPath, mismatchedMetadata);
            File.WriteAllBytes(systemPath + ".bak", mismatchedMetadata);
            File.WriteAllBytes(systemPath + ".tmp", validMetadata);
            SafeSave.Repair();
            SaveManager2.SystemLoad(ref check);
            Check(check.GetData("crcSlot2") == Crc(older).ToString(), "recovers a profile interrupted by the old repair");
            Check(File.ReadAllBytes(systemPath + ".tmp").AsSpan().SequenceEqual(validMetadata),
                "keeps the legacy recovery source through metadata publication");

            // A completed save of the new data: both files new and consistent.
            system.SetData("crcSlot2", Crc(newer).ToString());
            SafeSave.Write(systemPath, system.GetBytes());
            SafeSave.Write(slotPath, newer);
            Check(File.Exists(slotPath + ".bak") && Crc(File.ReadAllBytes(slotPath + ".bak")) == Crc(older), "previous slot kept as .bak");
            SafeSave.Repair();
            check = new SystemSaveData();
            SaveManager2.SystemLoad(ref check);
            Check(check.GetData("crcSlot2") == Crc(newer).ToString(), "repair leaves a consistent save alone");

            // Repeated failure before slot staging completes leaves both
            // generations of slot and metadata byte for byte unchanged.
            var pairPaths = new[] { slotPath, slotPath + ".bak", systemPath, systemPath + ".bak" };
            var pairBytes = Array.ConvertAll(pairPaths, File.ReadAllBytes);
            Directory.CreateDirectory(slotPath + ".tmp");
            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool failed = false;
                try { SafeSave.WriteSlot(SaveManager2.Slot.TWO, older); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed = true; }
                Check(failed, "blocked slot staging reports a write failure");
                for (int i = 0; i < pairPaths.Length; i++)
                    Check(File.ReadAllBytes(pairPaths[i]).AsSpan().SequenceEqual(pairBytes[i]), $"failed attempt preserves {pairPaths[i]}");
            }
            Directory.Delete(slotPath + ".tmp");

            // Restore a backup authenticated by the current checksum.
            File.Copy(slotPath, slotPath + ".bak", overwrite: true);
            var damaged = (byte[])newer.Clone();
            damaged[^1] ^= 0x80;
            File.WriteAllBytes(slotPath, damaged);
            Directory.CreateDirectory(slotPath + ".repair.tmp");
            Check(!SafeSave.TryRepair(), "blocked recovery reports a write failure");
            Check(File.ReadAllBytes(slotPath + ".bak").AsSpan().SequenceEqual(newer), "blocked recovery keeps the verified backup");
            Directory.Delete(slotPath + ".repair.tmp");
            SafeSave.Repair();
            Check(File.ReadAllBytes(slotPath).AsSpan().SequenceEqual(newer), "restored the intact slot backup");
            Check(File.ReadAllBytes(slotPath + ".bak").AsSpan().SequenceEqual(newer), "preserved the intact slot backup");

            // The backup can also match the older generation of metadata.
            File.WriteAllBytes(systemPath + ".bak", validMetadata);
            File.WriteAllBytes(slotPath + ".bak", older);
            File.WriteAllBytes(slotPath, damaged);
            SafeSave.Repair();
            Check(File.ReadAllBytes(slotPath).AsSpan().SequenceEqual(older), "restored the slot backup from the previous generation");
            SaveManager2.SystemLoad(ref check);
            Check(check.GetData("crcSlot2") == Crc(older).ToString(), "published the matching checksum after restoring the slot");

            // Genuine damage: no backup matches, so the slot stays mismatched
            // and REROLL's own damaged-save handling applies.
            File.Delete(systemPath + ".bak");
            system.SetData("crcSlot2", "1");
            SafeSave.Write(systemPath, system.GetBytes());
            File.Delete(systemPath + ".bak");
            SafeSave.Repair();
            check = new SystemSaveData();
            SaveManager2.SystemLoad(ref check);
            Check(check.GetData("crcSlot2") == "1", "unrelated damage is not papered over");

            // Slot TWO saved twice, then slot ONE: neither metadata file still has
            // slot TWO's first checksum as its current one, but its backup is good.
            SafeSave.WriteSlot(SaveManager2.Slot.TWO, older);
            SafeSave.WriteSlot(SaveManager2.Slot.TWO, newer);
            SafeSave.WriteSlot(SaveManager2.Slot.ONE, older);
            SafeSave.WriteSystem(new SystemSaveData());
            File.WriteAllBytes(slotPath, damaged);
            SafeSave.Repair();
            Check(File.ReadAllBytes(slotPath).AsSpan().SequenceEqual(older), "restored a backup older than both metadata files' current checksums");

            // A damaged slot that replaced a backup is not taken for a good one.
            File.WriteAllBytes(slotPath, damaged);
            File.WriteAllBytes(slotPath + ".bak", damaged);
            SafeSave.Repair();
            SaveManager2.SystemLoad(ref check);
            Check(check.GetData("crcSlot2") != Crc(damaged).ToString(), "a damaged backup is not restored");

            // No readable systemData: the slots that load keep their data, and
            // unreadable metadata is reported rather than thrown.
            var game = new SaveManager2.SaveData();
            game.Init();
            SaveManager2.Save(new GlobalWork
            {
                siMission = game.siMission, siGame = game.siGame, isVibration = game.isVibration, moveType = game.s32MoveType,
                bgmVolume = game.bgmVolume, seVolume = game.seVolume,
            }, SaveManager2.Slot.TWO);
            var whole = File.ReadAllBytes(slotPath);
            foreach (var bytes in new[] { null, Array.Empty<byte>(), new byte[200], System.Text.Encoding.UTF8.GetBytes(Crypt.Encrypt("{}")) })
            {
                File.WriteAllBytes(slotPath, whole);
                File.Delete(systemPath + ".bak");
                if (bytes == null) File.Delete(systemPath); else File.WriteAllBytes(systemPath, bytes);
                if (bytes != null) Check(!SaveManager2.SystemLoad(ref check), $"{bytes.Length} bytes that aren't a system save are refused");
                SafeSave.Repair();
                check = new SystemSaveData();
                Check(SaveManager2.SystemLoad(ref check) && check.GetData("crcSlot2") == Crc(whole).ToString(), "rebuilt the system data from the slot");
            }

            GD.Print($"safe-save-contract: PASS {checks}");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PrintErr(e); GetTree().Quit(1); }
        finally
        {
            UnityEngine.Application.UserRoot = oldRoot;
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }
}
