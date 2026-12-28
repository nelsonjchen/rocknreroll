using System;
using System.IO;
using System.Linq;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Host.Render;
using GS = KatamariReroll.Platform.GameSettings;
using Result = KatamariReroll.Host.AutoloadCountdown.Result;
using Slot = SaveManager2.Slot;
using V = UnityEngine.Vector2;

namespace KatamariReroll.Tests;

/// Autoload on the title's save screen (Host/AutoloadTitle, SaveFlow.TitleSlot). Headless, in a
/// scratch folder; run with HOME pointing at one too.
///   HOME=$(mktemp -d) Godot --headless --audio-driver Dummy --path csgame res://Tests/autoload_contract.tscn
/// - The countdown continues at zero, and at once with OK or both sticks forward.
/// - A turn, cancel or button, one stick held, or the mouse moved onto a card stops it for good.
/// - A stick that rests off-center, drifts or was already held does neither.
/// - It waits while the window is away or a panel is open, and the press that ends that doesn't count.
/// - The ring around the number runs down evenly with the countdown, waits with it and never grows back.
/// - The line with the ring is centered, wherever a language has the number.
/// - Settings can choose another save, or turn autoload off, while it counts.
/// - Which save it starts on, and when it doesn't count down.
/// - KATAMARI_IMPORT (default local/imported/cs): every word is in REROLL's font and fits.
public partial class AutoloadContract : Node
{
    const float Frame = 1f / 60f;
    int checks;
    void Check(bool condition, string label) { checks++; if (!condition) throw new Exception(label); GD.Print("  ok " + label); }

    public override async void _Ready()
    {
        var scratch = Path.Combine(Path.GetTempPath(), "rocknreroll-autoload-contract-" + Guid.NewGuid().ToString("N"));
        var oldRoot = UnityEngine.Application.UserRoot;
        int code = 0;
        try
        {
            Continues();
            Interruptions();
            Sticks();
            Away();
            Ring();
            Line();
            await Drawn();
            Slots(scratch);
            Words();
            GD.Print($"autoload-contract: PASS {checks}");
        }
        catch (Exception e) { GD.PrintErr("autoload-contract: FAIL " + e); code = 1; }
        finally
        {
            UnityEngine.Application.UserRoot = oldRoot;
            try { Directory.Delete(scratch, true); } catch (Exception) { }
        }
        GetTree().Quit(code);
    }

    static AutoloadCountdown.Input Sticks(V left, V right) => new() { Left = left, Right = right };
    static readonly AutoloadCountdown.Input Nothing = default;
    static readonly V Up = new(0f, 1f), SideLeft = new(-1f, 0f), Center = V.zero;

    /// Runs the same input for some seconds; stops early when it is decided. Returns the seconds run.
    static float Run(AutoloadCountdown countdown, float seconds, AutoloadCountdown.Input input, bool counting = true)
    {
        int frame = 0;
        for (; frame < Mathf.RoundToInt(seconds / Frame) && countdown.State == Result.Waiting; frame++) countdown.Tick(Frame, input, counting);
        return frame * Frame;
    }

    /// A countdown whose save screen just came up.
    static AutoloadCountdown Ready()
    {
        var countdown = new AutoloadCountdown();
        Run(countdown, 0.5f, Nothing, counting: false);
        return countdown;
    }

    /// A countdown one second in.
    static AutoloadCountdown Started()
    {
        var countdown = Ready();
        Run(countdown, 1f, Nothing);
        return countdown;
    }

    void Continues()
    {
        var countdown = Ready();
        var numbers = "";
        float time = 0f;
        while (countdown.State == Result.Waiting && time < 10f)
        {
            if (!numbers.EndsWith(countdown.Number.ToString())) numbers += countdown.Number;
            time += Run(countdown, Frame, Nothing);
        }
        Check(countdown.State == Result.Continue && Mathf.Abs(time - 3f) < 0.05f && numbers == "321", $"nothing pressed: 3, 2, 1, continues after {time:0.00} s");

        countdown = Started();
        Check(countdown.Tick(Frame, new() { Ok = true }, true) == Result.Continue, "OK continues at once");
        countdown = Started();
        Run(countdown, 3 * Frame, Sticks(Up, Center));
        Check(countdown.State == Result.Waiting && countdown.Tick(Frame, Sticks(Up, Up), true) == Result.Continue, "forward continues at once, the second stick 3 frames later");

        countdown = new AutoloadCountdown();
        Run(countdown, 5f, Nothing, counting: false);
        Check(countdown.State == Result.Waiting && countdown.Left == 3f, "it doesn't count before the save screen is up");
        Check(countdown.Tick(Frame, new() { Ok = true }, false) == Result.Continue, "OK while the Prince walks in counts already");
    }

    void Interruptions()
    {
        void Stops(string what, AutoloadCountdown.Input input, float within = Frame)
        {
            var countdown = Started();
            Run(countdown, within, input);
            Check(countdown.State == Result.Stopped, what + " stops it");
            Run(countdown, 5f, Nothing);
            countdown.Tick(Frame, new() { Ok = true }, true);
            Check(countdown.State == Result.Stopped, what + ": for good");
        }
        Stops("a turn left", Sticks(SideLeft, SideLeft));
        Stops("a turn right", Sticks(-SideLeft, -SideLeft));
        Stops("back", Sticks(-Up, -Up));
        Stops("one stick to the side", Sticks(Center, SideLeft));
        Stops("one stick held forward", Sticks(Up, Center), 0.5f);
        Stops("cancel or another button", new() { Other = true });
        Stops("a turn and OK together", new() { Ok = true, Left = SideLeft, Right = SideLeft });

        // Fast presses from the moment the screen opens: 6 a second.
        var mashed = new AutoloadCountdown();
        int frames = 0;
        for (; mashed.State == Result.Waiting && frames < 300; frames++) mashed.Tick(Frame, new() { Other = frames % 10 == 0 }, frames > 200);
        Check(mashed.State == Result.Stopped && frames < 30, $"cancel pressed over and over stops it (frame {frames})");

        V outside = new(0.9f, 0.3f), card = new(0.5f, 0.9f);
        var pointed = new AutoloadCountdown();
        Run(pointed, 1f, new() { Pointer = outside });
        Run(pointed, 0.5f, new() { Pointer = outside + new V(0.3f, 0f) });
        Check(pointed.State == Result.Waiting, "the mouse moving elsewhere doesn't stop it");
        pointed.Tick(Frame, new() { Pointer = card, OnCard = true }, true);
        Check(pointed.State == Result.Stopped, "the mouse moving onto a card stops it");
        pointed = Started(); // no mouse event yet: the pointer reads 0, 0
        Run(pointed, 0.5f, new() { Pointer = card, OnCard = true });
        Run(pointed, 0.5f, new() { Pointer = card + new V(0.002f, 0f), OnCard = true });
        Check(pointed.State == Result.Waiting, "a mouse resting on a card, or nudged there, doesn't stop it");
    }

    void Sticks()
    {
        // A PS3 pad through the game's own pad reading and calibration (a real one rests up to 0.17 off).
        var source = new Rewired.TouchGamepad();
        var joystick = Rewired.ReInput.ConnectTestJoystick(source, "PLAYSTATION(R)3 Controller");
        try
        {
            var player = Rewired.ReInput.players.GetPlayer(0);
            AutoloadCountdown.Input Read(float leftX, float leftY, float rightX, float rightY)
            {
                source.SetAxis(JoyAxis.LeftX, leftX); source.SetAxis(JoyAxis.LeftY, leftY);
                source.SetAxis(JoyAxis.RightX, rightX); source.SetAxis(JoyAxis.RightY, rightY);
                source.EndFrame();
                var (left, right) = (player.GetStick(true), player.GetStick(false));
                return Sticks(new V(left.X, -left.Y), new V(right.X, -right.Y));
            }
            Check(Read(-1f, 0f, 0f, -1f) is { Left.x: < -0.9f, Right.y: > 0.9f }, "the test pad's sticks are read");

            Result Drifts(Func<float, float> x)
            {
                var countdown = new AutoloadCountdown();
                for (int frame = 0; countdown.State == Result.Waiting && frame < 170; frame++)
                    countdown.Tick(Frame, Read(-x(frame * Frame), x(frame * Frame), -x(frame * Frame), -x(frame * Frame)), true);
                return countdown.State;
            }
            Check(Drifts(_ => 0.17f) == Result.Waiting, "sticks resting 0.17 off-center do nothing");
            Check(Drifts(t => 0.17f * Mathf.Sin(t * 9f)) == Result.Waiting, "sticks wandering by 0.17 do nothing");
            Check(Drifts(t => 0.17f + 0.2f * t) == Result.Waiting, "sticks drifting to 0.73 do nothing");
            // Held a little over where REROLL turns the Prince (0.4), from a rest off-center to the same side.
            var gentle = new AutoloadCountdown();
            Run(gentle, 1f, Read(0.17f, 0f, 0.17f, 0f));
            Run(gentle, 0.5f, Read(0.6f, 0f, 0.6f, 0f));
            Check(gentle.State == Result.Stopped, "a gentle turn on that pad stops it");
            Check(Drifts(_ => 1f) == Result.Waiting, "sticks already held when it starts do nothing");

            var countdown = new AutoloadCountdown();
            Run(countdown, 1f, Read(0.17f, -0.17f, -0.17f, 0.17f));
            Run(countdown, Frame, Read(-1f, 0f, -1f, 0f));
            Check(countdown.State == Result.Stopped, "a turn on that pad still stops it");
            countdown = new AutoloadCountdown();
            Run(countdown, 1f, Read(-1f, 0f, -1f, 0f));
            Run(countdown, 0.1f, Read(0f, 0f, 0f, 0f));
            Check(countdown.State == Result.Waiting, "letting go of held sticks doesn't stop it");
            Run(countdown, Frame, Read(-1f, 0f, -1f, 0f));
            Check(countdown.State == Result.Stopped, "and pushing them again does");
        }
        finally { Rewired.ReInput.DisconnectTestJoystick(joystick); }
    }

    void Away()
    {
        var countdown = Started();
        float left = countdown.Left;
        for (int frame = 0; frame < 600; frame++) countdown.Pause();
        Check(countdown.Left == left && countdown.State == Result.Waiting, "it waits while the window is away or a panel is open");
        countdown.Tick(Frame, new() { Other = true, Left = SideLeft, Right = SideLeft, Pointer = new V(0.5f, 0.9f), OnCard = true }, true);
        countdown.Tick(Frame, new() { Ok = true, Left = SideLeft, Right = SideLeft, Pointer = new V(0.5f, 0.9f), OnCard = true }, true);
        Check(countdown.State == Result.Waiting, "the click or button that brings the game back doesn't count");
        float more = Run(countdown, 5f, Nothing);
        Check(countdown.State == Result.Continue && Mathf.Abs(more + 2 * Frame - 0.2f - left) < 0.05f, $"then it goes on from where it was ({left:0.0} s left)");
        countdown = Started();
        countdown.Pause();
        Run(countdown, 0.5f, Nothing);
        Check(countdown.Tick(Frame, new() { Other = true }, true) == Result.Stopped, "and a new press stops it again");
        countdown = Ready();
        Run(countdown, 2.9f, Nothing);
        countdown.Pause();
        Check(countdown.Number == 1, "away at the last moment: still 1");
        countdown.Tick(Frame, new() { Other = true }, true);
        Run(countdown, 0.9f, Nothing);
        Check(countdown.State == Result.Waiting && countdown.Tick(Frame, new() { Other = true }, true) == Result.Stopped, "and there is time to stop it after coming back");
    }

    void Ring()
    {
        var countdown = Ready();
        Check(countdown.Ring == 1f, "the ring is whole when the save screen comes up");
        bool even = true;
        while (countdown.State == Result.Waiting)
        {
            float before = countdown.Ring;
            countdown.Tick(Frame, Nothing, true);
            float step = before - countdown.Ring;
            even &= Mathf.Abs(countdown.Ring - Mathf.Max(countdown.Left, 0f) / 3f) < 1e-4f && (countdown.State != Result.Waiting || Mathf.Abs(step - Frame / 3f) < 1e-4f);
        }
        Check(even && countdown.Ring < 0.01f, "it runs down by the same bit every frame, through 3, 2 and 1");

        // Away in the last second: there is time again to stop it, but the ring doesn't grow back.
        countdown = Ready();
        Run(countdown, 2.7f, Nothing);
        float shown = countdown.Ring;
        for (int frame = 0; frame < 600; frame++) countdown.Pause();
        Check(countdown.Left == 1f && countdown.Ring == shown, $"it waits with the countdown and doesn't jump ({shown:0.00}, then {countdown.Ring:0.00})");
        bool falls = true;
        while (countdown.State == Result.Waiting)
        {
            float before = countdown.Ring;
            countdown.Tick(Frame, Nothing, true);
            falls &= countdown.Ring <= before && before - countdown.Ring < 0.01f;
        }
        Check(falls && countdown.Ring < 0.01f, "then it runs down to nothing with the time that is left");
    }

    /// The game's canvas drawing a ring that runs down.
    async System.Threading.Tasks.Task Drawn()
    {
        var root = new UnityEngine.GameObject("ring", true);
        root.AddComponent<UnityEngine.Canvas>();
        var go = new UnityEngine.GameObject("ring", true);
        go.transform.SetParent(root.transform, false);
        var ring = go.AddComponent<CountdownRing>();
        ((UnityEngine.RectTransform)go.transform).sizeDelta = new V(AutoloadTitle.RingSize, AutoloadTitle.RingSize);
        ring.Width = AutoloadTitle.RingWidth;
        var canvas = new NativeCanvas();
        AddChild(canvas);
        int draws = 0;
        long bytes = 0;
        NativeCanvas.DebugDrawMeasurement = (_, allocated) => { if (++draws > 20) bytes += allocated; };
        try
        {
            for (int frame = 0; frame < 120; frame++)
            {
                ring.Amount = 1f - frame / 120f;
                canvas.Refresh(1280, 720);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
        }
        finally { NativeCanvas.DebugDrawMeasurement = null; canvas.QueueFree(); UnityEngine.Object.Destroy(root); }
        Check(draws > 100 && bytes == 0, $"drawing it as it runs down makes no garbage ({bytes} bytes in {draws} frames)");
    }

    void Line()
    {
        foreach (var (before, after) in new[] { (300f, 0f), (0f, 300f), (120f, 200f), (0f, 0f) })
        {
            var line = AutoloadTitle.Line(before, after);
            float left = line.Ring - AutoloadTitle.RingSize / 2f, right = line.Ring + AutoloadTitle.RingSize / 2f;
            float start = before > 0f ? line.Before - before / 2f : left, end = after > 0f ? line.After + after / 2f : right;
            Check(Mathf.Abs(start + end) < 0.01f && Mathf.Abs(end - start - line.Width) < 0.01f
                && (before == 0f || Mathf.Abs(left - (line.Before + before / 2f) - AutoloadTitle.RingGap) < 0.01f)
                && (after == 0f || Mathf.Abs(line.After - after / 2f - right - AutoloadTitle.RingGap) < 0.01f), $"{before} before and {after} after the number: centered, the ring clear of the words");
        }
        for (int language = 0; language < 6; language++)
            for (int slot = 0; slot < 3; slot++)
            {
                var (before, after) = AutoloadTitle.Words(language, slot);
                Check(before.Contains("<sprite") && !after.StartsWith(".") && !after.StartsWith("…") && !(before + after).Contains('{'), $"language {language}, letter {slot}: no dots after the ring: {before} ( ) {after}");
            }
    }

    void Slots(string scratch)
    {
        string folder = null;
        void Profile(string name, params Slot[] games)
        {
            var root = Path.Combine(scratch, name);
            Directory.CreateDirectory(root);
            UnityEngine.Application.UserRoot = root;
            folder = Path.Combine(root, "Saved/SaveGames", KatamariReroll.Platform.StandaloneProfile.AccountId, "Save");
            GS.Set("autoload", true);
            GS.Set("lastSlot", -1);
            SaveManager2.SwitchInit();
            foreach (var slot in games) SaveManager2.Save(Game(), slot);
        }
        string Title(bool shift = false)
        {
            SaveFlow.SceneOpened("Title2");
            int slot = SaveFlow.TitleSlot(shift, out bool countDown);
            return slot + (countDown ? " counts" : "");
        }

        Profile("none");
        Check(Title() == "-1", "no saves: REROLL's screen");
        Profile("three", Slot.ONE, Slot.TWO, Slot.THREE);
        GS.Set("lastSlot", 2);
        Check(Title() == "2 counts", "starts on the last-used save and counts down");
        Check(SaveFlow.Autoloads(2) && SaveFlow.LastGame == 2, "the countdown for that save goes on");
        GS.Set("lastSlot", 0);
        Check(!SaveFlow.Autoloads(2) && SaveFlow.LastGame == 0, "another slot chosen in Settings meanwhile: it doesn't, and the mark moves");
        GS.Set("lastSlot", 2);
        Check(Title(shift: true) == "2", "Shift: starts there, no countdown");
        GS.Set("autoload", false);
        Check(Title() == "-1" && !SaveFlow.Autoloads(2), "autoload off: REROLL's screen");

        // The newest save has the latest date REROLL wrote in it.
        Profile("empty", Slot.ONE, Slot.TWO);
        Date(Path.Combine(folder, "saveDataONE"), '1');
        GS.Set("lastSlot", 2);
        Check(Title() == "1", "last-used slot empty: the newest save, no countdown");
        File.WriteAllBytes(Path.Combine(folder, "saveDataTHREE"), new byte[100]);
        Check(Title() == "1", "last-used slot damaged: the newest save, no countdown");
        // Full size, but not a save: all zeros, half a save, noise.
        var good = File.ReadAllBytes(Path.Combine(folder, "saveDataTWO"));
        var half = (byte[])good.Clone();
        Array.Clear(half, half.Length / 2, half.Length / 2);
        var noise = new byte[good.Length];
        new Random(1).NextBytes(noise);
        foreach (var (what, bytes) in new[] { ("zeros", new byte[good.Length]), ("half a save", half), ("noise", noise) })
        {
            File.WriteAllBytes(Path.Combine(folder, "saveDataTHREE"), bytes);
            Check(Title() == "1", $"last-used slot holds {what}: the newest save, no countdown");
        }
        // A whole save that can't be opened now (another program holds it): it is still the last-used one.
        if (!OperatingSystem.IsWindows())
        {
            var locked = Path.Combine(folder, "saveDataTHREE");
            File.WriteAllBytes(locked, good);
            File.SetUnixFileMode(locked, UnixFileMode.None);
            Check(Title() == "1", "last-used slot can't be opened: the newest save, no countdown");
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Check(Title() == "2 counts", "opened again: it counts down");
            File.WriteAllBytes(locked, noise);
        }
        SafeSave.MarkAwaitingRepair(Slot.TWO);
        Check(Title() == "0", "a save waiting for its repair isn't offered");
        Profile("only-damaged");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "saveDataONE"), new byte[100]);
        GS.Set("lastSlot", 0);
        Check(Title() == "-1", "only a damaged save: REROLL's screen");
        // The title starts a new game by itself only when there really is no save.
        Profile("only-locked");
        Check(SaveFlow.NoSaves(false, SafeSave.TryRepair()), "no save files: a new game starts");
        if (!OperatingSystem.IsWindows())
            foreach (var name in new[] { "saveDataONE", "systemData" })
            {
                Profile("only-locked-" + name, Slot.ONE);
                GS.Set("lastSlot", 0);
                var locked = Path.Combine(folder, name);
                File.SetUnixFileMode(locked, UnixFileMode.None);
                Check(!SaveFlow.NoSaves(false, SafeSave.TryRepair()), $"the only save, and {name} can't be opened: REROLL's save screen, not a new game");
                if (name == "saveDataONE") Check(Title() == "-1", "and nothing is continued");
                File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        Profile("never", Slot.TWO);
        Check(Title() == "1", "no slot used yet: the newest save, no countdown");
        // Each save has the date as its computer's region wrote it, and the region can change between two.
        foreach (var (first, second) in new[] { ("th-TH", "en-US"), ("en-TH", "en-US"), ("fa-IR", "en-US"), ("ar-SA", "th-TH"), ("en-US", "ar-SA"), ("da-DK", "en-US"), ("en-US", "sv-SE") })
        {
            Profile($"region-{first}-{second}");
            var before = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                System.Globalization.CultureInfo.CurrentCulture = new(first);
                SaveManager2.Save(Game(), Slot.TWO);
                Older(Path.Combine(folder, "saveDataTWO"));
                System.Globalization.CultureInfo.CurrentCulture = new(second);
                SaveManager2.Save(Game(), Slot.ONE);
                Check(Title() == "0", $"a save from {first}, then a newer one from {second}: the newer one");
            }
            finally { System.Globalization.CultureInfo.CurrentCulture = before; }
        }

        // Original REROLL's preset has autoload off when the profile never saved it.
        var original = Path.Combine(scratch, "original");
        Profile("original", Slot.ONE);
        File.WriteAllText(Path.Combine(original, "settings.json"), "{\"preset\":\"original\",\"lastSlot\":0}");
        UnityEngine.Application.UserRoot = Path.Combine(scratch, "none"); _ = GS.Preset; // read it afresh
        UnityEngine.Application.UserRoot = original;
        Check(GS.Preset == "original" && !GS.Autoload && Title() == "-1", "Original REROLL: REROLL's screen");

        // Last: from here on a game has run in this session.
        foreach (var scene in new[] { "Title3", "TutorialOpening" })
        {
            typeof(SaveFlow).GetField("gamePlayed", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).SetValue(null, false);
            Profile("quit-" + scene, Slot.ONE);
            GS.Set("lastSlot", 0);
            Check(Title() == "0 counts", "the game was just started");
            SaveFlow.SceneOpened(scene);
            Check(Title() == "0", $"back at the title after {scene}: starts there, no countdown");
        }
    }

    static GlobalWork Game()
    {
        var data = new SaveManager2.SaveData();
        data.Init();
        return new()
        {
            saveSlotIndex = data.saveSlotIndex, siMission = data.siMission, siGame = data.siGame, isVibration = data.isVibration,
            moveType = data.s32MoveType, bgmVolume = data.bgmVolume, seVolume = data.seVolume, saveYMD = data.saveYMD, saveTime = data.saveTime,
        };
    }

    /// Puts slot two's save a year back.
    void Older(string path)
    {
        var data = default(SaveManager2.SaveData);
        data.Init();
        SafeSave.LoadSlot(ref data, Slot.TWO, out _);
        var bytes = File.ReadAllBytes(path);
        var (day, time) = (new string(data.saveYMD), new string(data.saveTime));
        int at = bytes.AsSpan().LastIndexOf(System.Text.Encoding.UTF8.GetBytes(day + time));
        Check(at > 0, "the save holds its date");
        System.Text.Encoding.ASCII.GetBytes((int.Parse(day[..4]) - 1).ToString("0000", System.Globalization.CultureInfo.InvariantCulture)).CopyTo(bytes, at);
        File.WriteAllBytes(path, bytes);
    }

    /// Puts the save's year ("2026/12/21") in another millennium.
    void Date(string path, char millennium)
    {
        var bytes = File.ReadAllBytes(path);
        var year = System.Text.Encoding.ASCII.GetBytes(DateTime.Now.Year + "/");
        int at = bytes.AsSpan().IndexOf(year);
        Check(at > 0, "the save holds its date");
        bytes[at] = (byte)millennium;
        File.WriteAllBytes(path, bytes);
    }

    void Words()
    {
        var import = System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT")
            ?? Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../local/imported/cs"));
        var font = new FontFile();
        var path = Path.Combine(import, "resources.assets", "resources.assets.1175.ttf");
        if (font.LoadDynamicFont(path) != Error.Ok) throw new Exception($"can't load {path}");
        foreach (var table in new[] { AutoloadTitle.CountText, AutoloadTitle.MoveText })
        {
            Check(table.Length == 6, $"six languages: {table[1]}");
            foreach (var text in table)
            {
                var line = string.Format(text, "mm", 3); // the letter's picture is about this wide
                var missing = line.Where(c => !char.IsWhiteSpace(c) && !font.HasChar(c)).ToArray();
                float used = font.GetStringSize(line, fontSize: AutoloadTitle.TextSize).X * 1.04f;
                if (table == AutoloadTitle.CountText) used += AutoloadTitle.RingSize + 2f * AutoloadTitle.RingGap;
                Check(missing.Length == 0 && used <= AutoloadTitle.MoveWidth, $"{used:0} of {AutoloadTitle.MoveWidth:0}: {line}{new string(missing)}");
            }
        }
    }
}
