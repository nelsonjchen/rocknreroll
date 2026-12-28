using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Godot;
using KatamariReroll.Host;
using MyGame;
using GS = KatamariReroll.Platform.GameSettings;
using Slot = SaveManager2.Slot;

namespace KatamariReroll.Tests;

/// The save flow with REROLL's own SaveManager2 and synthetic saves; headless, in a scratch folder
/// (KATAMARI_CONTRACT_DIR, else the temp folder):
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/save_flow_contract.tscn -- [--seeds N] [--seed N] [--ops N] [--full-disk]
/// - A save reads back the same whatever region the computer is set to.
/// - Files that can't be opened don't throw, and nothing is written over them. A slot that can't be opened blocks only its own saves,
///   and a systemData.bak that can't be opened blocks saves only while a slot may need it.
/// - Windows: while another program copies a save file, saving is refused without losing a game.
/// - A slot that is cut short is damaged; reading it doesn't throw.
/// - With no readable systemData, a slot of garbage isn't taken for a save, and its good backup is used.
/// - A save file put back by hand is never lost: where the port's own backup takes its place it is kept beside it.
/// - A save brought into a slot that systemData doesn't know is taken, and never replaced by an older backup.
///   So is a newer one brought into that slot later, by its date. One that is only damaged is not.
/// - A new game's first autosave takes the first empty slot, never one that holds a game.
/// - Fuzz: random saves, autosaves, loads, slot changes, damage, blocked and interrupted writes and
///   relaunches (--files lists the folder after each step). After every relaunch each slot holds its newest save, or one the damage explains.
/// - --full-disk: KATAMARI_CONTRACT_DIR is a small volume of its own; saves are tried with every amount of room left.
public partial class SaveFlowContract : Node
{
    int checks, failed;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failed++;
        GD.Print((condition ? "  ok " : "  FAIL ") + label);
    }

    readonly string[] args = OS.GetCmdlineUserArgs();
    int Number(string name, int fallback) { int at = Array.IndexOf(args, name); return at >= 0 && at + 1 < args.Length ? int.Parse(args[at + 1]) : fallback; }

    string scratch;
    static string Folder => Path.Combine(UnityEngine.Application.UserRoot, "Saved", "SaveGames", Platform.StandaloneProfile.AccountId, "Save");
    static string SlotPath(int slot) => Path.Combine(Folder, "saveData" + (Slot)slot);
    static string SystemPath => Path.Combine(Folder, "systemData");

    void Fresh(string name)
    {
        UnityEngine.Application.UserRoot = Path.Combine(scratch, name);
        Directory.CreateDirectory(UnityEngine.Application.UserRoot);
    }

    /// A game with `progress` clears of Make a Star 1.
    static GlobalWork Game(int progress)
    {
        var data = new SaveManager2.SaveData();
        data.Init();
        var game = new GlobalWork();
        Take(game, data);
        game.saveSlotIndex = -1;
        game.siMission[1].u16ClearCount = progress;
        return game;
    }

    // Loading a save, without the sound controller: every field that the game and the save have under one name, and the
    // one that differs.
    static void Take(GlobalWork game, SaveManager2.SaveData data)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.Public;
        object save = data;
        foreach (var from in typeof(SaveManager2.SaveData).GetFields(fields))
            if (typeof(GlobalWork).GetField(from.Name, fields) is { } to && to.FieldType == from.FieldType) to.SetValue(game, from.GetValue(save));
        game.moveType = data.s32MoveType;
    }

    static int? Read(int slot, out SaveManager2.SaveData data)
    {
        data = new SaveManager2.SaveData();
        data.Init();
        return SaveManager2.ExistFile((Slot)slot) && SaveManager2.Load(ref data, (Slot)slot) ? data.siMission[1].u16ClearCount : null;
    }
    static int? Read(int slot) => Read(slot, out _);

    /// The last title started a new game by itself.
    static bool startsNewGame;
    /// The slots the last title called damaged.
    static int called;

    /// Title2Manager.Start's checks: repair, then every damaged slot is reset, as its dialog does. The slots reset.
    /// The three are what happens to the files meanwhile: after the repair, once everything is read, and while the first dialog shows.
    static List<int> Title(Action repaired = null, Action read = null, Action asked = null)
    {
        var reset = new List<int>();
        called = 0;
        var damaged = new bool[3];
        bool loads = false;
        bool finished = SafeSave.TryRepair();
        repaired?.Invoke();
        var system = new SystemSaveData();
        bool broken = SaveManager2.ExistSystemData() && !SaveManager2.SystemLoad(ref system);
        if (broken) SafeSave.RewriteUnreadableSystem(finished, ref system);
        for (int slot = 0; slot < 3; slot++)
        {
            bool error = broken;
            if (!broken && SaveManager2.ExistFile((Slot)slot))
            {
                var data = new SaveManager2.SaveData();
                data.Init();
                if (!SaveManager2.FileSizeCheck((Slot)slot)) error = true;
                else if (SafeSave.LoadSlot(ref data, (Slot)slot, out error))
                {
                    loads = true;
                    if (SaveManager2.LoadBytes(out var bytes, (Slot)slot)) error = !uint.TryParse(system.GetData("crcSlot" + (slot + 1)), out uint crc) || crc != MyUtility.Crc32(bytes, 0, bytes.Length);
                }
            }
            damaged[slot] = error;
        }
        read?.Invoke();
        finished = SafeSave.StillRepaired(finished);
        for (int slot = 0; slot < 3; slot++)
        {
            if (!damaged[slot]) continue;
            if (!SafeSave.SayDamaged(finished, (Slot)slot)) continue;
            called++;
            asked?.Invoke();
            asked = null;
            SaveFlow.ResetDamaged(Game(0), (Slot)slot);
            if (SafeSave.IsEmpty((Slot)slot)) reset.Add(slot);
        }
        startsNewGame = SaveFlow.NoSaves(loads, finished);
        return reset;
    }

    public override void _Ready()
    {
        scratch = Path.Combine(OS.GetEnvironment("KATAMARI_CONTRACT_DIR") is { Length: > 0 } dir ? dir : Path.GetTempPath(), "save-flow-" + Guid.NewGuid().ToString("N"));
        var oldRoot = UnityEngine.Application.UserRoot;
        try
        {
            Directory.CreateDirectory(scratch);
            if (args.Contains("--full-disk")) FullDisk();
            else
            {
                if (!args.Contains("--seed")) { Regions(); OldRegions(); Whole(); Unreadable(); ClosedMeanwhile(); GoodAgain(); HiddenFiles(); Linked(); Short(); Blocked(); LastPlayed(); BlockedSystemBackup(); Copied(); HeldDuringRepair(); Garbage(); PutBack(); BroughtIn(); AfterABackup(); Records(); Shaky(); }
                int only = Number("--seed", -1);
                for (int seed = only < 0 ? 1 : only; seed <= (only < 0 ? Number("--seeds", 6) : only); seed++) Fuzz(seed, Number("--ops", 40));
            }
        }
        catch (Exception e) { failed++; GD.PrintErr(e); }
        finally
        {
            UnityEngine.Application.UserRoot = oldRoot;
            try { Directory.Delete(scratch, true); } catch (Exception) { }
        }
        GD.Print($"save-flow-contract: {(failed == 0 ? "PASS" : "FAIL")} {checks - failed}/{checks}");
        GetTree().Quit(failed == 0 ? 0 : 1);
    }

    void Regions()
    {
        var before = CultureInfo.CurrentCulture;
        GD.Print($"  this computer's region: {before.Name}, {DateTime.Now:yyyy/MM/dd}");
        try
        {
            foreach (var region in new[] { "en-US", "ja-JP", "ko-KR", "hu-HU", "sr-Latn-RS", "ar-EG", "de-DE", "th-TH", "ar-SA" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(region);
                Fresh("region-" + region);
                var game = Game(3);
                game.u8Sw1stMakikomi = 1;
                game.u8Sw1stPhoto = 1;
                bool saved = SaveFlow.TrySave(game, Slot.ONE);
                var progress = Read(0, out var data);
                Check(saved && progress == 3 && data.u8Sw1stMakikomi == 1 && data.u8Sw1stKuzure == 0 && data.u8Sw1stWater == 0 && data.u8Sw1stPhoto == 1
                        && new string(data.saveYMD) == new string(game.saveYMD) && new string(data.saveTime) == new string(game.saveTime),
                    $"{region}: a save reads back whole ({new string(data.saveYMD)} {new string(data.saveTime)}, first-time flags {data.u8Sw1stMakikomi} {data.u8Sw1stKuzure} {data.u8Sw1stWater} {data.u8Sw1stPhoto})");
            }
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    /// Slot 1's bytes as a build before the date fix wrote them: a date two characters too long.
    static byte[] LongDate(byte[] bytes, GlobalWork game, string separator)
    {
        var date = System.Text.Encoding.UTF8.GetBytes(new string(game.saveYMD) + new string(game.saveTime));
        int at = bytes.AsSpan().LastIndexOf(date);
        var ymd = new string(game.saveYMD);
        var written = System.Text.Encoding.UTF8.GetBytes(ymd[..4] + separator + ymd[5..7] + separator + ymd[8..] + new string(game.saveTime));
        return bytes[..at].Concat(written).Concat(bytes[(at + date.Length)..]).Take(bytes.Length).ToArray();
    }

    /// The same whole save, of another day.
    static byte[] WithDate(byte[] bytes, string day)
    {
        var changed = bytes.ToArray();
        for (int at = 0; at + 10 <= changed.Length; at++)
            if (changed[at] == '2' && System.Text.RegularExpressions.Regex.IsMatch(System.Text.Encoding.Latin1.GetString(changed, at, 10), @"^20\d\d/\d\d/\d\d$"))
                System.Text.Encoding.ASCII.GetBytes(day).CopyTo(changed, at);
        return changed;
    }

    /// Saves already written that way load right, and stay right once saved again.
    void OldRegions()
    {
        foreach (var (region, separator) in new[] { ("ko-KR, hu-HU", ". "), ("ar-EG", "\u200f/") })
            foreach (int photo in new[] { 0, 1 })
            {
                Fresh("old-region-" + checks);
                var game = Game(3);
                game.u8Sw1stMakikomi = 1;
                game.u8Sw1stWater = 1;
                game.u8Sw1stPhoto = photo;
                SaveFlow.TrySave(game, Slot.ONE);
                var (day, time) = (new string(game.saveYMD), new string(game.saveTime));
                File.WriteAllBytes(SlotPath(0), LongDate(File.ReadAllBytes(SlotPath(0)), game, separator));
                File.Delete(SystemPath);
                File.Delete(SystemPath + ".bak");
                SafeSave.Repair();
                bool Right(SaveManager2.SaveData d) => (d.u8Sw1stMakikomi, d.u8Sw1stKuzure, d.u8Sw1stMvMonoSuccess, d.u8Sw1stMvMonoFailure, d.u8Sw1stRest, d.u8Sw1stWater, d.u8Sw1stPhoto) == (1, 0, 0, 0, 0, 1, photo);
                string Flags(SaveManager2.SaveData d) => $"{d.u8Sw1stMakikomi} {d.u8Sw1stKuzure} {d.u8Sw1stMvMonoSuccess} {d.u8Sw1stMvMonoFailure} {d.u8Sw1stRest} {d.u8Sw1stWater} {d.u8Sw1stPhoto}";
                var progress = Read(0, out var data);
                Check(progress == 3 && Right(data) && new string(data.saveYMD) == day && new string(data.saveTime) == time,
                    $"{region}: a save from an older build loads whole ({new string(data.saveYMD)} {new string(data.saveTime)}, first-time flags {Flags(data)})");
                Take(game, data);
                SaveFlow.TrySave(game, Slot.ONE);
                Read(0, out data);
                Check(Right(data), $"and again after the next save ({Flags(data)})");
            }
    }

    /// With no systemData, every real save is kept, whatever the player did in it.
    void Whole()
    {
        var game = Game(9);
        foreach (var mission in game.siMission) { mission.u16ClearCount = 99999; mission.u8Name_A = -1; mission.u32ClearSize = int.MaxValue; }
        game.siMission[1].u16ClearCount = 9;
        var random = new Random(3);
        for (int i = 0; i < game.siGame.newPhoto.Length; i++) { random.NextBytes(game.siGame.newPhoto[i]); game.siGame.newPhotoSize[i] = game.siGame.newPhoto[i].Length; game.siGame.newPhotoDate[i] = "261221".ToCharArray(); }
        for (int i = 0; i < game.siGame.memoryPhoto.Length; i++) { random.NextBytes(game.siGame.memoryPhoto[i]); game.siGame.memoryPhotoSize[i] = game.siGame.memoryPhoto[i].Length; game.siGame.memoryPhotoDate[i] = "261221".ToCharArray(); }
        Array.Fill(game.siGame.u8SwMonoCatch, 1);
        Array.Fill(game.siGame.oujiArray, 1);
        game.u8Sw1stMakikomi = game.u8Sw1stKuzure = game.u8Sw1stMvMonoSuccess = game.u8Sw1stMvMonoFailure = game.u8Sw1stRest = game.u8Sw1stWater = game.u8Sw1stPhoto = 1;
        var lost = new List<string>();
        int tried = 0;
        foreach (float volume in new[] { 0f, 0.0001f, 0.35f, 1f, 1.0001f, 10f, -80f })
            foreach (bool on in new[] { false, true })
                foreach (var separator in new[] { null, ". ", "\u200f/" })
                {
                    game.bgmVolume = volume; game.seVolume = 1f - volume; game.isStereo = on; Array.Fill(game.isVibration, on);
                    game.siGame.trialVersion = on ? 1 : 0;
                    if (Directory.Exists(Folder)) Directory.Delete(Folder, true); // no backup from the last one
                    Fresh("whole");
                    SaveFlow.TrySave(game, Slot.ONE);
                    if (separator != null) File.WriteAllBytes(SlotPath(0), LongDate(File.ReadAllBytes(SlotPath(0)), game, separator));
                    File.Delete(SystemPath);
                    File.Delete(SystemPath + ".bak");
                    tried++;
                    if (Title().Count > 0 || Read(0) != 9) lost.Add($"volume {volume}, switches {on}, separator '{separator}'");
                }
        Check(lost.Count == 0, $"no systemData: a fully played save is kept ({tried - lost.Count} of {tried}{(lost.Count > 0 ? "; lost: " + string.Join("; ", lost.Take(3)) : "")})");
    }

    /// As a file another program holds open on Windows, or one restored with the wrong permissions.
    void Unreadable()
    {
        foreach (var name in new[] { "saveDataONE", "systemData" })
        {
            Fresh("unreadable-" + name);
            SaveFlow.TrySave(Game(1), Slot.ONE);
            SaveFlow.TrySave(Game(2), Slot.TWO);
            var path = Path.Combine(Folder, name);
            var bytes = File.ReadAllBytes(path);
            var shut = new Unavailable(path);
            string threw = null;
            List<int> reset = null;
            int? other = null;
            try { reset = Title(); other = Read(1); }
            catch (Exception e) { threw = e.GetType().Name; }
            shut.Dispose();
            Check(threw == null, $"{name} can't be opened: the title goes on ({threw ?? "no exception"})");
            if (name == "saveDataONE") Check(other == 2, "and the other slot still loads");
            Check(reset is not { Count: > 0 } && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes), "and nothing is written over it");
            Check(Title().Count == 0 && Read(0) == 1 && Read(1) == 2, "opened again, both saves load");
        }
    }

    /// A file that another program takes for a moment, right after the title's repair: nothing is reset, no new
    /// game starts by itself, and the games are back by themselves.
    void ClosedMeanwhile()
    {
        foreach (var names in new[] { new[] { "systemData" }, new[] { "saveDataONE" }, new[] { "saveDataONE", "saveDataTWO" } })
            foreach (bool open in new[] { true, false })
            {
                string label = $"{string.Join(" and ", names)} closed after the repair, {(open ? "open again at once" : "still closed at the dialogs")}: ";
                Fresh("meanwhile-" + names[0] + names.Length + open);
                SaveFlow.TrySave(Game(1), Slot.ONE);
                SaveFlow.TrySave(Game(2), Slot.TWO);
                SaveFlow.TitleOpened();
                var shut = new List<Unavailable>();
                void Open() { shut.ForEach(file => file.Dispose()); shut.Clear(); }
                var reset = Title(repaired: () => shut.AddRange(names.Select(name => new Unavailable(Path.Combine(Folder, name)))), read: () => { if (open) Open(); });
                Open();
                Check(reset.Count == 0 && !startsNewGame, label + $"nothing is reset, no new game starts ({reset.Count} reset{(startsNewGame ? ", a new game" : "")})");
                SafeSave.Recover();
                Check(Read(0) == 1 && Read(1) == 2, label + $"both games are back without a new title ({Read(0)} {Read(1)})");
                Check(Title().Count == 0 && Read(0) == 1 && Read(1) == 2, label + "and the next title loads them");
            }
        // No game yet, only the system data that the first tutorial left: the new game gets its slot.
        Fresh("meanwhile-no-game");
        SaveFlow.TitleOpened();
        var seen = new SystemSaveData();
        SaveManager2.SystemSave(ref seen);
        Unavailable system = null;
        Title(repaired: () => system = new Unavailable(SystemPath), read: () => system.Dispose());
        int first = SaveFlow.FirstEmptySlot();
        Check(startsNewGame && first == 0, $"systemData closed after the repair and no game yet: a new game starts, and autosave has a slot for it ({first})");
        // systemData is gone, or half written, for a moment: a sync program puts another copy in its place.
        foreach (bool half in new[] { false, true })
        {
            Fresh("meanwhile-replaced-" + half);
            for (int progress = 1; progress <= 2; progress++) { SaveFlow.TrySave(Game(progress), Slot.ONE); SaveFlow.TrySave(Game(progress + 2), Slot.TWO); }
            SaveFlow.TitleOpened();
            var data = File.ReadAllBytes(SystemPath);
            var none = Title(repaired: () => { File.Delete(SystemPath); if (half) File.WriteAllBytes(SystemPath, data[..(data.Length / 2)]); }, read: () => File.WriteAllBytes(SystemPath, data));
            SafeSave.Recover();
            Check(called == 0 && none.Count == 0 && !startsNewGame && Read(0) == 2 && Read(1) == 4,
                $"systemData {(half ? "half written" : "gone")} right after the repair, and back: no save is called damaged ({called} called, {none.Count} reset, {Read(0)} {Read(1)})");
        }
        // A slot that is really damaged is still told of and emptied, and the other one stays.
        Fresh("meanwhile-damaged");
        SaveFlow.TrySave(Game(1), Slot.ONE);
        SaveFlow.TrySave(Game(2), Slot.TWO);
        SaveFlow.TitleOpened();
        File.WriteAllBytes(SlotPath(0), new byte[100]);
        var emptied = Title();
        Check(emptied.SequenceEqual(new[] { 0 }) && Read(0) == null && Read(1) == 2 && !startsNewGame, $"a slot that is cut short is emptied, no other ({string.Join(",", emptied)})");
    }

    /// While the damaged-save dialog shows, the save comes back whole (a sync program was still writing it), or the
    /// file is closed: the answer doesn't empty it.
    void GoodAgain()
    {
        foreach (bool closed in new[] { false, true })
        {
            Fresh("good-again-" + closed);
            SaveFlow.TrySave(Game(1), Slot.ONE);
            SaveFlow.TrySave(Game(2), Slot.TWO);
            SaveFlow.TitleOpened();
            var bytes = File.ReadAllBytes(SlotPath(0));
            File.WriteAllBytes(SlotPath(0), new byte[100]);
            Unavailable shut = null;
            var reset = Title(asked: () => { File.WriteAllBytes(SlotPath(0), bytes); if (closed) shut = new Unavailable(SlotPath(0)); });
            shut?.Dispose();
            SafeSave.Recover();
            Check(reset.Count == 0 && File.ReadAllBytes(SlotPath(0)).AsSpan().SequenceEqual(bytes) && Read(0) == 1 && Read(1) == 2 && !startsNewGame,
                $"slot 1 is whole again when the dialog is answered{(closed ? ", but closed" : "")}: it is kept ({reset.Count} reset, {Read(0)} {Read(1)})");
        }
        // A slot whose reset failed comes back too: what its file holds then is looked at again.
        Fresh("reset-fails");
        SaveFlow.TrySave(Game(1), Slot.ONE);
        SaveFlow.TitleOpened();
        var whole = File.ReadAllBytes(SlotPath(0));
        File.WriteAllBytes(SlotPath(0), new byte[100]);
        var block = SlotPath(0) + ".tmp";
        Title(asked: () => Directory.CreateDirectory(block));
        Directory.Delete(block);
        File.WriteAllBytes(SlotPath(0), whole);
        Check(SafeSave.Recover() && Read(0) == 1, $"the reset failed and the save is put back: it loads without a new title ({Read(0)})");
    }

    /// Other programs close the save files and the folder again and again, at any moment of a title or a save. Whatever
    /// the title made of it, no slot is emptied or set back, and once they are open both games are there.
    void Shaky()
    {
        if (OperatingSystem.IsWindows()) return;
        Fresh("shaky");
        var have = new[] { 2, 2 };
        for (int progress = 1; progress <= 2; progress++) foreach (var slot in new[] { Slot.ONE, Slot.TWO }) SaveFlow.TrySave(Game(progress), slot);
        var random = new Random(Number("--shaky-seed", 1));
        int rounds = Number("--shaky", 25), waited = 0, refused = 0, saves = 0;
        var wrong = new List<string>();
        const UnixFileMode open = UnixFileMode.UserRead | UnixFileMode.UserWrite, openFolder = open | UnixFileMode.UserExecute;
        for (int round = 1; round <= rounds; round++)
        {
            bool stop = false;
            int seed = random.Next(), shut = round % 5; // how long: from an instant to longer than the repair waits
            var others = System.Threading.Tasks.Task.Run(() =>
            {
                var turn = new Random(seed);
                var names = new[] { "systemData", "saveDataONE", "saveDataTWO", "systemData.bak", "saveDataONE.bak", "." };
                while (!System.Threading.Volatile.Read(ref stop))
                {
                    var name = names[turn.Next(names.Length)];
                    var path = Path.GetFullPath(Path.Combine(Folder, name));
                    try { File.SetUnixFileMode(path, UnixFileMode.None); } catch (IOException) { }
                    System.Threading.Thread.Sleep(shut == 0 ? turn.Next(2500) : turn.Next(1 << shut * 2));
                    try { File.SetUnixFileMode(path, name == "." ? openFolder : open); } catch (IOException) { }
                    System.Threading.Thread.Sleep(turn.Next(12));
                }
            });
            string threw = null;
            var reset = new List<int>();
            int tried = -1, told = 0;
            try
            {
                SaveFlow.TitleOpened();
                reset = Title();
                told = called;
                if (startsNewGame) threw = "a new game started";
                if (round % 2 == 0)
                {
                    tried = random.Next(2);
                    saves++;
                    if (SaveFlow.TrySave(Game(round + 10), (Slot)tried)) { have[tried] = round + 10; tried = -1; } else refused++;
                }
            }
            catch (Exception e) { threw = e.ToString(); }
            System.Threading.Volatile.Write(ref stop, true);
            others.Wait();
            if (SafeSave.IsAwaitingRepair(Slot.ONE) || SafeSave.IsAwaitingRepair(Slot.TWO)) waited++;
            SaveFlow.TitleOpened();
            var again = Title();
            for (int slot = 0; slot < 2; slot++)
                if (Read(slot) is var now && now != have[slot])
                {
                    if (slot != tried || now != round + 10) wrong.Add($"round {round}: slot {slot + 1} has {now?.ToString() ?? "nothing"}, not {have[slot]}");
                    have[slot] = now ?? 0;
                }
            if (told > 0 || called > 0 || reset.Count > 0 || again.Count > 0 || threw != null) wrong.Add($"round {round}: {told} and {called} called damaged, {reset.Count} and {again.Count} reset, {threw}");
        }
        Check(wrong.Count == 0, $"files closed again and again: both games are kept ({rounds} titles, {waited} left waiting, {saves} saves, {refused} refused{(wrong.Count > 0 ? "; " + string.Join("; ", wrong.Take(4)) : "")})");
    }

    /// The folder can be listed but its files can't be reached (rights without "search", a share that answers half): they
    /// look missing one by one.
    void HiddenFiles()
    {
        if (OperatingSystem.IsWindows()) return;
        Fresh("hidden");
        for (int progress = 1; progress <= 2; progress++) SaveFlow.TrySave(Game(progress), Slot.ONE);
        SaveFlow.TitleOpened();
        File.SetUnixFileMode(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        bool finished, empty;
        try
        {
            Title();
            finished = SafeSave.TryRepair();
            empty = SafeSave.IsEmpty(Slot.ONE);
        }
        finally { File.SetUnixFileMode(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        Check(!startsNewGame && !finished && !empty, $"files that can't be reached aren't missing ones (repair {(finished ? "finished" : "waits")}, slot 1 {(empty ? "empty" : "not empty")})");
        Check(SafeSave.Recover() && Read(0) == 2, $"reached again: the game is back without a new title ({Read(0)})");
        // The whole folder, right after the title's repair: every file looks missing.
        try { Title(repaired: () => File.SetUnixFileMode(Folder, UnixFileMode.None)); }
        finally { File.SetUnixFileMode(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        Check(!startsNewGame && SafeSave.Recover() && Read(0) == 2, $"a folder closed right after the repair: no new game, and the cards show the game once it opens ({(startsNewGame ? "a new game" : Read(0))})");
    }

    /// The Save folder, or one file in it, is a link to a drive that isn't connected: the saves there aren't missing or
    /// damaged ones, and nothing takes their place.
    void Linked()
    {
        if (OperatingSystem.IsWindows()) return; // links need rights there
        foreach (var name in new[] { "", "saveDataONE", "systemData" })
        {
            string label = $"{(name == "" ? "the Save folder" : name)} on a drive that is away: ";
            Fresh("linked-" + name);
            for (int progress = 1; progress <= 2; progress++) SaveFlow.TrySave(Game(progress), Slot.ONE);
            SaveFlow.TitleOpened();
            var (drive, away) = (Path.Combine(scratch, "drive" + name), Path.Combine(scratch, "away" + name));
            Directory.CreateDirectory(drive);
            var (link, target) = (name == "" ? Folder : Path.Combine(Folder, name), Path.Combine(drive, "kept"));
            if (name == "") { Directory.Move(link, target); Directory.CreateSymbolicLink(link, target); }
            else { File.Move(link, target); File.CreateSymbolicLink(link, target); }
            Check(Title().Count == 0 && Read(0) == 2, label + "connected, the game loads");
            Directory.Move(drive, away);
            var reset = Title();
            bool empty = SafeSave.IsEmpty(Slot.ONE), closed = SafeSave.IsUnavailable(Slot.ONE), saved = SaveFlow.TrySave(Game(9), Slot.ONE);
            Check(reset.Count == 0 && !startsNewGame && !empty && closed, label + $"it waits ({reset.Count} reset{(startsNewGame ? ", a new game" : "")}{(empty ? ", empty" : "")}{(closed ? "" : ", not said to be closed")})");
            Check(!saved && new FileInfo(link).LinkTarget != null, label + "and nothing is written in its place");
            if (Directory.Exists(drive)) Directory.Delete(drive, true);
            Directory.Move(away, drive);
            Check(SafeSave.Recover() && Read(0) == 2, label + $"connected again, the game is back without a new title ({Read(0)})");
            // The drive goes away after the title's repair: the same, and the player isn't told that a save is damaged.
            bool told = false;
            reset = Title(repaired: () => Directory.Move(drive, away), asked: () => told = true);
            Check(reset.Count == 0 && !told && !startsNewGame && SafeSave.IsAway(Slot.ONE), label + $"gone right after the repair: it waits ({reset.Count} reset{(told ? ", called damaged" : "")}{(startsNewGame ? ", a new game" : "")}{(SafeSave.IsAway(Slot.ONE) ? "" : ", not known to be away")})");
            Directory.Move(away, drive);
            Check(SafeSave.Recover() && Read(0) == 2, label + $"and connected again, the game is back without a new title ({Read(0)})");
            Check(SaveFlow.TrySave(Game(3), Slot.ONE) && Read(0) == 3 && Title().Count == 0 && Read(0) == 3, label + $"a new save is there, and at the next title too ({Read(0)}, {(new FileInfo(link).LinkTarget != null ? "still a link" : "now a file of its own")})");
            Check(new FileInfo(link).LinkTarget != null && Directory.GetFiles(drive, "*.tmp", SearchOption.AllDirectories).Length == 0, label + "it is still a link, so the save is on the drive, with nothing left beside it");
            if (name != "saveDataONE") continue;
            // Another computer that shares the drive saved there: a whole save, of another day, and no damage.
            var theirs = WithDate(File.ReadAllBytes(target), "2031/02/03");
            File.WriteAllBytes(target, theirs);
            bool waits = Title().Count > 0;
            int? theirGame = Read(0, out var shared);
            Check(!waits && theirGame == 3 && new string(shared.saveYMD) == "2031/02/03" && File.ReadAllBytes(target).AsSpan().SequenceEqual(theirs),
                label + $"saved by another computer, its game is there ({new string(shared.saveYMD)})");
            using (var file = File.OpenWrite(target)) file.SetLength(4096);
            Check(Title().Count == 0 && Read(0) == 2 && new FileInfo(link).LinkTarget != null, label + $"damaged there, its backup comes back there ({Read(0)})");
            theirs = WithDate(File.ReadAllBytes(target), "2031/02/04");
            File.WriteAllBytes(target, theirs);
            int resets = Title().Count;
            Check(resets == 0 && File.ReadAllBytes(target).AsSpan().SequenceEqual(theirs), label + $"the other computer saves over that backup: its game is there ({resets} reset)");
            // And beside a PC's systemData, which knows neither.
            for (int progress = 4; progress <= 5; progress++) SaveFlow.TrySave(Game(progress), Slot.ONE);
            SaveFlow.TrySave(Game(9), Slot.TWO);
            var (own, pc) = (new SystemSaveData(), new SystemSaveData());
            SafeSave.Parse(own, File.ReadAllBytes(SystemPath));
            foreach (var key in new[] { "eula", "crcSlot2", "crcSlot3", "version_day" }) pc.SetData(key, own.GetData(key));
            pc.SetData("crcSlot1", "12345");
            theirs = WithDate(File.ReadAllBytes(target), "2031/02/05");
            File.WriteAllBytes(target, theirs);
            File.WriteAllBytes(SystemPath, pc.GetBytes());
            resets = Title().Count;
            Check(resets == 0 && Read(0) == 5 && Read(1) == 9 && File.ReadAllBytes(target).AsSpan().SequenceEqual(theirs) && new FileInfo(link).LinkTarget != null,
                label + $"saved by another computer, beside a PC's systemData: its game is there ({Read(0)} {Read(1)}, {resets} reset)");
        }
        // A link that leads back to itself can't be followed at all.
        Fresh("linked-loop");
        SaveFlow.TrySave(Game(1), Slot.ONE);
        SaveFlow.TitleOpened();
        File.Delete(SlotPath(0));
        File.CreateSymbolicLink(SlotPath(0), SlotPath(0));
        string threw = null;
        int emptied = 0;
        try { emptied = Title().Count; SafeSave.IsAway(Slot.ONE); } catch (Exception e) { threw = e.GetType().Name; }
        Check(threw == null && emptied == 0 && !startsNewGame && new FileInfo(SlotPath(0)).LinkTarget != null, $"a slot that is a link to itself waits too ({threw ?? "no exception"}, {emptied} reset)");
    }

    /// A slot file that is cut short: REROLL's load reads past its end.
    void Short()
    {
        foreach (int length in new[] { 0, 1, 100, 4096, (int)SaveManager2.SAVE_DATA_SIZE / 2 })
        {
            Fresh("short-" + length);
            SaveFlow.TrySave(Game(1), Slot.ONE);
            SaveFlow.TrySave(Game(2), Slot.TWO);
            using (var file = File.OpenWrite(SlotPath(0))) file.SetLength(length);
            var data = new SaveManager2.SaveData();
            data.Init();
            string threw = null;
            bool loaded = false, unreadable = false;
            try { loaded = SafeSave.LoadSlot(ref data, Slot.ONE, out unreadable); }
            catch (Exception e) { threw = e.GetType().Name; }
            Check(threw == null && !loaded && unreadable, $"a slot of {length} bytes is damaged, not an error ({threw ?? "no exception"})");
            // Without any systemData the repair goes by the slots themselves (RebuildSystem).
            foreach (var path in new[] { SystemPath, SystemPath + ".bak" }) File.Delete(path);
            List<int> reset = null;
            try { reset = Title(); }
            catch (Exception e) { threw = e.GetType().Name; }
            Check(reset != null && Read(0) == null && Read(1) == 2, $"and with no systemData the title goes on and keeps slot 2 ({(reset == null ? threw : "no exception")})");
        }
    }

    /// Slot 1 can't be opened: the other slots still save, and slot 1 is as it was once it opens again.
    void Blocked()
    {
        foreach (var state in new[] { "", "whose last save was interrupted", "and no systemData" })
        {
            Fresh("blocked-" + checks);
            GS.TrySet("autosave", true);
            SaveFlow.TrySave(Game(1), Slot.ONE);
            SaveFlow.TrySave(Game(2), Slot.TWO);
            if (state.Contains("interrupted"))
            {
                // The power went before the last of the save's renames: systemData is one save ahead of the slot.
                var last = File.ReadAllBytes(SlotPath(0));
                SaveFlow.TrySave(Game(9), Slot.ONE);
                File.WriteAllBytes(SlotPath(0), last);
            }
            bool noSystem = state.Contains("no systemData");
            if (noSystem) foreach (var path in new[] { SystemPath, SystemPath + ".bak" }) File.Delete(path);
            string label = $"slot 1 can't be opened{(state == "" ? "" : ", " + state)}: ";
            var bytes = File.ReadAllBytes(SlotPath(0));
            var shut = new Unavailable(SlotPath(0));
            bool finished = SafeSave.TryRepair();
            int resets = Title().Count;
            Check(!finished && resets == 0, label + $"the title knows the repair isn't finished, and resets nothing ({resets} reset)");
            bool Auto(int progress, Slot slot)
            {
                var game = Game(progress);
                game.saveSlotIndex = (int)slot;
                SaveFlow.Saved(slot);
                return SaveFlow.AutosaveOnArrival(game) && Read((int)slot) == progress;
            }
            if (!noSystem)
            {
                Check(SaveFlow.TrySave(Game(3), Slot.TWO) && Read(1) == 3, label + "slot 2 saves");
                Check(SaveFlow.TrySave(Game(4), Slot.THREE) && Read(2) == 4, label + "empty slot 3 saves");
                Check(Auto(5, Slot.TWO) && Auto(6, Slot.THREE), label + "slots 2 and 3 autosave");
                resets = Title().Count;
                Check(resets == 0 && Read(1) == 5 && Read(2) == 6, label + "the next launch keeps both");
            }
            else SaveFlow.TrySave(Game(3), Slot.TWO); // nothing records slot 1's checksum: refused, so slot 1 isn't taken for damaged later
            Check(!SaveFlow.TrySave(Game(7), Slot.ONE) && !Auto(8, Slot.ONE), label + "a save to slot 1 is refused");
            shut.Dispose();
            Check(File.ReadAllBytes(SlotPath(0)).AsSpan().SequenceEqual(bytes), label + "its bytes are unchanged");
            resets = Title().Count;
            Check(resets == 0 && Read(0) == 1 && (noSystem ? Read(1) == 2 : Read(1) == 5 && Read(2) == 6),
                label + $"opened again, every save loads ({Read(0)} {Read(1)} {Read(2)}, {resets} reset)");
            Check(SaveFlow.TrySave(Game(10), Slot.ONE) && Read(0) == 10, label + "and slot 1 saves again");
        }

        // systemData damaged too, and its backup is older than slot 1: publishing that one would roll slot 1 back once it opens.
        Fresh("blocked-newest");
        SaveFlow.TrySave(Game(1), Slot.ONE);
        SaveFlow.TrySave(Game(2), Slot.TWO);
        SaveFlow.TrySave(Game(5), Slot.ONE);
        File.WriteAllBytes(SystemPath, new byte[200]);
        var held = new Unavailable(SlotPath(0));
        int early = Title().Count;
        bool saved = SaveFlow.TrySave(Game(3), Slot.TWO);
        held.Dispose();
        int late = Title().Count;
        Check(!saved && early + late == 0 && Read(0) == 5 && Read(1) == 2,
            $"slot 1 can't be opened, and systemData damaged: saves are refused, and it opens as it was ({Read(0)} {Read(1)}, {early + late} reset)");
    }

    /// settings.json can't be opened while a slot is used: the slot is the last played all the same, and is saved with the next setting that can be.
    void LastPlayed()
    {
        Fresh("last-played");
        GS.Set("lastSlot", 0);
        var path = Path.Combine(UnityEngine.Application.UserRoot, "settings.json");
        using (new Unavailable(path)) SaveFlow.Saved(Slot.TWO);
        Check(SaveFlow.LastSlot == 1, $"settings.json can't be opened: the slot just used is the last played ({SaveFlow.LastSlot})");
        GS.Set("autosave", true);
        Check(SaveFlow.LastSlot == 1 && File.ReadAllText(path).Contains("\"lastSlot\": 1"), "and is saved with the next setting");
    }

    /// systemData.bak can't be opened. While every slot matches systemData nothing needs it; otherwise it may
    /// hold the only proof of a slot, and the next save would replace it.
    void BlockedSystemBackup()
    {
        if (OperatingSystem.IsWindows()) return;
        const UnixFileMode open = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        string backup;

        // Slot 3 has never been used.
        Fresh("blocked-backup");
        backup = SystemPath + ".bak";
        GS.TrySet("autosave", true);
        SaveFlow.TrySave(Game(1), Slot.ONE);
        SaveFlow.TrySave(Game(2), Slot.TWO);
        const string healthy = "systemData.bak can't be opened, all else is whole: ";
        void Lock() => File.SetUnixFileMode(backup, UnixFileMode.None); // each save replaces it with one that opens
        Lock();
        Check(SafeSave.TryRepair() && Title().Count == 0, healthy + "the title has nothing to repair or reset");
        Check(SaveFlow.TrySave(Game(3), Slot.TWO) && Read(1) == 3, healthy + "slot 2 saves");
        Lock();
        Check(SaveFlow.TrySave(Game(4), Slot.THREE) && Read(2) == 4, healthy + "empty slot 3 saves");
        Lock();
        var played = Game(5);
        SaveFlow.Saved(Slot.ONE);
        Check(SaveFlow.AutosaveOnArrival(played) && Read(0) == 5, healthy + "slot 1 autosaves");
        Check(File.Exists(backup) && File.ReadAllBytes(backup).Length > 0, healthy + "a save leaves a backup that opens");
        Check(Title().Count == 0 && Read(0) == 5 && Read(1) == 3 && Read(2) == 4, healthy + "the next launch keeps all three");

        // REROLL's own order, interrupted: systemData is one save ahead of slot 1, and only its backup knows slot 1 as it is.
        foreach (var damaged in new[] { false, true })
        {
            Fresh("blocked-backup-needed" + damaged);
            backup = SystemPath + ".bak";
            SaveFlow.TrySave(Game(1), Slot.ONE);
            SaveFlow.TrySave(Game(2), Slot.TWO);
            foreach (var slot in new[] { 0, 1 }) File.Delete(SlotPath(slot) + ".bak");
            var system = new SystemSaveData();
            SaveManager2.SystemLoad(ref system);
            File.WriteAllBytes(backup, File.ReadAllBytes(SystemPath));
            system.SetData("crcSlot1", "1");
            system.SetData("crcBackup1", "");
            File.WriteAllBytes(SystemPath, damaged ? new byte[200] : system.GetBytes());
            var bytes = File.ReadAllBytes(backup);
            string label = $"systemData.bak can't be opened, and {(damaged ? "systemData is damaged" : "slot 1 needs it")}: ";
            Lock();
            Check(!SafeSave.TryRepair() && Title().Count == 0, label + "the title resets nothing");
            Check(!SaveFlow.TrySave(Game(7), Slot.ONE) && !SaveFlow.TrySave(Game(8), Slot.TWO), label + "saves are refused");
            File.SetUnixFileMode(backup, open);
            Check(File.ReadAllBytes(backup).AsSpan().SequenceEqual(bytes), label + "it is left as it was");
            int resets = Title().Count;
            Check(resets == 0 && Read(0) == 1 && Read(1) == 2, label + $"opened again, both saves load ({Read(0)} {Read(1)}, {resets} reset)");
        }
    }

    /// Windows only: a backup or sync program reads a file and lets others read it too, but not replace it.
    /// The save's last renames fail then, with systemData perhaps already one save ahead.
    void Copied()
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var name in new[] { "saveDataONE", "saveDataONE.bak", "systemData", "systemData.bak" })
        {
            Fresh("copied-" + name);
            for (int progress = 1; progress <= 2; progress++) SaveFlow.TrySave(Game(progress), Slot.ONE);
            SaveFlow.TrySave(Game(5), Slot.TWO);
            bool one, two;
            int during, resets;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            using (new FileStream(Path.Combine(Folder, name), FileMode.Open, System.IO.FileAccess.Read, FileShare.Read))
            {
                one = SaveFlow.TrySave(Game(3), Slot.ONE);
                two = SaveFlow.TrySave(Game(6), Slot.TWO);
                clock.Stop();
                during = Title().Count;
            }
            string label = $"{name} is being copied: ";
            Check(during == 0 && !one && two == name.StartsWith("saveData"), label + $"slot 1 is refused, slot 2 {(two ? "saves" : "is refused")}, the title resets nothing ({during} reset, two saves took {clock.ElapsedMilliseconds} ms)");
            resets = Title().Count;
            Check(resets == 0 && Read(0) == 2 && Read(1) == (two ? 6 : 5), label + $"afterwards both slots hold their last good save ({Read(0)} {Read(1)}, {resets} reset)");
            Check(SaveFlow.TrySave(Game(4), Slot.ONE) && Read(0) == 4 && Title().Count == 0 && Directory.GetFiles(Folder, "*.tmp").Length == 0, label + "and slot 1 saves again, with nothing left behind");
        }
        Fresh("scanned");
        SaveFlow.TrySave(Game(1), Slot.ONE);
        var scan = new FileStream(SlotPath(0), FileMode.Open, System.IO.FileAccess.Read, FileShare.Read);
        var release = System.Threading.Tasks.Task.Delay(700).ContinueWith(_ => scan.Dispose());
        Check(SaveFlow.TrySave(Game(2), Slot.ONE) && Read(0) == 2, "a virus scan holds slot 1 for 0.7 s: the save waits and is written");
        release.Wait();
    }

    /// Two slots need their backups while another program keeps their files from being replaced: the title waits about
    /// two seconds in all (FileRetry), and looking again later doesn't stop the picture.
    void HeldDuringRepair()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return;
        Fresh("held-repair");
        foreach (var slot in new[] { Slot.ONE, Slot.TWO })
        {
            for (int progress = 1; progress <= 2; progress++) SaveFlow.TrySave(Game(progress), slot);
            using var file = File.OpenWrite(SlotPath((int)slot));
            file.SetLength(4096);
        }
        var paths = new[] { SlotPath(0), SlotPath(1) };
        var readers = new List<FileStream>();
        void Hold(bool on)
        {
            if (OperatingSystem.IsWindows())
            {
                if (on) readers.AddRange(paths.Select(path => new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read)));
                else readers.ForEach(reader => reader.Dispose());
            }
            else foreach (var path in paths) System.Diagnostics.Process.Start("/bin/chmod", on ? new[] { "+a", "everyone deny delete", path } : new[] { "-N", path }).WaitForExit();
        }
        Hold(true);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool finished = SafeSave.TryRepair();
        long title = clock.ElapsedMilliseconds;
        clock.Restart();
        bool recovered = SafeSave.Recover();
        long later = clock.ElapsedMilliseconds;
        Hold(false);
        Check(!finished && title is > 1000 and < 4000, $"two slots that need a repair can't be replaced: the title waits about two seconds ({title} ms)");
        Check(!recovered && later < 500, $"and looking again doesn't stop the picture ({later} ms)");
        Check(SafeSave.TryRepair() && Read(0) == 1 && Read(1) == 1, $"let go: both backups come back ({Read(0)} {Read(1)})");
    }

    void Garbage()
    {
        var random = new Random(5);
        int taken = 0;
        const int tries = 25;
        for (int i = 0; i < tries; i++)
        {
            Fresh("garbage");
            SaveFlow.TrySave(Game(1), Slot.ONE);
            var bytes = new byte[SaveManager2.SAVE_DATA_SIZE];
            random.NextBytes(bytes);
            File.WriteAllBytes(SlotPath(1), bytes);
            File.Delete(SystemPath);
            File.Delete(SystemPath + ".bak");
            SafeSave.Repair();
            var system = new SystemSaveData();
            if (!SaveManager2.SystemLoad(ref system) || system.GetData("crcSlot2") != "") taken++;
            if (system.GetData("crcSlot1") == "") Check(false, $"garbage {i}: the good slot beside it is kept");
        }
        Check(taken == 0, $"no systemData: a slot of garbage isn't taken for a save ({taken} of {tries} were)");

        foreach (var (what, damage) in new (string, Action<string>)[]
        {
            ("cut short", path => { using var file = File.OpenWrite(path); file.SetLength(4096); }),
            ("blank", path => File.WriteAllBytes(path, new byte[SaveManager2.SAVE_DATA_SIZE])),
        })
        {
            Fresh("garbage-" + what);
            SaveFlow.TrySave(Game(1), Slot.ONE);
            SaveFlow.TrySave(Game(2), Slot.ONE);
            damage(SlotPath(0));
            File.WriteAllBytes(SystemPath, new byte[200]);
            File.WriteAllBytes(SystemPath + ".bak", new byte[200]);
            Title();
            Check(Read(0) == 1, $"no readable systemData and a slot {what}: its backup is restored (progress {Read(0)?.ToString() ?? "lost"})");
        }
    }

    /// Files beside the slots that hold these bytes.
    static int Kept(byte[] bytes) => Directory.GetFiles(Folder, "*.kept-*").Count(file => File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes));

    /// The player puts back a copy of one slot's file only: systemData knows another save.
    void PutBack()
    {
        Fresh("put-back");
        SaveFlow.TrySave(Game(1), Slot.ONE);
        var first = File.ReadAllBytes(SlotPath(0));
        SaveFlow.TrySave(Game(2), Slot.ONE);
        SaveFlow.TrySave(Game(3), Slot.ONE);
        File.WriteAllBytes(SlotPath(0), first);
        Check(Title().Count == 0 && Read(0) == 2 && Kept(first) == 1, $"slot 1's file put back by hand: the backup is restored ({Read(0)}), and the file is kept ({Kept(first)})");
        File.WriteAllBytes(SlotPath(0), first);
        Title();
        Check(Directory.GetFiles(Folder, "*.kept-*").Length == 1, "put back again: it isn't kept twice");
        for (int progress = 4; progress <= 6; progress++) SaveFlow.TrySave(Game(progress), Slot.ONE);
        Check(Kept(first) == 1, "and later saves leave it alone");

        // One bit wrong in a photo: a whole save by its layout, with the date of the one recorded.
        Fresh("put-back-no-backup");
        SaveFlow.TrySave(Game(9), Slot.ONE);
        first = File.ReadAllBytes(SlotPath(0));
        first[1_000_000] ^= 0x40;
        File.WriteAllBytes(SlotPath(0), first);
        int resets = Title().Count;
        for (int progress = 4; progress <= 6; progress++) SaveFlow.TrySave(Game(progress), Slot.ONE);
        Check(resets == 1 && Kept(first) == 1, $"damaged, with no backup: the slot is reset as in REROLL ({resets}), and the file is still there after more saves ({Kept(first)})");

        // It can't be kept (a full disk): then nothing replaces it.
        Fresh("put-back-blocked");
        for (int progress = 1; progress <= 3; progress++) SaveFlow.TrySave(Game(progress), Slot.ONE);
        File.WriteAllBytes(SlotPath(0), first);
        var blocked = SlotPath(0) + ".kept.tmp";
        Directory.CreateDirectory(blocked);
        resets = Title().Count;
        Check(resets == 0 && File.ReadAllBytes(SlotPath(0)).AsSpan().SequenceEqual(first), "it can't be kept: the file stays where the player put it");
        Check(!SaveFlow.TrySave(Game(7), Slot.ONE) && File.ReadAllBytes(SlotPath(0)).AsSpan().SequenceEqual(first), "and a save over it is refused");
        Directory.Delete(blocked);
        Check(Title().Count == 0 && Read(0) == 2 && Kept(first) == 1, "once it can, the backup is restored and the file kept");

        Fresh("put-back-garbage");
        for (int progress = 1; progress <= 2; progress++) SaveFlow.TrySave(Game(progress), Slot.ONE);
        var bytes = new byte[SaveManager2.SAVE_DATA_SIZE];
        new Random(4).NextBytes(bytes);
        File.WriteAllBytes(SlotPath(0), bytes);
        Check(Title().Count == 0 && Read(0) == 1 && Directory.GetFiles(Folder, "*.kept-*").Length == 0, "garbage in slot 1: the backup is restored, and the garbage isn't kept");
    }

    /// The save with another date in it, ten characters as well.
    static byte[] OnDay(byte[] save, string day)
    {
        var data = new SaveManager2.SaveData();
        data.Init();
        File.WriteAllBytes(SlotPath(2), save);
        Read(2, out data);
        File.Delete(SlotPath(2));
        var changed = (byte[])save.Clone();
        System.Text.Encoding.UTF8.GetBytes(day).CopyTo(changed, save.AsSpan().LastIndexOf(System.Text.Encoding.UTF8.GetBytes(new string(data.saveYMD))));
        return changed;
    }

    /// Saves from REROLL on a PC, beside the port's own.
    void BroughtIn()
    {
        Fresh("pc");
        SaveFlow.TrySave(Game(50), Slot.TWO);
        var (pcSlot, pcSystem) = (File.ReadAllBytes(SlotPath(1)), File.ReadAllBytes(SystemPath));

        Fresh("brought-slot");
        SaveFlow.TrySave(Game(1), Slot.ONE);
        File.WriteAllBytes(SlotPath(1), pcSlot);
        int resets = Title().Count;
        Check(resets == 0 && Read(0) == 1 && Read(1) == 50, $"a PC save copied into unused slot 2 loads beside slot 1 ({Read(0)} {Read(1)}, {resets} reset)");

        // The player goes on in REROLL, and copies the newer save over again.
        var newer = OnDay(pcSlot, "2031/01/02");
        File.WriteAllBytes(SlotPath(1), newer);
        resets = Title().Count;
        Check(resets == 0 && Read(0) == 1 && File.ReadAllBytes(SlotPath(1)).AsSpan().SequenceEqual(newer), $"a newer one copied over it loads too ({Read(1)}, {resets} reset)");
        File.WriteAllBytes(SlotPath(1), pcSlot);
        resets = Title().Count;
        Check(resets == 0 && File.ReadAllBytes(SlotPath(1)).AsSpan().SequenceEqual(pcSlot), $"and the first again ({Read(1)}, {resets} reset)");
        File.Delete(SlotPath(1));
        Title();
        File.WriteAllBytes(SlotPath(1), newer);
        resets = Title().Count;
        Check(resets == 0 && File.ReadAllBytes(SlotPath(1)).AsSpan().SequenceEqual(newer), $"and one copied after the slot's file was deleted ({Read(1)}, {resets} reset)");
        Check(Directory.GetFiles(Folder, "*.kept-*").Length == 0, "none of them needed a copy");
        var system = new SystemSaveData();
        SaveManager2.SystemLoad(ref system);
        SaveManager2.SystemSave(ref system); // as the first tutorial does
        var damaged = (byte[])newer.Clone();
        damaged[1_000_000] ^= 0x40;
        File.WriteAllBytes(SlotPath(1), damaged);
        resets = Title().Count;
        Check(resets == 1 && Read(1) == null && Kept(damaged) == 1, $"the same save with one bit wrong is still damaged ({resets} reset)");
        File.WriteAllBytes(SlotPath(1), newer);
        resets = Title().Count;
        Check(resets == 0 && Read(1) == 50, $"a save copied into a slot that was reset loads ({Read(1)}, {resets} reset)");
        SaveFlow.TrySave(Game(51), Slot.TWO);
        SaveFlow.TrySave(Game(52), Slot.TWO);
        File.WriteAllBytes(SlotPath(1), pcSlot);
        resets = Title().Count;
        Check(resets == 0 && Read(1) == 51 && Kept(pcSlot) == 1, $"once the port saved there, its backup comes back and the file is kept ({Read(1)}, {resets} reset)");

        // Emptied by hand, as the setup help says: a slot's file alone comes back from its backup.
        Fresh("emptied");
        for (int progress = 1; progress <= 3; progress++) SaveFlow.TrySave(Game(progress), Slot.TWO);
        File.Delete(SlotPath(1));
        resets = Title().Count;
        Check(resets == 0 && Read(1) == 2, $"slot 2 without its file: the backup comes back ({Read(1)}, {resets} reset)");
        foreach (var end in new[] { "", ".bak" }) File.Delete(SlotPath(1) + end);
        resets = Title().Count;
        Check(resets == 0 && Read(1) == null && !File.Exists(SlotPath(1)) && Title().Count == 0, $"without its file and its backup it is empty, and stays so ({resets} reset)");
        Check(SaveFlow.TrySave(Game(7), Slot.TWO) && Title().Count == 0 && Read(1) == 7, $"and takes a new game ({Read(1)})");

        Fresh("brought-garbage");
        SaveFlow.TrySave(Game(1), Slot.ONE);
        var bytes = new byte[SaveManager2.SAVE_DATA_SIZE];
        new Random(4).NextBytes(bytes);
        File.WriteAllBytes(SlotPath(1), bytes);
        resets = Title().Count;
        Check(resets == 1 && Read(0) == 1 && Read(1) == null, $"garbage copied there is still damaged ({resets} reset)");

        for (int saves = 1; saves <= 3; saves++)
        {
            Fresh("brought-system-" + saves);
            for (int progress = 1; progress <= saves; progress++) SaveFlow.TrySave(Game(progress), Slot.ONE);
            File.WriteAllBytes(SlotPath(1), pcSlot);
            File.WriteAllBytes(SystemPath, pcSystem);
            resets = Title().Count;
            Check(resets == 0 && Read(0) == saves && Read(1) == 50, $"a PC's systemData and slot 2, over slot 1 saved {saves} times: both keep their newest save ({Read(0)} {Read(1)}, {resets} reset)");
        }

        // A PC that used slot 1 as well: its systemData has a checksum of its own for it, and none of the port's keys.
        Fresh("pc-both");
        SaveFlow.TrySave(Game(40), Slot.ONE);
        SaveFlow.TrySave(Game(50), Slot.TWO);
        pcSlot = File.ReadAllBytes(SlotPath(1));
        var written = new SystemSaveData();
        SafeSave.Parse(written, File.ReadAllBytes(SystemPath));
        var plain = new SystemSaveData();
        foreach (var key in new[] { "eula", "crcSlot1", "crcSlot2", "crcSlot3", "version_day" }) plain.SetData(key, written.GetData(key));
        pcSystem = plain.GetBytes();
        for (int saves = 1; saves <= 3; saves++)
        {
            Fresh("brought-both-" + saves);
            SaveFlow.TrySave(Game(9), Slot.THREE);
            for (int progress = 1; progress <= saves; progress++) SaveFlow.TrySave(Game(progress), Slot.ONE);
            var newest = File.ReadAllBytes(SlotPath(0));
            File.WriteAllBytes(SlotPath(1), pcSlot);
            File.WriteAllBytes(SystemPath, pcSystem);
            resets = Title().Count;
            Check(resets == 0 && Read(0) == saves && Read(1) == 50 && Read(2) == 9, $"the same from a PC that used slot 1 too, over slot 1 saved {saves} times ({Read(0)} {Read(1)} {Read(2)}, {resets} reset)");
            resets = Title().Count;
            Check(resets == 0 && Read(0) == saves, $"and at the next start ({Read(0)}, {resets} reset)");
            if (saves == 1) continue;
            // From here on it is the port's own again: what is damaged later still comes back from the backup.
            newest[1_000_000] ^= 0x40;
            File.WriteAllBytes(SlotPath(0), newest);
            resets = Title().Count;
            Check(resets == 0 && Read(0) == saves - 1, $"damaged after that, slot 1 comes back from its backup ({Read(0)}, {resets} reset)");
        }

        // The slot's file is damaged, and its backup is the one the port recorded last.
        Fresh("brought-both-damaged");
        for (int progress = 1; progress <= 2; progress++) SaveFlow.TrySave(Game(progress), Slot.ONE);
        File.WriteAllBytes(SlotPath(0), bytes);
        File.WriteAllBytes(SlotPath(1), pcSlot);
        File.WriteAllBytes(SystemPath, pcSystem);
        resets = Title().Count;
        Check(resets == 0 && Read(0) == 1 && Read(1) == 50, $"garbage in slot 1 beside a PC's systemData: its backup comes back ({Read(0)} {Read(1)}, {resets} reset)");

        // Another slot was saved since: systemData.bak then records that backup as one.
        foreach (var (what, there) in new[] { ("garbage", bytes), ("another PC save", OnDay(pcSlot, "2031/01/02")) })
        {
            Fresh("brought-both-earlier-" + what);
            for (int progress = 1; progress <= 2; progress++) SaveFlow.TrySave(Game(progress), Slot.TWO);
            SaveFlow.TrySave(Game(9), Slot.THREE);
            File.WriteAllBytes(SlotPath(1), there);
            File.WriteAllBytes(SystemPath, pcSystem);
            resets = Title().Count;
            Check(resets == 0 && Read(1) == 1 && Read(2) == 9 && (what == "garbage" || Kept(there) == 1), $"{what} over slot 2, saved before slot 3, beside a PC's systemData: its backup comes back ({Read(1)} {Read(2)}, {resets} reset)");
        }

        // Another program holds slot 1 while the title first looks: what it repairs meanwhile must not make the PC's record the port's.
        for (int saves = 1; saves <= 2; saves++)
        {
            Fresh("brought-both-held-" + saves);
            SaveFlow.TrySave(Game(9), Slot.THREE);
            for (int progress = 1; progress <= saves; progress++) SaveFlow.TrySave(Game(progress), Slot.ONE);
            File.WriteAllBytes(SlotPath(1), pcSlot);
            File.WriteAllBytes(SystemPath, pcSystem);
            using (new Unavailable(SlotPath(0))) resets = Title().Count;
            resets += Title().Count;
            Check(resets == 0 && Read(0) == saves && Read(1) == 50 && Read(2) == 9, $"slot 1, saved {saves} times, can't be opened at first beside a PC's systemData: it keeps its newest save ({Read(0)} {Read(1)} {Read(2)}, {resets} reset)");
        }

        // Profiles older than the port's own keys: nothing says that systemData is a PC's, so a backup still comes back.
        Fresh("no-own-keys");
        for (int progress = 1; progress <= 3; progress++) SaveFlow.TrySave(Game(progress), Slot.ONE);
        foreach (var path in new[] { SystemPath, SystemPath + ".bak" })
        {
            SafeSave.Parse(written, File.ReadAllBytes(path));
            foreach (var key in new[] { "eula", "crcSlot1", "crcSlot2", "crcSlot3", "version_day" }) plain.SetData(key, written.GetData(key));
            File.WriteAllBytes(path, plain.GetBytes());
        }
        damaged = File.ReadAllBytes(SlotPath(0));
        damaged[1_000_000] ^= 0x40;
        File.WriteAllBytes(SlotPath(0), damaged);
        resets = Title().Count;
        Check(resets == 0 && Read(0) == 2, $"one bit wrong in a profile older than the port's own keys: its backup comes back ({Read(0)}, {resets} reset)");
    }

    /// The game went back to a slot's backup. A save the player then puts in the emptied slot is another one, not a damaged one.
    void AfterABackup()
    {
        foreach (var how in new[] { "restored", "renamed" })
        {
            Fresh("after-backup-" + how);
            SaveFlow.TrySave(Game(1), Slot.ONE);
            var other = OnDay(File.ReadAllBytes(SlotPath(0)), "2031/01/02");
            SaveFlow.TrySave(Game(2), Slot.ONE);
            SaveFlow.TrySave(Game(3), Slot.ONE);
            if (how == "restored") File.WriteAllBytes(SlotPath(0), other);
            else File.Move(SlotPath(0) + ".bak", SlotPath(0), true);
            int resets = Title().Count;
            Check(resets == 0 && Read(0) == 2, $"backup {how}: the game goes on from it ({Read(0)}, {resets} reset)");
            var backup = File.ReadAllBytes(SlotPath(0));
            // The same save with one bit wrong, and no backup: still damaged.
            var damaged = (byte[])backup.Clone();
            damaged[1_000_000] ^= 0x40;
            var system = (File.ReadAllBytes(SystemPath), File.ReadAllBytes(SystemPath + ".bak"));
            File.Delete(SlotPath(0) + ".bak");
            File.WriteAllBytes(SlotPath(0), damaged);
            Check(Title().Count == 1 && Kept(damaged) == 1, $"backup {how}: the same save with one bit wrong is damaged");
            (File.Exists(SlotPath(0) + ".bak") ? (Action)(() => File.Delete(SlotPath(0) + ".bak")) : () => { })();
            File.WriteAllBytes(SystemPath, system.Item1);
            File.WriteAllBytes(SystemPath + ".bak", system.Item2);
            File.WriteAllBytes(SlotPath(0), other);
            resets = Title().Count;
            Check(resets == 0 && File.ReadAllBytes(SlotPath(0)).AsSpan().SequenceEqual(other), $"backup {how}: another save put into the emptied slot loads ({Read(0)}, {resets} reset)");
        }
    }

    // ---- fuzz ----

    /// What a slot's file and its backup hold: the progress saved, or null for no save (never written, reset, damaged).
    /// Also: saves a damaged slot may come back as, when it isn't certain which backup survived.
    sealed class Held { public int? Main, Backup; public bool MainOk = true, BackupOk = true, Flipped; public readonly HashSet<int?> Also = new(); }

    void Fuzz(int seed, int ops)
    {
        var random = new Random(seed);
        var log = new List<string>();
        var held = new[] { new Held(), new Held(), new Held() };
        int progress = 0;
        string wrong = null;
        Fresh("fuzz-" + seed);
        var game = Game(0);
        int known = -1;
        bool autosave = true;
        SaveFlow.TitleOpened();

        // Every save first repairs what it can, in the other slots too.
        void Repaired()
        {
            foreach (var h in held) if (!h.MainOk && h.BackupOk && h.Backup != null) (h.Main, h.MainOk) = (h.Backup, true);
        }
        void Committed(int slot)
        {
            Repaired();
            var h = held[slot];
            h.Also.Add(h.Main); h.Also.Add(h.Backup);
            (h.Backup, h.BackupOk) = (h.Main, h.MainOk);
            (h.Main, h.MainOk) = (game.siMission[1].u16ClearCount, true);
        }
        Dictionary<string, byte[]> Snapshot() => Directory.Exists(Folder)
            ? Directory.GetFiles(Folder).Where(f => !f.EndsWith(".tmp")).ToDictionary(f => f, File.ReadAllBytes) : new();
        void Relaunch(string why)
        {
            static bool Reads(string path) => File.Exists(path) && SafeSave.Parse(new SystemSaveData(), File.ReadAllBytes(path));
            bool systemLost = !Reads(SystemPath), bothLost = systemLost && !Reads(SystemPath + ".bak");
            // What the player had: a damaged slot may be its backup, or reset when that is no good either.
            var expected = new HashSet<int?>[3];
            for (int slot = 0; slot < 3; slot++)
            {
                var h = held[slot];
                expected[slot] = new HashSet<int?>();
                if (h.MainOk) expected[slot].Add(h.Main);
                else if (h.BackupOk && h.Backup != null) expected[slot].Add(h.Backup);
                else expected[slot].Add(null);
                // The backup of systemData is one save older, so a flipped bit in the newest save can't be told from that save.
                if (!h.MainOk && (!h.BackupOk || (h.Flipped && systemLost))) { expected[slot].UnionWith(h.Also); expected[slot].Add(null); }
                // Nothing says a blank slot is meant to be blank: its backup comes back.
                if (bothLost && h.Main == null) expected[slot].UnionWith(h.Also);
            }
            Title();
            for (int slot = 0; slot < 3; slot++)
            {
                var now = Read(slot);
                if (!expected[slot].Contains(now))
                    wrong ??= $"after {why}, slot {slot + 1} holds {now?.ToString() ?? "nothing"}, not {string.Join(" or ", expected[slot].Select(e => e?.ToString() ?? "nothing"))}";
                var h = held[slot];
                (h.Main, h.MainOk) = (now, true);
            }
            if (Title().Count > 0) wrong ??= $"after {why}, a second launch reset a slot";
            for (int slot = 0; slot < 3; slot++)
                held[slot] = new Held { Main = Read(slot), Backup = null, BackupOk = false };
            // Backups: keep only what the next damage could prove, from the files themselves.
            for (int slot = 0; slot < 3; slot++)
                if (File.Exists(SlotPath(slot) + ".bak"))
                {
                    var bytes = File.ReadAllBytes(SlotPath(slot) + ".bak");
                    var system = new SystemSaveData();
                    if (SaveManager2.SystemLoad(ref system) && system.GetData("crcBackup" + (slot + 1)) == MyUtility.Crc32(bytes, 0, bytes.Length).ToString())
                        (held[slot].Backup, held[slot].BackupOk) = (ProgressIn(bytes), true);
                    else if (bytes.Length == SaveManager2.SAVE_DATA_SIZE) held[slot].Also.Add(ProgressIn(bytes));
                }
            game = Game(0);
            known = -1;
            SaveFlow.TitleOpened();
        }

        for (int op = 0; op < ops && wrong == null; op++)
        {
            int slot = random.Next(3);
            string step = null;
            try
            {
                switch (random.Next(13))
                {
                    case 0 or 1 or 2: // play, arrive on the planet
                    {
                        game.siMission[1].u16ClearCount = ++progress;
                        step = $"play to {progress}, autosave {(autosave ? "on" : "off")}, slot {known + 1}";
                        var before = Enumerable.Range(0, 3).Select(s => File.Exists(SlotPath(s)) ? File.GetLastWriteTimeUtc(SlotPath(s)) : default).ToArray();
                        // A slot of a game: one that loads, or a damaged one whose backup does.
                        static bool Loads(string path) => File.Exists(path) && new FileInfo(path).Length == SaveManager2.SAVE_DATA_SIZE && ProgressIn(File.ReadAllBytes(path)) != null;
                        var games = Enumerable.Range(0, 3).Select(s => Loads(SlotPath(s)) || !held[s].MainOk && Loads(SlotPath(s) + ".bak")).ToArray();
                        int unused = Enumerable.Range(0, 3).FirstOrDefault(s => !File.Exists(SlotPath(s)) && !File.Exists(SlotPath(s) + ".bak"), -1);
                        if (!SaveFlow.AutosaveOnArrival(game)) wrong ??= "autosave failed";
                        if (autosave && known < 0) // a new game takes the first empty slot
                        {
                            known = SaveFlow.CurrentSlot;
                            step += $", new game took slot {known + 1}";
                            if (known >= 0 && games[known]) wrong ??= $"a new game took slot {known + 1}, which held a game";
                            if (unused >= 0 && (known < 0 || known > unused)) wrong ??= $"a new game took slot {known + 1}, not the empty slot {unused + 1}";
                            if (known >= 0 && Read(known) != progress) wrong ??= $"a new game's save isn't in slot {known + 1}";
                        }
                        else if (SaveFlow.CurrentSlot != known) wrong ??= $"the slot being played is {SaveFlow.CurrentSlot + 1}, not {known + 1}";
                        for (int s = 0; s < 3; s++)
                            if ((File.Exists(SlotPath(s)) ? File.GetLastWriteTimeUtc(SlotPath(s)) : default) != before[s] != (autosave && s == known) && held[s].MainOk)
                                wrong ??= $"autosave wrote slot {s + 1} wrongly";
                        if (autosave && known >= 0) Committed(known);
                        break;
                    }
                    case 3 or 4: // save by hand (the slot becomes the one being played)
                        step = $"save {game.siMission[1].u16ClearCount} to slot {slot + 1}";
                        if (!SaveFlow.TrySave(game, (Slot)slot)) wrong ??= "save failed";
                        SaveFlow.Saved((Slot)slot);
                        known = slot;
                        Committed(slot);
                        break;
                    case 5: // load
                    {
                        step = $"load slot {slot + 1}";
                        if (!held[slot].MainOk || Read(slot, out var data) == null) break;
                        Take(game, data);
                        SaveFlow.Saved((Slot)slot);
                        known = slot;
                        break;
                    }
                    case 6:
                        autosave = !autosave;
                        step = $"autosave {(autosave ? "on" : "off")}";
                        GS.TrySet("autosave", autosave);
                        break;
                    case 7: // the write is refused part way (a locked or full disk), then works again
                    {
                        var blocked = random.Next(3) switch { 0 => SlotPath(slot) + ".tmp", 1 => SystemPath + ".save.tmp", _ => SafeSave.StagedBackup(SlotPath(slot)) };
                        step = $"save to slot {slot + 1} refused at {Path.GetFileName(blocked)}";
                        if (!File.Exists(SlotPath(slot)) || held.Any(h => !h.MainOk)) break;
                        var before = Snapshot();
                        File.Delete(blocked);
                        Directory.CreateDirectory(blocked);
                        int was = game.saveSlotIndex;
                        bool saved = SaveFlow.TrySave(game, (Slot)slot);
                        Directory.Delete(blocked);
                        Repaired();
                        if (saved) wrong ??= "a refused save reported success";
                        if (game.saveSlotIndex != was) wrong ??= "a refused save changed the slot being played";
                        foreach (var name in new[] { SlotPath(slot), SystemPath })
                            if (before.TryGetValue(name, out var bytes) && !File.ReadAllBytes(name).AsSpan().SequenceEqual(bytes)) wrong ??= $"a refused save changed {Path.GetFileName(name)}";
                        // The primary may already have been copied to the backup.
                        held[slot].Also.Add(held[slot].Main); held[slot].Also.Add(held[slot].Backup);
                        held[slot].BackupOk = false;
                        break;
                    }
                    case 8: // the power goes during a save: some of its four renames happened
                    {
                        if (held.Any(h => !h.MainOk)) break;
                        var before = Snapshot();
                        game.siMission[1].u16ClearCount = ++progress;
                        SaveFlow.TrySave(game, (Slot)slot);
                        var after = Snapshot();
                        var order = new[] { SlotPath(slot) + ".bak", SystemPath + ".bak", SystemPath, SlotPath(slot) };
                        int done = random.Next(5);
                        for (int i = done; i < 4; i++)
                            if (before.TryGetValue(order[i], out var bytes)) File.WriteAllBytes(order[i], bytes);
                            else File.Delete(order[i]);
                        if (done < 4) File.WriteAllBytes(SlotPath(slot) + ".tmp", after[SlotPath(slot)][..random.Next(1 << 20)]);
                        step = $"power lost {done} renames into saving {progress} to slot {slot + 1}";
                        if (done == 4) Committed(slot);
                        else held[slot].Also.Add(held[slot].Main);
                        if (done < 4) (held[slot].Backup, held[slot].BackupOk) = done > 0 ? (held[slot].Main, held[slot].MainOk) : (held[slot].Backup, held[slot].BackupOk);
                        Relaunch(step);
                        break;
                    }
                    case 9: // a slot file is damaged
                    {
                        if (!File.Exists(SlotPath(slot))) break;
                        int how = random.Next(4);
                        var bytes = File.ReadAllBytes(SlotPath(slot));
                        if (how == 0) bytes = bytes[..random.Next(bytes.Length)];
                        else if (how == 1) bytes[random.Next(5000)] ^= 0x40;
                        else if (how == 2) random.NextBytes(bytes);
                        else Array.Clear(bytes);
                        File.WriteAllBytes(SlotPath(slot), bytes);
                        step = $"slot {slot + 1} {new[] { "cut", "flipped", "garbage", "blank" }[how]}";
                        held[slot].MainOk = false;
                        // One flipped bit shows only against its checksum: without it the slot may be kept.
                        if (how == 1) held[slot].Also.Add(held[slot].Main);
                        held[slot].Flipped = how == 1;
                        break;
                    }
                    case 10: // system data is damaged, then the game starts again
                    {
                        int how = random.Next(3), which = random.Next(3); // the file, its backup, both
                        foreach (var path in new[] { SystemPath, SystemPath + ".bak" })
                        {
                            if (!File.Exists(path) || (which == 0 && path != SystemPath) || (which == 1 && path == SystemPath)) continue;
                            if (how == 0) File.Delete(path);
                            else if (how == 1) File.WriteAllBytes(path, Array.Empty<byte>());
                            else { var b = File.ReadAllBytes(path); random.NextBytes(b); File.WriteAllBytes(path, b); }
                        }
                        step = $"systemData {new[] { "deleted", "emptied", "garbage" }[how]} ({new[] { "main", "backup", "both" }[which]})";
                        Relaunch(step);
                        break;
                    }
                    case 11: step = "quit and relaunch"; Relaunch(step); break;
                    case 12: step = "new game"; game = Game(0); known = -1; SaveFlow.TitleOpened(); break;
                }
            }
            catch (Exception e) { wrong ??= e.ToString(); }
            log.Add(step ?? "-");
            if (args.Contains("--files")) GD.Print($"[files] {op} {step}: {Files()}");
        }
        Check(wrong == null, wrong == null ? $"fuzz seed {seed}: {ops} steps" : $"fuzz seed {seed}: {wrong}\n      " + string.Join("\n      ", log.TakeLast(12)));
        try { Directory.Delete(UnityEngine.Application.UserRoot, true); } catch (Exception) { }
    }

    // --files: every file's progress and whether system data vouches for it.
    static string Files()
    {
        if (!Directory.Exists(Folder)) return "";
        var system = new SystemSaveData();
        bool read = SaveManager2.ExistSystemData() && SaveManager2.SystemLoad(ref system);
        return (read ? "system ok" : "system bad") + string.Concat(Enumerable.Range(0, 3).SelectMany(slot => new[] { "", ".bak" }.Select(kind =>
        {
            var path = SlotPath(slot) + kind;
            if (!File.Exists(path)) return "";
            var bytes = File.ReadAllBytes(path);
            string crc = MyUtility.Crc32(bytes, 0, bytes.Length).ToString();
            string by = crc == system.GetData("crcSlot" + (slot + 1)) ? "slot" : crc == system.GetData("crcBackup" + (slot + 1)) ? "backup" : "unknown";
            return $" {slot + 1}{kind}={(bytes.Length == SaveManager2.SAVE_DATA_SIZE ? ProgressIn(bytes) : "short")}:{by}";
        })));
    }

    /// The progress a file's bytes load as, or null for a reset slot.
    static int? ProgressIn(byte[] bytes)
    {
        var before = UnityEngine.Application.UserRoot;
        try
        {
            UnityEngine.Application.UserRoot = before + "-probe";
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(SlotPath(0), bytes);
            var data = new SaveManager2.SaveData();
            data.Init();
            return SafeSave.LoadSlot(ref data, Slot.ONE, out _) ? data.siMission[1].u16ClearCount : null;
        }
        finally
        {
            Directory.Delete(UnityEngine.Application.UserRoot, true);
            UnityEngine.Application.UserRoot = before;
        }
    }

    // ---- full disk ----

    void FullDisk()
    {
        Fresh("full");
        var filler = Path.Combine(scratch, "filler");
        var drive = new DriveInfo(scratch);
        GS.TrySet("autosave", true);
        SaveFlow.TrySave(Game(1), Slot.ONE);
        SaveFlow.TrySave(Game(2), Slot.ONE);
        SaveFlow.TrySave(Game(5), Slot.TWO);
        int current = 2, refused = 0, kept = 0;
        for (long room = 0; room <= 20 << 20; room += 1 << 20)
        {
            using (var file = File.Create(filler)) file.SetLength(0);
            Fill(filler, drive, room);
            long free = drive.AvailableFreeSpace;
            var game = Game(current + 1);
            bool saved = SaveFlow.TrySave(game, Slot.ONE);
            GS.TrySet("lastSlot", 0);
            var left = Directory.GetFiles(Folder, "*.tmp").Concat(Directory.GetFiles(UnityEngine.Application.UserRoot, "*.tmp")).Select(f => $"{Path.GetFileName(f)} {new FileInfo(f).Length}").ToArray();
            if (saved) current++; else refused++;
            if (!saved) Check(SaveTrouble.reason == SaveTrouble.FullText, $"{free >> 10} KB free: it says the disk is full");
            Check(left.Length == 0, $"{free >> 10} KB free: {(saved ? "saved" : "refused")}, no part-written file keeps the room ({string.Join(", ", left)})");
            // The next launch, still full: every save is still there.
            var reset = Title();
            if (reset.Count == 0 && Read(0) == current && Read(1) == 5) kept++;
            else Check(false, $"{free >> 10} KB free: slot 1 holds {Read(0)} not {current}, slot 2 {Read(1)}, reset {string.Join(",", reset)}");
            File.Delete(filler);
        }
        Check(refused > 0 && current > 2, $"{refused} saves refused, {current - 2} written, {kept} launches with every save");
        Check(SaveFlow.TrySave(Game(99), Slot.ONE) && Read(0) == 99, "with room again, saving works");
        Check(GS.Get("autosave", false), "settings.json is still whole");
    }

    static void Fill(string path, DriveInfo drive, long room)
    {
        var block = new byte[1 << 16];
        new Random(1).NextBytes(block);
        using var file = new FileStream(path, FileMode.Create, System.IO.FileAccess.Write, FileShare.None, 1);
        try { while (drive.AvailableFreeSpace > room + block.Length) { file.Write(block); file.Flush(true); } }
        catch (IOException) { }
    }
}
