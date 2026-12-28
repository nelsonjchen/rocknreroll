using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Godot;
using KatamariReroll.Host;
using GS = KatamariReroll.Platform.GameSettings;
using Slot = SaveManager2.Slot;

namespace KatamariReroll.Tests;

/// Which slot autosave writes (Host/SaveFlow), and that its words fit (Host/AutosaveUi). Headless,
/// in a scratch folder; run with HOME pointing at one too.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/autosave_contract.tscn
/// - A new game takes the first empty slot, and never writes a slot that holds a game or can't be read.
/// - A new game after another game in one session doesn't inherit that game's slot.
/// - Autosave follows the slot last loaded or saved; off, it writes nothing.
/// - What is changed on the planets is saved once the player is back on them, on Quit Game, and as the
///   window closes; walking in and out of their screens writes nothing, nor does anything half-finished.
/// - A write that fails claims no slot, keeps the old file, and is tried again.
/// - The house's Data screen opens at once under a write that isn't done, and reads the slots after it.
/// - A save that another copy of the game wrote to the slot being played is kept beside it, not lost, and only
///   that one: also when a hung write had the save files' lock as the slot was loaded, or its file was swapped.
/// - A write that hangs is given up on. Whenever it goes on, it changes no file, claims no slot and says nothing,
///   whatever the player did since: the title, a new game, a load, a save by hand, a mission.
/// - KATAMARI_IMPORT (default local/imported/cs): every word is in REROLL's font and fits its place.
public partial class AutosaveContract : Node
{
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    string scratch, folder;

    public override void _Ready()
    {
        scratch = Path.Combine(Path.GetTempPath(), "rocknreroll-autosave-contract-" + Guid.NewGuid().ToString("N"));
        var oldRoot = UnityEngine.Application.UserRoot;
        int code = 0;
        try
        {
            NewGames();
            UnreadableSlots();
            DriveAway();
            AfterAnotherGame();
            LoadThenSaveElsewhere();
            Off();
            TurnedOnLater();
            ClosedWithoutAutosave();
            TutorialFromTheBird();
            FailedWrite();
            ChangesOnThePlanets();
            NothingToSave();
            WindowsSignsOut();
            HalfFinished();
            ChangesThatCannotBeWritten();
            ChangedByAnotherCopy();
            LoadedUnderTheLock();
            SwappedWhilePlayed();
            LateWrites();
            StuckDisk();
#if !RECOVERED_ALC
            DataScreen();
            AlbumClosed();
#endif
            if (missed > 0) throw new Exception($"{missed} of the planets' checks failed");
            Words();
            GD.Print($"autosave-contract: PASS {checks}");
        }
        catch (Exception e) { GD.PrintErr("autosave-contract: FAIL " + e); code = 1; }
        finally
        {
            UnityEngine.Application.UserRoot = oldRoot;
            try { Directory.Delete(scratch, true); } catch (Exception) { }
        }
        GetTree().Quit(code);
    }

    /// A fresh profile, holding a game with this many clears in each named slot; then the title.
    void Profile(string name, params (Slot Slot, int Clears)[] games) => Profile(name, "chef", games);

    void Profile(string name, string preset, params (Slot Slot, int Clears)[] games)
    {
        var root = Path.Combine(scratch, name);
        Directory.CreateDirectory(root);
        UnityEngine.Application.UserRoot = root;
        folder = Path.Combine(root, "Saved/SaveGames", KatamariReroll.Platform.StandaloneProfile.AccountId, "Save");
        GS.Set("preset", preset);
        if (preset == "chef") GS.Set("autosave", true);
        SaveManager2.SwitchInit();
        foreach (var (slot, clears) in games) SaveManager2.Save(Game(clears), slot);
        SaveFlow.TitleOpened();
    }

    static GlobalWork Game(int clears)
    {
        var data = new SaveManager2.SaveData();
        data.Init();
        data.siMission[1].u16ClearCount = clears;
        return Work(data);
    }

    static GlobalWork Work(SaveManager2.SaveData data) => new()
    {
        saveSlotIndex = data.saveSlotIndex, siMission = data.siMission, siGame = data.siGame, isVibration = data.isVibration,
        moveType = data.s32MoveType, bgmVolume = data.bgmVolume, seVolume = data.seVolume, saveYMD = data.saveYMD, saveTime = data.saveTime,
    };

    /// The clears saved in a slot, or -1 when it holds no game.
    static int Clears(Slot slot)
    {
        var data = new SaveManager2.SaveData();
        data.Init();
        return SaveManager2.Load(ref data, slot) ? data.siMission[1].u16ClearCount : -1;
    }

    static string Slots() => string.Join(",", Clears(Slot.ONE), Clears(Slot.TWO), Clears(Slot.THREE));
    string Hash(Slot slot) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, "saveData" + slot))));

    void NewGames()
    {
        Profile("new-0");
        var game = Game(9);
        Check(SaveFlow.AutosaveOnArrival(game) && Slots() == "9,-1,-1", "new game, no saves: takes na");
        Check(SaveFlow.CurrentSlot == 0 && SaveFlow.LastSlot == 0 && game.saveSlotIndex == 0, "na is now the slot last used");
        game.siMission[1].u16ClearCount = 10;
        Check(SaveFlow.AutosaveOnArrival(game) && Slots() == "10,-1,-1", "the next arrival writes na again, no other slot");

        Profile("new-1", (Slot.ONE, 1));
        SaveFlow.AutosaveOnArrival(Game(9));
        Check(Slots() == "1,9,-1" && SaveFlow.LastSlot == 1, "new game, na full: takes m");

        Profile("new-1b", (Slot.TWO, 2));
        SaveFlow.AutosaveOnArrival(Game(9));
        Check(Slots() == "9,2,-1", "new game, only m full: takes na, not REROLL's default m");

        Profile("new-2", (Slot.ONE, 1), (Slot.TWO, 2));
        SaveFlow.AutosaveOnArrival(Game(9));
        Check(Slots() == "1,2,9", "new game, na and m full: takes co");

        Profile("new-3", (Slot.ONE, 1), (Slot.TWO, 2), (Slot.THREE, 3));
        var before = (Hash(Slot.ONE), Hash(Slot.TWO), Hash(Slot.THREE));
        game = Game(9);
        Check(SaveFlow.AutosaveOnArrival(game) && before == (Hash(Slot.ONE), Hash(Slot.TWO), Hash(Slot.THREE)), "new game, all full: no file changes");
        Check(SaveFlow.AutosaveSlot == -1 && !SaveFlow.AutosaveFailed, "all full: no Autosave mark, no failure sign, REROLL's own card");
        // The player saves by hand over co.
        Check(SaveFlow.TrySave(game, Slot.THREE), "saved by hand");
        SaveFlow.Saved(Slot.THREE);
        game.siMission[1].u16ClearCount = 10;
        SaveFlow.AutosaveOnArrival(game);
        Check(Slots() == "1,2,10" && SaveFlow.AutosaveSlot == 2, "after a save by hand, autosave follows that slot");
    }

    void UnreadableSlots()
    {
        Profile("unreadable", (Slot.ONE, 1));
        File.WriteAllBytes(Path.Combine(folder, "saveDataTWO"), new byte[100]);
        SaveFlow.AutosaveOnArrival(Game(9));
        Check(new FileInfo(Path.Combine(folder, "saveDataTWO")).Length == 100 && Clears(Slot.THREE) == 9, "a slot that is cut short is not empty");

        Profile("repair", (Slot.ONE, 1));
        SafeSave.MarkAwaitingRepair(Slot.ONE);
        var hash = Hash(Slot.ONE);
        SaveFlow.AutosaveOnArrival(Game(9));
        Check(Hash(Slot.ONE) == hash && Clears(Slot.TWO) == 9, "a slot waiting for its repair is not empty");

        // Its file is damaged and its backup is good, but the title's repair failed that once.
        foreach (var damage in new[] { "zeroed", "missing" })
        {
            Profile(damage, (Slot.ONE, 1), (Slot.ONE, 2));
            var file = Path.Combine(folder, "saveDataONE");
            if (damage == "zeroed") File.WriteAllBytes(file, new byte[SaveManager2.SAVE_DATA_SIZE]); else File.Delete(file);
            var block = file + ".repair.tmp";
            Directory.CreateDirectory(block);
            Check(!SafeSave.TryRepair(), $"{damage} slot: the title can't repair it");
            Directory.Delete(block);
            var game = Game(9);
            SaveFlow.AutosaveOnArrival(game);
            SaveFlow.AutosaveOnArrival(game); // the save after the first visit's card
            Check(Slots() == "1,9,-1", $"{damage} slot with a good backup is not empty, and comes back: {Slots()}");
        }

        // Another program holds the file, or its permissions are wrong.
        Profile("closed", (Slot.ONE, 1));
        var closed = Path.Combine(folder, "saveDataONE");
        using (new Unavailable(closed)) Check(SaveFlow.FirstEmptySlot() == 1, "a slot that can't be opened is not empty");
        SaveFlow.AutosaveOnArrival(Game(9));
        Check(Slots() == "1,9,-1", "and it keeps its game once it opens again");

        Profile("wiped", (Slot.ONE, 1));
        SaveManager2.Save(Game(0), Slot.ONE, emptyMode: true);
        SaveFlow.TitleOpened();
        SaveFlow.AutosaveOnArrival(Game(9));
        Check(Slots() == "9,-1,-1", "a slot the title emptied (\"no data\") is empty");
    }

    /// Windows tells the game that the session ends (Host/WindowsQuit): the messages only, on any system.
    void WindowsSignsOut()
    {
        var game = Playing("windows-ends");
        Planet(game, () =>
        {
            Screen(); game.moveType[0] = 1; // changed on a screen that is still open
            foreach (var (message, sure) in new (uint, nint)[] { (0x0F, 1), (0x11, 1), (0x16, 0) }) WindowsQuit.Heard(message, sure);
            Case(Saved(Slot.TWO).s32MoveType[0] == 0, "Windows asks whether the session may end, or it doesn't: nothing is saved yet");
            WindowsQuit.Heard(0x16, 1);
            Case(Saved(Slot.TWO).s32MoveType[0] == 1 && Slots() == "1,2,-1", "Windows signs out: what was changed on the open screen is saved before the answer");
        });
    }

    /// A new game comes back from its first level while the drive with the saves is away.
    void DriveAway()
    {
        if (OperatingSystem.IsWindows()) return; // links need rights there
        foreach (var name in new[] { "", "saveDataONE" })
        {
            string label = $"new game, {(name == "" ? "the Save folder" : "slot 1, the others full,")} on a drive that is away: ";
            if (name == "") Profile("away-folder", (Slot.TWO, 2)); else Profile("away-slot", (Slot.ONE, 1), (Slot.TWO, 2), (Slot.THREE, 3));
            string link = name == "" ? folder : Path.Combine(folder, name), drive = Path.Combine(scratch, "drive" + name), away = drive + "-away";
            Directory.CreateDirectory(drive);
            var target = Path.Combine(drive, "kept");
            if (name == "") { Directory.Move(link, target); Directory.CreateSymbolicLink(link, target); }
            else { File.Move(link, target); File.CreateSymbolicLink(link, target); }
            SaveFlow.TitleOpened();
            var game = Game(9);
            Planet(game, () =>
            {
                Directory.Move(drive, away);
                SaveFlow.SceneOpened("GameMain"); SaveFlow.SceneOpened("UI_MainMenu");
                Case(SaveFlow.AutosaveFailed && SaveTrouble.reason == SaveTrouble.FolderText, label + "the sign says that it isn't saved");
                Walk(game);
                Directory.Move(away, drive);
                System.Threading.Thread.Sleep(20);
                Screen(); Walk(game); SaveFlow.FinishWrite(wait: true);
            });
            if (name == "") Case(Slots() == "9,2,-1" && !SaveFlow.AutosaveFailed, label + $"connected again, it is saved on the next return to the planet ({Slots()})");
            else Case(Slots() == "1,2,3" && !SaveFlow.AutosaveFailed, label + $"connected again, three games are there: the sign goes, and no slot is taken ({Slots()})");
        }
        // The drive is back only when the next level ends; or Autosave is turned on while it is away.
        foreach (bool later in new[] { false, true })
        {
            string label = later ? "Autosave turned on while the drive with slot 1 is away: " : "the drive with slot 1 is back during the next level: ";
            Profile("away-level" + later, (Slot.ONE, 1), (Slot.TWO, 2), (Slot.THREE, 3));
            string link = Path.Combine(folder, "saveDataONE"), drive = Path.Combine(scratch, "drive-level" + later), away = drive + "-away";
            Directory.CreateDirectory(drive);
            File.Move(link, Path.Combine(drive, "kept"));
            File.CreateSymbolicLink(link, Path.Combine(drive, "kept"));
            SaveFlow.TitleOpened();
            GS.Set("autosave", !later);
            var game = Game(9);
            Planet(game, () =>
            {
                Directory.Move(drive, away);
                SaveFlow.SceneOpened("GameMain"); SaveFlow.SceneOpened("UI_MainMenu"); Walk(game);
                if (later) { GS.Set("autosave", true); SaveFlow.SettingsClosed(); Walk(game); }
                Case(SaveFlow.AutosaveFailed, label + "the sign says that it isn't saved");
                SaveFlow.SceneOpened("Select"); SaveFlow.SceneOpened("GameMain");
                Directory.Move(away, drive);
                System.Threading.Thread.Sleep(20);
                SaveFlow.SceneOpened("UI_MainMenu");
            });
            Case(Slots() == "1,2,3" && !SaveFlow.AutosaveFailed, label + $"three games are there after it: the sign goes ({Slots()})");
        }
    }

    void AfterAnotherGame()
    {
        Profile("second-game", (Slot.TWO, 2));
        SaveFlow.Saved(Slot.TWO); // continued from the title
        var first = Game(3);
        SaveFlow.AutosaveOnArrival(first);
        Check(Slots() == "-1,3,-1", "the continued game autosaves to m");
        SaveFlow.TitleOpened();
        Check(SaveFlow.CurrentSlot == -1, "back at the title: no slot");
        SaveFlow.AutosaveOnArrival(Game(9));
        Check(Slots() == "9,3,-1", "a new game after it takes na and leaves m alone");
        SaveFlow.TitleOpened();
        SaveFlow.AutosaveOnArrival(Game(5));
        Check(Slots() == "9,3,5", "and a third game takes co");
    }

    void LoadThenSaveElsewhere()
    {
        Profile("load-save", (Slot.ONE, 1), (Slot.THREE, 3));
        SaveFlow.Saved(Slot.THREE);
        var game = Game(4);
        SaveFlow.AutosaveOnArrival(game);
        Check(Slots() == "1,-1,4", "loaded co: autosave writes co");
        SaveFlow.TrySave(game, Slot.TWO);
        SaveFlow.Saved(Slot.TWO);
        game.siMission[1].u16ClearCount = 5;
        SaveFlow.AutosaveOnArrival(game);
        Check(Slots() == "1,5,4" && SaveFlow.AutosaveSlot == 1, "saved to m by hand: autosave moves to m, co stays");
    }

    void Off()
    {
        Profile("off", (Slot.ONE, 1));
        GS.Set("autosave", false);
        Check(SaveFlow.AutosaveOnArrival(Game(9)) && Slots() == "1,-1,-1", "autosave off, new game: nothing is written");
        SaveFlow.Saved(Slot.ONE);
        Check(SaveFlow.AutosaveOnArrival(Game(9)) && Slots() == "1,-1,-1", "autosave off, loaded game: nothing is written");
        Check(SaveFlow.AutosaveSlot == -1 && SaveFlow.CurrentSlot == 0, "autosave off: no mark, no autosave card");
    }

    void TurnedOnLater()
    {
        foreach (bool firstVisit in new[] { false, true })
        {
            string label = firstVisit ? "after the first visit's card" : "after an arrival";
            Profile("later-" + firstVisit, (Slot.ONE, 1));
            GS.Set("autosave", false);
            var game = Game(9);
            Planet(game, () =>
            {
                SaveFlow.SceneOpened("UI_MainMenu");
                SaveFlow.SceneOpened("GameMain"); SaveFlow.SceneOpened("UI_MainMenu");
                if (firstVisit) SaveFlow.FirstVisitSeen();
                Walk(game);
                SaveFlow.Closing(game);
            });
            Case(Slots() == "1,-1,-1", $"new game, autosave off: nothing is written ({label})");
            GS.Set("autosave", true); SaveFlow.SettingsClosed(); // the panel, open over the planet
            Planet(game, () => { Walk(game); SaveFlow.FinishWrite(wait: true); });
            Case(Slots() == "1,9,-1" && SaveFlow.CurrentSlot == 1, $"autosave turned on later, {label}: the game is saved to the first empty slot ({Slots()})");
        }

        Profile("later-closed", "original");
        GS.Set("autosave", false);
        var closed = Game(9);
        Planet(closed, () =>
        {
            SaveFlow.SceneOpened("GameMain"); SaveFlow.SceneOpened("UI_MainMenu"); Walk(closed);
            GS.Set("autosave", true); SaveFlow.Closing(closed);
        });
        Case(Slots() == "9,-1,-1", $"turned on and the window closed at once: saved ({Slots()})");

        Profile("later-full", (Slot.ONE, 1), (Slot.TWO, 2), (Slot.THREE, 3));
        GS.Set("autosave", false);
        var full = Game(9);
        Planet(full, () =>
        {
            SaveFlow.SceneOpened("GameMain"); SaveFlow.SceneOpened("UI_MainMenu"); Walk(full);
            GS.Set("autosave", true); SaveFlow.SettingsClosed(); Walk(full); SaveFlow.Closing(full);
        });
        Case(Slots() == "1,2,3" && !SaveFlow.AutosaveFailed, "with every slot in use nothing is written over");
    }

    /// Control Type and Vibration belong to the save: without Autosave the closed window doesn't keep them. The keys do
    /// (KeepOpenScreens). docs/public/release-notes.md says both.
    void ClosedWithoutAutosave()
    {
        foreach (bool on in new[] { true, false })
        {
            var game = Playing("closed-options-" + on);
            GS.Set("autosave", on);
            Screen();
            (game.moveType[0], game.isVibration[0]) = (1, false);
            SaveFlow.Closing(game);
            var saved = Saved(Slot.TWO);
            Case((saved.s32MoveType[0], saved.isVibration[0]) == (on ? (1, false) : (0, true)), $"the window closed on the bird's options, autosave {(on ? "on: Control Type and Vibration are saved" : "off: the save stays as it was")}");
        }
    }

    void TutorialFromTheBird()
    {
        Profile("bird", (Slot.ONE, 1), (Slot.TWO, 2));
        SaveFlow.Saved(Slot.TWO);
        var game = Game(2);
        var open = TutorialReplay.Open;
        try
        {
            TutorialReplay.Open = SaveFlow.SceneOpened;
            TutorialReplay.Enabled = true;
            Planet(game, () =>
            {
                SaveFlow.SceneOpened("UI_MainMenu"); Walk(game); SaveFlow.FinishWrite(wait: true);
                Screen(); // the bird's: Control Type, then its Tutorial row
                game.moveType[0] = 1;
                TutorialReplay.Begin();
                SaveFlow.Closing(game); // the window, during the tutorial
                SaveFlow.FinishWrite(wait: true); // UnityHost._ExitTree
            });
        }
        finally { TutorialReplay.Open = open; TutorialReplay.Enabled = false; TutorialReplay.Finish(game); }
        var data = new SaveManager2.SaveData(); data.Init();
        Case(SaveManager2.Load(ref data, Slot.TWO) && data.s32MoveType[0] == 1 && Slots() == "1,2,-1", "an option changed just before the bird's Tutorial row is saved, also if the player quits in the tutorial");
    }

    /// The game the scenes' own code finds (GlobalWork's one instance) is this one meanwhile.
    static void Planet(GlobalWork game, Action play)
    {
        var instance = typeof(SingletonMonoBehaviour<GlobalWork>).GetField("instance", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        var before = instance.GetValue(null);
        instance.SetValue(null, game);
        try { play(); } finally { instance.SetValue(null, before); }
    }

    void FailedWrite()
    {
        Profile("failed", (Slot.ONE, 1));
        var block = Path.Combine(folder, "saveDataTWO.tmp");
        Directory.CreateDirectory(block); // the staged file can't be created
        var game = Game(9);
        Check(!SaveFlow.AutosaveOnArrival(game) && SaveFlow.AutosaveFailed, "a write that fails is reported");
        Check(SaveFlow.CurrentSlot == -1 && Slots() == "1,-1,-1", "it claims no slot, so the card doesn't promise autosave");
        Directory.Delete(block);
        Check(SaveFlow.AutosaveOnArrival(game) && !SaveFlow.AutosaveFailed && Slots() == "1,9,-1", "the next try works and ends the failure sign");

        Directory.CreateDirectory(block);
        game.siMission[1].u16ClearCount = 10;
        Check(!SaveFlow.AutosaveOnArrival(game) && Clears(Slot.TWO) == 9, "a later failure keeps the old save");
        SaveFlow.TrySave(game, Slot.THREE);
        SaveFlow.Saved(Slot.THREE);
        Check(!SaveFlow.AutosaveFailed && SaveFlow.AutosaveSlot == 2, "a save by hand ends the failure sign too");
    }

    // ---- changes made on the planets ----

    int missed;
    /// Goes on after a failure, so one run tells about every case.
    void Case(bool condition, string label)
    {
        checks++;
        if (condition) GD.Print("  ok " + label); else { missed++; GD.PrintErr("  MISSED " + label); }
    }

    int frame;
    /// The planets' own frames: the player has control of the Prince, or a screen or a talk has it.
    void Walk(GlobalWork game, int frames = 3) { for (int i = 0; i < frames; i++) SaveFlow.PlanetTick(true, ++frame, game); }
    void Talk(GlobalWork game) { for (int i = 0; i < 3; i++) SaveFlow.PlanetTick(false, ++frame, game); }
    void Screen() => frame += 100; // a screen covers the planets: no frames there

    static readonly Slot[] All = { Slot.ONE, Slot.TWO, Slot.THREE };
    string Files() { SaveFlow.FinishWrite(wait: true); return string.Join(" ", All.Select(slot => { var file = Path.Combine(folder, "saveData" + slot); return File.Exists(file) ? File.GetLastWriteTimeUtc(file).Ticks.ToString() : "-"; })); }
    static SaveManager2.SaveData Saved(Slot slot) { var data = new SaveManager2.SaveData(); data.Init(); SaveManager2.Load(ref data, slot); return data; }

    /// m is loaded and played: on the planet, nothing to save. It has two presents, a new photo and one in the album.
    GlobalWork Playing(string name, string preset = "chef")
    {
        Profile(name, preset, (Slot.ONE, 1));
        var game = Game(2);
        game.isVibration[0] = game.isVibration[1] = true;
        game.siGame.u8SwItem[3] = game.siGame.u8SwItem[4] = game.siGame.u8ItemList[4] = 1;
        game.siGame.u8EquipItem = -1;
        game.siGame.u8SwAppearNewConstellation = 1;
        Photo(game.siGame.newPhoto, game.siGame.newPhotoSize, game.siGame.newPhotoDate, 0, 7);
        Photo(game.siGame.memoryPhoto, game.siGame.memoryPhotoSize, game.siGame.memoryPhotoDate, 2, 9);
        SaveFlow.TrySave(game, Slot.TWO);
        SaveFlow.SceneOpened("Title3");
        SaveFlow.Saved(Slot.TWO);
        SaveFlow.SceneOpened("UI_MainMenu");
        Walk(game);
        return game;
    }

    static void Photo(byte[][] photos, int[] sizes, char[][] dates, int at, byte value)
    {
        Array.Fill(photos[at], value, 0, 5000);
        sizes[at] = 5000;
        $"26120{value}".CopyTo(0, dates[at], 0, 6);
    }

    /// MemoryScene.SetSIGame: leaving the album replaces every photo with a copy.
    static void LeaveAlbum(GlobalWork game, Action<SI_GAME> change = null)
    {
        var copy = (SI_GAME)typeof(MemoryScene).GetMethod("CopyPhotoOnly", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Invoke(null, new object[] { game.siGame });
        change?.Invoke(copy);
        typeof(MemoryScene).GetMethod("SetSIGame", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Invoke(null, new object[] { copy, game });
    }

    static readonly (string Name, Action<GlobalWork> Change, Func<SaveManager2.SaveData, bool> Kept)[] Changes =
    {
        ("a present is put on", g => g.siGame.u8EquipItem = 3, s => s.siGame.u8EquipItem == 3),
        ("the new present was looked at", g => Array.Clear(g.siGame.u8ItemList), s => s.siGame.u8ItemList[4] == 0),
        ("a new photo goes into the album", g => LeaveAlbum(g, a => { (a.memoryPhoto[0], a.newPhoto[0]) = (a.newPhoto[0], a.memoryPhoto[0]); (a.memoryPhotoDate[0], a.newPhotoDate[0]) = (a.newPhotoDate[0], a.memoryPhotoDate[0]); (a.memoryPhotoSize[0], a.newPhotoSize[0]) = (5000, 0); }),
            s => s.siGame.newPhotoSize[0] == 0 && s.siGame.memoryPhotoSize[0] == 5000 && s.siGame.memoryPhoto[0][4999] == 7 && s.siGame.memoryPhotoDate[0][5] == '7'),
        ("a photo is thrown away", g => LeaveAlbum(g, a => { Array.Clear(a.memoryPhoto[2]); Array.Clear(a.memoryPhotoDate[2]); a.memoryPhotoSize[2] = 0; }), s => s.siGame.memoryPhotoSize[2] == 0),
        ("Control Type", g => g.moveType[0] = 1, s => s.s32MoveType[0] == 1),
        ("Vibration", g => g.isVibration[0] = false, s => !s.isVibration[0]),
        ("the BGM volume", g => g.bgmVolume = .25f, s => s.bgmVolume == .25f),
        ("the SE volume", g => g.seVolume = .5f, s => s.seVolume == .5f),
        ("the constellations were looked at", g => g.siGame.u8SwAppearNewConstellation = 0, s => s.siGame.u8SwAppearNewConstellation == 0),
    };

    void ChangesOnThePlanets()
    {
        foreach (var (name, change, kept) in Changes)
        {
            var game = Playing("planet-" + Array.FindIndex(Changes, c => c.Name == name));
            var before = Files();
            Screen();
            change(game);
            Walk(game);
            var after = Files();
            Case(after != before && kept(Saved(Slot.TWO)) && Slots() == "1,2,-1", $"{name}: saved back on the planet, in the slot played");
            Walk(game); Screen(); Walk(game);
            Case(Files() == after, $"{name}: and once only");
        }
        {
            var game = Playing("planet-off-again");
            game.siGame.u8EquipItem = 3; Screen(); Walk(game); SaveFlow.FinishWrite(wait: true);
            game.siGame.u8EquipItem = -1; Screen(); Walk(game);
            Files();
            Case(!SaveFlow.AutosaveFailed && Saved(Slot.TWO).siGame.u8EquipItem == -1, "and a present taken off again");
        }
        {
            var game = Playing("planet-eternal");
            var before = Files();
            Talk(game);
            game.siGame.explainedEternal = 1;
            Walk(game);
            Case(Files() != before && Saved(Slot.TWO).siGame.explainedEternal == 1, "the King's talk about Eternal: saved when it is over");
        }
        foreach (string answer in new[] { "a level", "a level, and the window closes at once" })
        {
            // The talk goes on to the question, and the answer to the level: the player never walks in between.
            var game = Playing("planet-eternal-level" + answer.Length);
            Planet(game, () =>
            {
                Talk(game);
                game.siGame.explainedEternal = 1;
                Talk(game);
                SaveFlow.SceneOpened("Select");
                game.siMission[1].u16ClearCount = 50; // half a mission is never saved
                if (answer == "a level") SaveFlow.SceneOpened("GameMain");
                SaveFlow.Closing(game);
            });
            Case(Saved(Slot.TWO).siGame.explainedEternal == 1 && Clears(Slot.TWO) == 2, $"the King's talk about Eternal, then {answer}: saved, and nothing of the level");
        }
        {
            // The write is still on its way when the window closes.
            var game = Playing("planet-level-slow-disk");
            byte[] before = File.ReadAllBytes(Path.Combine(folder, "saveDataTWO")), after = null;
            Planet(game, () =>
            {
                Talk(game);
                game.siGame.explainedEternal = 1;
                SaveFlow.BeforeWrite = () => System.Threading.Thread.Sleep(500);
                SaveFlow.SceneOpened("Select");
                SaveFlow.Closing(game);
                after = File.ReadAllBytes(Path.Combine(folder, "saveDataTWO"));
                SaveFlow.FinishWrite(wait: true);
                SaveFlow.BeforeWrite = null;
            });
            Case(!after.AsSpan().SequenceEqual(before), "the window closes in the level while that save is being written: the game waits for it");
        }
        {
            var game = Playing("planet-level");
            var before = Files();
            Planet(game, () => { Talk(game); SaveFlow.SceneOpened("Select"); SaveFlow.SceneOpened("GameMain"); });
            Case(Files() == before, "a level chosen with nothing changed: nothing is written");
        }
        {
            var game = Playing("planet-settings");
            var before = Files();
            for (int i = 0; i < 30; i++) { game.bgmVolume = i / 33f; Walk(game, 1); }
            Case(Files() == before, "a slider that moves writes nothing");
            SaveFlow.SettingsClosed();
            Walk(game);
            Case(Files() != before && Saved(Slot.TWO).bgmVolume == 29 / 33f, "Settings closed over the planet: saved");
        }
        {
            var game = Playing("planet-clock");
            game.moveType[0] = 1;
            Screen();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            SaveFlow.PlanetTick(true, ++frame, game);
            double main = clock.Elapsed.TotalMilliseconds;
            SaveFlow.FinishWrite(wait: true);
            GD.Print($"  -- {main:0.0} ms on the main thread, written after {clock.Elapsed.TotalMilliseconds:0} ms");
        }
        foreach (var how in new[] { "Quit Game", "the window closes" })
        {
            // Settings changed something, and the player leaves before the planet's next frame.
            var game = Playing("leave-" + how.Length);
            game.moveType[0] = 1;
            if (how == "Quit Game") SaveFlow.Leaving(game); else SaveFlow.Closing(game);
            Files();
            Case(Saved(Slot.TWO).s32MoveType[0] == 1 && Clears(Slot.TWO) == 2, $"{how}: what is left is saved");
            SaveFlow.SceneOpened("Title2");
            Case(SaveFlow.CurrentSlot == -1 && Clears(Slot.TWO) == 2, "and the title reads it");
        }
        {
            var game = Playing("title-at-once");
            game.moveType[0] = 1;
            SaveFlow.Leaving(game);
            SaveFlow.SceneOpened("Title2"); // the write may still run
            Case(Saved(Slot.TWO).s32MoveType[0] == 1, "back at the title at once: it waited for the save");
        }
        {
            var game = Playing("next-game");
            game.moveType[0] = 1; Screen(); Walk(game, 1);
            Case(SaveFlow.TrySave(game, Slot.THREE), "a save by hand right after"); SaveFlow.Saved(Slot.THREE);
            game.moveType[0] = 0; Screen(); Walk(game); Files();
            Case(Saved(Slot.TWO).s32MoveType[0] == 1 && Saved(Slot.THREE).s32MoveType[0] == 0 && SaveFlow.CurrentSlot == 2, "goes on in the slot saved to by hand");
        }
        {
            var game = Playing("mission-meanwhile");
            game.moveType[0] = 1; Screen(); Walk(game, 1);
            SaveFlow.SceneOpened("Select"); SaveFlow.SceneOpened("GameMain");
            SaveFlow.FinishWrite(wait: true);
            Case((bool)typeof(SaveFlow).GetField("playedSinceArrival", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).GetValue(null), "a mission started while it writes: its arrival saves as always");
        }
        Case(KatamariReroll.Host.SettingsControls.Note.Contains("Autosave"), "Settings says that autosave keeps Control Type");
        GS.Set("autosave", false);
        Case(KatamariReroll.Host.SettingsControls.Note.EndsWith("REROLL's next save.") && KatamariReroll.Host.SettingsControls.VolumesNote.EndsWith("REROLL's next save."), "and with autosave off that they wait for the next save");
    }

    void NothingToSave()
    {
        var game = Playing("walk");
        var before = Files();
        for (int i = 0; i < 5; i++) { Screen(); LeaveAlbum(game); Walk(game); Talk(game); Walk(game); SaveFlow.SettingsClosed(); Walk(game); }
        SaveFlow.Leaving(game); SaveFlow.Closing(game);
        Case(Files() == before, "in and out of every screen, Settings, Quit Game and closing: nothing is written");
        game.siGame.u8EquipItem = 3; game.siGame.u8EquipItem = -1; Screen(); Walk(game);
        Case(Files() == before, "a present put on and off again: nothing");

        // REROLL turns Vibration off while a pad is away.
        var pads = SaveFlow.PadAway;
        SaveFlow.PadAway = _ => true;
        game.isVibration[0] = game.isVibration[1] = false; Screen(); Walk(game);
        Case(Files() == before && !game.isVibration[0], "no pad: Vibration off isn't the player's change");
        SaveFlow.PadAway = _ => false;
        Screen(); Walk(game);
        Case(Files() == before, "nor when the pad is back");
        game.isVibration[0] = true; Screen(); Walk(game);
        Case(Files() != before && Saved(Slot.TWO).isVibration[0], "the player turns it on: saved");
        SaveFlow.PadAway = pads;

        foreach (var preset in new[] { "chef", "original" })
        {
            game = Playing("off-" + preset, preset);
            if (preset == "chef") GS.Set("autosave", false);
            before = Files();
            foreach (var (_, change, _) in Changes) { Screen(); change(game); Walk(game); }
            SaveFlow.SettingsClosed(); Walk(game);
            SaveFlow.Closing(game); SaveFlow.Leaving(game);
            Case(!GS.Autosave && Files() == before && Slots() == "1,2,-1", $"{(preset == "chef" ? "autosave off" : "Original REROLL")}: no change is saved by itself");
        }
    }

    void HalfFinished()
    {
        void Quiet(string label, params string[] scenes)
        {
            var game = Playing("half-" + scenes[^1] + scenes.Length);
            var before = Files();
            foreach (var scene in scenes) SaveFlow.SceneOpened(scene);
            game.siMission[1].u16ClearCount = 50; game.moveType[0] = 1;
            SaveFlow.Closing(game); SaveFlow.Leaving(game);
            Case(Files() == before, label);
        }
        Quiet("closed before a mission: nothing half-finished is saved", "Select");
        Quiet("closed in a mission", "Select", "GameMain");
        Quiet("closed in its result", "Select", "GameMain", "Select", "Result2");
        Quiet("closed in the constellations that follow a result", "Select", "GameMain", "Select", "Result2", "UI_Star");
        Quiet("closed while choosing cousins for VS", "UI_Kinoko");
        Quiet("closed in an ending", "UI_Star", "Ending");
        Quiet("closed in the tutorial", "Option", "TutorialOpening");

        {
            // On the Mushroom the Prince may travel until a cousin is chosen, so the planets' ticks go on.
            var game2 = Playing("vs-mushroom");
            var before = Files();
            SaveFlow.SceneOpened("UI_Kinoko");
            var real = SaveFlow.OnMushroom;
            SaveFlow.OnMushroom = () => true;
            try
            {
                Walk(game2); game2.moveType[0] = 1; Screen(); Walk(game2); SaveFlow.SettingsClosed(); Walk(game2);
                Case(Files() == before, "on the Space Mushroom, choosing cousins: nothing is saved");
                Talk(game2); SaveFlow.Closing(game2); SaveFlow.Leaving(game2);
                Case(Files() == before, "nor when the window closes there");
            }
            finally { SaveFlow.OnMushroom = real; }
            Talk(game2); Walk(game2);
            Case(Files() != before && Saved(Slot.TWO).s32MoveType[0] == 1, "and it is saved once the player leaves it");
        }

        var played = Playing("back-from-vs");
        SaveFlow.SceneOpened("UI_Kinoko"); Talk(played); Walk(played);
        played.moveType[0] = 1;
        SaveFlow.Closing(played);
        Case(Saved(Slot.TWO).s32MoveType[0] == 1, "back from the VS screen, closing saves again");
        SaveFlow.SceneOpened("UI_Collection_Top"); SaveFlow.SceneOpened("UI_Collection_Memory");
        played.moveType[0] = 0;
        SaveFlow.Closing(played);
        Case(Saved(Slot.TWO).s32MoveType[0] == 0, "and in the collection");

        Profile("no-slot", (Slot.ONE, 1));
        var game = Game(9);
        SaveFlow.SceneOpened("UI_MainMenu");
        var files = Files();
        game.moveType[0] = 1; Screen(); Walk(game); SaveFlow.Closing(game); SaveFlow.Leaving(game);
        Case(Files() == files, "a game without a slot gets it on arriving from a mission, not here");
        Profile("all-full", (Slot.ONE, 1), (Slot.TWO, 2), (Slot.THREE, 3));
        SaveFlow.AutosaveOnArrival(game);
        SaveFlow.SceneOpened("UI_MainMenu");
        files = Files();
        Screen(); Walk(game); SaveFlow.Closing(game); SaveFlow.Leaving(game);
        Case(Files() == files, "and with all three full, none is written over");
    }

    void ChangesThatCannotBeWritten()
    {
        var game = Playing("planet-blocked");
        var block = Path.Combine(folder, "saveDataTWO.tmp");
        Directory.CreateDirectory(block);
        game.moveType[0] = 1; Screen(); Walk(game);
        SaveFlow.FinishWrite(wait: true);
        Case(SaveFlow.AutosaveFailed && Saved(Slot.TWO).s32MoveType[0] == 0 && Clears(Slot.TWO) == 2, "a change that can't be written: the sign says so, the old save stays");
        SaveFlow.Closing(game); SaveFlow.Leaving(game); SaveFlow.FinishWrite(wait: true);
        Case(SaveFlow.AutosaveFailed, "closing goes on without it");
        game.moveType[0] = 0; Screen(); Walk(game);
        Case(!SaveFlow.AutosaveFailed, "taken back: there is nothing left to save, and the sign goes");
        game.moveType[0] = 1; Screen(); Walk(game); SaveFlow.FinishWrite(wait: true);
        Directory.Delete(block);
        Screen(); Walk(game); SaveFlow.FinishWrite(wait: true);
        Case(!SaveFlow.AutosaveFailed && Saved(Slot.TWO).s32MoveType[0] == 1, "the next return to the planet saves it");

        if (OperatingSystem.IsWindows()) return;
        // A disk that hangs: writing to a pipe nobody reads.
        System.Diagnostics.Process.Start("mkfifo", block).WaitForExit();
        game.moveType[0] = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        SaveFlow.Closing(game);
        SaveFlow.FinishWrite(wait: true);
        double waited = clock.Elapsed.TotalSeconds;
        if (waited > 5) using (var reader = new FileStream(block, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite))
        {
            var bytes = new byte[1 << 20];
            while (reader.Read(bytes) > 0) { }
        }
        SaveFlow.FinishWrite(wait: false);
        Case(waited is > 5 and < 12, $"a disk that hangs keeps the game open for {waited:0} s, not for good");
    }

    // ---- writes that hang ----

    /// Holds up the next autosave written off the main thread, and gives it up after a short while.
    sealed class Stall : IDisposable
    {
        readonly System.Threading.ManualResetEventSlim go = new();
        int held;
        public Stall()
        {
            SaveFlow.GiveUpAfter = 300;
            SaveFlow.BeforeWrite = () => { if (System.Threading.Interlocked.Exchange(ref held, 1) == 0) go.Wait(); };
        }
        /// The write goes on, and has the time to end. So have those after it: a busy Mac needs more than 300 ms for one.
        public void Release()
        {
            SaveFlow.GiveUpAfter = 10_000;
            go.Set();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            do System.Threading.Thread.Sleep(300); while (SaveFlow.Stuck && clock.ElapsedMilliseconds < 10_000);
        }
        public void Dispose() { go.Set(); SaveFlow.BeforeWrite = null; SaveFlow.GiveUpAfter = 10_000; }
    }

    static T Within<T>(int ms, Func<T> work, out bool quick)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = work();
        quick = clock.ElapsedMilliseconds < ms;
        if (!quick) GD.Print($"  -- {clock.ElapsedMilliseconds} ms");
        return result;
    }

    /// m is played and holds 2 clears; the write of a change to it (Control Type) hangs.
    GlobalWork Hanging(string name, params (Slot Slot, int Clears)[] more)
    {
        var game = Playing(name);
        foreach (var (slot, clears) in more) SaveManager2.Save(Game(clears), slot);
        return game;
    }
    void Change(GlobalWork game) { game.moveType[0] = 1; Screen(); Walk(game, 1); }
    static GlobalWork Load(Slot slot) { var game = Work(Saved(slot)); SaveFlow.Saved(slot); return game; }
    static void GivenUp() { System.Threading.Thread.Sleep(350); }

    /// Two copies of the game open: the other one's save is newer than the game this one holds.
    void ChangedByAnotherCopy()
    {
        foreach (bool arriving in new[] { true, false })
        {
            string when = arriving ? "back from a mission" : "a change on the planet";
            Profile("other-copy-" + arriving, (Slot.ONE, 1), (Slot.ONE, 50));
            var theirs = Directory.GetFiles(folder).ToDictionary(file => file, File.ReadAllBytes);
            var newest = theirs[Path.Combine(folder, "saveDataONE")];
            int Kept() => Directory.GetFiles(folder, "*.kept-*").Count(file => File.ReadAllBytes(file).AsSpan().SequenceEqual(newest));
            SaveManager2.Save(Game(2), Slot.ONE);
            var game = Load(Slot.ONE);
            foreach (var (file, bytes) in theirs) File.WriteAllBytes(file, bytes);
            void Play()
            {
                game.siMission[1].u16ClearCount++;
                if (arriving) SaveFlow.AutosaveOnArrival(game);
                else { SaveFlow.SceneOpened("UI_MainMenu"); Screen(); Walk(game); SaveFlow.FinishWrite(wait: true); }
            }
            for (int plays = 0; plays < 3; plays++) Play();
            Check(Clears(Slot.ONE) == 5 && Kept() == 1, $"another copy saved to this slot, {when}: its save is kept after three more ({Clears(Slot.ONE)}, {Kept()} kept)");
            Check(Directory.GetFiles(folder, "*.kept-*").Length == 1, "and this copy's own saves aren't");
        }
    }

    int Kept(byte[] bytes) => Directory.GetFiles(folder, "*.kept-*").Count(file => File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes));
    int AllKept => Directory.GetFiles(folder, "*.kept-*").Length;

    /// The slot is loaded while a write that hangs has the save files' lock, so the file can't be looked at.
    void LoadedUnderTheLock()
    {
        Profile("lock-theirs", (Slot.ONE, 1), (Slot.ONE, 50));
        var theirs = Directory.GetFiles(folder).ToDictionary(Path.GetFileName, File.ReadAllBytes);
        Profile("lock-ours", (Slot.ONE, 2));
        var ours = Directory.GetFiles(folder).ToDictionary(Path.GetFileName, File.ReadAllBytes);
        void Put(System.Collections.Generic.Dictionary<string, byte[]> files) { Directory.CreateDirectory(folder); foreach (var (name, bytes) in files) File.WriteAllBytes(Path.Combine(folder, name), bytes); }
        GlobalWork LoadLocked()
        {
            using var held = new System.Threading.ManualResetEventSlim();
            using var done = new System.Threading.ManualResetEventSlim();
            var writer = System.Threading.Tasks.Task.Run(() => { lock (SafeSave.gate) { held.Set(); done.Wait(); } });
            held.Wait();
            var loaded = Load(Slot.ONE);
            done.Set(); writer.Wait();
            return loaded;
        }
        void Play(GlobalWork game) { for (int plays = 0; plays < 3; plays++) { game.siMission[1].u16ClearCount++; SaveFlow.AutosaveOnArrival(game); } }

        foreach (bool first in new[] { true, false })
        {
            string when = first ? "the first load since the start" : "this copy saved there before";
            Profile("lock-" + first); // no save by this process yet
            if (first) Put(ours); else SaveManager2.Save(Game(2), Slot.ONE);
            var game = LoadLocked();
            Put(theirs);
            Play(game);
            Check(Clears(Slot.ONE) == 5 && Kept(theirs["saveDataONE"]) == 1 && AllKept == 1, $"loaded under a held lock, {when}, then another copy saved: its save is kept, no other ({Clears(Slot.ONE)}, {Kept(theirs["saveDataONE"])} of {AllKept} kept)");
        }
        Profile("lock-alone", (Slot.ONE, 2));
        Play(LoadLocked());
        Check(Clears(Slot.ONE) == 5 && AllKept == 0, $"loaded under a held lock and nobody else saved: nothing is kept ({AllKept})");
    }

    /// The slot's file is replaced while its game is played: the backup that comes back is this game's own.
    void SwappedWhilePlayed()
    {
        Profile("swap-theirs", (Slot.ONE, 50));
        var file = File.ReadAllBytes(Path.Combine(folder, "saveDataONE"));
        foreach (bool whole in new[] { true, false })
        {
            Profile("swap-" + whole, (Slot.ONE, 1), (Slot.ONE, 2), (Slot.ONE, 3));
            var game = Load(Slot.ONE);
            File.WriteAllBytes(Path.Combine(folder, "saveDataONE"), whole ? file : new byte[file.Length]);
            game.siMission[1].u16ClearCount = 4;
            SaveFlow.AutosaveOnArrival(game);
            Check(Clears(Slot.ONE) == 4 && Kept(file) == (whole ? 1 : 0) && AllKept == (whole ? 1 : 0), $"the slot's file replaced by {(whole ? "another save" : "garbage")} while played: this game's own backup isn't kept ({Clears(Slot.ONE)}, {AllKept} kept)");
        }
    }

    void LateWrites()
    {
        {
            var game = Hanging("late-title"); using var stall = new Stall();
            Change(game);
            SaveFlow.SceneOpened("Title2");
            var read = Hash(Slot.TWO);
            stall.Release();
            Case(Hash(Slot.TWO) == read, "back at the title, a write given up on: the title's saves don't change under it");
            SaveFlow.FinishWrite(wait: false);
            Case(SaveFlow.CurrentSlot == -1 && !SaveFlow.AutosaveFailed, $"the next game has no slot yet: {SaveFlow.CurrentSlot}");
            SaveFlow.AutosaveOnArrival(Game(9));
            Case(Slots() == "1,2,9" && SaveFlow.CurrentSlot == 2 && SaveFlow.LastSlot == 2, $"a new game then takes the empty co, not m: {Slots()}");
        }
        {
            var game = Hanging("late-newgame"); using var stall = new Stall();
            Change(game);
            SaveFlow.SceneOpened("Title2");
            var next = Game(9);
            SaveFlow.SceneOpened("TutorialOpening"); SaveFlow.SceneOpened("GameMain");
            stall.Release();
            SaveFlow.FinishWrite(wait: false); SaveFlow.AutosaveOnArrival(next);
            Case(Slots() == "1,2,9" && SaveFlow.CurrentSlot == 2, $"and one that goes on in the new game's first mission: {Slots()}");
        }
        {
            var game = Hanging("late-load", (Slot.THREE, 3)); using var stall = new Stall();
            Change(game); GivenUp();
            var other = Load(Slot.THREE); // at the house
            stall.Release();
            Screen(); Walk(other); SaveFlow.FinishWrite(wait: true);
            other.moveType[0] = 1; Screen(); Walk(other); Files(); SaveFlow.AutosaveOnArrival(other);
            Case(Slots() == "1,2,3" && SaveFlow.CurrentSlot == 2 && SaveFlow.LastSlot == 2 && Saved(Slot.THREE).s32MoveType[0] == 1, $"another game was loaded meanwhile: it stays in its slot, {Slots()}, plays {SaveFlow.CurrentSlot + 1}");
        }
        {
            var game = Hanging("late-reload"); using var stall = new Stall();
            Change(game); GivenUp();
            game = Load(Slot.TWO);
            var read = Hash(Slot.TWO);
            stall.Release(); Screen(); Walk(game);
            Case(Files() is var _ && Hash(Slot.TWO) == read && Saved(Slot.TWO).s32MoveType[0] == game.moveType[0], "the same slot was loaded again: it holds what is played");
        }
        {
            var game = Hanging("late-hand"); using var stall = new Stall();
            Change(game); GivenUp();
            game.siMission[1].u16ClearCount = 7; game.siGame.u8EquipItem = 3;
            bool ok = Within(2000, () => SaveFlow.TrySave(game, Slot.TWO), out bool quick);
            if (ok) SaveFlow.Saved(Slot.TWO);
            Case(quick, "a save by hand doesn't wait for a write given up on");
            stall.Release(); SaveFlow.FinishWrite(wait: false);
            if (!ok) { Case(SaveTrouble.reason == SaveTrouble.FolderText, "(it says it couldn't save; again)"); ok = SaveFlow.TrySave(game, Slot.TWO); if (ok) SaveFlow.Saved(Slot.TWO); }
            Case(ok && Clears(Slot.TWO) == 7 && Saved(Slot.TWO).siGame.u8EquipItem == 3, $"the newer save by hand stays: {Slots()}");
        }
        {
            var game = Hanging("late-newer"); using var stall = new Stall();
            Change(game); GivenUp();
            SaveFlow.FinishWrite(wait: false);
            // The write is out of the way, but not gone: only the disk's own order is left to protect the newer save.
            game.siMission[1].u16ClearCount = 7;
            SaveManager2.Save(game, Slot.TWO);
            var newer = Hash(Slot.TWO);
            stall.Release();
            Case(Hash(Slot.TWO) == newer, "a write given up on never lands over a newer save");
        }
        {
            var game = Hanging("late-elsewhere", (Slot.THREE, 3)); using var stall = new Stall();
            Change(game); GivenUp();
            SaveFlow.TrySave(game, Slot.THREE); stall.Release();
            if (SaveFlow.TrySave(game, Slot.THREE)) SaveFlow.Saved(Slot.THREE);
            SaveFlow.FinishWrite(wait: false);
            game.siMission[1].u16ClearCount = 8; SaveFlow.AutosaveOnArrival(game);
            Case(Slots() == "1,2,8" && SaveFlow.CurrentSlot == 2 && game.saveSlotIndex == 2, $"saved by hand to another slot: autosave goes on there, {Slots()}");
        }
        {
            var game = Hanging("late-failure", (Slot.THREE, 3)); using var stall = new Stall();
            Change(game); GivenUp(); SaveFlow.FinishWrite(wait: false);
            var other = Load(Slot.THREE);
            var block = Path.Combine(folder, "saveDataTWO.tmp"); Directory.CreateDirectory(block);
            stall.Release(); SaveFlow.FinishWrite(wait: true);
            Directory.Delete(block);
            Case(!SaveFlow.AutosaveFailed && SaveFlow.CurrentSlot == 2 && Slots() == "1,2,3", "one that fails in the end says nothing about the game loaded since");
        }
        {
            var game = Hanging("late-other", (Slot.THREE, 3)); using var stall = new Stall();
            Change(game); GivenUp();
            var other = Load(Slot.THREE); other.moveType[0] = 1; Screen(); Walk(other);
            Case(SaveFlow.AutosaveFailed && SaveFlow.CurrentSlot == 2, "the disk still hangs: the sign comes for the game loaded since too");
            Within(1000, () => { SaveFlow.Closing(other); return 0; }, out bool quick);
            Case(quick, "and closing doesn't wait for it again");
            stall.Release(); Screen(); Walk(other); Files();
            Case(!SaveFlow.AutosaveFailed && Slots() == "1,2,3" && Saved(Slot.THREE).s32MoveType[0] == 1 && Saved(Slot.TWO).s32MoveType[0] == 0, "which is saved, to its own slot, once it answers");
        }
        {
            // A new game whose arrival couldn't be saved has no slot; its next try, on the planet, hangs.
            Profile("late-claim", (Slot.ONE, 1), (Slot.TWO, 2));
            var game = Game(9);
            SaveFlow.SceneOpened("UI_MainMenu"); SaveFlow.SceneOpened("GameMain"); SaveFlow.SceneOpened("Title3");
            using var stall = new Stall();
            Screen(); Walk(game, 1);
            SaveFlow.SceneOpened("Title2");
            stall.Release();
            Load(Slot.ONE); SaveFlow.FinishWrite(wait: false);
            var played = Work(Saved(Slot.ONE)); played.moveType[0] = 1;
            SaveFlow.SceneOpened("UI_MainMenu"); Screen(); Walk(played); Files(); SaveFlow.AutosaveOnArrival(played);
            Case(Slots() == "1,2,-1" && SaveFlow.CurrentSlot == 0 && SaveFlow.LastSlot == 0 && Saved(Slot.ONE).s32MoveType[0] == 1, $"a new game's claim to a slot ends with that game: {Slots()}, plays {SaveFlow.CurrentSlot + 1}");
        }
        {
            var game = Hanging("late-again"); using var stall = new Stall();
            Change(game); GivenUp(); Walk(game);
            Case(SaveFlow.AutosaveFailed && SaveFlow.CurrentSlot == 1, "still on the planet: the sign says it wasn't saved");
            game.siGame.u8EquipItem = 3; Screen(); Walk(game, 1); // while the first still hangs
            stall.Release(); Files();
            Screen(); Walk(game); Files();
            var saved = Saved(Slot.TWO);
            Case(!SaveFlow.AutosaveFailed && saved.s32MoveType[0] == 1 && saved.siGame.u8EquipItem == 3 && Slots() == "1,2,-1", "the next return to the planet saves everything, and the sign goes");
        }
        {
            var game = Hanging("late-back"); using var stall = new Stall();
            Change(game); GivenUp(); Walk(game);
            game.moveType[0] = 0; Screen(); Walk(game); stall.Release(); Screen(); Walk(game); Files();
            Case(!SaveFlow.AutosaveFailed && Saved(Slot.TWO).s32MoveType[0] == 0, "a change taken back after it hung: the save has it as played");
        }
        {
            var game = Hanging("late-mission"); using var stall = new Stall();
            Change(game);
            SaveFlow.SceneOpened("Select"); SaveFlow.SceneOpened("GameMain"); // and Retry
            GivenUp(); SaveFlow.SceneOpened("Select"); SaveFlow.SceneOpened("GameMain");
            game.siMission[1].u16ClearCount = 6;
            stall.Release();
            SaveFlow.SceneOpened("Select");
            Case(SaveFlow.AutosaveOnArrival(game) && Slots() == "1,6,-1" && Saved(Slot.TWO).s32MoveType[0] == 1 && !SaveFlow.AutosaveFailed, $"a mission and Retry meanwhile: the arrival saves it all, {Slots()}");
        }
        {
            var game = Hanging("slow"); using var stall = new Stall();
            SaveFlow.GiveUpAfter = 5_000;
            Change(game);
            System.Threading.Tasks.Task.Run(() => { System.Threading.Thread.Sleep(200); stall.Release(); });
            SaveFlow.SceneOpened("Title2");
            Case(Saved(Slot.TWO).s32MoveType[0] == 1 && SaveFlow.CurrentSlot == -1 && Slots() == "1,2,-1", "a slow write is waited for at the title, and is in the save");
        }
        {
            var game = Hanging("empty-lock"); using var stall = new Stall();
            SaveFlow.GiveUpAfter = 5_000;
            Change(game);
            SaveManager2.Save(Game(3), Slot.THREE);
            System.Threading.Tasks.Task.Run(() => { System.Threading.Thread.Sleep(200); stall.Release(); });
            bool empty = Within(2500, () => SafeSave.IsEmpty(Slot.THREE), out bool quick);
            Case(quick && !empty, "looking for an empty slot lets a write on its way finish");
        }
    }

    /// The write that comes to this file hangs there for three seconds: a pipe nobody reads yet.
    static System.Threading.Tasks.Task HangAt(string pipe)
    {
        System.Diagnostics.Process.Start("mkfifo", pipe).WaitForExit();
        return System.Threading.Tasks.Task.Run(() =>
        {
            System.Threading.Thread.Sleep(3000);
            using var stream = new FileStream(pipe, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite);
            var bytes = new byte[1 << 20];
            while (stream.Read(bytes) > 0) { }
        });
    }

    /// The disk hangs in the middle of a write, which holds the save files' lock.
    void StuckDisk()
    {
        if (OperatingSystem.IsWindows()) return;
        // The write is still under way when the house's Data screen opens, or REROLL writes its system data.
        foreach (var (name, asks) in new (string, Action)[] { ("the house's Data screen", () => { for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.ElapsedMilliseconds < 400; ) SafeSave.Recover(); }), ("writing the system data", () => { var system = new SystemSaveData(); SaveManager2.SystemSave(ref system); }) })
        {
            var game = Hanging("stuck-" + (name[0] == 't' ? "house" : "system"));
            SaveFlow.GiveUpAfter = 300;
            var pipe = Path.Combine(folder, "saveDataTWO.tmp");
            var reader = HangAt(pipe);
            Change(game);
            System.Threading.Thread.Sleep(100); // it has the lock by now
            Within(2000, () => { asks(); return 0; }, out bool quick);
            Case(quick && SaveFlow.AutosaveFailed, $"a disk that hangs: {name} doesn't stand still behind it");
            if (!quick) return; // the write went through, and the pipe is the save now: reading it would hang
            reader.Wait(); for (int i = 0; i < 100 && SaveFlow.Stuck; i++) System.Threading.Thread.Sleep(100);
            Case(!SaveFlow.Stuck && Slots() == "1,2,-1" && Saved(Slot.TWO).s32MoveType[0] == 0, $"{name}: the write given up on changed nothing, {Slots()}");
            SaveFlow.GiveUpAfter = 10_000;
        }
        foreach (bool renaming in new[] { false, true })
        {
            var game = Hanging(renaming ? "stuck-rename" : "stuck-stage", (Slot.THREE, 3));
            SaveFlow.GiveUpAfter = 300;
            var pipe = Path.Combine(folder, renaming ? "saveDataTWO.bak.new.tmp" : "saveDataTWO.tmp");
            var reader = HangAt(pipe);
            Change(game); GivenUp();
            Within(2000, () => { SaveFlow.SceneOpened("Title2"); return SafeSave.TryRepair(); }, out bool quick);
            string label = renaming ? "a disk that hangs in the renames" : "a disk that hangs";
            Case(quick, $"{label}: the title comes up");
            var next = Game(9);
            int index = next.saveSlotIndex;
            Within(2000, () => SafeSave.IsEmpty(Slot.THREE) | SaveFlow.AutosaveOnArrival(next) | SaveFlow.TrySave(next, Slot.THREE), out quick);
            Case(quick && Slots() == "1,2,3" && SaveFlow.CurrentSlot == -1 && SaveFlow.AutosaveFailed && next.saveSlotIndex == index && Directory.GetFiles(folder, "saveData-*").Length == 0, $"{label}: the game goes on, the sign says so, and no slot is taken");
            reader.Wait(); for (int i = 0; i < 100 && SaveFlow.Stuck; i++) System.Threading.Thread.Sleep(100);
            if (renaming) File.Delete(Path.Combine(folder, "saveDataTWO.bak")); // the pipe, renamed
            File.Delete(Path.Combine(folder, "saveDataONE")); File.Delete(Path.Combine(folder, "saveDataONE.bak"));
            Case(SafeSave.TryRepair() && Clears(Slot.TWO) == 2 && Saved(Slot.TWO).s32MoveType[0] == (renaming ? 1 : 0), $"{label}: the slot holds one whole save");
            SaveFlow.TitleOpened();
            Case(SaveFlow.AutosaveOnArrival(next) && Slots() == "9,2,3", $"{label}: and saving works again after it, {Slots()}");
            SaveFlow.GiveUpAfter = 10_000;
        }
    }

#if !RECOVERED_ALC
    const System.Reflection.BindingFlags Inside = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    /// REROLL's own Data screen, with something in each of its places.
    static T Mount<T>() where T : UnityEngine.Component
    {
        var parent = new UnityEngine.GameObject(typeof(T).Name);
        parent.SetActive(false);
        object Thing(Type type)
        {
            if (type.IsArray)
            {
                var three = Array.CreateInstance(type.GetElementType(), 3);
                for (int i = 0; i < 3; i++) three.SetValue(Thing(type.GetElementType()), i);
                return three;
            }
            var holder = new UnityEngine.GameObject(type.Name, true, true);
            holder.transform.SetParent(parent.transform, false);
            return type == typeof(UnityEngine.GameObject) ? holder : type == typeof(UnityEngine.RectTransform) ? holder.transform : holder.AddComponent(type);
        }
        var made = parent.AddComponent<T>();
        foreach (var field in typeof(T).GetFields(Inside))
            if (field.IsDefined(typeof(UnityEngine.SerializeField), false) && (field.FieldType.IsArray || typeof(UnityEngine.Object).IsAssignableFrom(field.FieldType))
                && (field.FieldType.Assembly == typeof(UnityEngine.GameObject).Assembly || field.FieldType.Namespace?.StartsWith("UnityEngine") == true))
                field.SetValue(made, Thing(field.FieldType));
        return made;
    }

    /// The window closes in the photo album with a photo in hand: what was done before it is saved, and the photo is
    /// back in the place it came from.
    void AlbumClosed()
    {
        foreach (var hand in new[] { "nothing", "a photo of the album", "a new photo", "a photo of the album, after an exchange", "a photo of the album, after an exchange for a new one" })
        {
            var game = Playing("album-" + hand.Length);
            Photo(game.siGame.memoryPhoto, game.siGame.memoryPhotoSize, game.siGame.memoryPhotoDate, 5, 8);
            SaveFlow.TrySave(game, Slot.TWO); SaveFlow.Saved(Slot.TWO); Walk(game);
            Planet(game, () =>
            {
                SaveFlow.SceneOpened("UI_Collection_Memory"); Screen();
                var album = new UnityEngine.GameObject("album").AddComponent<MemoryScene>(); // no frame runs: its Start doesn't
                void Set(string name, object value) => typeof(MemoryScene).GetField(name, Inside).SetValue(album, value);
                var photos = (SI_GAME)typeof(MemoryScene).GetMethod("CopyPhotoOnly", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).Invoke(null, new object[] { game.siGame });
                var held = new UnityEngine.GameObject("hand").AddComponent<UnityEngine.UI.Image>();
                Set("_siGame", photos); Set("_image_attachPhoto", held);
                Array.Clear(photos.memoryPhoto[2]); Array.Clear(photos.memoryPhotoDate[2]); photos.memoryPhotoSize[2] = 0; // burnt before
                // As MemoryScene.EditImage picks one up.
                void Pick(byte[][] from, int[] sizes, char[][] dates, int at, int index)
                {
                    Set("workPhoto", from[at].Clone()); Set("workPhotoDate", dates[at].Clone()); Set("workPhotoSize", sizes[at]); Set("_attachedPhotoIndex", index);
                    Array.Clear(from[at]); Array.Clear(dates[at]); sizes[at] = 0;
                }
                bool fresh = hand.Contains("new");
                held.enabled = hand != "nothing";
                if (fresh) { Pick(photos.newPhoto, photos.newPhotoSize, photos.newPhotoDate, 0, -1); Set("_attachedWorkPhoto", true); }
                else if (held.enabled) Pick(photos.memoryPhoto, photos.memoryPhotoSize, photos.memoryPhotoDate, 5, 5);
                if (hand.Contains("exchange"))
                {
                    // Laid on the photo in place 7, which is in the hand then (ExchangeImageSaveData).
                    var work = (byte[])typeof(MemoryScene).GetField("workPhoto", Inside).GetValue(album);
                    Photo(photos.memoryPhoto, photos.memoryPhotoSize, photos.memoryPhotoDate, 7, work[0]);
                    var other = new byte[work.Length]; Array.Fill(other, (byte)6, 0, 5000);
                    Set("workPhoto", other); Set("workPhotoDate", "261206".PadRight(photos.memoryPhotoDate[7].Length, '\0').ToCharArray()); Set("workPhotoSize", 5000);
                }
                SaveFlow.Closing(game);
                Case(!held.enabled || photos.memoryPhotoSize[5] == 0 || fresh, $"{hand} in hand: the open album itself stays as it is");
                UnityEngine.Object.DestroyImmediate(album.gameObject); UnityEngine.Object.DestroyImmediate(held.gameObject);
            });
            var saved = Saved(Slot.TWO).siGame;
            string Holds(byte[][] all, int[] sizes) => string.Join(" ", Enumerable.Range(0, all.Length).Where(i => sizes[i] > 0).Select(i => $"{i}:{all[i][0]}"));
            var now = $"{Holds(saved.memoryPhoto, saved.memoryPhotoSize)} new {Holds(saved.newPhoto, saved.newPhotoSize)}";
            var expected = !hand.Contains("exchange") ? "5:8 new 0:7" : hand.Contains("new") ? "5:8 7:7 new 0:6" : "5:6 7:8 new 0:7";
            Case(now == expected, $"the window closes in the album with {hand} in hand: the photo burnt before is gone, and no other ({now})");
        }
    }

    /// The player goes into the house while an autosave is on its way to a slow disk.
    void DataScreen()
    {
        T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Inside).GetValue(owner);
        var input = (MyGame.InputController)Activator.CreateInstance(typeof(MyGame.InputController), nonPublic: true);
        typeof(SingletonMonoBehaviour<MyGame.InputController>).GetField("instance", Inside | System.Reflection.BindingFlags.Static).SetValue(null, input);
        var house = Mount<UIOujiStarSave>();
        var slots = Mount<SaveSlotSelector>();
        void Set(string name, object value) => typeof(UIOujiStarSave).GetField(name, Inside).SetValue(house, value);
        var pads = new UnityEngine.GameObject("pads");
        Field<MyGame.InputPadBase[]>(input, "gamePad")[0] = pads.AddComponent<MyGame.InputPadRewired>();
        input.KeyboardInitialize();
        var pad = Field<MyGame.InputPadBase[]>(input, "gamePad")[0];
        typeof(MyGame.InputPadRewired).GetField("isKeyboardActive", Inside).SetValue(pad, true); // no pads here
        Set("_input", input); Set("_uiInput", new UIInputController(input)); Set("_saveSlotSelector", slots); Set("_uiOujiStar", Mount<UIOujiStar>());
        Set("btnClick", pads.AddComponent<VSButtonClick>()); Field<VSButtonClick>(house, "btnClick").ClickIndex = -1;
        foreach (var dialog in new[] { "_uiDialogOne", "_uiDialogYesNo" })
        {
            var type = typeof(UIOujiStarSave).GetField(dialog, Inside).FieldType;
            var closed = new UnityEngine.GameObject(dialog); closed.SetActive(false);
            Set(dialog, closed.AddComponent(type));
        }
        var update = typeof(UIOujiStarSave).GetMethod("Update", Inside);
        var parent = Field<UnityEngine.GameObject>(house, "_go_parent");
        int Frame() { update.Invoke(house, null); return 0; }
        bool Loads() => Field<bool>(house, "_existSaveData");
        int Read(Slot slot) => Field<SaveManager2.SaveData[]>(slots, "_saveDatas")[(int)slot].s32MoveType[0];

        foreach (bool hangs in new[] { false, true })
        {
            string label = hangs ? "a write that hangs" : "a slow write";
            var game = Hanging(hangs ? "house-hangs" : "house-slow"); using var stall = new Stall();
            SaveFlow.GiveUpAfter = hangs ? 1_000 : 5_000;
            Change(game);
            parent.SetActive(false);
            if (!hangs) System.Threading.Tasks.Task.Run(() => { System.Threading.Thread.Sleep(600); stall.Release(); });
            Within(300, () => { house.Show(null); return 0; }, out bool quick);
            Case(quick && house.Showing(), $"{label}: the Data screen opens at once");
            Within(300, () => { for (int i = 0; i < 20; i++) Frame(); return SafeSave.Recover(); }, out quick);
            Case(quick && !Loads(), $"{label}: the screen goes on, and offers no save to load yet");
            var wait = System.Diagnostics.Stopwatch.StartNew();
            long longest = 0;
            while (!Loads() && wait.ElapsedMilliseconds < 4_000)
            {
                var one = System.Diagnostics.Stopwatch.StartNew();
                Frame(); longest = Math.Max(longest, one.ElapsedMilliseconds);
                System.Threading.Thread.Sleep(10);
            }
            Case(Loads() && longest < 300, $"{label}: then it has them, and no frame stood still ({longest} ms)");
            Case(Read(Slot.TWO) == (hangs ? 0 : 1) && SaveFlow.AutosaveFailed == hangs, $"{label}: they are the slots {(hangs ? "as they were" : "with that write in them")}");
        }
    }
#endif

    void Words()
    {
        var import = System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT")
            ?? Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../local/imported/cs"));
        var font = new FontFile();
        var path = Path.Combine(import, "resources.assets", "resources.assets.1175.ttf");
        if (font.LoadDynamicFont(path) != Error.Ok) throw new Exception($"can't load {path}");
        foreach (var (table, asia, efigs, width) in AutosaveUi.PortText())
        {
            Check(table.Length == 6, $"six languages: {table[1].Replace("\n", " ")}");
            for (int language = 0; language < table.Length; language++)
                foreach (var line in table[language].Split('\n'))
                {
                    var missing = line.Where(c => !char.IsWhiteSpace(c) && !font.HasChar(c)).ToArray();
                    // 4% spare: REROLL rounds each letter's advance to a whole unit.
                    float used = font.GetStringSize(line, fontSize: language == 0 ? asia : efigs).X * 1.04f;
                    Check(missing.Length == 0 && used <= width, $"{used:0} of {width:0}: {line}{new string(missing)}");
                }
        }
    }
}
