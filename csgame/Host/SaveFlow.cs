using System;
using System.IO;
using System.Threading.Tasks;
using DefineEnum;
using MyGame;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Autosave and autoload (Settings → Saves; on in Chef's choice).
///
/// REROLL itself only saves when the player picks a slot on the planet's Data
/// screen. Autosave saves to the slot being played, through REROLL's own
/// SaveManager2.Save (which stamps the date and updates the slot checksum),
/// whenever the player arrives back on the Prince's planet after a mission,
/// and once something was changed on the planets: a present,
/// the photo album, Control Type, Vibration, a volume (the port's Settings too),
/// a talk the King gives once. PlanetTick saves those when the player is back on
/// the planet, off the main thread; Leaving and Closing save what is left. Only
/// data that differs from the slot's is written.
/// The slot being played is the one last loaded from or saved to. A new game
/// has none (REROLL quietly defaults to slot 2): its first arrival takes the
/// first empty slot. When all three hold a game it isn't autosaved until the
/// player saves by hand, so another game's slot is never written over.
/// AutosaveUi shows the player what happened.
///
/// Autoload: the title's save screen starts on the last-played save and
/// continues it by itself after a short countdown (AutoloadTitle).
public static class SaveFlow
{
    /// SaveSlotSelector's dialog after a save by hand failed.
    public static string WriteFailureMessage => SaveTrouble.CouldNotSave;
    static int playedSlot = -1;
    static bool newGame, playedSinceArrival, failed, gamePlayed, titleOpened;
    /// On the planets or one of their screens: the game's data is whole. Not in a
    /// mission or its result, in VS, an ending, the tutorial or at the title.
    static bool planetSide;
    /// A game was continued or started, and the player hasn't gone back to the title.
    internal static bool Playing { get; private set; }

    static bool AutosaveOn => Platform.GameSettings.Autosave;
    internal static bool AutoloadOn => Platform.GameSettings.Autoload;
    /// The slot the next launch continues: the one last loaded or saved, or the player's pick in Settings.
    public static int LastSlot => Platform.GameSettings.GetInt("lastSlot", -1);
    /// The slot of the game being played (0-2), or -1 until it is loaded from
    /// or saved to one (Settings → Saves shows it).
    public static int CurrentSlot => playedSlot;
    /// The slot autosave writes, or -1 when it won't write any.
    public static int AutosaveSlot => AutosaveOn ? playedSlot : -1;
    /// The last autosave could not be written, and nothing was saved since. Or it is only off because settings.json couldn't be read.
    public static bool AutosaveFailed => AutosaveOn ? failed : Platform.GameSettings.AutosaveHeld;

    public static void Install()
    {
        bool started = false;
        U.SceneManagement.SceneManager.sceneLoaded += (scene, _) =>
        {
            if (!started && !OneGame.Start()) return;
            started = true;
            SceneOpened(scene.name);
        };
    }

    internal static void SceneOpened(string name)
    {
        FinishWrite(wait: name == "Title2"); // the title reads the slots
        // A level was chosen. The player didn't walk again after a talk of the King's that led to it.
        if (name == "Select" && planetSide) SaveChanges(TheGame);
        planetSide = name is "Title3" or "UI_MainMenu" || planetSide && IsPlanetScreen(name);
        // A game was continued or started: the title comes back only by quitting it.
        if (name is "Title3" or "TutorialOpening" or "GameMain" or "UI_MainMenu") gamePlayed = Playing = true;
        if (name is "Title3" or "GameMain" or "UI_MainMenu") SettingsControls.ForgetForNewGame();
        if (name is "Title3" or "TutorialOpening") LeaveTitleVolumes();
        if (name == "GameEnd2") AutosaveUi.QuitQuestion();
        if (name == "GameMain") playedSinceArrival = true;
        else if (name == "Title2") TitleOpened();
        else if (name == "GameEnd") Leaving(TheGame);
        // A failed write keeps the progress marked unsaved, so the next
        // arrival on the planet tries again.
        else if (name == "UI_MainMenu" && playedSinceArrival) Arrived();
        else if (name == "UI_MainMenu") TellHeld(); // a save was just loaded
    }

    /// The title: no game is being played until one is continued or started, so
    /// a new game never inherits the slot of the game played before it.
    internal static void TitleOpened()
    {
        if (!titleOpened) Platform.GameSettings.NextSlotPicked = false; // in setup, for this launch
        titleOpened = true;
        Drop();
        playedSlot = -1;
        newGame = true;
        playedSinceArrival = failed = Playing = planetSide = false;
        TitleLevels = null;
        slotData = null;
    }

    /// OujiStarCharacter.Start: the King's first-visit talk and the save card are
    /// over. Saved again, or the arrival's save would play them again when loaded.
    public static void FirstVisitSeen() => Arrived();

    /// With autosave off, a new game's progress stays marked unsaved until it has a slot: autosave may be
    /// turned on later (Settings, on the planet), and takes the first empty one then.
    static void Arrived() => playedSinceArrival = !Autosave() || !AutosaveOn && playedSlot < 0;

    /// False only when a save was attempted and could not be written.
    static bool Autosave() => AutosaveOnArrival(SingletonMonoBehaviour<GlobalWork>.Instance);

    static GlobalWork TheGame => SingletonMonoBehaviour<GlobalWork>.IsGenerated() ? SingletonMonoBehaviour<GlobalWork>.Instance : null;

    // Kept separate from the scene notification so headless contracts can
    // exercise the exact save path after preparing a scratch profile.
    internal static bool AutosaveOnArrival(GlobalWork global)
    {
        if (global != null) TellHeld();
        if (!AutosaveOn || global == null) return true;
        FinishWrite(wait: true);
        if (Stuck) { TookTooLong(); Unsaved(tell: true); return false; }
        int slot = SlotToWrite();
        if (slot < 0) return !MayGetSlot(tell: true);
        bool saved = TrySave(global, (SaveManager2.Slot)slot);
        if (saved && slot != playedSlot) Saved((SaveManager2.Slot)slot);
        failed = !saved;
        AutosaveUi.Report();
        if (saved) SettingsToo();
        if (saved) Godot.GD.Print($"[autosave] slot {slot + 1}");
        return saved;
    }

    /// settings.json couldn't be read, in this launch or an earlier one, and Autosave may have been off in it. The player
    /// is told each time the planet opens, until Autosave is set.
    static void TellHeld()
    {
        if (!Platform.GameSettings.AutosaveHeld) return;
        SaveTrouble.reason = SaveTrouble.SettingsText;
        AutosaveUi.Report();
    }

    /// The disk takes files again. What it refused of the settings (the slot to continue, a switch) is written too, or
    /// it would be lost at the end. The game doesn't wait here for a program that holds settings.json: the next one tries again.
    static void SettingsToo() => Platform.GameSettings.SaveRefused(tries: 1);

    /// The slot being played, a new game's first empty one, or -1.
    static int SlotToWrite() => playedSlot >= 0 ? playedSlot : newGame ? FirstEmptySlot() : -1;

    /// A new game found no empty slot. When one can't be looked into now (its drive is away, another program holds it)
    /// the game may get it later, so its autosave failed. Three games that are there end it in silence.
    static bool MayGetSlot(bool tell)
    {
        for (var slot = SaveManager2.Slot.ONE; slot < SaveManager2.Slot.MAX; slot++)
            if (SafeSave.IsUnavailable(slot))
            {
                SaveTrouble.Failed(new IOException(), slot);
                Unsaved(tell);
                return true;
            }
        return failed = false;
    }

    // ---- changes made on the planets ----

    /// The screens opened from the planets. The Space Mushroom's VS screen isn't one.
    static bool IsPlanetScreen(string name) =>
        name is "UI_OujiStar" or "Option" or "Quality" or "GameEnd2" or "GameEnd" or "UI_Star" or "UI_Moon" or "GameDebug" || name.StartsWith("UI_Collection_", StringComparison.Ordinal);

    static bool inControl, look;
    static int lastTick;

    /// StartsMover.Update, by PlanetQuickMenu.Tick: it stops while a screen covers the planets.
    internal static void PlanetTick(StartsMover mover) => PlanetTick(mover.PortCanTravel, U.Time.frameCount, TheGame);

    /// Looks for changes once each time the player gets control of the Prince back.
    internal static void PlanetTick(bool canMove, int frame, GlobalWork global)
    {
        FinishWrite(wait: false);
        bool back = canMove && (!inControl || lastTick != frame - 1 || look);
        (inControl, lastTick) = (canMove, frame);
        if (!back) return;
        planetSide = true; // back from the VS screen too
        look = writing != null; // once that one is done
        if (!look) SaveChanges(global);
    }

    /// The Settings panel closed. It pauses the game, so PlanetTick doesn't see it come and go.
    /// With autosave off the sign of a failure goes: turned on again, the next failure is a new one.
    internal static void SettingsClosed()
    {
        look = true;
        if (!AutosaveOn) failed = false;
    }

    /// Quit Game's goodbye, on the way out or back to the title.
    internal static void Leaving(GlobalWork global)
    {
        SaveChanges(global);
        if (!Stuck) SettingsToo(); // also without Autosave
    }

    /// The window is closing (Command-Q too). Waits for the save; whatever happens, the game closes.
    internal static void Closing()
    {
        SettingFiles.KeepOpenScreens(); // not part of a save, so also without Autosave
        Closing(TheGame);
        if (!Stuck) Platform.GameSettings.SaveRefused(Platform.FileRetry.Tries); // also without Autosave
    }
    internal static void Closing(GlobalWork global)
    {
        try
        {
            FinishWrite(wait: true); // also in a level, that of a change just before it
            if (!CanSaveChanges(global)) return;
            KeepOpenScreens(global);
            SaveChanges(global);
            FinishWrite(wait: true);
        }
        catch (Exception e) { Godot.GD.PushWarning($"[save-flow] Could not save while closing. {e.Message}"); }
    }

    /// REROLL's options screen writes the keys and controllers chosen in it when it is left with cancel. For the other
    /// ways out: its Tutorial row, and the closing window (SettingFiles.KeepOpenScreens).
    internal static void KeepKeys()
    {
        if (!U.SceneManagement.SceneManager.GetSceneByName("Option").isLoaded) return;
        try { SingletonMonoBehaviour<MyGame.InputController>.Instance.SaveSetting(); }
        catch (Exception e) { Godot.GD.PushWarning($"[save-flow] Could not save the keys. {e.Message}"); }
    }

    /// REROLL's Sound screen and photo album write what was changed in them when they are left.
    static void KeepOpenScreens(GlobalWork global)
    {
        foreach (var sound in U.Object.FindObjectsOfType<UIOujiStarSound>())
            if (sound.Showing() && OptionsPage.Field<U.UI.Slider>(sound, "_slider_bgm") is { } bgm && OptionsPage.Field<U.UI.Slider>(sound, "_slider_se") is { } se)
                (global.bgmVolume, global.seVolume) = (bgm.value, se.value);
        foreach (var album in U.Object.FindObjectsOfType<MemoryScene>())
            if (PhotoAlbum.Kept(album) is { } photos)
                keepAlbum.Invoke(null, new object[] { photos, global });
    }
    static readonly System.Reflection.MethodInfo keepAlbum = typeof(MemoryScene).GetMethod("SetSIGame", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);

    /// The Space Mushroom is the screen where two players choose their cousins: nothing is saved from there.
    internal static Func<bool> OnMushroom = () => PadSharing.VersusSelectOpen;
    /// A new game gets its slot on arriving from a mission; without one, only an arrival's save that failed, or
    /// came while autosave was off, is left to do.
    static bool CanSaveChanges(GlobalWork global) =>
        AutosaveOn && planetSide && !OnMushroom() && global != null && (playedSlot >= 0 || playedSinceArrival);

    /// The answer Yes to "Quit Game?" will save what is unsaved (Leaving). Not promised after a save that failed. The
    /// new game's empty slot isn't looked for while a write is on its way: that has one, and its files wait for it.
    internal static bool SavesOnQuit =>
        AutosaveOn && !failed && !Stuck && (writing != null || CanSaveChanges(TheGame) && SlotToWrite() >= 0);

    static void SaveChanges(GlobalWork global)
    {
        FinishWrite(wait: true);
        if (!CanSaveChanges(global)) return;
        if (!Changed(global, out var now)) { failed = false; return; } // a change that couldn't be saved was taken back
        if (Stuck) { TookTooLong(); Unsaved(!failed); return; }
        int slot = SlotToWrite();
        if (slot < 0) { MayGetSlot(tell: !failed); return; }
        var stamp = (global.saveYMD, global.saveTime);
        var file = Bytes(global);
        var permit = new Permit();
        writing = new Writing((SaveManager2.Slot)slot, global, now, (global.saveYMD, global.saveTime), Environment.TickCount64 + GiveUpAfter, permit,
            Task.Run(() =>
            {
                try { BeforeWrite?.Invoke(); SafeSave.WriteSlot((SaveManager2.Slot)slot, file, permit); return null; }
                catch (Exception e) { return e; }
            }));
        (global.saveYMD, global.saveTime) = stamp;
        playedSinceArrival = false; // a mission may start before it is done
    }

    /// Whether a write may still replace the slot's file. Used by the write, under the save files' lock, right
    /// before its first rename, or taken away by the game: whichever comes first.
    internal sealed class Permit
    {
        int spent;
        internal bool Spent => System.Threading.Volatile.Read(ref spent) != 0;
        internal bool Use() => System.Threading.Interlocked.Exchange(ref spent, 1) == 0;
        internal bool TakeBack() => Use();
    }

    sealed record Writing(SaveManager2.Slot Slot, GlobalWork Global, SlotData Data, (char[] Day, char[] Time) Stamp, long GiveUp, Permit Permit, Task<Exception> Done);

    /// The one write of the game and slot being played that isn't done. Only through it does a write change what is
    /// remembered here, and it is dropped before either changes (TitleOpened, Saved) and when it takes too long.
    static Writing writing;
    /// How long a write may take, in ms. Contracts shorten it, and hold a write up in BeforeWrite.
    internal static int GiveUpAfter = 10_000;
    internal static Action BeforeWrite;

    /// Forgets the write: it changes no file any more, whenever it goes on. One already past that point has the
    /// save files' lock, so whatever is saved later lands after it.
    static void Drop()
    {
        if (writing is not { } write) return;
        writing = null;
        if (!write.Permit.TakeBack()) slotData = null; // the slot may hold either
        dropped = write.Done;
    }

    static Task dropped;
    /// A dropped write still hangs, maybe with the save files' lock. Saving fails at once until it is over,
    /// where the game would stand still.
    internal static bool Stuck => dropped is { IsCompleted: false };

    /// An autosave is on its way to the files, which can't be read yet without waiting for it. False once it is
    /// done or given up on.
    public static bool StillWriting()
    {
        FinishWrite(wait: false);
        return writing != null;
    }

    /// Takes note of an autosave written off the main thread, once it is done. After ten seconds it is
    /// given up on. With `wait`, none is left when this returns.
    internal static void FinishWrite(bool wait)
    {
        if (writing is not { } write) return;
        int left = (int)Math.Max(0, write.GiveUp - Environment.TickCount64);
        if (!write.Done.IsCompleted && !(wait && write.Done.Wait(left)))
        {
            if (!wait && left > 0) return;
            Drop();
            TookTooLong();
            Unsaved(!failed);
            return;
        }
        writing = null;
        if (write.Done.Result is not { } error)
        {
            slotData = write.Data;
            (write.Global.saveYMD, write.Global.saveTime) = write.Stamp;
            write.Global.saveSlotIndex = (int)write.Slot;
            write.Global.siGame.canLoadSaveData = 1;
            if ((int)write.Slot != playedSlot)
            {
                bool mission = playedSinceArrival;
                TookSlot(write.Slot);
                playedSinceArrival = mission; // started meanwhile
            }
            failed = false;
            AutosaveUi.Report();
            SettingsToo();
            Godot.GD.Print($"[autosave] slot {(int)write.Slot + 1}: changed on the planet");
            return;
        }
        var (shown, why) = (failed, SaveTrouble.reason);
        NotSaved(error, write.Slot);
        Unsaved(!shown || why != SaveTrouble.reason);
    }

    /// The next arrival tries again, and every return to the planet. `tell`: the sign doesn't say so yet.
    /// With autosave turned off meanwhile there is no sign, and the next failure is a new one.
    static void Unsaved(bool tell)
    {
        playedSinceArrival = true;
        failed = AutosaveOn;
        if (tell && failed) AutosaveUi.Report();
    }

    /// What the slot holds, as SaveManager2.Save writes it but without a date.
    sealed record SlotData(byte[] Bytes, bool[] Vibration);
    static SlotData slotData;

    static SlotData Remembered(GlobalWork global) => new(Undated(global), (bool[])global.isVibration.Clone());

    /// The game's data, `now`, isn't what its slot holds.
    static bool Changed(GlobalWork global, out SlotData now)
    {
        if (slotData == null) { now = Remembered(global); return true; }
        // REROLL turns Vibration off while a pad is away. The player didn't change that.
        var vibration = (bool[])global.isVibration.Clone();
        bool switchedOff = false;
        for (int pad = 0; pad < vibration.Length; pad++)
            if (vibration[pad] != slotData.Vibration[pad] && PadAway(pad)) { global.isVibration[pad] = slotData.Vibration[pad]; switchedOff = true; }
        now = Remembered(global);
        bool changed = !now.Bytes.AsSpan().SequenceEqual(slotData.Bytes);
        vibration.CopyTo(global.isVibration, 0);
        if (switchedOff) now = Remembered(global);
        if (!changed) slotData = now; // Vibration stays as it is now when the pad is back
        return changed;
    }

    internal static Func<int, bool> PadAway = pad =>
        SingletonMonoBehaviour<InputController>.IsGenerated() && SingletonMonoBehaviour<InputController>.Instance.Pad(pad) is { ConnectCount: 0 };

    /// The file SaveManager2.Save would write now. About 1 ms; writing it takes 50.
    static byte[] Bytes(GlobalWork global)
    {
        var (slot, loadable) = (global.saveSlotIndex, global.siGame.canLoadSaveData);
        try { return SafeSave.Unwritten(() => SaveManager2.Save(global, SaveManager2.Slot.ONE)); }
        finally { (global.saveSlotIndex, global.siGame.canLoadSaveData) = (slot, loadable); }
    }

    static bool undated;
    static byte[] Undated(GlobalWork global)
    {
        var stamp = (global.saveYMD, global.saveTime);
        undated = true;
        try { return Bytes(global); }
        finally { undated = false; (global.saveYMD, global.saveTime) = stamp; }
    }

    /// The first slot that holds no game, or -1.
    internal static int FirstEmptySlot()
    {
        SafeSave.Recover(); // the title may have left them all waiting for a file that can be read by now
        for (int i = 0; i < 3; i++)
            if (SafeSave.IsEmpty((SaveManager2.Slot)i)) return i;
        return -1;
    }

    public static bool TrySave(GlobalWork global, SaveManager2.Slot slot, bool emptyMode = false)
    {
        FinishWrite(wait: true);
        if (Stuck) { TookTooLong(); return false; }
        var previousSlot = global.saveSlotIndex;
        var previousLoadable = global.siGame.canLoadSaveData;
        var previousDate = global.saveYMD;
        var previousTime = global.saveTime;
        try
        {
            SaveManager2.Save(global, slot, emptyMode);
            if (!emptyMode) slotData = Remembered(global);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            global.saveSlotIndex = previousSlot;
            global.siGame.canLoadSaveData = previousLoadable;
            global.saveYMD = previousDate;
            global.saveTime = previousTime;
            NotSaved(e, slot);
            return false;
        }
    }

    /// Title2Manager: OK or cancel on REROLL's damaged-save dialog, which empties the slot. Not when it is whole by
    /// now, or can't be read: the dialog may have been open for long.
    public static void ResetDamaged(GlobalWork global, SaveManager2.Slot slot)
    {
        FinishWrite(wait: true);
        if (Stuck) { SafeSave.AwaitRepair(slot); return; }
        lock (SafeSave.gate)
            if (SafeSave.IsDamaged(slot) && !TrySave(global, slot, emptyMode: true)) SafeSave.AwaitRepair(slot);
    }

    static void NotSaved(Exception e, SaveManager2.Slot slot)
    {
        SaveTrouble.Failed(e, slot);
        Godot.GD.PushWarning($"[save-flow] Could not save slot {(int)slot + 1}. In-game progress still needs saving. {e.Message}");
    }

    /// The disk hangs. Its files aren't looked at to say why: that could hang too.
    static void TookTooLong()
    {
        SaveTrouble.reason = SaveTrouble.FolderText;
        Godot.GD.PushWarning("[save-flow] Could not save: the disk did not answer. In-game progress still needs saving.");
    }

    /// SaveManager2.Save's date and time. A save holds exactly ten and five
    /// characters, but .NET's date separator is longer in some regions (Korean
    /// "2026. 12. 21", Hungarian, Serbian, Arabic), which moved every field after
    /// it: the first-time flags loaded wrong and the photo album stayed shut.
    public static char[] Stamp(string format)
    {
        if (undated) return new string('0', format.Length).ToCharArray();
        var now = DateTime.Now;
        var text = now.ToString(format);
        return (text.Length == format.Length ? text : now.ToString(format, System.Globalization.CultureInfo.InvariantCulture)).ToCharArray();
    }

    /// SaveManager2.Load: a save an older build wrote in one of those regions. Its
    /// date is two characters too long, so the day is at the start of the time and
    /// each first-time flag is two bytes on. The flags are 0 or 1; one that went
    /// through this more than once counts as seen.
    public static void Unshift(ref SaveManager2.SaveData data)
    {
        var (day, time, low) = (data.saveYMD, data.saveTime, data.u8Sw1stMakikomi);
        if (char.IsAsciiDigit(time[0]) && char.IsAsciiDigit(time[1]) && char.IsAsciiDigit(time[2]) && char.IsAsciiDigit(time[3]) && !char.IsAsciiDigit(time[4]))
        {
            var digits = Array.FindAll(day, char.IsAsciiDigit);
            if (digits.Length == 6) data.saveYMD = $"{new string(digits, 0, 4)}/{new string(digits, 4, 2)}/{time[0]}{time[1]}".ToCharArray();
            data.saveTime = new[] { time[2], time[3], time[4], (char)(low & 0xFF), (char)(low >> 8 & 0xFF) };
            data.u8Sw1stMakikomi >>= 16; data.u8Sw1stKuzure >>= 16; data.u8Sw1stMvMonoSuccess >>= 16; data.u8Sw1stMvMonoFailure >>= 16;
            data.u8Sw1stRest >>= 16; data.u8Sw1stWater >>= 16; data.u8Sw1stPhoto >>= 16;
        }
        static int Flag(int value) => value == 0 ? 0 : 1;
        data.u8Sw1stMakikomi = Flag(data.u8Sw1stMakikomi); data.u8Sw1stKuzure = Flag(data.u8Sw1stKuzure);
        data.u8Sw1stMvMonoSuccess = Flag(data.u8Sw1stMvMonoSuccess); data.u8Sw1stMvMonoFailure = Flag(data.u8Sw1stMvMonoFailure);
        data.u8Sw1stRest = Flag(data.u8Sw1stRest); data.u8Sw1stWater = Flag(data.u8Sw1stWater); data.u8Sw1stPhoto = Flag(data.u8Sw1stPhoto);
    }

    /// Title2Manager: REROLL starts a new game at once when no save loads. Not while there
    /// is one that can't be opened now (another program holds it): its save screen comes up,
    /// so the player starts a new game only by choosing to.
    public static bool NoSaves(bool anyLoads, bool repairFinished)
    {
        if (anyLoads) TitleVolumes();
        SettingsControls.ApplyForNewGame(); // the title has just reset them
        return !anyLoads && !Array.Exists(new[] { SaveManager2.Slot.ONE, SaveManager2.Slot.TWO, SaveManager2.Slot.THREE },
            // One that is there and isn't "no data" couldn't be read a moment ago.
            slot => SafeSave.IsUnavailable(slot) || SaveManager2.ExistFile(slot) && (!repairFinished || !SafeSave.IsEmpty(slot)));
    }

    /// REROLL's title resets BGM and SE to full until a game is continued, so its music was loud for a player who
    /// keeps them low. In Chef's choice it plays at those of the last-used save, or the newest. Only the mixer has
    /// them, and Settings' sliders show them: a new game still starts at full.
    static void TitleVolumes()
    {
        if (!RerollFixes.On || !SingletonMonoBehaviour<SoundController>.IsGenerated()) return;
        int slot = LastGame is >= 0 and var last ? last : Newest();
        if (slot < 0 || Read((SaveManager2.Slot)slot) is not { } game) return;
        Mix(game.bgmVolume, game.seVolume);
        TitleLevels = (game.bgmVolume, game.seVolume);
    }
    internal static (float Bgm, float Se)? TitleLevels { get; private set; }

    static void LeaveTitleVolumes()
    {
        if (TitleLevels == null) return;
        TitleLevels = null;
        if (TheGame is { } global) Mix(global.bgmVolume, global.seVolume);
    }

    static void Mix(float bgm, float se)
    {
        var sound = SingletonMonoBehaviour<SoundController>.Instance;
        sound.SetVolume(SoundController.eAudioMixerGroup.BGM, bgm);
        sound.SetVolume(SoundController.eAudioMixerGroup.SE, se);
    }

    /// Title2Manager, continuing a slot: the cards were read when they showed, and another program or copy of the
    /// game may have saved since. Reads it again; a file that can't be read, or isn't known, leaves what the card shows.
    public static void ReadAgain(ref SaveManager2.SaveData shown, SaveManager2.Slot slot)
    {
        if (Stuck) return; // that write has the save files' lock
        var data = default(SaveManager2.SaveData);
        data.Init();
        if (SafeSave.LoadSlot(ref data, slot, out _) && SafeSave.Vouched(slot)) shown = data;
    }

    /// Title2: the slot the Prince starts in front of, or -1 for REROLL's own start.
    /// It continues by itself (`countDown`) only when the game was just started and
    /// that slot is the last-played save. When that one is empty or damaged, the
    /// newest good save is offered but not continued: it may be another game.
    internal static int TitleSlot(bool shift, out bool countDown)
    {
        countDown = false;
        if (!AutoloadOn) return -1;
        int slot = LastGame;
        if (slot < 0) return Newest();
        countDown = !gamePlayed && !shift;
        return slot;
    }

    /// The title's countdown may still continue this slot: Settings can change both meanwhile.
    internal static bool Autoloads(int slot) => AutoloadOn && LastSlot == slot;

    /// The last-used slot, or -1 when there is none or it holds no readable game.
    internal static int LastGame => LastSlot is >= 0 and <= 2 and var slot && Read((SaveManager2.Slot)slot) != null ? slot : -1;

    /// The game in a slot, or null when it is empty, unreadable or waits for its repair.
    static SaveManager2.SaveData? Read(SaveManager2.Slot slot)
    {
        var data = default(SaveManager2.SaveData);
        data.Init();
        return SaveManager2.FileSizeCheck(slot) && SafeSave.LoadSlot(ref data, slot, out _) ? data : null;
    }

    /// The save with the latest date and time, or -1 when there is none.
    static int Newest()
    {
        int best = -1;
        long bestStamp = 0;
        for (int i = 0; i < 3; i++)
        {
            if (Read((SaveManager2.Slot)i) is not { } data) continue;
            long stamp = Moment(new string(data.saveYMD) + new string(data.saveTime));
            if (best < 0 || stamp > bestStamp) { best = i; bestStamp = stamp; }
        }
        return best;
    }

    /// A save's date and time as one number to compare. The save has it as its computer's region writes it: with
    /// other separators, and a Thai year (2569), an Islamic one (1448) or a Persian one (1405) for 2026. The Islamic
    /// year when REROLL came out was 1440, and the Persian one is that only in 2061.
    internal static long Moment(string stamp)
    {
        var digits = string.Concat(System.Linq.Enumerable.Where(stamp, char.IsAsciiDigit));
        if (digits.Length != 12) return 0;
        int Part(int at, int length) => int.Parse(digits.AsSpan(at, length));
        var (year, month, day, hour, minute) = (Part(0, 4), Part(4, 2), Part(6, 2), Part(8, 2), Part(10, 2));
        try
        {
            System.Globalization.Calendar calendar = year switch
            {
                > 2400 => new System.Globalization.ThaiBuddhistCalendar(),
                >= 1440 and < 1600 => new System.Globalization.UmAlQuraCalendar(),
                >= 1390 and < 1440 => new System.Globalization.PersianCalendar(),
                _ => new System.Globalization.GregorianCalendar(),
            };
            return calendar.ToDateTime(year, month, day, hour, minute, 0, 0).Ticks;
        }
        catch (ArgumentOutOfRangeException) { return 0; }
    }

    /// A save was loaded or written to this slot: it becomes the last-played one.
    public static void Saved(SaveManager2.Slot slot)
    {
        Drop(); // it was the game's before
        SafeSave.Loaded(slot);
        if (TheGame is { } global) slotData = Remembered(global);
        TookSlot(slot);
    }

    static void TookSlot(SaveManager2.Slot slot)
    {
        playedSlot = (int)slot;
        // The game and the slot are the same again: nothing is left to autosave.
        newGame = playedSinceArrival = failed = false;
        if (!Platform.GameSettings.NextSlotPicked) Platform.GameSettings.TrySet("lastSlot", (int)slot);
    }

    /// SaveSlotSelector: every slot became unreadable while the load screen
    /// opened; close the screen and its frame. Returns the screen's new
    /// "playing its opening animation" state, which is over.
    public static bool CloseEmpty(Action hideScreen, Action hideFrame)
    {
        hideScreen();
        hideFrame();
        return false;
    }
}
