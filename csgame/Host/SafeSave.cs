using System;
using System.IO;
using MyGame;

namespace KatamariReroll.Host;

/// Crash-safe saves (always on, every preset; no setting).
///
/// REROLL writes the slot's checksum into systemData first and the slot file
/// second, each by truncating the file in place. A crash or power loss between
/// or during those writes leaves a checksum that doesn't match the slot, and
/// REROLL's title then reports the slot as damaged and wipes it.
///
/// - Write: every save file is written to a temporary file, flushed, and
///   renamed over the old one, so a file is always either the old or the new
///   version. The previous version is kept as `<name>.bak`.
/// - Repair: before Title2 validates the slots, check the primary and backup
///   slot bytes against both sets of recorded checksums. Keep the recovery
///   copies in place until the primary slot and its metadata agree.
///   systemData also records each backup's checksum (crcBackup1-3; REROLL
///   ignores keys it doesn't know), so a backup stays usable after other
///   slots were saved. If no systemData can be read at all, the checksums are
///   taken from the slots that hold a whole save (IsWhole), where REROLL would
///   reset all three.
/// - Keep: a whole save that nothing recorded (a file the player put back by
///   hand) is copied to `<name>.kept-<checksum>` before a backup or a reset
///   takes its place, and so is a save another copy of the game wrote to the
///   slot being played. The game never reads or removes those.
/// - Date: systemData also records the date in each slot's save (dateSlot1-3). A whole save with
///   another date is another save, not a damaged one: with no backup to restore it is taken. Also with one, while the
///   slot holds a save that didn't come from the port (broughtSlot1-3, its checksum): the backup is an older game's.
public static class SafeSave
{
    internal static readonly object gate = new();
    static string unavailableFolder;
    static int unavailableSlots;
    // A save file could not be opened (or repaired) since the last repair that finished.
    static bool trouble;
    static long nextRepair;

    public static void MarkAwaitingRepair(SaveManager2.Slot slot)
    {
        var folder = SaveFolder;
        if (unavailableFolder != folder)
        {
            unavailableFolder = folder;
            unavailableSlots = 0;
        }
        unavailableSlots |= 1 << (int)slot;
    }

    public static bool IsAwaitingRepair(SaveManager2.Slot slot) =>
        unavailableSlots != 0 && unavailableFolder == SaveFolder && (unavailableSlots & (1 << (int)slot)) != 0;

    /// The slot has a game that can't be read now, or may have one: its file can't be opened, or it waits for its repair.
    public static bool IsUnavailable(SaveManager2.Slot slot)
    {
        var path = SlotPath(slot);
        if (CantOpen(slot)) return trouble = true; // Recover looks at it again, also when it closed after the title's repair
        return IsAwaitingRepair(slot) && (File.Exists(path) || File.Exists(path + ".bak"));
    }

    /// Another program holds the slot's file, or its permissions are wrong.
    public static bool CantOpen(SaveManager2.Slot slot)
    {
        var path = SlotPath(slot);
        return !CanList(SaveFolder) || CantOpen(File.Exists(path) ? path : path + ".bak");
    }

    /// Finishes the repair once every save file can be opened again, or only backups that
    /// nothing needs stay closed. True when it did: the slots are to be read again.
    /// Cheap while a file stays closed, and when none was.
    public static bool Recover()
    {
        if (SaveFlow.StillWriting() || SaveFlow.Stuck) return false; // it has the lock: asked again later
        lock (gate)
        {
            if (!trouble || Environment.TickCount64 < nextRepair) return false;
            var folder = SaveFolder;
            if (!CanList(folder) || Array.Exists(SaveFiles, name => CantOpen(Path.Combine(folder, name)))) return false;
            try
            {
                if (Array.Find(RepairCore(folder, tries: 1), e => e != null) is { } blocked) throw blocked; // the picture doesn't wait: it is asked again
                // The title checks each slot against its checksum only once, before this.
                var system = ReadSystem(Path.Combine(folder, "systemData"));
                unavailableSlots = 0;
                for (var slot = SaveManager2.Slot.ONE; slot < SaveManager2.Slot.MAX; slot++)
                    if (File.Exists(SlotPath(slot)) && !Vouched(folder, system, slot)) MarkAwaitingRepair(slot);
                trouble = false;
                Godot.GD.Print("[safe-save] the save files can be opened again");
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                nextRepair = Environment.TickCount64 + 10_000; // it reads every slot
                return false;
            }
        }
    }

    /// The slot is damaged now too: every file that says so can be read, and it isn't the save they record. Any other
    /// slot the title took for damaged isn't emptied: it loads, or waits for its repair. Asked under the lock.
    internal static bool IsDamaged(SaveManager2.Slot slot)
    {
        try
        {
            var folder = SaveFolder;
            if (RepairCore(folder)[(int)slot] is { } blocked) throw blocked;
            // REROLL called slots damaged that were never used, when only systemData was.
            if (RerollFixes.On && !IsThere(SlotPath(slot)) && !IsThere(SlotPath(slot) + ".bak")) return false;
            var data = default(SaveManager2.SaveData);
            data.Init();
            if (!Vouched(folder, ReadSystem(Path.Combine(folder, "systemData")), slot)) return true;
            LoadSlot(ref data, slot, out bool unreadable);
            return unreadable;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AwaitRepair(slot);
            return false;
        }
    }

    /// Recover looks at it again.
    internal static void AwaitRepair(SaveManager2.Slot slot)
    {
        MarkAwaitingRepair(slot);
        trouble = true;
    }

    /// The file every save needs besides its slot's.
    internal static bool CantOpenSystem => CantOpen(Path.Combine(SaveFolder, "systemData")) || CantOpen(Path.Combine(SaveFolder, "systemData.bak"));

    static readonly string[] SaveFiles = { "systemData", "saveDataONE", "saveDataTWO", "saveDataTHREE" };

    static bool CantOpen(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            stream.ReadByte(); // a file kept online opens, and fails here
            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return LeadsNowhere(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    /// The path is, or goes through, a link to something that isn't there now (a drive that isn't connected). What
    /// it names isn't missing, and a save in its place would be another one.
    static bool LeadsNowhere(string path)
    {
        for (; !string.IsNullOrEmpty(path); path = Path.GetDirectoryName(path))
        {
            // Windows says yes for a folder's link (a junction) whose drive is away too; looking into it fails.
            if (Directory.Exists(path)) return new FileInfo(path).LinkTarget != null && !Listed(path);
            if (new FileInfo(path) is { LinkTarget: not null } link)
                try { return link.ResolveLinkTarget(returnFinalTarget: true) is { } target && !File.Exists(target.FullName); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; } // one that leads to itself
        }
        return false;
    }

    static bool Listed(string folder)
    {
        try { using var entries = Directory.EnumerateFileSystemEntries(folder).GetEnumerator(); entries.MoveNext(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// The slot's file, or systemData, is on a drive that isn't connected (LeadsNowhere).
    internal static bool IsAway(SaveManager2.Slot slot) => LeadsNowhere(SlotPath(slot)) || LeadsNowhere(Path.Combine(SaveFolder, "systemData"));

    /// The player locked a file that a save to this slot replaces.
    internal static bool IsLocked(SaveManager2.Slot slot) =>
        Array.Exists(new[] { SlotPath(slot), Path.Combine(SaveFolder, "systemData") }, path => Platform.FileRetry.IsLocked(path) || Platform.FileRetry.IsLocked(path + ".bak"));

    /// False for a folder whose permissions hide what is in it: every file looks missing.
    static bool CanList(string folder)
    {
        try
        {
            foreach (var _ in Directory.EnumerateFileSystemEntries(folder)) break;
            return true;
        }
        catch (DirectoryNotFoundException) { return !LeadsNowhere(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// Surely no game in this slot, so autosave may take it: it has neither a file
    /// nor a backup, or it holds "no data" (REROLL's title saves that over a damaged
    /// slot) with the checksum recorded for it. A slot that is damaged, awaits its
    /// repair or can't be opened may still hold a game, or have one in its backup.
    public static bool IsEmpty(SaveManager2.Slot slot)
    {
        SaveFlow.FinishWrite(wait: true); // not under the lock, which that write needs (TryRead)
        if (SaveFlow.Stuck) return false;
        lock (gate)
            try
            {
                if (IsAwaitingRepair(slot) || !CanList(SaveFolder)) return false;
                var path = Path.Combine(SaveFolder, "saveData" + slot);
                if (!IsThere(path)) return !IsThere(path + ".bak");
                if (SlotChecksum(path, out _) is not { } crc
                    || crc != ReadChecksum(ReadSystem(Path.Combine(SaveFolder, "systemData")), "crcSlot" + ((int)slot + 1))) return false;
                var data = default(SaveManager2.SaveData);
                data.Init();
                data.siGame.canLoadSaveData = -1; // stays when the slot wasn't read
                return !LoadSlot(ref data, slot, out _) && data.siGame.canLoadSaveData == 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    [ThreadStatic] static bool unwritten;
    [ThreadStatic] static byte[] kept;

    /// The bytes that `save` (SaveManager2.Save) would write to its slot.
    internal static byte[] Unwritten(Action save)
    {
        unwritten = true;
        try { save(); return kept; }
        finally { unwritten = false; kept = null; }
    }

    /// Per slot, the checksum of the save this game last loaded or wrote there.
    static readonly uint?[] seen = new uint?[(int)SaveManager2.Slot.MAX];
    static string seenFolder;

    static uint? Seen(string folder, SaveManager2.Slot slot) => seenFolder == folder ? seen[(int)slot] : null;

    static void Saw(string folder, SaveManager2.Slot slot, uint? checksum)
    {
        if (seenFolder != folder) Array.Clear(seen);
        seenFolder = folder;
        seen[(int)slot] = checksum;
    }

    /// The game being played is now the one in this slot (SaveFlow.Saved).
    internal static void Loaded(SaveManager2.Slot slot)
    {
        // A write that hangs has the lock: the game doesn't wait for it (SaveFlow.Stuck). What was seen before
        // stays, and is still this game's own: any other save found there later is kept.
        if (!System.Threading.Monitor.TryEnter(gate)) return;
        try
        {
            // A file that isn't the save systemData records wasn't the one loaded (SaveFlow.ReadAgain).
            var there = SlotChecksum(SlotPath(slot), out _);
            Saw(SaveFolder, slot, there == ReadChecksum(ReadSystem(Path.Combine(SaveFolder, "systemData")), "crcSlot" + ((int)slot + 1)) ? there : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Saw(SaveFolder, slot, null); }
        finally { System.Threading.Monitor.Exit(gate); }
    }

    public static void WriteSlot(SaveManager2.Slot slot, byte[] data) => WriteSlot(slot, data, null);

    /// The permit is used right before the slot's files change; when it was taken back they stay as they are.
    internal static void WriteSlot(SaveManager2.Slot slot, byte[] data, SaveFlow.Permit permit)
    {
        if (unwritten) { kept = data; return; }
        lock (gate)
        {
            if (permit is { Spent: true }) return;
            var folder = SaveFolder;
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "saveData" + slot);
            var systemPath = Path.Combine(folder, "systemData");
            var (slotFile, systemFile) = (Behind(path), Behind(systemPath));
            var stagedSlot = slotFile + ".tmp";
            var stagedSystem = systemFile + ".save.tmp";
            foreach (var target in new[] { path, systemPath })
            {
                Platform.FileRetry.RefuseLocked(target);
                UnlockBackup(target + ".bak");
                Platform.FileRetry.RefuseLocked(target + ".bak");
            }
            try
            {
                // A staging failure must leave both generations untouched.
                Stage(stagedSlot, data);
                // Another slot that can't be opened doesn't stop this one.
                if (RepairCore(folder)[(int)slot] is { } blocked) throw blocked;
                var system = ReadSystem(systemPath) ?? new SystemSaveData();
                int number = (int)slot + 1;
                // Another copy of the game (an older build, another computer on a shared folder) saved to
                // the slot being played since. The backup alone would lose that save at the next one.
                if ((int)slot == SaveFlow.CurrentSlot && ReadChecksum(system, "crcSlot" + number) is { } there
                    && there != Seen(folder, slot) && SlotChecksum(path, out var theirs) == there) Keep(path, theirs, there);
                // The slot being replaced becomes the backup.
                system.SetData("crcBackup" + number, system.GetData("crcSlot" + number) ?? string.Empty);
                uint checksum = MyUtility.Crc32(data, 0, data.Length);
                system.SetData("crcSlot" + number, checksum.ToString());
                if (IsWhole(data, out uint date)) RecordDate(system, number, checksum, date);
                Stage(stagedSystem, system.GetBytes());
                if (permit?.Use() == false) return;

                // Keep the committed pair available for RepairCore if the
                // process stops between the two final renames.
                RotateBackup(path);
                RotateBackup(systemPath);
                Replace(stagedSystem, systemFile);
                Replace(stagedSlot, slotFile);
                Saw(folder, slot, checksum);
                if (unavailableFolder == folder) unavailableSlots &= ~(1 << (int)slot);
            }
            finally
            {
                RemoveStage(stagedSlot);
                RemoveStage(stagedSystem);
            }
        }
    }

    /// SaveManager2.SystemSave. It holds the checksums, which every save writes anyway, and
    /// that the first tutorial was seen: a failed write is logged and the game goes on.
    public static void WriteSystem(SystemSaveData system)
    {
        SaveFlow.FinishWrite(wait: true);
        if (SaveFlow.Stuck) { Godot.GD.PushWarning("[safe-save] Could not write the system data: the disk did not answer."); return; }
        lock (gate)
            try
            {
                var folder = SaveFolder;
                Directory.CreateDirectory(folder);
                RepairCore(folder);
                var path = Path.Combine(folder, "systemData");
                var current = ReadSystem(path);
                if (current != null)
                    for (int number = 1; number <= (int)SaveManager2.Slot.MAX; number++)
                    {
                        var key = "crcSlot" + number;
                        system.SetData(key, current.GetData(key) ?? string.Empty);
                        foreach (var own in new[] { "crcBackup" + number, "dateSlot" + number, "broughtSlot" + number })
                            if (current.GetData(own) is { } value) system.SetData(own, value);
                    }
                Write(path, system.GetBytes());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Godot.GD.PushWarning("[safe-save] Could not write the system data. " + e.Message);
            }
    }

    /// The file itself, for one that the player keeps elsewhere through a link: a file renamed over the link would take
    /// its place, and the linked one stay old. Its backup stays in the save folder.
    static string Behind(string path) =>
        new FileInfo(path) is { LinkTarget: not null } link && link.ResolveLinkTarget(returnFinalTarget: true) is { } file ? file.FullName : path;

    /// Renames a finished file over the one it replaces.
    static void Replace(string staged, string path, int tries = Platform.FileRetry.Tries)
    {
        try { Platform.FileRetry.Move(staged, path, tries); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The new file was written beside it, so the folder takes files: this one is held.
            // Windows calls that "access denied" too, though the file opens for reading.
            if (File.Exists(staged)) e.Data[NotReplaced] = true;
            throw;
        }
    }

    const string NotReplaced = "KatamariReroll.NotReplaced";

    /// This save failed because a file could not be replaced: most likely another program has it open.
    internal static bool CouldNotReplace(Exception e) => e.Data.Contains(NotReplaced);

    public static void Write(string path, byte[] data)
    {
        Platform.FileRetry.RefuseLocked(path);
        var file = Behind(path);
        var temp = file + ".tmp";
        Stage(temp, data);
        RotateBackup(path);
        Replace(temp, file);
    }

    static void Stage(string path, byte[] data) => Staged(path, () =>
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        stream.Write(data, 0, data.Length);
        stream.Flush(flushToDisk: true);
    });

    // A full disk: the part that was written doesn't stay behind.
    static void Staged(string path, Action write)
    {
        try { write(); }
        catch { RemoveStage(path); throw; }
    }

    static void RotateBackup(string path)
    {
        if (!IsThere(path)) return;
        var backup = path + ".bak";
        var stagedBackup = StagedBackup(path);
        // Not File.Copy: it copies a lock too, and the locked copy would refuse every later save.
        Staged(stagedBackup, () => File.WriteAllBytes(stagedBackup, File.ReadAllBytes(path)));
        UnlockBackup(backup);
        Replace(stagedBackup, backup);
    }

    // Not `.bak.tmp`: older builds may have left a locked one.
    internal static string StagedBackup(string path) => path + ".bak.new.tmp";

    /// Older builds copied Windows' read-only attribute to the backup, where the player wouldn't look for it.
    static void UnlockBackup(string backup)
    {
        if (OperatingSystem.IsWindows() && Platform.FileRetry.IsLocked(backup)) File.SetAttributes(backup, FileAttributes.Normal);
    }

    static void RemoveStage(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static void PublishRepair(string path, byte[] data, int tries)
    {
        Platform.FileRetry.RefuseLocked(path);
        var file = Behind(path);
        var temp = file + ".repair.tmp";
        Stage(temp, data);
        Replace(temp, file, tries);
    }

    /// Copies a slot's bytes beside it, once. Published whole or not at all; throws when it
    /// can't be, and then the slot isn't replaced.
    static void Keep(string path, byte[] data, uint checksum, int tries = Platform.FileRetry.Tries)
    {
        var kept = $"{path}.kept-{checksum:X8}";
        if (File.Exists(kept)) return;
        var temp = path + ".kept.tmp";
        Stage(temp, data);
        Replace(temp, kept, tries);
        Godot.GD.Print($"[safe-save] kept a copy of an unknown save: {kept}");
    }

    internal static string SlotPath(SaveManager2.Slot slot) => Path.Combine(SaveFolder, "saveData" + slot);

    static string SaveFolder => PathOf("Save");

    /// The file SaveManager2 names, in the player's save folder.
    public static string PathOf(string name) => UnityEngine.Application.persistentDataPath.Replace("/LocalLow/", "/Local/")
        + "/Saved/SaveGames/" + Platform.StandaloneProfile.AccountId + "/" + name;

    public static void Repair() => TryRepair();

    /// Title2Manager: REROLL rewrites system data it can't read. Only once the
    /// repair finished: otherwise the backups may still recover it.
    public static void RewriteUnreadableSystem(bool repairFinished, ref SystemSaveData data)
    {
        if (StillRepaired(repairFinished)) SaveManager2.SystemSave(ref data);
    }

    /// Title2Manager, before its dialog about a slot that looked damaged: it still does. systemData may have been gone or half
    /// written for a moment (a sync program puts another copy in its place), and then every save looked damaged.
    public static bool SayDamaged(bool repairFinished, SaveManager2.Slot slot)
    {
        if (!repairFinished) { MarkAwaitingRepair(slot); return false; }
        lock (gate) return IsDamaged(slot);
    }

    /// Title2Manager, before it resets a slot: the repair finished, and every save file it read since could be read.
    public static bool StillRepaired(bool repairFinished) => repairFinished && !trouble;

    public static bool TryRepair()
    {
        if (SaveFlow.Stuck) { trouble = true; return false; } // the title goes on without; Recover finishes it
        lock (gate)
            try
            {
                // Another program (a virus scan) may hold a file for a moment.
                Platform.FileRetry.Run(() =>
                {
                    if (Array.Find(RepairCore(SaveFolder, tries: 1), e => e != null) is { } blocked) throw blocked;
                });
                unavailableSlots = 0;
                trouble = false;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                trouble = true;
                Godot.GD.PushWarning($"[safe-save] Repair could not finish. Check write access to the save directory. {e.Message}");
                return false;
            }
    }

    /// Per slot, why it could not be checked or repaired (its file can't be
    /// opened), or null. Such a slot keeps its file and its checksums, for the
    /// next repair, and the others go on. `tries`: for each file it replaces (FileRetry).
    static Exception[] RepairCore(string folder, int tries = Platform.FileRetry.Tries)
    {
        if (!CanList(folder)) throw new UnauthorizedAccessException($"The save folder can't be opened: {folder}");
        var blocked = new Exception[(int)SaveManager2.Slot.MAX];
        var systemPath = Path.Combine(folder, "systemData");
        var primary = ReadSystem(systemPath);
        // A backup that can't be opened isn't needed while systemData vouches for every slot. For any
        // other slot it may be the only proof, and the next save would replace it: nothing is written.
        SystemSaveData backup = null;
        bool unsure = false; // whether systemData is a PC's can't be told now (`foreign`): no key of the port goes into it
        try { backup = ReadSystem(systemPath + ".bak"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && primary != null && Vouched(folder, primary)) { unsure = true; }
        var system = primary ?? backup;
        if (system == null) { RebuildSystem(folder, systemPath, tries); return blocked; }

        // Older builds rotated the metadata backup before publishing a
        // repair. An interruption there left the checksum in the temp.
        var staged = ReadSystem(systemPath + ".tmp");
        bool changed = primary == null;
        // systemData came from a PC, over the port's own: the port never leaves its keys out again, and its backup has them.
        // What it says of a slot is about the PC's save. Asked before the repair adds a key.
        bool foreign = primary != null && !HasOwnKeys(primary) && HasOwnKeys(backup);
        // Written when it can be: what a later start may need, and no slot needs now.
        bool noted = false;
        // The port's word on each slot's own backup goes over into it. Otherwise nothing would know those files after the
        // next save, and a slot damaged then would be reset, with its good backup under the damaged file.
        for (int number = 1; foreign && number <= (int)SaveManager2.Slot.MAX; number++)
            if (backup.GetData("crcBackup" + number) is { } known) { system.SetData("crcBackup" + number, known); noted = true; }
        for (var slot = SaveManager2.Slot.ONE; slot < SaveManager2.Slot.MAX; slot++)
            try { RepairSlot(slot); }
            // Without the newest systemData this throws: publishing an older one
            // would leave the slot looking damaged once it opens again. Beside a PC's too: once the
            // port's keys are in it, the next repair would take what the PC says of that slot for the port's word.
            catch (Exception e) when (primary != null && !foreign && e is (IOException or UnauthorizedAccessException)) { blocked[(int)slot] = e; }
        if (changed) PublishRepair(systemPath, system.GetBytes(), tries);
        else if (noted && !unsure)
            try { PublishRepair(systemPath, system.GetBytes(), tries: 1); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the slots load without it
        return blocked;

        void RepairSlot(SaveManager2.Slot slot)
        {
            int number = (int)slot + 1;
            var path = Path.Combine(folder, "saveData" + slot);
            var key = "crcSlot" + number;
            var expected = ReadChecksum(system, key);
            var previous = ReadChecksum(backup, key);
            var actual = SlotChecksum(path, out var slotBytes);
            if (actual.HasValue && actual == expected)
            {
                if (foreign && !unsure)
                    try
                    {
                        // The slot the port saved last: its systemData, now the backup, knows that file only as the save before.
                        if (previous.HasValue && SlotChecksum(path + ".bak", out _) == previous) system.SetData("crcBackup" + number, previous.Value.ToString());
                        if (actual != previous) RecordBrought(system, number, actual.Value);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { unsure = true; } // noted later: the slot loads without it
                // A PC's systemData has no date for it: with one, a newer save the player copies over it later is told from a damaged one.
                if (!unsure && RecordedDate(system, number) == null && IsWhole(slotBytes, out uint day)) { RecordDate(system, number, actual.Value, day); noted = true; }
                return;
            }

            // A save interrupted between metadata and slot publication
            // still has its most recently committed slot in the primary.
            bool interruptedRepair = expected.HasValue && expected == previous
                && actual == ReadChecksum(staged, key);
            if (actual.HasValue && (actual == previous || interruptedRepair))
            {
                RecordSave(system, number, actual.Value, slotBytes);
                changed = true;
                Godot.GD.Print($"[safe-save] slot {number}: checksum restored to match the intact previous save");
                return;
            }

            var backupChecksum = SlotChecksum(path + ".bak", out var bytes);
            // The newest systemData is damaged and its backup is one save older:
            // a slot it doesn't know is that newest save, unless the slot's own
            // backup hasn't moved on either, which says it is a damaged one.
            // Nor does it know a slot that was brought in beside it, or whose systemData
            // was replaced by a PC's. A save by the port is always recorded before its slot.
            bool damaged = backupChecksum.HasValue && backupChecksum != expected
                && backupChecksum == ReadChecksum(system, "crcBackup" + number);
            bool restorable = backupChecksum.HasValue && (backupChecksum == expected || backupChecksum == previous
                || backupChecksum == ReadChecksum(foreign ? backup : system, "crcBackup" + number));
            // Beside a PC's systemData the port's own is the backup, one save older: the same rule goes by that.
            bool newest = foreign && !(backupChecksum.HasValue && backupChecksum != previous
                && backupChecksum == ReadChecksum(backup, "crcBackup" + number));
            uint date = 0;
            bool whole = actual.HasValue && IsWhole(slotBytes, out date);
            // The player may also bring a newer save into a slot whose last one was brought in, or was reset. And a slot
            // that is a link to a shared drive is written by the other computers too: a save of another date is theirs.
            // So may the one before a PC's save that came into the slot be: the backup beside it is the port's, of before that.
            var known = foreign ? backup : system;
            bool brought = ReadChecksum(known, "broughtSlot" + number) is { } from && from == ReadChecksum(known, key);
            bool shared = new FileInfo(path).LinkTarget != null;
            if (whole && ((primary == null || !expected.HasValue) && !damaged || newest
                || (shared || brought || !restorable) && RecordedDate(known, number) is { } recorded && recorded != date
                // The player made the slot's backup its file. It may have the date of the save after it (they go by the minute).
                || !restorable && actual == ReadChecksum(system, "crcBackup" + number)))
            {
                system.SetData(key, actual.Value.ToString());
                RecordDate(system, number, actual.Value, date);
                if (foreign || brought) RecordBrought(system, number, actual.Value);
                // Its backup may be known only as the save before (crcSlotN of a systemData one save older).
                if (restorable) system.SetData("crcBackup" + number, backupChecksum.Value.ToString());
                changed = true;
                Godot.GD.Print($"[safe-save] slot {number}: kept, a whole save the system data doesn't know");
                return;
            }

            // It may be damaged, or a save the player put back by hand. The title or the next save replaces it.
            if (whole) Keep(path, slotBytes, actual.Value, tries);

            if (!restorable) return;

            // Publish the slot first. If interrupted, the restored bytes
            // can still be verified by one of the two metadata files.
            PublishRepair(path, bytes, tries);
            if (backupChecksum != expected)
            {
                RecordSave(system, number, backupChecksum.Value, bytes);
                changed = true;
            }
            // The one before the save this game last loaded or wrote there: its own, not another copy's.
            if (expected.HasValue && Seen(folder, slot) == expected) Saw(folder, slot, backupChecksum);
            Godot.GD.Print($"[safe-save] slot {number}: restored the verified backup");
        }
    }

    /// Every slot is the save this system data records, or was never used.
    /// Only for an exception filter: a slot that can't be opened either throws here,
    /// which the filter takes as not vouched for.
    static bool Vouched(string folder, SystemSaveData system)
    {
        for (var slot = SaveManager2.Slot.ONE; slot < SaveManager2.Slot.MAX; slot++)
        {
            var path = Path.Combine(folder, "saveData" + slot);
            if (!File.Exists(path) && !File.Exists(path + ".bak")) continue;
            if (!Vouched(folder, system, slot)) return false;
        }
        return true;
    }

    /// The slot's file is the save that systemData records. False too when either can't be read.
    internal static bool Vouched(SaveManager2.Slot slot)
    {
        lock (gate)
            try { return Vouched(SaveFolder, ReadSystem(Path.Combine(SaveFolder, "systemData")), slot); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static bool Vouched(string folder, SystemSaveData system, SaveManager2.Slot slot) =>
        SlotChecksum(Path.Combine(folder, "saveData" + slot), out _) is { } crc && crc == ReadChecksum(system, "crcSlot" + ((int)slot + 1));

    /// Neither systemData nor its backup can be read (or a slot was copied in
    /// without one): nothing says the slots are damaged, so record the
    /// checksums of those that hold a whole save, or whose backup does.
    static void RebuildSystem(string folder, string systemPath, int tries)
    {
        var system = new SystemSaveData();
        bool found = false;
        for (var slot = SaveManager2.Slot.ONE; slot < SaveManager2.Slot.MAX; slot++)
        {
            var path = Path.Combine(folder, "saveData" + slot);
            if (!IsThere(path)) continue;
            var crc = SlotChecksum(path, out var bytes);
            if (!crc.HasValue || !IsWhole(bytes, out uint date))
            {
                crc = SlotChecksum(path + ".bak", out bytes);
                if (!crc.HasValue || !IsWhole(bytes, out date)) continue;
                PublishRepair(path, bytes, tries);
                Godot.GD.Print($"[safe-save] slot {(int)slot + 1}: restored its backup");
            }
            system.SetData("crcSlot" + ((int)slot + 1), crc.Value.ToString());
            RecordDate(system, (int)slot + 1, crc.Value, date);
            RecordBrought(system, (int)slot + 1, crc.Value); // it may be
            // The backup by the same rule: nothing else says which file it is.
            try { if (SlotChecksum(path + ".bak", out bytes) is { } backup && IsWhole(bytes, out _)) system.SetData("crcBackup" + ((int)slot + 1), backup.ToString()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the slot loads without it
            found = true;
        }
        if (!found) return;
        PublishRepair(systemPath, system.GetBytes(), tries);
        Godot.GD.Print("[safe-save] system data rebuilt from the slots");
    }

    /// Without a checksum to go by: the bytes read as a save SaveManager2.Save
    /// wrote (its layout, field by field), not as garbage that happens to decode.
    /// `date`: a checksum of the date and time in it.
    static bool IsWhole(byte[] bytes, out uint date)
    {
        date = 0;
        var data = default(SaveManager2.SaveData);
        data.Init();
        var (mission, game) = (data.siMission[0], data.siGame);
        try
        {
            using var reader = new BinaryReader(new MemoryStream(bytes));
            void Ints(int count) => reader.BaseStream.Seek(4L * count, SeekOrigin.Current);
            bool Flag() => reader.ReadByte() <= 1;
            void Photos(byte[][] photos, char[][] dates)
            {
                foreach (var photo in photos) reader.BaseStream.Seek(photo.Length, SeekOrigin.Current);
                Ints(photos.Length);
                foreach (var date in dates) reader.ReadChars(date.Length);
            }
            Ints(2 + data.siMission.Length * (17 + mission.u32CatchRanking.Length + mission.u8CatchRankCategory.Length + mission.u8CatchRankName.Length));
            Ints(9 + game.u8ItemList.Length + 4 + game.u8SwItem.Length + game.u8SwMonoCatch.Length + game.u8SwMovie.Length + game.u8SwNameMonoCatch.Length + 3);
            Photos(game.newPhoto, game.newPhotoDate);
            Photos(game.memoryPhoto, game.memoryPhotoDate);
            Ints(game.oujiArray.Length);
            if (reader.ReadInt32() is not (0 or 1)) return false; // canLoadSaveData
            Ints(1);
            foreach (var _ in data.isVibration) if (!Flag()) return false;
            if (!Flag()) return false;
            Ints(2 + data.s32MoveType.Length);
            int dated = (int)reader.BaseStream.Position;
            // The year; the rest of the date follows the computer's region.
            foreach (var digit in reader.ReadChars(4)) if (!char.IsAsciiDigit(digit)) return false;
            reader.ReadChars(data.saveYMD.Length - 4 + data.saveTime.Length);
            date = MyUtility.Crc32(bytes, dated, (int)reader.BaseStream.Position - dated);
            Ints(7);
            // Nothing after it (a save from a region with a longer date has a few bytes more).
            return bytes.AsSpan((int)reader.BaseStream.Position + 16).IndexOfAnyExcept((byte)0) < 0;
        }
        catch (Exception e) when (e is ArgumentException or IOException) { return false; }
    }

    /// Title2Manager: SaveManager2.Load, with a slot whose bytes it can't
    /// decode, or that ends too soon, reported as damaged instead of stopping the title.
    public static bool LoadSlot(ref SaveManager2.SaveData data, SaveManager2.Slot slot, out bool unreadable)
    {
        unreadable = false;
        try { return SaveManager2.Load(ref data, slot); }
        catch (Exception e) when (e is ArgumentException or EndOfStreamException) { return !(unreadable = true); }
    }

    /// SaveManager2.SwitchLoad: false for a file that can't be opened (another
    /// program holds it, or its permissions are wrong), which stopped the title.
    /// The file stays as it is, and a save to it is refused while it can't be read.
    public static bool TryRead(string path, out byte[] data)
    {
        SaveFlow.FinishWrite(wait: true); // an autosave on its way to that file
        try { data = File.ReadAllBytes(path); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            data = null;
            trouble = true;
            Godot.GD.PushWarning($"[safe-save] Could not open a save file. {e.Message}");
            return false;
        }
    }

    /// File.Exists, which says no too for a file it can't ask about (a folder without the right to search it, a network
    /// drive that fails): that one throws here, as when it can't be opened. So does a link that leads nowhere, for which
    /// it says yes. Never taken for a missing save, or a damaged one.
    static bool IsThere(string path)
    {
        if (File.Exists(path)) return !LeadsNowhere(path) ? true : throw new IOException($"The drive with this file isn't connected: {path}");
        try { using var stream = File.OpenRead(path); return true; }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    static SystemSaveData ReadSystem(string path)
    {
        if (!IsThere(path)) return null;
        var system = new SystemSaveData();
        return Parse(system, File.ReadAllBytes(path)) ? system : null;
    }

    /// SaveManager2.SystemLoad: false for any data that isn't a system save.
    /// REROLL's deserialization throws on empty data and on missing or
    /// duplicate keys.
    public static bool Parse(SystemSaveData system, byte[] bytes)
    {
        try { return system.SetBytes(bytes); }
        catch (Exception e) when (e is ArgumentException or NullReferenceException) { return false; }
    }

    static uint? ReadChecksum(SystemSaveData system, string key) =>
        uint.TryParse(system?.GetData(key), out uint crc) ? crc : null;

    /// Keys that only the port writes. Every save it makes since December 2026 leaves some.
    static bool HasOwnKeys(SystemSaveData system)
    {
        for (int number = 1; system != null && number <= (int)SaveManager2.Slot.MAX; number++)
            if ((system.GetData("crcBackup" + number) ?? system.GetData("dateSlot" + number)) != null) return true;
        return false;
    }

    /// With the checksum of the save it belongs to: older builds and REROLL change crcSlotN alone.
    static void RecordDate(SystemSaveData system, int number, uint checksum, uint date) => system.SetData("dateSlot" + number, $"{checksum} {date}");

    /// The slot holds a save that the port may not have written. True until the next save there: that one has another checksum.
    static void RecordBrought(SystemSaveData system, int number, uint checksum) => system.SetData("broughtSlot" + number, checksum.ToString());

    /// The slot now holds this save. With its date, or the next save the player puts there by hand would look damaged.
    static void RecordSave(SystemSaveData system, int number, uint checksum, byte[] bytes)
    {
        system.SetData("crcSlot" + number, checksum.ToString());
        if (IsWhole(bytes, out uint date)) RecordDate(system, number, checksum, date);
    }

    static uint? RecordedDate(SystemSaveData system, int number) =>
        system.GetData("dateSlot" + number)?.Split(' ') is [var checksum, var date] && checksum == system.GetData("crcSlot" + number)
            && uint.TryParse(date, out uint value) ? value : null;

    /// SaveManager2.GetFileSize. FileInfo has a link's own size, and a linked save was taken for a damaged one.
    public static long SizeOf(string path)
    {
        if (LeadsNowhere(path)) { trouble = true; return 0; } // the title: not a damaged one (StillRepaired)
        var file = new FileInfo(path);
        if (file.LinkTarget != null && file.ResolveLinkTarget(returnFinalTarget: true) is { } target) file = new FileInfo(target.FullName);
        return file.Exists ? file.Length : 0;
    }

    static uint? SlotChecksum(string path, out byte[] bytes)
    {
        bytes = null;
        if (!IsThere(path) || SizeOf(path) != SaveManager2.SAVE_DATA_SIZE) return null;
        bytes = File.ReadAllBytes(path);
        if (bytes.Length != SaveManager2.SAVE_DATA_SIZE) return null;
        return MyUtility.Crc32(bytes, 0, bytes.Length);
    }
}
