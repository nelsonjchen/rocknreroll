using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KatamariReroll.Host;
using GS = KatamariReroll.Platform.GameSettings;

namespace KatamariReroll.Tests;

/// settings.json that refused a change and takes it later, that is held for long at the start, or that can't be read.
public partial class PersistenceContract
{
    string settingsFile;
    void Settled(string name, string text)
    {
        UnityEngine.Application.UserRoot = Fresh(name);
        settingsFile = Path.Combine(UnityEngine.Application.UserRoot, "settings.json");
        if (text != null) File.WriteAllText(settingsFile, text);
    }

    /// The next start of the game: only the file counts.
    static void NextStart() => typeof(GS).GetField("data", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).SetValue(null, null);

    /// What the disk refused is written once there is room, though no other setting changes (DOOR67).
    void RefusedThenRoom()
    {
        var game = new GlobalWork(); // off the planets: nothing of it is saved
        foreach (var way in new[] { "the closing window", "Quit Game" })
        {
            Settled("refused-" + way, "{\"autosave\": true, \"lastSlot\": 0, \"theirs\": 1}");
            _ = GS.Autosave;
            Directory.CreateDirectory(settingsFile + ".tmp"); // as a full disk: the file reads, and can't be written
            Check(!GS.TrySet("autosave", false) && !GS.TrySet("lastSlot", 1), way + ": two changes are refused");
            void Leave() { if (way == "Quit Game") SaveFlow.Leaving(game); else SaveFlow.Closing(); }
            Leave();
            Check(!GS.Autosave && File.ReadAllText(settingsFile).Contains("\"autosave\": true"), way + ": without room the file stays as it is");
            Directory.Delete(settingsFile + ".tmp");
            Leave();
            NextStart();
            Check(!GS.Autosave && GS.GetInt("lastSlot", -1) == 1 && GS.GetInt("theirs", 0) == 1, way + ": with room again both are in the file, beside what was there");
            // Nothing is left to write: another copy's file, or one that can't be read, isn't touched.
            File.WriteAllText(settingsFile, "{\"autosave\": tru");
            Leave();
            Check(File.ReadAllText(settingsFile) == "{\"autosave\": tru" && !File.Exists(settingsFile + ".unreadable"), way + ": with nothing refused the file isn't written");
        }
    }

    /// Held by another program for longer than any wait so far: what is read once, at the start, is the player's (DOOR32).
    void HeldForThreeSeconds()
    {
        Settled("held-three-seconds", "{\"preset\": \"original\"}");
        var shut = new Unavailable(settingsFile);
        var opens = Task.Run(() => { Thread.Sleep(3000); shut.Dispose(); });
        bool smooth = GS.SmoothMotion, wide = GS.WideScreen;
        opens.Wait();
        Check(!smooth && !wide, "settings.json held for three seconds at the start: smooth motion and wide windows are Original REROLL's");
    }

    /// An edit by hand went wrong, or the file is damaged (DOOR31).
    void NotReadable()
    {
        // A comma or a comment too many: every setting is still there to read.
        foreach (var slip in new[] { "{\"preset\": \"original\", \"autosave\": false, \"soundChosen\": true, \"sound\": false,}", "{\"preset\": \"original\", // mine\n\"autosave\": false, \"soundChosen\": true, \"sound\": false /* quiet */}" })
        {
            Settled("slip-" + checks, slip);
            Check(!GS.Autosave && !GS.AutosaveHeld && !GS.Sound && GS.Original, "a comma or a comment too many: the settings are read");
            GS.TrySet("lastSlot", 0);
            Check(File.ReadAllText(settingsFile + ".unreadable") == slip, "the next setting saved keeps the player's own text aside");
            NextStart();
            Check(!GS.Autosave && !GS.Sound && GS.Original && GS.GetInt("lastSlot", -1) == 0, "and all of them are in the new file");
        }
        // Nothing to go by: autosave may have been off, so it writes nothing until the player turns it on.
        foreach (var broken in new[] { "{\"autosave\": false, \"sound\": fal", "{\"autosave\": false \"lastSlot\": 1}", "", "[]", "\0\0\0\0" })
        {
            var what = broken.Length == 0 ? "nothing" : broken.Replace("\0", "\\0");
            Settled("broken-" + checks, broken);
            Check(!GS.Autosave && !GS.IsFirstRun(), $"settings.json holding {what}: autosave stays off");
            GS.TrySet("lastSlot", 0);
            Check(!GS.Autosave && File.ReadAllText(settingsFile + ".unreadable") == broken, "also once another setting is saved, and the old file is kept aside");
            var game = new GlobalWork();
            void Told(string when)
            {
                SaveTrouble.reason = null;
                Check(!GS.Autosave && !File.ReadAllText(settingsFile).Contains("\"autosave\""), when + ": autosave writes nothing, and the new file doesn't say that the player turned it off");
                Check(SaveFlow.AutosaveOnArrival(game) && SaveFlow.AutosaveFailed && SaveTrouble.reason == SaveTrouble.SettingsText && !Directory.Exists(SafeSave.PathOf("Save")), "    the planet says so, and no slot is written");
            }
            SaveFlow.TitleOpened();
            Told("this session");
            NextStart();
            Told("the next start");
            Check(GS.GetInt("lastSlot", -1) == 0 && GS.Autoload, "    the slot to continue is known, and Autoload on");
            GS.TrySet("lastSlot", 1);
            NextStart();
            Told("the third, after another setting");
            File.Delete(settingsFile);
            GS.TrySet("lastSlot", 2);
            NextStart();
            Told("also when the file went away in between");
            // An older version doesn't know the mark: what the player chose there counts.
            var kept = File.ReadAllText(settingsFile);
            foreach (bool on in new[] { true, false })
            {
                File.WriteAllText(settingsFile, kept.Replace("{", "{ \"autosave\": " + (on ? "true," : "false,")));
                NextStart();
                Check(GS.Autosave == on && !GS.AutosaveHeld, $"    turned {(on ? "on" : "off")} by an older version: it is, and nothing is said");
            }
            File.WriteAllText(settingsFile, kept.Replace("{", "{ \"preset\": \"original\","));
            NextStart();
            Check(!GS.Autosave && !GS.AutosaveHeld, "    Original REROLL has no autosave, and nothing to say about it");
            // The player's word, on or off, in this session or a later one, ends it.
            foreach (bool on in new[] { true, false })
                foreach (bool later in new[] { false, true })
                {
                    Settled("chosen-" + checks, broken);
                    SaveFlow.AutosaveOnArrival(game);
                    Check(SaveFlow.AutosaveFailed, "the planet says so before the player has done anything");
                    if (later) { GS.TrySet("lastSlot", 0); NextStart(); }
                    GS.TrySet("autosave", on);
                    Check(GS.Autosave == on && !SaveFlow.AutosaveFailed, $"the player turns it {(on ? "on" : "off")}{(later ? " at the next start" : "")}: it is");
                    NextStart();
                    Check(GS.Autosave == on && !GS.AutosaveHeld && !File.ReadAllText(settingsFile).Contains("autosaveHeld"), "    and stays so, without a word");
                }
        }
        // A preset picked in Settings.
        foreach (var pick in new[] { "chef", "original" })
        {
            Settled("preset-" + pick, "{\"autosave\": fal");
            GS.TrySet("lastSlot", 0);
            NextStart();
            Check(GS.AutosaveHeld, $"held, and {pick} is picked");
            var root = new Godot.Control();
            var screen = new Setup.SetupScreen(root);
            Setup.SettingsOverlay.Wire(screen);
            screen.LoadSaved();
            var type = typeof(Setup.SetupScreen);
            Check((bool)type.GetProperty("IsCustom", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(screen), "    the Preset row says Custom, so that either preset can be picked");
            var hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            var choose = type.GetMethod("ChoosePreset", hidden);
            choose.Invoke(screen, new[] { Enum.Parse(Nullable.GetUnderlyingType(choose.GetParameters()[0].ParameterType), pick, ignoreCase: true) });
            root.Free();
            for (int start = 0; start < 2; start++, NextStart())
                Check(GS.Autosave == (pick == "chef") && !GS.AutosaveHeld && GS.Preset == pick, $"    autosave is {(pick == "chef" ? "on" : "off")} as in the preset, {(start == 0 ? "at once" : "and at the next start")}");
        }
        // The disk is full as the mark is to be written: the old file stays, so the next start still knows.
        Settled("full-disk", "{\"autosave\": fal");
        Directory.CreateDirectory(settingsFile + ".tmp");
        Check(!GS.TrySet("lastSlot", 1) && GS.AutosaveHeld && File.ReadAllText(settingsFile) == "{\"autosave\": fal", "a full disk: the damaged file stays, and autosave off");
        NextStart();
        Check(!GS.Autosave && GS.AutosaveHeld, "    also at the next start");
        GS.TrySet("lastSlot", 1);
        Directory.Delete(settingsFile + ".tmp");
        GS.SaveRefused(tries: 1);
        NextStart();
        Check(!GS.Autosave && GS.AutosaveHeld && GS.GetInt("lastSlot", -1) == 1 && !File.ReadAllText(settingsFile).Contains("\"autosave\""), "    and once there was room");
        Directory.CreateDirectory(settingsFile + ".tmp");
        Check(!GS.TrySet("autosave", true) && GS.Autosave && !GS.AutosaveHeld, "    turned on while it is full again: on");
        Directory.Delete(settingsFile + ".tmp");
        GS.SaveRefused(tries: 1);
        NextStart();
        Check(GS.Autosave && !GS.AutosaveHeld, "    and at the next start");
        // Another copy has written the new file, with the mark, and this one's own save is refused.
        Settled("two-copies-full", "{\"autosave\": fal");
        Check(GS.AutosaveHeld, "a second copy of the game runs");
        File.WriteAllText(settingsFile, "{\"autosaveHeld\": true}");
        Directory.CreateDirectory(settingsFile + ".tmp");
        Check(!GS.TrySet("lastSlot", 0) && !GS.Autosave && GS.AutosaveHeld, "    the other one wrote the new file, and this one can't save: autosave stays off");
        Directory.Delete(settingsFile + ".tmp");
        GS.SaveRefused(tries: 1);
        Check(!GS.Autosave && GS.AutosaveHeld, "    also once it can");
        // Two copies of the game: what the player chose in the other one counts here too.
        Settled("two-copies", "{\"autosave\": fal");
        Check(GS.AutosaveHeld, "a second copy of the game runs");
        File.WriteAllText(settingsFile, "{\"autosave\": true}");
        GS.TrySet("lastSlot", 0);
        Check(GS.Autosave && !GS.AutosaveHeld && !File.ReadAllText(settingsFile).Contains("autosaveHeld"), "    autosave turned on there: on here too, without a mark");
        // Put right while the game runs.
        Settled("mended", "{\"preset\": \"chef\"");
        _ = GS.Autosave;
        File.WriteAllText(settingsFile, "{\"preset\": \"chef\"}");
        GS.Reread();
        Check(GS.Autosave, "put right in the editor: read as it is now");
        // Put right, and the next thing is a setting that is saved: its words count, and it has none on autosave.
        Settled("mended-then-saved", "{\"preset\": \"chef\"");
        _ = GS.Autosave;
        File.WriteAllText(settingsFile, "{\"preset\": \"chef\"}");
        GS.TrySet("lastSlot", 0);
        Check(GS.Autosave && !GS.AutosaveHeld && !File.ReadAllText(settingsFile).Contains("autosave"), "put right, and a setting saved: autosave is on, as the file has it");
        // The new file can't be written, and it is tried again after every autosave: one copy of the old is enough.
        Settled("one-copy", "{\"autosave\": fal");
        Directory.CreateDirectory(settingsFile + ".tmp");
        GS.TrySet("lastSlot", 0);
        for (int time = 0; time < 5; time++) GS.SaveRefused(tries: 1);
        Check(Directory.GetFiles(UnityEngine.Application.UserRoot, "*.unreadable*").Length == 1, $"refused six times: the old file is kept once ({Directory.GetFiles(UnityEngine.Application.UserRoot, "*.unreadable*").Length})");
        Directory.Delete(settingsFile + ".tmp");
        GS.SaveRefused(tries: 1);
        File.WriteAllText(settingsFile, "{\"other\": fal");
        GS.TrySet("lastSlot", 1);
        Check(File.ReadAllText(settingsFile + ".unreadable") == "{\"autosave\": fal" && File.ReadAllText(settingsFile + ".unreadable-2") == "{\"other\": fal", "another one that can't be read has a copy of its own");
        // Held by another program at the start, and then it can't be read either.
        Settled("held-and-broken", "{\"autosave\": fal");
        using (new Unavailable(settingsFile)) _ = GS.Autosave;
        Thread.Sleep(1100);
        Check(!GS.Autosave && GS.AutosaveHeld, "held at the start and broken: autosave is off once that is seen");
        // Shut at the start, and damaged as the first setting is saved, before the game has looked again.
        Settled("shut-then-broken", "{\"autosave\": fal");
        using (new Unavailable(settingsFile)) _ = GS.Autosave;
        GS.TrySet("lastSlot", 0);
        NextStart();
        Check(!GS.Autosave && GS.AutosaveHeld && GS.GetInt("lastSlot", -1) == 0, "shut at the start, and broken when a setting is saved: held at the next start too");
        // Shut, and whole: what it says counts as soon as it opens.
        foreach (bool on in new[] { true, false })
        {
            Settled("shut-" + on, on ? "{\"preset\": \"chef\"}" : "{\"preset\": \"chef\", \"autosave\": false}");
            using (new Unavailable(settingsFile)) Check(!GS.Autosave && GS.AutosaveHeld, "shut at the start: autosave writes nothing, and the planet says so");
            GS.TrySet("lastSlot", 0);
            Check(GS.Autosave == on && !GS.AutosaveHeld && !File.ReadAllText(settingsFile).Contains("autosaveHeld"), $"    open again: autosave is {(on ? "on" : "off")}, as the file has it, without a mark");
        }
        // A folder in its place, for good: held in every launch, and the player's word counts for the session.
        Settled("folder", null);
        Directory.CreateDirectory(settingsFile);
        for (int start = 0; start < 2; start++, NextStart())
        {
            Check(!GS.Autosave && GS.AutosaveHeld && !GS.TrySet("lastSlot", 0) && GS.AutosaveHeld, "a folder where settings.json should be: autosave writes nothing, and the planet says so");
            GS.TrySet("autosave", start == 0);
            Check(GS.Autosave == (start == 0) && !GS.AutosaveHeld, "    set by the player: it is, for this session");
        }
        // A player who has it off never hears of it, whatever else is in the file.
        foreach (var off in new[] { "{\"autosave\": false}", "{\"autosave\": false, \"autosaveHeld\": true}", "{\"autosaveHeld\": true, \"preset\": \"chef\", \"autosave\": false,}", "{\"preset\": \"original\", \"autosaveHeld\": true}" })
        {
            Settled("off-" + checks, off);
            for (int start = 0; start < 2; start++, NextStart())
            {
                Check(!GS.Autosave && !GS.AutosaveHeld, $"{off}: off, and no word about it");
                GS.TrySet("lastSlot", start);
            }
        }
        // A new player has no file at all.
        Settled("none", null);
        Check(GS.Autosave, "no file: autosave is on, as for any new player");
        SaveFlow.TitleOpened();
    }
}
