using System;
using System.IO;
using System.Linq;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Setup;
using GS = KatamariReroll.Platform.GameSettings;
using Ach = KatamariReroll.Platform.LocalAchievements;

namespace KatamariReroll.Tests;

/// The player's data, from spec/persistence.qnt; headless, in scratch folders only. Run with HOME
/// pointing at a scratch folder too: AppFolder's module initializer moves HOME's real old folder
/// in every process.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/persistence_contract.tscn
/// - settings.json: a value another copy of the game saved is not written back over; a file that
///   won't parse is kept as settings.json.unreadable, not replaced by one key.
/// - What settings.json refused is written when there is room again; one that can't be read leaves autosave
///   off until the player turns it on; one held for three seconds is waited for.
/// - achievements.json: unlocks only accumulate; one another copy saved, or one this copy couldn't
///   read at startup, is kept; a failed read writes nothing; a file that won't parse is kept aside.
/// - REROLL's settings files: a shorter input.setting replaces the old one whole and decrypts; a
///   settings file that can't be read no longer stops the launch.
/// - The old-named folder: saves and settings move even when game-data can't; an old log moves in
///   under another name; a Save folder is never split; a fresh start's Save folder is put aside.
/// - First-run setup saves the preset it shows, and a rerun keeps the player's own switches.
/// - A debug-seeded slot gets the same known-slot autosave path as a title continue.
/// - Renames (FileRetry): a briefly locked file (Windows antivirus, indexer) is retried a few
///   times; a lasting failure, a missing file and other errors are not hidden.
/// - The game-code edit list applies to CRLF decompiler output (Windows) as to LF.
public partial class PersistenceContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    string scratch;
    string Fresh(string name)
    {
        var dir = Path.Combine(scratch, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public override async void _Ready()
    {
        scratch = Path.Combine(Path.GetTempPath(), "rocknreroll-persistence-contract-" + Guid.NewGuid().ToString("N"));
        var oldRoot = UnityEngine.Application.UserRoot;
        int code = 0;
        try
        {
            Settings();
            DebugSeededAutosave();
            Achievements();
            SettingFiles();
            NoSettingFolder();
            RefusedThenRoom();
            NotReadable();
            HeldForThreeSeconds();
            ClosedAtStart();
            Folders();
            UnreachableSaves();
            await FirstRun();
            await MissingKeys();
            Retries();
            EditListLineEndings();
            GD.Print($"persistence-contract: PASS {checks}");
        }
        catch (Exception e) { GD.PrintErr("persistence-contract: FAIL " + e); code = 1; }
        finally
        {
            UnityEngine.Application.UserRoot = oldRoot;
            try { Restore(scratch); Directory.Delete(scratch, true); } catch (Exception) { }
        }
        GetTree().Quit(code);
    }

    /// A settings.json without a switch's key (written by the game before setup saved
    /// anything, or by a version that didn't have the switch yet) reads as its preset.
    async System.Threading.Tasks.Task MissingKeys()
    {
        // Switches a preset doesn't decide: sound is the player's own, the US three need a disc.
        var own = new[] { "sound", "dub", "voices", "signs" };
        foreach (var preset in new[] { "chef", "original" })
        {
            string at = "{\"preset\": \"" + preset + "\", \"lastSlot\": 0}";
            UnityEngine.Application.UserRoot = Fresh("missing-" + preset);
            File.WriteAllText(Path.Combine(UnityEngine.Application.UserRoot, "settings.json"), at);
            var panel = new Control();
            AddChild(panel);
            var screen = new SetupScreen(panel);
            screen.Start(new[] { "--reason", "update" }, standalone: false);
            SettingsOverlay.Wire(screen);
            screen.LoadSaved();
            var toggles = (System.Collections.Generic.Dictionary<string, bool>)typeof(SetupScreen)
                .GetField("toggles", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(screen);
            var read = toggles.Where(entry => !own.Contains(entry.Key)).ToDictionary(entry => entry.Key, entry => entry.Value);
            typeof(SetupScreen).GetMethod("ApplyPreset", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(screen, null);
            var wrong = read.Where(entry => toggles[entry.Key] != entry.Value).Select(entry => entry.Key).ToArray();
            Check(wrong.Length == 0, $"{preset}: a switch never saved reads as the preset sets it (wrong: {string.Join(", ", wrong)})");
            panel.QueueFree();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) _ = GS.PadSharing;
            Check(GC.GetAllocatedBytesForCurrentThread() == before, $"{preset}: reading it allocates nothing (input polling)");
        }
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    void Retries()
    {
        int calls = 0;
        KatamariReroll.Platform.FileRetry.Run(() => { if (++calls < 3) throw new IOException("in use by another process"); }, delayMs: 1);
        Check(calls == 3, "retry: two transient IOExceptions, then the rename succeeds");
        calls = 0;
        KatamariReroll.Platform.FileRetry.Run(() => { if (++calls < 2) throw new UnauthorizedAccessException("access denied"); }, delayMs: 1);
        Check(calls == 2, "retry: a transient UnauthorizedAccessException is retried");
        Exception Fails(Exception thrown)
        {
            calls = 0;
            try { KatamariReroll.Platform.FileRetry.Run(() => { calls++; throw thrown; }, delayMs: 1); }
            catch (Exception e) { return e; }
            return null;
        }
        var lasting = new UnauthorizedAccessException("locked");
        Check(Fails(lasting) == lasting && calls == KatamariReroll.Platform.FileRetry.Tries, $"retry: a lasting failure is rethrown after {KatamariReroll.Platform.FileRetry.Tries} tries");
        Check(Fails(new FileNotFoundException("gone")) is FileNotFoundException && calls == 1, "retry: a missing file is not retried");
        Check(Fails(new InvalidOperationException("bug")) is InvalidOperationException && calls == 1, "retry: other errors are not retried");
        // A real rename over an existing file still replaces it.
        var dir = Fresh("retry");
        File.WriteAllText(Path.Combine(dir, "a.tmp"), "new");
        File.WriteAllText(Path.Combine(dir, "a"), "old");
        KatamariReroll.Platform.FileRetry.Move(Path.Combine(dir, "a.tmp"), Path.Combine(dir, "a"));
        Check(File.ReadAllText(Path.Combine(dir, "a")) == "new" && !File.Exists(Path.Combine(dir, "a.tmp")), "retry: Move replaces the old file");
    }

    void DebugSeededAutosave()
    {
        var user = Fresh("debug-seeded-autosave");
        UnityEngine.Application.UserRoot = user;
        GS.Set("autosave", true);

        // This is the original-format slot ONE that --unlock-through seeds.
        var seeded = new SaveManager2.SaveData();
        seeded.Init();
        var global = new GlobalWork
        {
            saveSlotIndex = seeded.saveSlotIndex,
            u32MoonMaxSize = seeded.u32MoonMaxSize,
            u32KataMaxSize = seeded.u32KataMaxSize,
            siMission = seeded.siMission,
            siGame = seeded.siGame,
            isVibration = seeded.isVibration,
            moveType = seeded.s32MoveType,
            isStereo = seeded.isStereo,
            bgmVolume = seeded.bgmVolume,
            seVolume = seeded.seVolume,
            saveYMD = seeded.saveYMD,
            saveTime = seeded.saveTime,
            u8Sw1stMakikomi = seeded.u8Sw1stMakikomi,
            u8Sw1stKuzure = seeded.u8Sw1stKuzure,
            u8Sw1stMvMonoSuccess = seeded.u8Sw1stMvMonoSuccess,
            u8Sw1stMvMonoFailure = seeded.u8Sw1stMvMonoFailure,
            u8Sw1stRest = seeded.u8Sw1stRest,
            u8Sw1stWater = seeded.u8Sw1stWater,
            u8Sw1stPhoto = seeded.u8Sw1stPhoto,
        };
        SaveManager2.SwitchInit();
        SaveManager2.Save(global, SaveManager2.Slot.ONE, emptyMode: false);

        // A clear happens after the seed. It must not reach disk until the
        // seeded slot takes the same SaveFlow path as title continue.
        global.siMission[1].u16ClearCount = 2;
        Check(KatamariReroll.Host.SaveFlow.AutosaveOnArrival(global), "an unselected debug seed does not fail autosave");
        var beforeKnown = new SaveManager2.SaveData();
        beforeKnown.Init();
        Check(SaveManager2.Load(ref beforeKnown, SaveManager2.Slot.ONE) && beforeKnown.siMission[1].u16ClearCount == 0,
            "an unselected debug seed does not overwrite slot ONE");

        // DebugProgress calls this after its successful slot-ONE load.
        KatamariReroll.Host.SaveFlow.Saved(SaveManager2.Slot.ONE);
        Check(KatamariReroll.Host.SaveFlow.AutosaveOnArrival(global), "the debug-seeded slot accepts the arrival autosave");
        var afterAutosave = new SaveManager2.SaveData();
        afterAutosave.Init();
        Check(SaveManager2.Load(ref afterAutosave, SaveManager2.Slot.ONE) && afterAutosave.siMission[1].u16ClearCount == 2,
            "a clear on a debug-seeded profile persists through slot ONE autosave");
    }

    void EditListLineEndings()
    {
        static string Sha(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        const string lf = "class A\n{\n\tint b;\n}\n";
        var json = $$"""
            {"format": "rocknreroll-editlist/1", "sources": {"A.cs": "{{Sha(lf)}}"},
             "edits": [{"file": "A.cs", "at": 3, "remove": {"count": 1, "sha256": "{{Sha("\tint b;\n")}}"},
                        "anchor": {"before": "{{Sha("{\n")}}", "after": "{{Sha("}\n")}}"}, "insert": ["\tint c;"]}]}
            """;
        const string expected = "class A\n{\n\tint c;\n}\n";
        var fromLf = KatamariReroll.Import.EditList.Apply(json, new System.Collections.Generic.Dictionary<string, string> { ["A.cs"] = lf });
        Check(fromLf["A.cs"] == expected, "edit list: LF source is edited");
        var fromCrlf = KatamariReroll.Import.EditList.Apply(json, new System.Collections.Generic.Dictionary<string, string> { ["A.cs"] = lf.Replace("\n", "\r\n") });
        Check(fromCrlf["A.cs"] == expected, "edit list: CRLF source (Windows decompile) gives the same result");
        bool refused = false;
        try { KatamariReroll.Import.EditList.Apply(json, new System.Collections.Generic.Dictionary<string, string> { ["A.cs"] = lf.Replace("\n", "\r") }); }
        catch (KatamariReroll.Import.EditList.MismatchException) { refused = true; }
        Check(refused, "edit list: lone-CR source is still refused");
    }

    static void Restore(string dir)
    {
        foreach (var d in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories))
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(d, (UnixFileMode)0b111_101_101);
    }

    void Settings()
    {
        var user = Fresh("settings");
        UnityEngine.Application.UserRoot = user;
        var path = Path.Combine(user, "settings.json");
        GS.Set("autosave", true);
        Check(GS.Get("autosave", false), "Set reads back");
        // Another copy of the game saves a different switch (its own rename over the file).
        File.WriteAllText(path, "{\"autosave\": true, \"smoothMotion\": false}");
        GS.Set("lastSlot", 2);
        var text = File.ReadAllText(path);
        Check(text.Contains("\"smoothMotion\": false"), "a switch another copy saved is kept");
        Check(GS.Get("smoothMotion", true) == false, "and this copy now reads it");
        Check(!File.Exists(path + ".tmp"), "no temporary file left");

        // A file that doesn't parse (hand-edited, say) is kept aside, not replaced silently.
        File.WriteAllText(path, "{\"autosave\": true, \"padSharing\": false,}");
        GS.Set("lastSlot", 1);
        Check(File.Exists(path + ".unreadable") && File.ReadAllText(path + ".unreadable").Contains("padSharing"), "the unreadable file is kept as settings.json.unreadable");
        Check(GS.GetInt("lastSlot", -1) == 1, "the new value is saved");
        File.WriteAllText(path, "{\"usDub\": true,,}");
        GS.Set("lastSlot", 0);
        Check(File.ReadAllText(path + ".unreadable").Contains("padSharing") && File.ReadAllText(path + ".unreadable-2").Contains("usDub"), "a second unreadable file doesn't replace the first copy");

        // Changes made while the file can't be read, or its folder can't be written, outlast the next one that can, and are saved with it.
        foreach (bool folder in new[] { false, true })
        {
            var refusing = Fresh("settings-refused-" + folder);
            UnityEngine.Application.UserRoot = refusing;
            path = Path.Combine(refusing, "settings.json");
            var by = folder ? "a locked folder" : "a locked file";
            File.WriteAllText(path, "{\"autosave\": true, \"lastSlot\": 0, \"smoothGlobe\": true}");
            using (new Unavailable(folder ? refusing : path)) Check(!GS.TrySet("autosave", false) && !GS.TrySet("lastSlot", 1) && !GS.TrySet("lastSlot", 2), by + " refuses three changes");
            Check(!GS.Get("autosave", true) && GS.GetInt("lastSlot", -1) == 2, by + ": they apply this session");
            Check(GS.TrySet("smoothGlobe", false) && !GS.Get("smoothGlobe", true), by + ": a later change is saved");
            Check(!GS.Get("autosave", true) && GS.GetInt("lastSlot", -1) == 2, by + ": the refused ones still apply");
            text = File.ReadAllText(path);
            Check(text.Contains("\"autosave\": false") && text.Contains("\"lastSlot\": 2"), by + ": and are saved with it");
        }
        // Once saved they are the file's: what another copy writes afterwards isn't written over.
        File.WriteAllText(path, "{\"autosave\": true, \"lastSlot\": 1}");
        GS.Set("smoothGlobe", true);
        Check(GS.Get("autosave", false) && GS.GetInt("lastSlot", -1) == 1, "saved once, not again over a newer file");
        // A refused change belongs to its own user folder.
        using (new Unavailable(path)) GS.TrySet("autosave", false);
        UnityEngine.Application.UserRoot = Fresh("settings-other");
        GS.Set("lastSlot", 0);
        Check(!GS.Has("autosave"), "another user folder doesn't get it");

        // A file the player locked (Finder's Locked, Windows' Read-only) stays locked: no waiting for it, as for another program.
        UnityEngine.Application.UserRoot = Fresh("settings-locked");
        path = Path.Combine(UnityEngine.Application.UserRoot, "settings.json");
        File.WriteAllText(path, "{\"autosave\": true, \"lastSlot\": 0}");
        void Lock(bool on)
        {
            if (OperatingSystem.IsWindows()) File.SetAttributes(path, on ? FileAttributes.ReadOnly : FileAttributes.Normal);
            else if (OperatingSystem.IsMacOS()) System.Diagnostics.Process.Start("/usr/bin/chflags", new[] { on ? "uchg" : "nouchg", path }).WaitForExit();
        }
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            Lock(true);
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                bool saved = GS.TrySet("autosave", false) | GS.TrySet("lastSlot", 1);
                Check(!saved && clock.ElapsedMilliseconds < 500, $"a settings.json the player locked is refused at once ({clock.ElapsedMilliseconds} ms for two changes)");
                Check(!GS.Get("autosave", true) && GS.GetInt("lastSlot", -1) == 1, "the changes apply this session");
                Check(!File.Exists(path + ".tmp"), "and leave no temporary file");
            }
            finally { Lock(false); }
            Check(GS.TrySet("smoothGlobe", false) && File.ReadAllText(path) is var unlocked && unlocked.Contains("\"autosave\": false") && unlocked.Contains("\"lastSlot\": 1"), "unlocked again, they are saved with the next one");

            // REROLL's own settings files (Display Settings, Key Assignment) the same.
            path = Path.Combine(UnityEngine.Application.UserRoot, "quality.setting");
            File.WriteAllText(path, "locked");
            Lock(true);
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                bool saved = KatamariReroll.Host.SettingFiles.TryReplace(path, new byte[] { 1 }, 0, 1);
                Check(!saved && clock.ElapsedMilliseconds < 500, $"a locked quality.setting is refused at once ({clock.ElapsedMilliseconds} ms)");
                Check(!File.Exists(path + ".tmp") && File.ReadAllText(path) == "locked", "and stays as it is, with no temporary file");
            }
            finally { Lock(false); }
            Check(KatamariReroll.Host.SettingFiles.TryReplace(path, new byte[] { 1 }, 0, 1) && File.ReadAllBytes(path) is { Length: 1 }, "unlocked, it is replaced");
        }

        // Hand-edited files: whatever they hold, reading them never throws and a save still works.
        foreach (var odd in new[] { "{\"lastSlot\": 1, \"lastSlot\": 2}", "{\"preset\": 5, \"lastSlot\": 1.0, \"autosave\": \"yes\"}", "{\"preset\": null, \"autosave\": null}", "[1]", "null", "", "\uFEFF{\"lastSlot\": 2}" })
        {
            UnityEngine.Application.UserRoot = Fresh("odd-" + checks);
            path = Path.Combine(UnityEngine.Application.UserRoot, "settings.json");
            File.WriteAllText(path, odd);
            string threw = null;
            try
            {
                _ = GS.IsFirstRun(); _ = GS.GetInt("lastSlot", -1); _ = GS.Preset; _ = GS.Autosave; _ = GS.PadSharing;
                GS.Set("lastSlot", 0);
            }
            catch (Exception e) { threw = e.GetType().Name + ": " + e.Message; }
            Check(threw == null && GS.GetInt("lastSlot", -1) == 0, $"settings.json holding {(odd == "" ? "nothing" : odd)} is read and written ({threw ?? "fine"})");
        }
    }

    static string[] Unlocked(string path) =>
        System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, bool>>(File.ReadAllText(path))
            .Where(entry => entry.Value).Select(entry => entry.Key).OrderBy(id => id, StringComparer.Ordinal).ToArray();
    static string Ids(string path) => string.Join(",", Unlocked(path));
    static void Store() { Ach.StoreStats(); Ach.FinishPendingWrites(); }

    void Achievements()
    {
        var user = Fresh("achievements");
        UnityEngine.Application.UserRoot = user;
        var path = Path.Combine(user, "achievements.json");
        Ach.SetAchievement("A");
        Store();
        Check(Ids(path) == "A", "an unlock is saved");
        Check(Directory.GetFiles(user, "achievements.json*.tmp").Length == 0, "no temporary file left");

        // Another copy of the game unlocks B and saves (its own rename over the file).
        File.WriteAllText(path, "{\"A\":true,\"B\":true}");
        Ach.SetAchievement("C");
        Store();
        Check(Ids(path) == "A,B,C", "an unlock another copy saved is kept");

        // A file that doesn't parse is kept aside; the new file still holds every unlock this copy knows.
        File.WriteAllText(path, "{\"A\":true,\"E\":true,");
        Ach.SetAchievement("D");
        Store();
        Check(File.Exists(path + ".unreadable") && File.ReadAllText(path + ".unreadable").Contains("\"E\""), "the unreadable file is kept as achievements.json.unreadable");
        Check(Ids(path) == "A,C,D", "the new file keeps this copy's unlocks");
        File.WriteAllText(path, "not json");
        Store();
        Check(File.ReadAllText(path + ".unreadable").Contains("\"E\"") && File.ReadAllText(path + ".unreadable-2") == "not json", "a second unreadable file doesn't replace the first copy");

        // A read that fails writes nothing, even over unlocks this copy never saw.
        File.WriteAllText(path, "{\"A\":true,\"C\":true,\"D\":true,\"F\":true}");
        using (new Unavailable(path))
        {
            Ach.SetAchievement("G");
            Store();
        }
        Check(Ids(path) == "A,C,D,F", "a failed read writes nothing");
        Store();
        Check(Ids(path) == "A,C,D,F,G", "the next save adds the unlock");

        // A copy that couldn't read the file at startup doesn't write over it.
        var second = Fresh("achievements-unread");
        UnityEngine.Application.UserRoot = second;
        var secondPath = Path.Combine(second, "achievements.json");
        File.WriteAllText(secondPath, "{\"A\":true,\"B\":true}");
        bool seenAtStart;
        using (new Unavailable(secondPath)) Ach.GetAchievement("A", out seenAtStart);
        Check(!seenAtStart, "this copy couldn't read the file at startup");
        Ach.SetAchievement("H");
        Store();
        Check(Ids(secondPath) == "A,B,H", "unlocks it couldn't read are kept");

        // A temporary file a crash left behind doesn't matter.
        File.WriteAllText(secondPath + "." + System.Environment.ProcessId + ".tmp", "{\"half");
        Ach.SetAchievement("I");
        Store();
        Check(Ids(secondPath) == "A,B,H,I" && Directory.GetFiles(second, "*.tmp").Length == 0, "a leftover temporary file is replaced");

        // GameDebug's clear-all removes exactly what it cleared.
        File.WriteAllText(secondPath, "{\"A\":true,\"B\":true,\"H\":true,\"I\":true,\"J\":true}");
        Ach.ClearAchievement("A");
        Ach.ClearAchievement("H");
        Store();
        Check(Ids(secondPath) == "B,I,J", "the debug clear removes only the ids it cleared");
        Ach.SetAchievement("A");
        Store();
        Check(Ids(secondPath) == "A,B,I,J", "and a later unlock comes back");
    }

    void SettingFiles()
    {
        var user = Fresh("reroll-files");
        UnityEngine.Application.UserRoot = user;
        var input = new MyGame.InputController();
        string longer = input.Encrypt("{\"keys\":[\"rewired\",\"keyboard\"],\"values\":[\"" + new string('x', 200) + "\",\"1,2,3,\"]}");
        string shorter = input.Encrypt("{\"keys\":[\"rewired\",\"keyboard\"],\"values\":[\"\",\"1,2,3,\"]}");
        Check(shorter.Length < longer.Length, "the second save is shorter");
        var fm = FileManager.Instance;
        fm.Write(FileManager.SaveTemporaryPath, "Setting/input.setting", System.Text.Encoding.UTF8.GetBytes(longer));
        fm.Write(FileManager.SaveTemporaryPath, "Setting/input.setting", System.Text.Encoding.UTF8.GetBytes(shorter));
        var back = System.Text.Encoding.UTF8.GetString(fm.Read(FileManager.SaveTemporaryPath, "Setting/input.setting"));
        Check(back == shorter, "a shorter input.setting replaces the old one whole");
        Check(input.Decrypt(back).TrimEnd('\0').EndsWith("]}"), "and decrypts");
        Check(!File.Exists(Path.Combine(FileManager.SaveTemporaryPath, "Setting/input.setting.tmp")), "no temporary file left");

        // A file an older build left with a stale tail: decoding throws, and the launch goes on.
        var stale = shorter + longer.Substring(shorter.Length);
        bool threw = false;
        try { input.Decrypt(stale); } catch (FormatException) { threw = true; }
        Check(threw, "a stale tail doesn't decode (what stopped AppStart)");
        bool loaded = false;
        KatamariReroll.Host.SettingFiles.Load(() => { input.Decrypt(stale); loaded = true; }, "input.setting");
        Check(!loaded, "SettingFiles.Load keeps the defaults instead of throwing");
    }

    /// The first save makes the Setting folder. Where it can't, REROLL's page never closed; in Chef's choice the
    /// save fails like any other that can't be written.
    void NoSettingFolder()
    {
        foreach (var preset in new[] { "chef", "original" })
        {
            var user = UnityEngine.Application.UserRoot = Fresh("no-setting-folder-" + preset);
            GS.Set("preset", preset);
            File.WriteAllText(Path.Combine(user, "Saved"), "in the way");
            string threw = null;
            bool saved = false;
            try { saved = FileManager.Instance.Write(FileManager.SaveTemporaryPath, "Setting/input.setting", new byte[] { 1 }); }
            catch (IOException e) { threw = e.GetType().Name; }
            if (preset == "chef") Check(threw == null && !saved, $"the Setting folder can't be made: the save fails and the page goes on ({threw ?? "no exception"})");
            else Check(threw != null, "Original REROLL: as in REROLL");
            File.Delete(Path.Combine(user, "Saved"));
            Check(FileManager.Instance.Write(FileManager.SaveTemporaryPath, "Setting/input.setting", new byte[] { 1 }), $"{preset}: and once it can, the next one is saved");
        }
    }

    /// Another program reads a file for a moment while the game starts: its own choices don't turn into the defaults,
    /// which the next save would write over them.
    void ClosedAtStart()
    {
        void Shortly(string path, Action read)
        {
            var shut = new Unavailable(path);
            var opens = System.Threading.Tasks.Task.Run(() => { System.Threading.Thread.Sleep(200); shut.Dispose(); });
            read();
            opens.Wait();
        }
        var user = Fresh("closed-at-start");
        var path = Path.Combine(user, "settings.json");
        File.WriteAllText(path, "{\"preset\": \"chef\", \"autosave\": false, \"lastSlot\": 2}");
        UnityEngine.Application.UserRoot = user;
        bool autosave = true;
        Shortly(path, () => autosave = GS.Autosave);
        Check(!autosave && GS.GetInt("lastSlot", -1) == 2, "settings.json closed for a moment at the start: autosave stays off");
        FileManager.Instance.Write(FileManager.SaveTemporaryPath, "Setting/input.setting", new byte[] { 7 });
        byte[] keys = null;
        Shortly(Path.Combine(FileManager.SaveTemporaryPath, "Setting/input.setting"),
            () => KatamariReroll.Host.SettingFiles.Load(() => keys = FileManager.Instance.Read(FileManager.SaveTemporaryPath, "Setting/input.setting"), "input.setting"));
        Check(keys is { Length: 1 } && keys[0] == 7, "and input.setting: the player's keys load");
        // Longer than the game waits: read as soon as it can be, for autosave must not write what the player turned off.
        user = Fresh("closed-for-long");
        path = Path.Combine(user, "settings.json");
        File.WriteAllText(path, "{\"preset\": \"chef\", \"autosave\": false}");
        UnityEngine.Application.UserRoot = user;
        using (new Unavailable(path)) { autosave = GS.Autosave; Check(GS.AutosaveHeld, "settings.json can't be opened: the planet says so"); }
        System.Threading.Thread.Sleep(1100);
        Check(!autosave && !GS.Autosave && !GS.AutosaveHeld, "settings.json closed for longer: autosave writes nothing meanwhile, and is off once it can be read");
        // Sound and the tutorial's pictures are applied once, at the start. The sound is really on here: only where nothing plays it.
        if (AudioServer.GetDriverName() != "Dummy") return;
        foreach (var flag in new[] { true, false })
        {
            user = Fresh("closed-for-long-sound-" + flag);
            path = Path.Combine(user, "settings.json");
            File.WriteAllText(path, "{\"preset\": \"original\", \"soundChosen\": true, \"sound\": false}");
            UnityEngine.Application.UserRoot = user;
            var capture = System.Environment.GetEnvironmentVariable("KATAMARI_CAPTURE_NO_FOCUS");
            try
            {
                System.Environment.SetEnvironmentVariable("KATAMARI_CAPTURE_NO_FOCUS", null); // the Dummy driver plays nothing
                using (new Unavailable(path))
                {
                    Host.AudioOutput.Configure(new[] { "--enable-audio" });
                    Host.TutorialFixes.ReadSwitch();
                }
                Check(!AudioServer.IsBusMute(0) && Host.TutorialFixes.EasyArt, "settings.json closed for longer: sound and Easy art as a new player has them");
                if (!flag) typeof(Host.AudioOutput).GetField("argumentOn", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).SetValue(null, false); // a player's launch
                System.Threading.Thread.Sleep(1100);
                Check(!GS.Sound && AudioServer.IsBusMute(0) && !Host.AudioOutput.Enabled, $"and the player's sound off holds once it can be read{(flag ? ", with --enable-audio" : "")}");
                Check(!Host.TutorialFixes.EasyArt, "and so does Original REROLL's tutorial");
                Host.AudioOutput.Choose(true);
                GS.Reread();
                Check(!AudioServer.IsBusMute(0) && Host.AudioOutput.Enabled, "the Sound row turns it on from there");
                Host.AudioOutput.Choose(false);
                Check(AudioServer.IsBusMute(0) && !Host.AudioOutput.Enabled, "and off, in one press");
                // Another setting is saved before anything looked again.
                user = Fresh("closed-until-saved-" + flag);
                path = Path.Combine(user, "settings.json");
                File.WriteAllText(path, "{\"soundChosen\": true, \"sound\": false}");
                UnityEngine.Application.UserRoot = user;
                using (new Unavailable(path)) Host.AudioOutput.Configure(new[] { "--enable-audio" });
                GS.Set("wideScreen", true);
                Check(AudioServer.IsBusMute(0) && !GS.Sound, "nor does a setting saved meanwhile leave it playing");
            }
            finally
            {
                System.Environment.SetEnvironmentVariable("KATAMARI_CAPTURE_NO_FOCUS", capture);
                Host.AudioOutput.Configure(System.Array.Empty<string>());
                Host.TutorialFixes.EasyArt = false;
                AudioServer.SetBusMute(0, true);
            }
        }
    }

    /// The new folder's Save folder can't be looked into: it may hold saves, so the old one doesn't take its place.
    void UnreachableSaves()
    {
        if (OperatingSystem.IsWindows()) return;
        foreach (var mode in new[] { UnixFileMode.None, UnixFileMode.UserRead })
        {
            var oldDir = Fresh("unreachable/old" + (int)mode);
            var newDir = Fresh("unreachable/new" + (int)mode);
            Put(Path.Combine(SaveDir(oldDir), "systemData"), "old sys");
            Put(Path.Combine(SaveDir(oldDir), "saveDataONE"), "old slot1");
            Put(Path.Combine(SaveDir(newDir), "systemData"), "new sys");
            Put(Path.Combine(SaveDir(newDir), "saveDataONE"), "new slot1");
            File.SetUnixFileMode(SaveDir(newDir), mode);
            Platform.AppFolder.MoveContents(oldDir, newDir);
            if (Directory.Exists(SaveDir(newDir))) File.SetUnixFileMode(SaveDir(newDir), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            foreach (var aside in Directory.GetDirectories(Path.GetDirectoryName(SaveDir(newDir)), "Save.*")) File.SetUnixFileMode(aside, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Check(File.ReadAllText(Path.Combine(SaveDir(newDir), "saveDataONE")) == "new slot1" && File.Exists(Path.Combine(SaveDir(oldDir), "saveDataONE")), $"a Save folder that can't be looked into ({mode}) stays, and so does the old one");
        }
    }

    static string SaveDir(string root) => Path.Combine(root, "reroll", "Saved", "SaveGames", "local", "Save");
    static void Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, text); }

    void Folders()
    {
        // 1. game-data can't move (read-only): saves, settings and logs still do.
        var oldDir = Fresh("move1/old");
        var newDir = Fresh("move1/new");
        Put(Path.Combine(oldDir, "game-data", "build.json"), "{}");
        Put(Path.Combine(oldDir, "reroll", "settings.json"), "{\"preset\":\"chef\"}");
        Put(Path.Combine(SaveDir(oldDir), "systemData"), "crc1");
        Put(Path.Combine(SaveDir(oldDir), "saveDataONE"), "slot1");
        Put(Path.Combine(oldDir, "logs", "godot.log"), "old log");
        Put(Path.Combine(newDir, "logs", "godot.log"), "new log");
        var blocked = new Unavailable(Path.Combine(oldDir, "game-data"));
        Platform.AppFolder.MoveContents(oldDir, newDir);
        Check(File.Exists(Path.Combine(SaveDir(newDir), "saveDataONE")) && File.Exists(Path.Combine(SaveDir(newDir), "systemData")), "saves move although game-data can't");
        Check(File.Exists(Path.Combine(newDir, "reroll", "settings.json")), "settings move although game-data can't");
        Check(File.ReadAllText(Path.Combine(newDir, "logs", "godot (old folder).log")) == "old log", "the old log moves in under another name");
        Check(File.ReadAllText(Path.Combine(newDir, "logs", "godot.log")) == "new log", "the new log is untouched");
        Check(Directory.Exists(Path.Combine(oldDir, "game-data")), "game-data stays where it couldn't move from");
        blocked.Dispose();
        Platform.AppFolder.MoveContents(oldDir, newDir);
        Check(!Directory.Exists(oldDir) && File.Exists(Path.Combine(newDir, "game-data", "build.json")), "a rerun finishes the move and removes the old folder");

        // 2. The game started on a fresh folder (EULA systemData, no slots): the old saves move in whole.
        oldDir = Fresh("move2/old");
        newDir = Fresh("move2/new");
        Put(Path.Combine(SaveDir(oldDir), "systemData"), "crc for slot one");
        Put(Path.Combine(SaveDir(oldDir), "saveDataONE"), "slot1");
        Put(Path.Combine(SaveDir(newDir), "systemData"), "fresh eula");
        Platform.AppFolder.MoveContents(oldDir, newDir);
        Check(File.ReadAllText(Path.Combine(SaveDir(newDir), "systemData")) == "crc for slot one", "the old systemData comes with its slot");
        Check(File.Exists(Path.Combine(SaveDir(newDir), "saveDataONE")), "the old slot moves");
        Check(File.ReadAllText(Path.Combine(SaveDir(newDir) + ".before-move", "systemData")) == "fresh eula", "the fresh systemData is put aside, not deleted");
        Check(!Directory.Exists(oldDir), "the old folder is gone");

        // 3. Both have saves: nothing is split; the old Save folder stays whole.
        oldDir = Fresh("move3/old");
        newDir = Fresh("move3/new");
        Put(Path.Combine(SaveDir(oldDir), "systemData"), "old sys");
        Put(Path.Combine(SaveDir(oldDir), "saveDataTWO"), "old slot2");
        Put(Path.Combine(SaveDir(newDir), "systemData"), "new sys");
        Put(Path.Combine(SaveDir(newDir), "saveDataONE"), "new slot1");
        Platform.AppFolder.MoveContents(oldDir, newDir);
        Check(!File.Exists(Path.Combine(SaveDir(newDir), "saveDataTWO")), "no old slot lands beside the new systemData");
        Check(File.ReadAllText(Path.Combine(SaveDir(oldDir), "saveDataTWO")) == "old slot2" && File.Exists(Path.Combine(SaveDir(oldDir), "systemData")), "the old save set stays whole");
        Check(File.ReadAllText(Path.Combine(SaveDir(newDir), "systemData")) == "new sys", "the new saves are untouched");

        // 4. A folder named Save that isn't REROLL's save folder is merged like any other.
        oldDir = Fresh("move4/old");
        newDir = Fresh("move4/new");
        Put(Path.Combine(oldDir, "game-data", "Save", "a.txt"), "old a");
        Put(Path.Combine(newDir, "game-data", "Save", "b.txt"), "new b");
        Platform.AppFolder.MoveContents(oldDir, newDir);
        Check(File.Exists(Path.Combine(newDir, "game-data", "Save", "a.txt")) && File.Exists(Path.Combine(newDir, "game-data", "Save", "b.txt")), "another Save folder is merged, not swapped");
        Check(!Directory.Exists(Path.Combine(newDir, "game-data", "Save.before-move")), "nothing put aside");

        // 5. The old Save folder can't move (its folder is read-only): the new one is left in place.
        oldDir = Fresh("move5/old");
        newDir = Fresh("move5/new");
        Put(Path.Combine(SaveDir(oldDir), "systemData"), "old sys");
        Put(Path.Combine(SaveDir(oldDir), "saveDataONE"), "old slot1");
        Put(Path.Combine(SaveDir(newDir), "systemData"), "fresh eula");
        Put(Path.Combine(SaveDir(newDir), "saveDataONE.tmp"), "a staged write, not a slot");
        var account = Path.GetDirectoryName(SaveDir(oldDir));
        using (new Unavailable(account)) Platform.AppFolder.MoveContents(oldDir, newDir);
        Check(File.ReadAllText(Path.Combine(SaveDir(newDir), "systemData")) == "fresh eula", "a failed move leaves the new Save folder in place");
        Check(File.Exists(Path.Combine(SaveDir(oldDir), "saveDataONE")), "and the old saves where they were");
        Platform.AppFolder.MoveContents(oldDir, newDir);
        Check(File.ReadAllText(Path.Combine(SaveDir(newDir), "saveDataONE")) == "old slot1", "the next launch moves them (a .tmp isn't a slot)");

        // 6. A launch that stopped mid-swap (old saves in Save.moving) is finished at the next launch.
        newDir = Fresh("move6/new");
        Put(Path.Combine(SaveDir(newDir) + ".moving", "systemData"), "old sys");
        Put(Path.Combine(SaveDir(newDir) + ".moving", "saveDataTWO"), "old slot2");
        Put(Path.Combine(SaveDir(newDir), "systemData"), "fresh eula");
        Platform.AppFolder.MoveContents(Path.Combine(scratch, "move6", "no-old-folder"), newDir);
        Check(File.ReadAllText(Path.Combine(SaveDir(newDir), "saveDataTWO")) == "old slot2" && !Directory.Exists(SaveDir(newDir) + ".moving"), "a stopped swap is finished");
        Check(File.ReadAllText(Path.Combine(SaveDir(newDir) + ".before-move", "systemData")) == "fresh eula", "the fresh systemData is put aside");

        // 7. An older build run again after the move: its log collides a second time and still moves.
        oldDir = Fresh("move7/old");
        newDir = Fresh("move7/new");
        Put(Path.Combine(oldDir, "logs", "godot.log"), "second old log");
        Put(Path.Combine(newDir, "logs", "godot.log"), "new log");
        Put(Path.Combine(newDir, "logs", "godot (old folder).log"), "first old log");
        Platform.AppFolder.MoveContents(oldDir, newDir);
        Check(File.ReadAllText(Path.Combine(newDir, "logs", "godot (old folder 2).log")) == "second old log", "a second old log gets the next number");
        Check(!Directory.Exists(oldDir), "and the old folder goes");
    }

    async System.Threading.Tasks.Task FirstRun()
    {
        var tree = GetTree();
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        var user = Fresh("first-run");
        UnityEngine.Application.UserRoot = user;
        bool started = false;
        var panel = new Control();
        AddChild(panel);
        var screen = new SetupScreen(panel);
        screen.Start(new[] { "--reason", "missing" }, standalone: false);
        SettingsOverlay.WireSetup(screen, () => started = true);
        // Setup's last page opens Settings before the game's own keys exist. A Mac's Hebrew layout types / on Q.
        if (OperatingSystem.IsMacOS())
        {
            var (mac, layout) = (NativeInputBackend.Mac, MacKeyLayout.Layout);
            try
            {
                NativeInputBackend.Mac = true;
                foreach (var (name, place, typed) in new[] { ("US", Key.Q, Key.Q), ("Hebrew", Key.Q, Key.Slash), ("Greek", Key.Q, Key.Semicolon), ("French", Key.A, Key.Q) })
                {
                    MacKeyLayout.Layout = "com.apple.keylayout." + name;
                    using var q = new InputEventKey { Keycode = typed, PhysicalKeycode = place, KeyLabel = typed, Pressed = true };
                    Check(screen.TabKey("L1", q) && !screen.TabKey("R1", q), $"{name}: Q changes the tab in Settings opened from setup");
                }
            }
            finally { (NativeInputBackend.Mac, MacKeyLayout.Layout) = (mac, layout); }
        }
        screen.Close();
        Check(started, "closing setup starts the game");
        Check(GS.Preset == "chef" && GS.Has("preset"), "first run saves Chef's choice");
        Check(GS.Get("autosave", false) && GS.Get("autoload", false), "Chef's autosave and autoload are saved");
        panel.QueueFree();

        // The player turns autosave off; setup opens again (an update): the switch stays off.
        GS.Set("autosave", false);
        panel = new Control();
        AddChild(panel);
        screen = new SetupScreen(panel);
        screen.Start(new[] { "--reason", "update" }, standalone: false);
        SettingsOverlay.WireSetup(screen, () => { });
        screen.Close();
        Check(!GS.Get("autosave", true), "setup again keeps the player's own switches");
        panel.QueueFree();

        // A profile from before setup saved anything: switches, no preset. Setup must not reset them.
        user = Fresh("first-run-old-profile");
        UnityEngine.Application.UserRoot = user;
        File.WriteAllText(Path.Combine(user, "settings.json"), "{\"smoothMotion\": false, \"lastSlot\": 1}");
        panel = new Control();
        AddChild(panel);
        screen = new SetupScreen(panel);
        screen.Start(new[] { "--reason", "update" }, standalone: false);
        SettingsOverlay.WireSetup(screen, () => { });
        screen.Close();
        Check(!GS.Get("smoothMotion", true) && GS.GetInt("lastSlot", -1) == 1, "setup on an older profile keeps its switches");
        Check(!GS.Has("autosave"), "and saves nothing it wasn't asked to");
        panel.QueueFree();

        // The game itself writes keys (lastSlot, the US extras) before setup ever saves
        // the switches: autosave and autoload are then the preset's, not silently off.
        user = Fresh("first-run-game-written-profile");
        UnityEngine.Application.UserRoot = user;
        File.WriteAllText(Path.Combine(user, "settings.json"), "{\"lastSlot\": 0, \"usDub\": true, \"usVoices\": true, \"usSigns\": true}");
        Check(GS.Autosave && GS.Autoload, "a profile with neither key follows Chef's choice: autosave and autoload on");
        GS.Set("autosave", false);
        Check(!GS.Autosave && GS.Autoload, "the player's own switch wins");
        user = Fresh("first-run-original-profile");
        UnityEngine.Application.UserRoot = user;
        File.WriteAllText(Path.Combine(user, "settings.json"), "{\"preset\": \"original\"}");
        Check(!GS.Autosave && !GS.Autoload, "Original REROLL never autosaves or autoloads by default");

        // A legacy profile with only usLocalization: setup must not write US switches that beat it.
        user = Fresh("first-run-legacy-us");
        UnityEngine.Application.UserRoot = user;
        File.WriteAllText(Path.Combine(user, "settings.json"), "{\"usLocalization\": true, \"lastSlot\": 1}");
        panel = new Control();
        AddChild(panel);
        screen = new SetupScreen(panel);
        screen.Start(new[] { "--reason", "update" }, standalone: false);
        SettingsOverlay.WireSetup(screen, () => { });
        screen.Close();
        Check(!GS.Has("usDub") && !GS.Has("usVoices") && !GS.Has("usSigns"), "a legacy US profile gets no US switches written");
        Check(GS.UsDub, "so usLocalization still turns the dub on");
        panel.QueueFree();

        // A first run writes the US switches only when on (off is the fallback's).
        user = Fresh("first-run-no-us");
        UnityEngine.Application.UserRoot = user;
        panel = new Control();
        AddChild(panel);
        screen = new SetupScreen(panel);
        screen.Start(new[] { "--reason", "missing" }, standalone: false);
        SettingsOverlay.WireSetup(screen, () => { });
        screen.Close();
        Check(GS.Has("autosave") && !GS.Has("usDub"), "a first run without a disc leaves the US switches unwritten");
        panel.QueueFree();

        // Two copies of the app in setup for the first time: the one closed last doesn't write over what the other saved meanwhile.
        user = Fresh("first-run-two-copies");
        UnityEngine.Application.UserRoot = user;
        panel = new Control();
        AddChild(panel);
        screen = new SetupScreen(panel);
        screen.Start(new[] { "--reason", "first" }, standalone: false);
        SettingsOverlay.WireSetup(screen, () => { });
        var others = "{\"autosave\": false, \"smoothMotion\": false, \"preset\": \"original\"}";
        File.WriteAllText(Path.Combine(user, "settings.json"), others);
        screen.Close();
        Check(File.ReadAllText(Path.Combine(user, "settings.json")) == others, "setup closed after another copy's setup leaves that one's choice");
        Check(GS.Preset == "original" && !GS.Autosave, "and goes by it");
        panel.QueueFree();

        // A switch this copy saved itself, on the way, doesn't keep the rest from being saved.
        user = Fresh("first-run-one-switch");
        UnityEngine.Application.UserRoot = user;
        panel = new Control();
        AddChild(panel);
        screen = new SetupScreen(panel);
        screen.Start(new[] { "--reason", "first" }, standalone: false);
        SettingsOverlay.WireSetup(screen, () => { });
        screen.SaveSetting("widescreen", true);
        screen.Close();
        Check(GS.Has("preset") && GS.Get("autosave", false) && GS.Get("autoload", false), "a first run with one switch changed still saves the preset and the others");
        panel.QueueFree();

        // settings.json that can't be read is not a first run: nothing is written over it.
        user = Fresh("first-run-unreadable");
        UnityEngine.Application.UserRoot = user;
        var locked = Path.Combine(user, "settings.json");
        File.WriteAllText(locked, "{\"autosave\": false, \"smoothMotion\": false}");
        var unread = new Unavailable(locked);
        panel = new Control();
        AddChild(panel);
        screen = new SetupScreen(panel);
        screen.Start(new[] { "--reason", "update" }, standalone: false);
        SettingsOverlay.WireSetup(screen, () => { });
        Check(!GS.IsFirstRun(), "an unreadable settings.json is not a first run");
        // The read failure was passing (another program had the file): setup closes once it is readable.
        unread.Dispose();
        screen.Close();
        Check(File.ReadAllText(locked) == "{\"autosave\": false, \"smoothMotion\": false}", "a profile that couldn't be read at setup isn't written over");
        // A save the file refuses: contained, and the value applies this session.
        unread = new Unavailable(locked);
        bool saved = GS.TrySet("autoload", true);
        Check(!saved && GS.Get("autoload", false), "a failed save doesn't throw and applies this session");
        screen.SaveAll();
        Check(true, "SaveAll keeps going past failed saves");
        unread.Dispose();
        Check(File.ReadAllText(locked) == "{\"autosave\": false, \"smoothMotion\": false}", "the unreadable profile is left as it was");
        panel.QueueFree();

        // Applying a preset (building the screen, the QA tour) saves nothing; only a player's pick does.
        user = Fresh("qa-tour");
        UnityEngine.Application.UserRoot = user;
        File.WriteAllText(Path.Combine(user, "settings.json"), "{\"preset\": \"chef\", \"usDub\": true}");
        panel = new Control();
        AddChild(panel);
        screen = new SetupScreen(panel);
        screen.Start(new[] { "--reason", "update" }, standalone: false);
        SettingsOverlay.Wire(screen);
        typeof(SetupScreen).GetMethod("ApplyPreset", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(screen, null);
        Check(File.ReadAllText(Path.Combine(user, "settings.json")) == "{\"preset\": \"chef\", \"usDub\": true}", "applying a preset (the QA tour's step) writes nothing");
        const System.Reflection.BindingFlags inside = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(SetupScreen).GetMethod("ChoosePreset", inside).Invoke(screen, new[] { typeof(SetupScreen).GetField("preset", inside).GetValue(screen) });
        Check(GS.Has("autosave"), "the player's pick saves the switches");
        panel.QueueFree();
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }
}
