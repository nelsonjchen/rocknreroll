using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Import;
using KatamariReroll.Setup;

namespace KatamariReroll.Tests;

/// A new player's first run when something is wrong (headless, authored
/// fixture files in a scratch folder; run it with an isolated HOME):
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/first_run_contract.tscn
/// Every check runs and is listed; any failure fails the scene.
/// - The setup pages: a wrong folder, a wrong disc file, a dropped disc's
///   switches, an incomplete copy and one that completes while the page waits,
///   a disc or another copy chosen after the build finished,
///   an unsupported REROLL build, US extras an app update left behind.
/// - The game's Settings, closed and opened again during "Run setup again".
/// - A build quit before it finished: setup offers to continue.
/// - A rebuild asked for when nothing is known to be missing, from setup and from the game.
/// - The REROLL folder of the last build, put back while setup waits for it.
/// - Steam for Mac's download in either of its two places, and one cut short beside a finished one.
/// - A REROLL folder that the app may not read.
/// - Files another program holds: for a moment (a virus scan), and the game code of a game that still runs.
/// - GameImport: a REROLL folder that moved, a missing output file, an
///   import made from an incomplete copy.
public partial class FirstRunContract : Node
{
    int checks, failed;
    void Check(bool condition, string label)
    {
        checks++;
        if (!condition) failed++;
        GD.Print((condition ? "  ok " : "  FAIL ") + label);
    }

    static IEnumerable<T> All<T>(Node root) where T : Node
    {
        foreach (var child in root.GetChildren())
        {
            if (child.IsQueuedForDeletion()) continue;
            if (child is T t) yield return t;
            foreach (var deeper in All<T>(child)) yield return deeper;
        }
    }
    static string Shown(Node root) => string.Join("\n", All<Label>(root).Select(l => l.Text).Concat(All<RichTextLabel>(root).Select(l => l.GetParsedText())));
    static Button ButtonNamed(Node root, string text) => All<Button>(root).FirstOrDefault(b => b.Text == text);

    string scratch;
    // The list the app embeds: exports don't pack the text file.
    static string[] Embedded(string name)
    {
        using var reader = new StreamReader(typeof(GameImport).Assembly.GetManifestResourceStream(name));
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
    static readonly string[] Files = Embedded("reroll-files.txt");

    /// A folder with every REROLL file setup looks for, each a few bytes long.
    string Copy(string name)
    {
        var dir = Path.Combine(scratch, name);
        foreach (var file in Files.Concat(new[] { "katamari.exe", "katamari_Data/Managed/Assembly-CSharp.dll" }))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, file)));
            File.WriteAllText(Path.Combine(dir, file), "fixture");
        }
        return dir;
    }

    /// The same with the known game code, which setup needs to continue: borrowed
    /// from the development checkout's copy. Null without one.
    string KnownCopy(string name)
    {
        var code = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../local/reroll/katamari_Data/Managed/Assembly-CSharp.dll"));
        if (!File.Exists(code)) { GD.Print($"  skipped {name}: no REROLL copy at local/reroll"); return null; }
        var copy = Copy(name);
        File.Copy(code, Path.Combine(copy, "katamari_Data/Managed/Assembly-CSharp.dll"), overwrite: true);
        return copy;
    }

    /// A finished build's record and outputs for that copy.
    string Built(string name, string reroll, params string[] stages)
    {
        var root = Path.Combine(scratch, name);
        foreach (var (file, text) in new[]
        {
            ("code/Recovered.dll", "fixture"), ("reroll/audio/host_manifest.json", "{}"), ("us/voices/manifest.json", "{}"),
            ("us/text/manifest.json", "{}"), ("us/placements/manifest.json", "{}"), ("us/textures/manifest.json", "{}"), ("us/films/films.json", "{}"),
            ("cs/index.json", Index(Files)),
            (GameImport.RecordName, new JsonObject
            {
                ["version"] = GameImport.Version, ["gameCode"] = GameImport.GameCode(reroll), ["reroll"] = reroll,
                ["stages"] = new JsonArray(stages.Select(s => (JsonNode)JsonValue.Create(s)).ToArray()),
            }.ToJsonString()),
        })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, file)));
            File.WriteAllText(Path.Combine(root, file), text);
        }
        foreach (var (_, source) in JsonNode.Parse(Index(Files))["sources"].AsObject())
        {
            var group = Path.Combine(root, "cs", source["group"].GetValue<string>());
            Directory.CreateDirectory(group);
            foreach (var file in source["files"].AsArray()) File.WriteAllText(Path.Combine(group, file + ".json.zst"), "fixture");
        }
        return root;
    }

    static string Index(IEnumerable<string> files)
    {
        var sources = new JsonObject();
        foreach (var file in files)
        {
            if (Path.GetExtension(file) is ".resS" or ".resource" or ".usm" or ".dll") continue;
            var name = file["katamari_Data/".Length..].Replace("StreamingAssets/StandaloneWindows/", "bundle/");
            sources[name] = new JsonObject { ["group"] = name.Replace("/", "__"), ["files"] = new JsonArray(Path.GetFileName(name)), ["failures"] = new JsonArray() };
        }
        return new JsonObject { ["sources"] = sources }.ToJsonString();
    }

    async Task Frames(int count = 2) { for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }
    async Task Press(Node host, string button)
    {
        var found = ButtonNamed(host, button);
        if (found == null) { Check(false, $"there is a '{button}' button"); return; }
        found.EmitSignal(BaseButton.SignalName.Pressed);
        await Frames();
    }
    void Drop(string path) => GetTree().Root.EmitSignal(Window.SignalName.FilesDropped, new[] { path });
    async Task Until(Func<bool> done, double seconds)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && clock.Elapsed.TotalSeconds < seconds) await Frames(1);
    }

    async Task<(Control, SetupScreen)> Open(params string[] args)
    {
        var host = new Control();
        GetTree().Root.AddChild(host);
        var screen = new SetupScreen(host) { Close = () => { } };
        screen.Start(args, standalone: false);
        await Frames();
        return (host, screen);
    }

    public override async void _Ready()
    {
        try
        {
            scratch = Path.Combine(OS.GetEnvironment("KATAMARI_CONTRACT_DIR") is { Length: > 0 } dir ? dir : Path.GetTempPath(), "first run é " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            await Frames();
            Record();
            Reasons();
            LowScreens();
            await OtherScreen();
            await Unfinished();
            await Updated();
            await Folders();
            await WithoutAMouse();
            await OnAPad();
            await PressesAtOnce();
            await Incomplete();
            await BlankParts();
            Strays();
            await ChangedFiles();
            await PutBack();
            await SteamForMac();
            await NotAllowed();
            await HeldFiles();
            await Discs();
            await OddNames();
            await AfterTheBuild();
            await Unsupported();
            await OldExtras();
            await RunAgain();
            await DamagedInside();
            await RebuildEverything();
            await RebuildFromTheGame();
            await ClosedWhileBuilding();
            await DiscAgain();
            await DiscFromReady();
            await OffByHand();
            await WrongDisc();
            await WhatPlayDoes();
            await OwnChoices();
            await FilmsOnly();
            await FilmsOnlyInSetup();
            await RemovedAfterItFailed();
            await QuitBeforeTheDisc();
            await ReadyOverTheGame();
            foreach (var part in new Func<Task>[] { DownloadedAgain, FilmsGone, CodeStillBlank, ChosenCopyDeleted, RebuildAfterAnUpdate, DamagedLibraries, FilmsLeftOut,
                DiscDrives, QuitInTheFilms, StoreLink, AnotherCopyWhileBuilding, PickedLate }) await part();
            OtherCapitals();
            AbandonedDumps();
        }
        catch (Exception e) { failed++; GD.PrintErr(e); }
        finally { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); }
        GD.Print($"first-run-contract: {(failed == 0 ? "PASS" : "FAIL")} {checks - failed}/{checks}");
        GetTree().Quit(failed == 0 ? 0 : 1);
    }

    void Record()
    {
        var first = Copy("REROLL one");
        var second = Copy("REROLL two");
        var root = Built("moved", first, "unity", "audio");
        Directory.Delete(first, true);
        new GameImport(second, root).Run();
        Check(GameImport.ReadRecord(root)["reroll"].GetValue<string>() == second, "a build that reuses finished work records the folder REROLL is in now");
        Check(GameImport.Complete(root, second), "and is complete for it");

        // Another open copy of the app holds the folder while it imports.
        using (File.Open(Path.Combine(root, ".import.lock"), FileMode.OpenOrCreate, System.IO.FileAccess.Write, FileShare.None))
        {
            string refused = null;
            try { new GameImport(second, root).Run(); }
            catch (InvalidOperationException e) { refused = e.Message; }
            Check(refused?.Contains("another open copy") == true, "a second import into the same folder is refused, and says why: " + refused);
        }
        new GameImport(second, root).Run();

        Check(Launcher.CheckGameData(root).Reason == null, "the launcher finds the moved copy");
        var fresh = Path.Combine(scratch, "new install");
        Check(Launcher.CheckGameData(fresh).Reason == "first", "a new install is a first run, not damaged data");
        Directory.CreateDirectory(Path.Combine(fresh, "cs"));
        Check(Launcher.CheckGameData(fresh).Reason == "missing", "converted files without their record need rebuilding");
        Directory.Move(second, second + " away");
        Check(Launcher.CheckGameData(root).Reason == "moved", "a REROLL folder that is gone isn't called changed");
        Directory.Move(second + " away", second);

        // Setup was quit after its first stage: nothing is damaged, and the build carries on.
        root = Built("unfinished", second, "unity");
        File.Delete(Path.Combine(root, "reroll/audio/host_manifest.json"));
        Check(Launcher.CheckGameData(root).Reason == "unfinished", $"a build that was quit is unfinished, not damaged ({Launcher.CheckGameData(root).Reason})");
        Check(Launcher.CheckGameData(root).Reroll == second, "and setup starts from the copy it was using");
        root = Built("finished", second, "code", "unity", "audio");
        File.Delete(Path.Combine(root, "reroll/audio/host_manifest.json"));
        Check(Launcher.CheckGameData(root).Reason == "missing", "a finished build that lost a file is still missing data");

        root = Built("outputs", second, "code", "unity", "audio", "us");
        var code = GameImport.GameCode(second);
        Check(GameImport.Done(root, code).SetEquals(new[] { "code", "unity", "audio", "us" }), "every recorded stage with its output counts as done");
        foreach (var (name, file) in new[] { ("code", "code/Recovered.dll"), ("audio", "reroll/audio/host_manifest.json"), ("us", "us/voices/manifest.json") })
        {
            File.WriteAllText(Path.Combine(root, file), "");
            Check(!GameImport.Done(root, code).Contains(name), $"{name} runs again when {file} is empty");
            File.Delete(Path.Combine(root, file));
            Check(!GameImport.Done(root, code).Contains(name), $"{name} runs again when {file} is gone");
        }
        // The same build with another copy of REROLL, which a download left a blank part in.
        root = Built("another copy", second, "unity", "audio");
        var blank = Copy("REROLL with a blank part");
        string bundle = Path.Combine(blank, "katamari_Data/StreamingAssets/StandaloneWindows/st1");
        File.WriteAllBytes(bundle, Enumerable.Repeat((byte)7, 1 << 20).Concat(new byte[1 << 20]).Concat(Enumerable.Repeat((byte)7, 1 << 20)).ToArray());
        string told = null;
        try { new GameImport(blank, root).Run(); }
        catch (GameImport.GapsException e) { told = string.Join(" ", e.Files); }
        Check(told?.Contains("st1") == true && GameImport.ReadRecord(root)["reroll"].GetValue<string>() == second, $"another copy with a blank part in it isn't taken over without a word ({told ?? "nothing said"})");
        var accepted = new GameImport(blank, root);
        accepted.GapsAccepted.Add(Path.GetFullPath(bundle));
        accepted.Run();
        Check(GameImport.ReadRecord(root)["reroll"].GetValue<string>() == blank, "and is when the player says that it is meant to be so");
        // Deleted and downloaded again to the same place.
        string Again() { try { new GameImport(blank, root).Run(); return null; } catch (GameImport.GapsException e) { return string.Join(" ", e.Files); } }
        Check(Again() == null, "what the player accepted there isn't asked about again");
        root = Built("the same place", blank, "unity", "audio");
        told = Again();
        Check(told?.Contains("st1") == true, $"a new download in the same place, with a blank part, isn't taken for the old copy ({told ?? "nothing said"})");
        // REROLL's films that weren't there or not its own when the disc was imported were left out of the dub.
        root = Built("films left out", second, "code", "unity", "audio", "us");
        var us = Path.Combine(root, "us");
        var film = Path.Combine(second, "katamari_Data/StreamingAssets/Movies/02.usm");
        long length = File.Exists(film) ? new FileInfo(film).Length : -1;
        File.WriteAllText(Path.Combine(us, "films/films.json"), $"{{\"films\":{{}},\"left_out\":{{\"02\":{length}}}}}");
        Check(!GameImport.HasUsFilms(us), "an import that left out every film has no dub to offer");
        Check(GameImport.Done(root, GameImport.GameCode(second)).Contains("us") && !GameImport.UsExtrasNeedDisc(root), "a film left out needs no disc while it is as it was");
        File.WriteAllText(Path.Combine(us, "films/films.json"), $"{{\"films\":{{}},\"left_out\":{{\"02\":{length + 5}}}}}");
        Check(GameImport.UsExtrasNeedDisc(root), "once it is another file, the disc given again brings it in");
        // The US disc's: every list, and every file they name.
        root = Built("us outputs", second, "code", "unity", "audio", "us");
        var extras = new[] { ("us/voices/a.wav", "us/voices/manifest.json", "{\"banks\": {\"10\": {\"123\": {\"file\": \"a.wav\"}}}}"),
            ("us/films/02.sshd", "us/films/films.json", "{\"films\": {\"02\": {\"file\": \"02.sshd\"}}}"),
            ("us/textures/a.png", "us/textures/manifest.json", "{\"textures\": {\"x:1\": {\"file\": \"a.png\"}}}") };
        foreach (var (file, list, text) in extras)
        {
            File.WriteAllText(Path.Combine(root, file), "fixture");
            File.WriteAllText(Path.Combine(root, list), text);
        }
        Check(GameImport.Done(root, code).Contains("us") && !GameImport.UsExtrasNeedDisc(root), "US extras with every file they list are done");
        foreach (var file in extras.SelectMany(e => new[] { e.Item1, e.Item2 }).Append("us/text/manifest.json").Append("us/placements/manifest.json"))
        {
            var path = Path.Combine(root, file);
            var was = File.ReadAllText(path);
            File.Delete(path);
            Check(!GameImport.Done(root, code).Contains("us"), $"a disc given again is imported when {file} is gone");
            Check(Launcher.CheckGameData(root).Reason == null, $"and the game starts without {file}");
            if (file != "us/voices/manifest.json") Check(GameImport.UsExtrasNeedDisc(root), $"and setup asks for the disc without {file}");
            File.WriteAllText(path, was);
        }

        // Quit in the very first stage: the next start knows the copy and carries on.
        root = Path.Combine(scratch, "quit at once");
        try { new GameImport(second, root).Run(new System.Threading.CancellationToken(true)); }
        catch (OperationCanceledException) { }
        Check(Launcher.CheckGameData(root) is { Reason: "unfinished" } quit && quit.Reroll == second, $"a build quit in its first stage is unfinished, and knows its copy ({Launcher.CheckGameData(root)})");
        // Stopped at the check of the copy, before the first stage: the player quits and repairs the folder.
        root = Path.Combine(scratch, "quit at the check");
        var holed = Path.Combine(second, "katamari_Data/StreamingAssets/StandaloneWindows/m_10_abcde");
        File.WriteAllBytes(holed, "UnityFS\0"u8.ToArray().Concat(new byte[1 << 20]).ToArray());
        bool gaps = false;
        try { new GameImport(second, root).Run(); }
        catch (GameImport.GapsException) { gaps = true; }
        // The player tries another copy, and that one lacks a file: it is the one to come back to.
        var other = Copy("REROLL second try");
        var lost = Path.Combine(other, "katamari_Data/level7");
        File.Delete(lost);
        bool lacks = false;
        try { new GameImport(other, root).Run(); }
        catch (InvalidDataException) { lacks = true; }
        File.WriteAllText(lost, "fixture");
        Check(lacks && Launcher.CheckGameData(root) is { Reason: "unfinished" } tried && tried.Reroll == other, $"a first build that a second copy without all its files stopped knows that copy ({Launcher.CheckGameData(root)})");
        try { new GameImport(second, root).Run(); }
        catch (GameImport.GapsException) { }
        File.WriteAllText(holed, "fixture");
        Check(gaps && Launcher.CheckGameData(root) is { Reason: "unfinished" } stopped && stopped.Reroll == second, $"a first build stopped by a blank part knows its copy too, repaired since ({Launcher.CheckGameData(root)})");
        try { new GameImport(second, root).Run(new System.Threading.CancellationToken(true)); }
        catch (OperationCanceledException) { }
        Check(GameImport.ReadRecord(root)["files"] != null, "and the build that goes on notes which files it converts");
        root = Built("outputs again", second, "code", "unity", "audio");
        var stage = Path.Combine(root, "cs", "bundle__m_08_abcd", "m_08_abcd.json.zst");
        File.WriteAllText(stage, "");
        Check(!GameImport.Done(root, code).Contains("unity"), "unity runs again when a converted stage is empty");
        File.Delete(stage);
        Check(!GameImport.Done(root, code).Contains("unity") && Launcher.CheckGameData(root).Reason == "missing", $"or gone, and the launcher says so ({Launcher.CheckGameData(root).Reason})");
        File.WriteAllText(stage, "fixture");
        Check(GameImport.Done(root, code).Contains("unity"), "and doesn't when it is back");
        File.WriteAllText(Path.Combine(root, "cs", "index.json"), Index(Files.Where(f => !f.EndsWith("/m_08_abcd"))));
        Check(!GameImport.Done(root, code).Contains("unity"), "unity runs again when an incomplete copy left a file out");

        File.Delete(Path.Combine(second, "katamari_Data/StreamingAssets/StandaloneWindows/m_08_abcd"));
        string error = null;
        try { new GameImport(second, Path.Combine(scratch, "incomplete")).Run(); }
        catch (Exception e) { error = e.Message; }
        Check(error != null && error.Contains("m_08_abcd"), "an import from an incomplete copy stops and names a missing file: " + error);
    }

    /// Setup's window on a screen that is lower than it: large Windows scaling, or a small laptop.
    void LowScreens()
    {
        foreach (var (screen, taskbar, scale, whole) in new[]
        {
            (new Vector2I(1920, 1080), 48, 2f, false), (new Vector2I(1920, 1080), 48, 1.75f, false), (new Vector2I(1366, 768), 48, 1.25f, false),
            (new Vector2I(1920, 1080), 48, 1.5f, true), (new Vector2I(1920, 1080), 48, 1f, true), (new Vector2I(3024, 1964), 0, 2f, true),
        })
        {
            // A second screen to the right, with a title bar and a thin frame.
            var usable = new Rect2I(new Vector2I(2560, 0), screen - new Vector2I(0, (int)(taskbar * scale)));
            var (topLeft, borders) = (new Vector2I(1, (int)(31 * scale)), new Vector2I(2, (int)(32 * scale)));
            var wanted = new Vector2I((int)(850 * scale), (int)(587.5f * scale));
            var (size, position) = SetupScreen.FitScreen(wanted, usable, borders, topLeft);
            var frame = new Rect2I(position - topLeft, size + borders);
            string name = $"{screen.X}x{screen.Y} at {scale * 100}%";
            Check(usable.Encloses(frame), $"{name}: setup's window lies clear of the taskbar ({frame} in {usable})");
            Check(whole ? size == wanted : Mathf.Abs((float)size.X / size.Y - (float)wanted.X / wanted.Y) < .01f, $"{name}: {(whole ? "at its full size" : "and keeps its shape")} ({size})");
        }
        var none = SetupScreen.FitScreen(new Vector2I(850, 587), default, default, default);
        Check(none.Size == new Vector2I(850, 587), $"without a screen to ask, it keeps its size ({none.Size})");
    }

    /// Setup's window moved to a screen with another scaling. Windows doesn't raise the signal for that.
    async Task OtherScreen()
    {
        var window = GetWindow();
        var before = (window.Size, window.Unresizable, window.Title, window.Position);
        var scales = SetupScreen.ScreenScale;
        float scale = 2;
        SetupScreen.ScreenScale = _ => scale;
        var host = new Control();
        AddChild(host);
        try
        {
            new SetupScreen(host) { Close = () => { } }.Start(Array.Empty<string>(), standalone: true);
            await Frames();
            Check(window.Size == new Vector2I(1700, 1175), $"a screen at 200%: setup's window is 1700x1175 ({window.Size})");
            scale = 1;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool early = false;
            for (int step = 1; clock.Elapsed.TotalSeconds < 1; step++)
            {
                window.Position = new Vector2I(step % 2 + 10, 10);
                await Frames(1);
                early |= window.Size.X != 1700;
            }
            Check(!early, "while it is dragged to one at 100%, it keeps its size");
            await Until(() => window.Size.X != 1700, 2);
            Check(window.Size == new Vector2I(850, 587), $"let go there, it takes the size for that screen ({window.Size})");
            scale = 2;
            await Until(() => window.Size.X != 850, 2);
            Check(window.Size == new Vector2I(1700, 1175), $"and back again ({window.Size})");
        }
        finally
        {
            SetupScreen.ScreenScale = scales;
            host.QueueFree();
            (window.Size, window.Unresizable, window.Title, window.Position) = before;
        }
        await Frames();
    }

    /// What the build page says when the decompiler couldn't write a file, or memory ran out in it.
    void Reasons()
    {
        var input = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../local/reroll/katamari_Data/Managed/Assembly-CSharp-firstpass.dll"));
        if (!File.Exists(input)) { GD.Print("  skipped the decompiler's errors: no REROLL copy at local/reroll"); return; }
        var decompile = typeof(RecoveredBuild).GetMethod("Decompile", BindingFlags.Static | BindingFlags.NonPublic);
        var whole = Directory.CreateDirectory(Path.Combine(scratch, "decompiled")).FullName;
        decompile.Invoke(null, new object[] { input, whole });
        var blocked = Path.GetRelativePath(whole, Directory.GetFiles(whole, "*.cs", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).Last());
        // A folder in a file's place fails the write, as a full disk does.
        var second = Path.Combine(scratch, "decompiled again");
        Directory.CreateDirectory(Path.Combine(second, blocked));
        Exception error = null;
        try { decompile.Invoke(null, new object[] { input, second }); }
        catch (TargetInvocationException e) { error = e.InnerException; }
        for (var e = error; e != null; e = e.InnerException) GD.Print($"  {e.GetType().Name}: {e.Message}");
        var first = error is AggregateException many ? many.Flatten().InnerExceptions[0] : error; // as the page takes it
        Check(first is ICSharpCode.Decompiler.DecompilerException, $"the decompiler wraps what went wrong ({first?.GetType().Name})");
        var reason = first == null ? null : GameImport.Reason(first);
        Check(reason?.StartsWith("Error decompiling") == false && reason.Contains("denied"), "setup says what went wrong while decompiling: " + reason);

        Exception Wrapped(Exception inner) => new ICSharpCode.Decompiler.DecompilerException((ICSharpCode.Decompiler.Metadata.PEFile)null, "Error decompiling for 'Some.cs'", inner);
        reason = GameImport.Reason(Wrapped(new AggregateException(new OutOfMemoryException("fixture"))));
        Check(reason.Contains("Close other apps"), "and that memory ran out there: " + reason);
        Check(GameImport.Reason(Wrapped(new IOException("The disk is full"))) == "The disk is full", "or that the disk is full");
        Check(GameImport.Reason(new InvalidOperationException("another open copy", new IOException("in use"))) == "another open copy", "a second open copy keeps its own text");
        reason = GameImport.Reason(Wrapped(new NullReferenceException("fixture")));
        Check(reason.Contains("Some.cs"), "a fault of the decompiler's own still names the file: " + reason);
        var unconverted = typeof(GameImport).GetMethod("Unconverted", BindingFlags.Static | BindingFlags.NonPublic);
        reason = (string)unconverted.Invoke(null, new object[] { 3, new UnityDump.Failure("m_01_a", new IOException("The disk is full")) });
        Check(reason.Contains("The disk is full") && !reason.Contains("damaged"), "a full disk isn't taken for a damaged copy: " + reason);

        // The disk fills under the compiled game code, which the compiler reports as an error in the code.
        var build = new RecoveredBuild { OutputDir = Directory.CreateDirectory(Path.Combine(scratch, "compiled")).FullName, Log = _ => { } };
        string Compiled()
        {
            try
            {
                var sources = new Dictionary<string, (string, bool)> { ["Some.cs"] = ("public class Some { }", false) };
                return typeof(RecoveredBuild).GetMethod("Compile", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(build, new object[] { sources }) is true ? "compiled" : "not compiled";
            }
            catch (TargetInvocationException e) { return GameImport.Reason(e.InnerException); }
        }
        reason = Compiled();
        Check(reason == "compiled" && File.Exists(build.DllPath), "game code compiles: " + reason);
        foreach (var full in new[] { ".dll.new", ".pdb.new" })
        {
            build.Create = path => { using (File.Create(path)) { } return path.EndsWith(full) ? new FullDisk() : new MemoryStream(); };
            reason = Compiled();
            Check(reason == "The disk is full", $"a disk that fills while {full} is written is named: " + reason);
            Check(Directory.GetFiles(build.OutputDir, "*.new").Length == 0, "and nothing half-written stays");
        }
    }

    sealed class FullDisk : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("The disk is full");
        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("The disk is full");
        public override void WriteByte(byte value) => throw new IOException("The disk is full");
    }

    /// The page a new player sees after quitting during the build.
    async Task Unfinished()
    {
        var (host, _) = await Open("--reroll-dir", Copy("REROLL unfinished"), "--reason", "unfinished");
        Check(!Shown(host).Contains("damaged") && Shown(host).Contains("didn't finish"), "after a quit build, setup says it didn't finish");
        await Press(host, "Continue");
        Check(Shown(host).Contains("REROLL unfinished"), "and Continue goes on with the same copy");
        host.QueueFree();
        await Frames();
    }

    /// The app was updated: its game code must be its own, and that takes no clicks.
    async Task Updated()
    {
        var before = System.Environment.GetEnvironmentVariable("KATAMARI_GAME_DATA");
        try
        {
            var copy = Copy("REROLL before the update");
            var root = Built("app update", copy, "code", "unity", "audio");
            GameImport.CodeInputs App(string edits) => new() { SourcesJson = "sources", EditListJson = edits, References = { AssemblyPath() } };
            var (old, now) = (App("old edits"), App("new edits"));
            Check(old.Key != now.Key && now.Key == App("new edits").Key, "an app with other edits builds other game code");
            Check(Launcher.CheckGameData(root, now.Key).Reason == "code", $"game code of an app that didn't say which is rebuilt ({Launcher.CheckGameData(root, now.Key).Reason})");
            var record = GameImport.ReadRecord(root);
            record["codeKey"] = old.Key;
            File.WriteAllText(Path.Combine(root, GameImport.RecordName), record.ToJsonString());
            Check(Launcher.CheckGameData(root, old.Key).Reason == null, "the app that built it starts the game");
            Check(Launcher.CheckGameData(root, now.Key).Reason == "code", $"after an update only the code is out of date ({Launcher.CheckGameData(root, now.Key).Reason})");
            Check(GameImport.Done(root, GameImport.GameCode(copy), now.Key).SetEquals(new[] { "unity", "audio" }), "and the art and sound stand");

            // The page of an update, with nothing left to do: it goes on by itself.
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", root);
            var (host, screen) = await Open("--reroll-dir", copy, "--reason", "code");
            bool played = false;
            screen.Close = () => played = true;
            screen.CodeInputs = () => old;
            screen.UpdateCode();
            Check(Shown(host).Contains("was updated") && ButtonNamed(host, "Back") == null, "the page says why it rebuilds");
            await Until(() => played, 10);
            Check(played, "and the game opens without a click");
            host.QueueFree();
            await Frames();

            // The fixture's game code isn't REROLL's, so this rebuild fails: setup takes over.
            (host, screen) = await Open("--reroll-dir", copy, "--reason", "code");
            played = false;
            screen.Close = () => played = true;
            screen.CodeInputs = () => now;
            screen.UpdateCode();
            await Until(() => Shown(host).Contains("The build stopped"), 10);
            Check(!played && ButtonNamed(host, "Try again") != null && ButtonNamed(host, "Back") != null, "a rebuild that fails says so and leaves the way through setup");
            var marks = string.Join(" ", new[] { "Check your copy", "Read the game code", "Adapt it", "Rebuild it", "Read art and stages" }.Select(row => { var all = Shown(host).Split('\n').ToList(); return all[all.FindIndex(l => l.StartsWith(row)) - 1]; }));
            Check(marks == "✓ ✗ ○ ○ ○", $"with one cross, on the step that failed ({marks})");
            host.QueueFree();
            await Frames();

            // katamari.exe has gone since setup: there is nothing to rebuild from, so setup asks for a copy.
            var broken = Copy("REROLL without its program");
            File.Delete(Path.Combine(broken, "katamari.exe"));
            foreach (bool key in new[] { false, true })
            {
                (host, screen) = await Open("--reroll-dir", broken, "--reason", key ? "option" : "code");
                played = false;
                screen.Close = () => played = true;
                screen.CodeInputs = () => now;
                if (key) { screen.OldCodeFrom = broken; ButtonNamed(host, "Back to game").EmitSignal(BaseButton.SignalName.Pressed); }
                else screen.UpdateCode();
                Check(!Shown(host).Contains("simulated") && Shown(host).Contains("katamari.exe is missing") && ButtonNamed(host, "Back to game") == null,
                    $"without katamari.exe nothing pretends to be rebuilt{(key ? " (Back to game)" : "")}");
                await Press(host, "Start");
                Check(!played && Shown(host).Contains("Where is REROLL?") && All<Button>(host).All(b => b.Text != "Continue" || b.Disabled), "and setup waits for a copy it can use");
                host.QueueFree();
                await Frames();
            }

            // Option (Shift on Windows) held at the first start after an update.
            await Held(true);
            var held = Launcher.CheckGameData(root, now.Key);
            Check(held.Reason is "option" or "shift" && held.OldCode, "with the key held, setup opens and knows the game code is old");
            Check(Launcher.CheckGameData(root, old.Key) is { Reason: "option" or "shift", OldCode: false }, "the same app's own code isn't old");
            Check(Launcher.CheckGameData(Path.Combine(scratch, "nothing built")).Reason == "first", "with no game to go back to, the key changes nothing");
            await Held(false);
            // Held before the app was there: the app gets no event for it.
            var system = SetupScreen.SystemKeyHeld;
            SetupScreen.SystemKeyHeld = () => true;
            Check(Launcher.CheckGameData(root, old.Key).Reason is "option" or "shift", "a key that was already down when the app started opens setup too");
            Check(Launcher.CheckGameData(Path.Combine(scratch, "nothing built")).Reason == "first", "and also changes nothing without a game");
            SetupScreen.SystemKeyHeld = system;
            Check(Launcher.CheckGameData(root, old.Key).Reason == null && !SetupScreen.SystemKeyHeld(), "a test run doesn't look at the keyboard of whoever uses this computer");
            foreach (var (inputs, works) in new[] { (old, true), (now, false) })
            {
                (host, screen) = await Open("--reroll-dir", copy, "--reason", held.Reason);
                played = false;
                screen.Close = () => played = true;
                screen.CodeInputs = () => inputs;
                screen.OldCodeFrom = held.Reroll;
                Drop(Copy("REROLL picked but not built"));
                await Frames();
                ButtonNamed(host, "Back to game").EmitSignal(BaseButton.SignalName.Pressed);
                Check(!played && Shown(host).Contains("was updated"), "Back to game builds the game code first"); // before the next frame: it may be done by then
                await Until(() => played || Shown(host).Contains("The build stopped"), 10);
                Check(played == works, works ? "and then opens the game" : "and doesn't open the game on old code when that fails");
                Check(GameImport.ReadRecord(root)["reroll"].GetValue<string>() == copy, "from the copy the game was built from");
                host.QueueFree();
                await Frames();
            }
        }
        finally { System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", before); }
    }
    async Task Held(bool down)
    {
        Input.ParseInputEvent(new InputEventKey { Keycode = OS.HasFeature("windows") ? Key.Shift : Key.Alt, Pressed = down });
        Input.FlushBufferedEvents();
        await Frames();
    }
    // Any managed assembly on disk stands in for the app's own.
    static string AssemblyPath() => typeof(object).Assembly.Location;

    async Task Folders()
    {
        var good = Copy("REROLL good");
        var empty = Path.Combine(scratch, "Downloads");
        Directory.CreateDirectory(empty);
        var (host, _) = await Open("--reroll-dir", good);
        await Press(host, "Start");
        Drop(empty);
        await Frames();
        Check(Shown(host).Contains("katamari.exe"), "a folder without REROLL says what to choose instead");
        Check(Shown(host).Contains("REROLL good"), "the copy found before stays");
        Drop(Path.Combine(good, "katamari_Data"));
        await Frames();
        Check(!Shown(host).Contains("katamari.exe"), "the katamari_Data folder inside a copy finds the copy, and the message goes");
        host.QueueFree();
        await Frames();
    }

    /// The keyboard and a pad always have a button to start from, also while "Continue" waits.
    async Task WithoutAMouse()
    {
        bool windows = RerollSearch.Windows;
        async Task<string> Focused()
        {
            await Frames();
            return GetTree().Root.GuiGetFocusOwner() switch { Button { Disabled: false } b => b.Text, null => "nothing", var other => "disabled " + (other as Button)?.Text };
        }
        async Task Tap(Key key)
        {
            foreach (bool down in new[] { true, false }) Input.ParseInputEvent(new InputEventKey { Keycode = key, Pressed = down });
            await Frames();
        }
        try
        {
            RerollSearch.Windows = false;
            var (host, screen) = await Open();
            Check(await Focused() == "Start", $"Welcome starts on Start ({await Focused()})");
            await Tap(Key.Enter);
            Check(Shown(host).Contains("isn't on this Mac") && await Focused() == "Next", $"no copy found: the guide starts on Next ({await Focused()})");
            await Tap(Key.Enter);
            Check(Shown(host).Contains("Waiting for the download") && await Focused() == "Copy", $"waiting for the download, it starts on Copy ({await Focused()})");
            Poll(screen);
            Check(await Focused() == "Copy", $"and stays there while it looks for the files ({await Focused()})");
            await Tap(Key.Enter);
            Check(await Focused() == "Copied", $"Return copies the line ({await Focused()})");
            await Tap(Key.Down);
            await Tap(Key.Left);
            Check(await Focused() == "Choose folder…", $"Down and Left go to Choose folder… ({await Focused()})");
            await Tap(Key.Left);
            Check(await Focused() == "Back", $"and Left again to Back ({await Focused()})");
            await Tap(Key.Enter);
            Check(await Focused() == "Next", $"and Return goes back ({await Focused()})");

            RerollSearch.Windows = true;
            Step(screen, 1);
            Check(Shown(host).Contains("isn't on this PC") && await Focused() == "Choose folder…", $"on Windows it starts on Choose folder… ({await Focused()})");
            RerollSearch.Windows = false;

            var copy = Copy("REROLL other build"); // its game code is unknown, so Continue waits
            Drop(copy);
            Check(ButtonNamed(host, "Continue") is { Disabled: true } && await Focused() == "Choose another…", $"a copy setup can't use starts on Choose another… ({await Focused()})");
            Step(screen, 2);
            await Frames();
            var iso = Path.Combine(scratch, "not a disc.iso");
            File.WriteAllText(iso, "fixture");
            Drop(iso);
            Check(ButtonNamed(host, "Continue") is { Disabled: true } && await Focused() == "Remove", $"a wrong disc starts on Remove ({await Focused()})");
            host.QueueFree();
            await Frames();
        }
        finally { RerollSearch.Windows = windows; }
    }

    /// Presses made while setup stood still over a disc arrive together: they are one press of the button that was there.
    async Task PressesAtOnce()
    {
        foreach (int presses in new[] { 1, 3, 4 })
        {
            var (host, screen) = await Open();
            Step(screen, 2);
            await Frames();
            var focus = (GetTree().Root.GuiGetFocusOwner() as Button)?.Text;
            for (int i = 0; i < presses; i++)
                foreach (bool down in new[] { true, false }) Input.ParseInputEvent(new InputEventKey { Keycode = Key.Enter, Pressed = down });
            Input.FlushBufferedEvents();
            await Frames();
            int at = (int)typeof(SetupScreen).GetField("step", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(screen);
            Check(focus == "Skip for now" && at == 3 && !screen.Building, $"{presses} presses of Return at once on {focus}: page {at}{(screen.Building ? ", building" : "")}, {All<Button>(host).Count()} buttons");
            host.QueueFree();
            await Frames();
        }
    }

    /// The Preset page and the pages before it on a pad, whose buttons the launcher maps: the d-pad reaches
    /// everything, and B (Esc on a keyboard) is the page's own Back.
    async Task OnAPad()
    {
        PadUi.Map(circleConfirms: false);
        async Task Tap(JoyButton button)
        {
            foreach (bool down in new[] { true, false }) { Input.ParseInputEvent(new InputEventJoypadButton { ButtonIndex = button, Pressed = down }); await Frames(); }
        }
        Button Focused() => GetTree().Root.GuiGetFocusOwner() as Button;
        bool Card(string title) => Focused() is { ToggleMode: true } card && Shown(card).Contains(title);
        int At(SetupScreen of) => (int)typeof(SetupScreen).GetField("step", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(of);
        var (host, screen) = await Open();
        Step(screen, 3);
        await Frames();
        Check(Focused()?.Text == "Build", $"the Preset page starts on Build ({Focused()?.Text})");
        await Tap(JoyButton.DpadLeft);
        Check(Focused()?.Text == "Back", "d-pad left goes to Back");
        await Tap(JoyButton.DpadRight);
        await Tap(JoyButton.DpadUp);
        Check(Focused() is { ToggleMode: true }, "d-pad up goes to the presets");
        if (!Card("Original REROLL")) await Tap(JoyButton.DpadRight);
        Check(Card("Original REROLL"), "and across them");
        await Tap(JoyButton.A);
        Check(Focused()?.Text == "Build" && Switches(screen)["autosave"] == false && At(screen) == 3, "A picks one and leads back to Build");
        await Tap(JoyButton.DpadUp);
        await Tap(JoyButton.DpadDown);
        Check(Focused()?.Text is "Build" or "Back", "d-pad down leaves the presets");
        foreach (int page in new[] { 2, 1, 0 })
        {
            await Tap(JoyButton.B);
            Check(At(screen) == page, $"B goes back to page {page} (on {At(screen)})");
        }
        await Tap(JoyButton.B);
        Check(At(screen) == 0, "and stays on the first, which has no Back");
        Step(screen, 3);
        foreach (bool down in new[] { true, false }) Input.ParseInputEvent(new InputEventKey { Keycode = Key.Escape, Pressed = down });
        await Frames();
        Check(At(screen) == 2, "Esc is Back too");
        // Settings, opened from the last page: back to that page, not into the game.
        bool started = false;
        screen.Close = () => started = true;
        typeof(SetupScreen).GetField("settings", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(screen, true);
        Step(screen, 5);
        await Frames();
        await Tap(JoyButton.B);
        Check(!started && At(screen) == 5 && typeof(SetupScreen).GetField("settings", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(screen) is false, "B leaves Settings for the page it was opened from");
        // Its guide names the buttons of what the player uses, as setup wires it.
        var root = UnityEngine.Application.UserRoot;
        UnityEngine.Application.UserRoot = Path.Combine(scratch, "pad guide");
        Directory.CreateDirectory(UnityEngine.Application.UserRoot);
        try
        {
            SettingsOverlay.WireSetup(screen, () => { });
            foreach (var (pad, names) in new[] { ("DualSense Wireless Controller", "L1 R1 Cross Circle"), ("Nintendo Switch Pro Controller", "L R B A"), ("Xbox Wireless Controller", "LB RB A B"), ("", "LB RB A B") })
            {
                var said = string.Join(" ", new[] { "L1", "R1", "Enter", "Cancel" }.Select(prompt => PadUi.ButtonName(prompt, pad, "")));
                Check(said == names, $"the buttons of \"{pad}\": {said}");
            }
            string Guide() => string.Join(" ", All<Label>((Control)typeof(SetupScreen).GetField("actions", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(screen)).Where(label => !label.IsQueuedForDeletion()).Select(label => label.Text));
            await Tap(JoyButton.DpadLeft);
            screen.ShowSettings();
            await Frames();
            Check(Guide() == "LB RB Tab A Select B Back", $"Settings from setup, opened with a pad: its guide names the pad's buttons ({Guide()})");
            foreach (bool down in new[] { true, false }) Input.ParseInputEvent(new InputEventKey { Keycode = Key.Down, Pressed = down });
            await Frames();
            Check(Guide() == "Q E Tab Enter Select Esc Back", $"and the keys after a key ({Guide()})");
            await Tap(JoyButton.RightShoulder);
            Check(Guide() == "LB RB Tab A Select B Back" && (string)typeof(SetupScreen).GetField("settingsTab", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(screen) != "Play", $"and the pad's again after the pad, which changed the tab ({Guide()})");
            await Tap(JoyButton.B);
        }
        finally { UnityEngine.Application.UserRoot = root; }
        // An import that runs isn't left by a press.
        typeof(SetupScreen).GetField("buildRunning", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(screen, true);
        Step(screen, 4);
        await Frames();
        await Tap(JoyButton.B);
        Check(At(screen) == 4, "B doesn't leave a running build");
        host.QueueFree();
        await Frames();
    }

    async Task Incomplete()
    {
        if (KnownCopy("REROLL partial") is not { } copy) return;
        var gone = Path.Combine(copy, "katamari_Data/StreamingAssets/Movies/03.usm");
        var blank = Path.Combine(copy, "katamari_Data/level7");
        File.Delete(gone);
        File.WriteAllBytes(blank, new byte[64]);
        var (host, screen) = await Open("--reroll-dir", copy);
        await Press(host, "Start");
        Check(Shown(host).Contains("2 files"), "an incomplete copy says how many files are missing");
        Check(ButtonNamed(host, "Continue") is { Disabled: true }, "and can't continue");
        File.WriteAllText(gone, "fixture");
        File.WriteAllText(blank, "fixture");
        Poll(screen);
        await Frames();
        Check(Shown(host).Contains("Known version") && ButtonNamed(host, "Continue") is { Disabled: false }, "the page carries on by itself once the files are there");
        host.QueueFree();
        await Frames();

        // Broken off for good: a film that ends early or in reserved space, and raw data that is only that space.
        byte[] Chunk(string name, string text) => System.Text.Encoding.ASCII.GetBytes(name + "\0\0\0" + (char)64 + text.PadRight(64, '.'));
        var film = Chunk("CRID", "fixture").Concat(Chunk("@SFV", "fixture")).ToArray();
        var shipped = film.Concat(Chunk("@SFV", "#CONTENTS END   ===============")).ToArray();
        var data = Path.Combine(copy, "katamari_Data/resources.assets.resS");
        foreach (var (path, bytes, whole, what) in new[]
        {
            (gone, shipped, true, "a whole film is complete"),
            (gone, film, true, "one from another program, without REROLL's end mark, too"),
            (gone, film.Concat(new byte[32]).ToArray(), true, "also with a little padding"),
            (gone, shipped[..^60], false, "a film that breaks off is missing"),
            (gone, film.Concat(new byte[100_000]).ToArray(), false, "one that goes on as reserved space too"),
            (data, new byte[100_000], false, "raw data that is only reserved space is missing"),
            (data, new byte[99_000].Concat(film).ToArray(), true, "raw data that starts with zeros isn't"),
        })
        {
            File.WriteAllBytes(path, bytes);
            var (missing, _) = RerollCopy.Look(copy);
            Check(whole ? missing.Count == 0 : missing.Count == 1 && path.EndsWith(missing[0]), $"{what} ({string.Join(", ", missing)})");
            File.WriteAllText(path, "fixture");
        }
        // A download that stopped part way: the file has its size and some of its data, and holes between.
        byte[] Raw(int size, int hole, int from) { var bytes = Enumerable.Repeat((byte)7, size).ToArray(); Array.Clear(bytes, from, hole); return bytes; }
        byte[] Bundle(int claimed, int size)
        {
            var head = "UnityFS\0"u8.ToArray().Concat(new byte[] { 0, 0, 0, 6 }).Concat("5.x.x\0"u8.ToArray()).Concat("2018.1.9f2\0"u8.ToArray()).ToList();
            var length = new byte[8];
            System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(length, claimed);
            return head.Concat(length).Concat(Enumerable.Repeat((byte)7, size)).Take(size).ToArray();
        }
        byte[] Serialized(uint claimed, int size)
        {
            var bytes = Raw(size, 0, 0);
            foreach (var (at, value) in new[] { (0, 100u), (4, claimed), (8, 17u), (12, 200u) }) System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at), value);
            return bytes;
        }
        var bundle = Path.Combine(copy, "katamari_Data/StreamingAssets/StandaloneWindows/m_10_abcde");
        var level = Path.Combine(copy, "katamari_Data/level7");
        const int MB = 1 << 20;
        foreach (var (path, bytes, state, what) in new[]
        {
            (data, Raw(4 * MB, 3 * MB, MB), "gap", "raw data of which only the start arrived has a gap"),
            (data, Raw(4 * MB, MB, MB + 300_000), "gap", "so has raw data with a hole in it"),
            (data, new byte[MB].Concat(Raw(7 * MB, 6 * MB, MB)).ToArray(), "gap", "or of which one chunk near the start arrived"),
            (bundle, Raw(4 * MB, MB, 2 * MB), "gap", "and a bundle with one"),
            (data, Raw(4 * MB, 100_000, 4 * MB - 100_000), "gap", "or raw data without its end"),
            (data, new byte[8 * MB], "missing", "long raw data that is only reserved space is missing"),
            (data, Raw(4 * MB, 300_000, 2 * MB), "whole", "a shorter stretch of zeros is REROLL's own"),
            (bundle, Bundle(8000, 4000), "missing", "a bundle that is shorter than it says is missing"),
            (bundle, Bundle(8 * MB, 4 * MB).Concat(new byte[MB]).ToArray(), "missing", "also with a gap in it"),
            (bundle, Bundle(8000, 8000), "whole", "a whole one isn't"),
            (level, Serialized(8000, 4000), "missing", "a scene file that is shorter than it says is missing"),
            (level, Serialized(8000, 8000), "whole", "a whole one isn't"),
        })
        {
            File.WriteAllBytes(path, bytes);
            var (missing, gaps) = RerollCopy.Look(copy, thorough: path == bundle);
            Check(missing.Count == (state == "missing" ? 1 : 0) && gaps.Count == (state == "gap" ? 1 : 0) && missing.Concat(gaps).All(path.EndsWith), $"{what} ({string.Join(", ", missing.Concat(gaps))})");
            File.WriteAllText(path, "fixture");
        }
        var reroll = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../local/reroll"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        List<string> Lacking(bool thorough) { var (missing, gaps) = RerollCopy.Look(reroll, thorough); return missing.Concat(gaps).ToList(); }
        var lacking = Lacking(false);
        Check(lacking.Count == 0, $"REROLL's own files are all complete, in {clock.Elapsed.TotalMilliseconds:F0} ms ({string.Join(", ", lacking)})");
        clock.Restart();
        lacking = Lacking(true);
        Check(lacking.Count == 0, $"and have no gaps, in {clock.Elapsed.TotalMilliseconds:F0} ms ({string.Join(", ", lacking)})");

        // The decompiler reads these beside the game code, and only writes other text without them.
        File.Delete(Path.Combine(copy, "katamari_Data/Managed/Rewired_Core.dll"));
        (host, _) = await Open("--reroll-dir", copy);
        await Press(host, "Start");
        Check(Shown(host).Contains("incomplete") && Shown(host).Contains("Rewired_Core.dll") && ButtonNamed(host, "Continue") is { Disabled: true }, "a copy without one of the DLLs the game code needs is incomplete, and the page names it");
        host.QueueFree();
        await Frames();
    }

    /// Blank data in files that are otherwise whole: a download that stopped, or a mod that means it. Setup warns, and the player can go on.
    async Task BlankParts()
    {
        const string NoEdits = """{"format":"rocknreroll-editlist/1","sources":{},"edits":[]}""", NoSources = """{"include":[],"exclude":[]}""";
        if (KnownCopy("REROLL modded") is not { } copy) return;
        const int MB = 1 << 20;
        const string Data = "katamari_Data/resources.assets.resS", Bundle = "katamari_Data/StreamingAssets/StandaloneWindows/m_10_abcde", Level = "katamari_Data/level7";
        void Blank(string dir, string file) { var bytes = Enumerable.Repeat((byte)7, 4 * MB).ToArray(); Array.Clear(bytes, 2 * MB, MB); File.WriteAllBytes(Path.Combine(dir, file), bytes); }
        bool Goes(Node page) => ButtonNamed(page, "Continue") is { Disabled: false };
        GameImport.CodeInputs App(string edits) => new() { SourcesJson = NoSources, EditListJson = NoEdits + edits };
        var before = System.Environment.GetEnvironmentVariable("KATAMARI_GAME_DATA");
        try
        {
            var root = Built("modded", copy, "unity", "audio");
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", root);
            Blank(copy, Data);
            File.Delete(Path.Combine(copy, Level));
            var (host, screen) = await Open("--reroll-dir", copy);
            host.Size = new Vector2(680, 470); // setup's own size (Launcher)
            await Press(host, "Start");
            Check(!Goes(host) && ButtonNamed(host, "Use it anyway") == null, "a copy that lacks a file can't be used, whatever else is blank in it");
            File.WriteAllText(Path.Combine(copy, Level), "fixture");
            Poll(screen);
            await Frames(4);
            Check(Shown(host).Contains("may be unfinished") && Shown(host).Contains("resources.assets.resS") && !Shown(host).Contains("incomplete"), "with only a blank part, the page warns and names the file");
            Check(!Goes(host) && GetTree().Root.GuiGetFocusOwner() is Button { Text: "Choose another…" }, "and doesn't go on by itself, nor with a press too many");
            var page = All<ScrollContainer>(host).First();
            Check(page.GetVScrollBar().MaxValue <= page.Size.Y && ButtonNamed(host, "Continue")?.GetGlobalRect().End.X <= 680, $"it fits the window ({page.GetVScrollBar().MaxValue} of {page.Size.Y})");
            await Press(host, "Use it anyway");
            Check(Goes(host) && Shown(host).Contains("resources.assets.resS"), "Use it anyway lets setup go on");
            var other = KnownCopy("REROLL modded too");
            Blank(other, Data);
            Drop(other);
            await Frames();
            Check(!Goes(host) && Shown(host).Contains("may be unfinished"), "another folder is asked about on its own");
            Drop(copy);
            await Frames();
            Check(Goes(host), "and the first one isn't asked about again");

            // The build looks in every file.
            Blank(copy, Bundle);
            screen.CodeInputs = () => App("");
            Step(screen, 4);
            await Until(() => Shown(host).Contains("The build stopped"), 20);
            Check(Shown(host).Contains("m_10_abcde") && !Shown(host).Contains("resources.assets.resS") && ButtonNamed(host, "Try again") != null, "the build stops at a blank part it alone finds, and names that file");
            await Press(host, "Use it anyway");
            await Until(() => Shown(host).Contains("Ready") || Shown(host).Contains("The build stopped"), 60);
            Check(Shown(host).Contains("Ready"), "and goes on with it too");
            host.QueueFree();
            await Frames();

            // The next version of the app builds the game code again, without a page to ask on.
            (host, screen) = await Open("--reroll-dir", copy, "--reason", "code");
            bool played = false;
            screen.Close = () => played = true;
            screen.CodeInputs = () => App(" ");
            screen.UpdateCode();
            await Until(() => played || Shown(host).Contains("The build stopped"), 60);
            Check(played, "after an app update the game opens without asking again");
            host.QueueFree();
            await Frames();

            // One that has to build everything; the fixture's art stops it, not the blank parts.
            var record = GameImport.ReadRecord(root);
            record["version"] = GameImport.Version - 1;
            File.WriteAllText(Path.Combine(root, GameImport.RecordName), record.ToJsonString());
            (host, screen) = await Open("--reroll-dir", copy, "--reason", "update");
            await Press(host, "Start");
            Check(Goes(host), "nor when everything has to be built again");
            Step(screen, 4);
            await Until(() => Shown(host).Contains("The build stopped"), 60);
            Check(ButtonNamed(host, "Try again") != null && ButtonNamed(host, "Use it anyway") == null, "and that build begins");
            // Another file, blank since: that wasn't agreed to.
            Blank(copy, Level);
            await Press(host, "Try again");
            await Until(() => Shown(host).Contains("The build stopped"), 60);
            Check(Shown(host).Contains("level7") && ButtonNamed(host, "Use it anyway") != null, "a file that is blank since then is asked about");
            host.QueueFree();
            await Frames();

            // A first build that stops before its first stage is done.
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", Path.Combine(scratch, "modded, first build"));
            (host, screen) = await Open("--reroll-dir", other);
            await Press(host, "Start");
            await Press(host, "Use it anyway");
            Step(screen, 4);
            await Until(() => Shown(host).Contains("The build stopped"), 60);
            host.QueueFree();
            await Frames();
            (host, _) = await Open("--reroll-dir", other);
            await Press(host, "Start");
            Check(Goes(host), "a first build that was cut short remembers it too");
            host.QueueFree();
            await Frames();
        }
        finally { System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", before); }
    }

    /// Backups that a player keeps beside REROLL's files. REROLL asks for its bundles by name and never sees them.
    void Strays()
    {
        const string Bundles = "katamari_Data/StreamingAssets/StandaloneWindows";
        var real = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../local/reroll", Bundles, "ouji01"));
        if (!File.Exists(real)) { GD.Print("  skipped strays: no REROLL copy at local/reroll"); return; }
        var (reroll, output) = (Path.Combine(scratch, "REROLL backups"), Path.Combine(scratch, "strays"));
        Directory.CreateDirectory(Path.Combine(reroll, Bundles));
        Directory.CreateDirectory(Path.Combine(reroll, "katamari_Data/Resources"));
        foreach (var name in new[] { "ouji01", "ouji01.bak", "ouji01 copy" }) File.Copy(real, Path.Combine(reroll, Bundles, name));
        int failures = new UnityDump(Path.Combine(reroll, "katamari_Data"), output, ClassLayouts.Embedded()) { WritePayloads = false, Log = _ => { } }.Run();
        var sources = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "index.json")))["sources"].AsObject();
        Check(failures == 0 && sources.Count == 1 && sources.ContainsKey("bundle/ouji01"), $"backups beside a bundle aren't converted ({string.Join(", ", sources.Select(s => s.Key))})");
        var file = sources["bundle/ouji01"]["files"][0].GetValue<string>();
        var store = new Data.DumpStore(output);
        Check(store.Load(file).Directory.EndsWith("bundle__ouji01"), $"the game reads the bundle itself ({store.Load(file).Directory})");

        // A build that did convert one: its art is read from the backup.
        var copy = Copy("REROLL with backups");
        var root = Built("with backups", copy, "unity", "audio");
        var index = Index(Files.Append("katamari_Data/StreamingAssets/StandaloneWindows/st1.bak"));
        Directory.CreateDirectory(Path.Combine(root, "cs/bundle__st1.bak"));
        File.WriteAllText(Path.Combine(root, "cs/bundle__st1.bak/st1.bak.json.zst"), "fixture");
        File.WriteAllText(Path.Combine(root, "cs/index.json"), index);
        Check(!GameImport.Done(root, GameImport.GameCode(copy)).Contains("unity"), "a build made with backups is made again");
    }

    /// A mod or an update wrote one of REROLL's files anew: what was converted says where things were in the old one.
    async Task ChangedFiles()
    {
        if (KnownCopy("REROLL with a mod") is not { } copy) return;
        string In(string dir, string file) => Path.Combine(dir, "katamari_Data", file);
        const string Bundle = "StreamingAssets/StandaloneWindows/st1";
        var root = Built("before the mod", copy, "unity", "audio");
        string Reason() => Launcher.CheckGameData(root).Reason;
        string Files() => GameImport.ReadRecord(root)["files"]?.GetValue<string>();
        string Import(string from, bool running = false)
        {
            try { new GameImport(from, root) { GameRunning = running }.Run(); return null; }
            catch (Exception e) { return e.Message; }
        }
        File.WriteAllText(In(copy, Bundle), "a mod's fixture");
        Check(Reason() == null, "a build that doesn't say which files it was made from starts as before");
        Check(Import(copy) == null && Files() == null, "and importing nothing doesn't claim to know them");
        File.WriteAllText(In(copy, Bundle), "fixture");
        var record = GameImport.ReadRecord(root);
        record["files"] = RerollCopy.Lengths(copy);
        File.WriteAllText(Path.Combine(root, GameImport.RecordName), record.ToJsonString());
        Check(Reason() == null, "unchanged files start the game");
        foreach (var file in new[] { Bundle, "level7", "resources.assets.resS", "resources.resource" })
        {
            File.WriteAllText(In(copy, file), "a mod's fixture");
            Check(Reason() == "changed", $"setup opens when {file} has changed ({Reason() ?? "the game"})");
            File.WriteAllText(In(copy, file), "fixture");
            Check(Reason() == null, "and not when it is as it was");
        }

        File.Delete(In(copy, Bundle));
        Check(Reason() == "changed", $"setup opens when a file is gone ({Reason() ?? "the game"})");
        File.WriteAllText(In(copy, Bundle), "fix");
        Check(Reason() == "changed", $"and when one was cut short ({Reason() ?? "the game"})");
        File.WriteAllText(In(copy, Bundle), "fixture");

        // The same REROLL elsewhere, and one with a mod in it.
        var (moved, modded) = (KnownCopy("REROLL with a mod, moved"), KnownCopy("REROLL with another mod"));
        File.WriteAllText(In(modded, Bundle), "another mod's fixture");
        Check(Import(moved) == null && Reason() == null && Files() == RerollCopy.Lengths(copy), "the same files in another folder are used as they are");
        Check(Import(modded, running: true) == null && GameImport.RebuildAsked(root) && Reason() == "changed", $"a copy with other files, chosen in the game, is converted at the next start ({Reason() ?? "the game"})");
        Check(Files() == RerollCopy.Lengths(copy), "until then the record names the files that were converted");
        // The fixture's files aren't REROLL's: a conversion stops at the first stage, so it did start.
        var before = System.Environment.GetEnvironmentVariable("KATAMARI_GAME_DATA");
        try
        {
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", root);
            var (host, screen) = await Open("--reroll-dir", modded, "--reason", "changed");
            Check(Shown(host).Contains("REROLL's files have changed"), "setup says why it opened");
            Step(screen, 4);
            await Until(() => Shown(host).Contains("Ready") || Shown(host).Contains("The build stopped"), 60);
            Check(Shown(host).Contains("The build stopped"), "and its build converts them again");
            host.QueueFree();
            await Frames();
        }
        finally { System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", before); }
        root = Built("before the mod, again", copy, "unity", "audio");
        record["reroll"] = modded;
        File.WriteAllText(Path.Combine(root, GameImport.RecordName), record.ToJsonString());
        Check(Import(modded) != null && Reason() == "unfinished", $"as does one without the rebuild asked for, and until it is done setup opens again ({Reason() ?? "the game"})");
        // That build may have replaced some of what was converted before.
        File.WriteAllText(In(modded, Bundle), "fixture");
        Check(Reason() == "changed", $"also when the player takes the mod out again after a build that was quit ({Reason() ?? "the game"})");

        // US extras made while a mod had changed a sign: that sign was left out, and only the disc can bring it in.
        File.WriteAllText(In(modded, Bundle), "another mod's fixture");
        foreach (string part in new[] { null, "textures", "placements" })
        {
            root = Built("US extras, left out " + part, copy, "unity", "audio", "us");
            if (part != null) File.WriteAllText(Path.Combine(root, "us", part, "manifest.json"), """{"left_out":["a sign"]}""");
            var made = GameImport.ReadRecord(root);
            made["files"] = RerollCopy.Lengths(modded);
            File.WriteAllText(Path.Combine(root, GameImport.RecordName), made.ToJsonString());
            Check(Import(modded) == null && !GameImport.UsExtrasNeedDisc(root), $"US extras {(part == null ? "" : $"with something left out of the {part} ")}are used as they are while REROLL's files stay the same");
            Import(copy);
            Check(GameImport.UsExtrasNeedDisc(root) == (part != null), part != null ? $"with other files, what was left out of the {part} needs the disc again" : "whole ones don't need it with other files either");
        }

        // The copy the build was made from is gone, and the one chosen instead has other files.
        File.WriteAllText(In(modded, Bundle), "another mod's fixture");
        root = Built("before the clean download", copy, "unity", "audio");
        record["reroll"] = Path.Combine(scratch, "REROLL that was deleted");
        File.WriteAllText(Path.Combine(root, GameImport.RecordName), record.ToJsonString());
        Check(Reason() == "moved", $"setup opens for a copy that is gone ({Reason() ?? "the game"})");
        var import = new GameImport(modded, root);
        try { import.Run(); } catch (Exception) { } // the fixtures aren't REROLL's
        Check(!import.WasComplete && !GameImport.Complete(root, modded), "another download with other files isn't taken for the one that was converted");
    }

    /// The game was built from a folder that is gone now (a drive that isn't connected), and setup said to put it back.
    async Task PutBack()
    {
        if (KnownCopy("REROLL on a drive") is not { } copy) return;
        async Task<(Control, SetupScreen)> Reopen(string reason)
        {
            var host = new Control();
            GetTree().Root.AddChild(host);
            var screen = new SetupScreen(host) { Close = () => { }, LastReroll = copy };
            screen.Start(new[] { "--reason", reason }, standalone: false);
            await Frames();
            return (host, screen);
        }
        bool windows = RerollSearch.Windows;
        try
        {
            foreach (bool pc in new[] { false, true })
            {
                RerollSearch.Windows = pc;
                Directory.Move(copy, copy + " away");
                var (host, screen) = await Reopen("moved");
                await Press(host, "Start");
                Check(Shown(host).Contains("REROLL on a drive") && !Shown(host).Contains("isn't on this"), $"{(pc ? "PC" : "Mac")}: the page names the folder it waits for");
                Poll(screen);
                await Frames();
                Check(ButtonNamed(host, "Continue") is null or { Disabled: true }, "and waits while it is gone");
                Directory.Move(copy + " away", copy);
                Poll(screen);
                await Frames();
                Check(Shown(host).Contains("Known version") && ButtonNamed(host, "Continue") is { Disabled: false }, "put back, it is found without a click");
                host.QueueFree();
                await Frames();
            }

            // An app update that needs a full rebuild says so first, wherever the copy is.
            foreach (bool pc in new[] { false, true })
            {
                RerollSearch.Windows = pc;
                Directory.Move(copy, copy + " away");
                var (updated, _) = await Reopen("update");
                updated.Size = new Vector2(680, 470); // setup's own size (Launcher)
                await Press(updated, "Start");
                await Frames(4);
                Check(Shown(updated).Contains("REROLL on a drive") && !Shown(updated).Contains("isn't on this"), $"{(pc ? "PC" : "Mac")}: so does it after an app update");
                var page = All<ScrollContainer>(updated).First();
                Check(page.GetVScrollBar().MaxValue <= page.Size.Y, $"and it fits the window ({page.GetVScrollBar().MaxValue} of {page.Size.Y})");
                updated.QueueFree();
                Directory.Move(copy + " away", copy);
                await Frames();
            }
            RerollSearch.Windows = windows;

            // katamari.exe is gone, and comes back.
            var program = Path.Combine(copy, "katamari.exe");
            File.Move(program, program + ".away");
            var (other, waiting) = await Reopen("incomplete");
            await Press(other, "Start");
            Check(Shown(other).Contains("REROLL on a drive") && !Shown(other).Contains("isn't on this"), "without katamari.exe the page names the folder too");
            File.Move(program + ".away", program);
            Poll(waiting);
            await Frames();
            Check(Shown(other).Contains("Known version"), "so is katamari.exe, put back in its folder");
            other.QueueFree();
            await Frames();
        }
        finally { RerollSearch.Windows = windows; }
    }

    /// Steam for Mac's download_depot writes below its own program (Steam.AppBundle); setup also looks in the data folder.
    async Task SteamForMac()
    {
        if (KnownCopy("REROLL from Steam") is not { } copy) return;
        var (windows, home) = (RerollSearch.Windows, System.Environment.GetEnvironmentVariable("HOME"));
        const string Depot = "steamapps/content/app_848350/depot_848351", Film = "katamari_Data/StreamingAssets/Movies/03.usm";
        try
        {
            RerollSearch.Windows = false;
            string Place(int account, bool bundle) => Path.Combine(scratch, $"account {account}", "Library/Application Support/Steam", bundle ? "Steam.AppBundle/Steam/Contents/MacOS" : "", Depot);
            void Put(string place, bool whole)
            {
                Directory.CreateDirectory(place);
                foreach (var file in Directory.GetFiles(copy, "*", SearchOption.AllDirectories))
                {
                    var to = Path.Combine(place, Path.GetRelativePath(copy, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    File.Copy(file, to, overwrite: true);
                }
                if (!whole) File.Delete(Path.Combine(place, Film));
            }
            int account = 0;
            foreach (var (bundle, other, what) in new[]
            {
                (true, false, "beside Steam's program"), (false, false, "in Steam's data folder"),
                (true, true, "beside Steam's program, with one cut short in the data folder"), (false, true, "in the data folder, with one cut short beside the program"),
            })
            {
                account++;
                System.Environment.SetEnvironmentVariable("HOME", Path.Combine(scratch, $"account {account}"));
                if (other) Put(Place(account, !bundle), whole: false);
                var (host, screen) = await Open();
                host.Size = new Vector2(680, 470); // setup's own size (Launcher)
                await Press(host, "Start");
                if (!other)
                {
                    await Press(host, "Next");
                    await Frames(4);
                    var page = All<ScrollContainer>(host).First();
                    Check(Shown(host).Contains("Waiting for the download") && ButtonNamed(host, "Choose folder…") is { Disabled: false }, "the page that waits for the download can choose a folder too");
                    Check(page.GetVScrollBar().MaxValue <= page.Size.Y, $"and it fits the window ({page.GetVScrollBar().MaxValue} of {page.Size.Y})");
                }
                else Check(Shown(host).Contains("incomplete"), "a download cut short is named as incomplete");
                Put(Place(account, bundle), whole: false);
                Poll(screen);
                await Frames();
                Check(ButtonNamed(host, "Continue") is null or { Disabled: true }, "a download that still runs isn't used");
                Put(Place(account, bundle), whole: true);
                Poll(screen);
                await Frames();
                Check(ButtonNamed(host, "Continue") is { Disabled: false } && Shown(host).Contains("Steam download") && Shown(host).Contains("Steam.AppBundle") == bundle,
                    $"a finished download {what} is found without a click");
                host.QueueFree();
                await Frames();
                (host, _) = await Open();
                await Press(host, "Start");
                Check(ButtonNamed(host, "Continue") is { Disabled: false } && Shown(host).Contains("Steam.AppBundle") == bundle, $"and at the next start ({what})");
                host.QueueFree();
                await Frames();
            }

            // The Steam copy the player picked stays while it downloads, though the last build's folder is still there, with a version setup doesn't know.
            account++;
            System.Environment.SetEnvironmentVariable("HOME", Path.Combine(scratch, $"account {account}"));
            var last = Copy("REROLL of the last build");
            Put(Place(account, true), whole: false);
            var picked = new Control();
            GetTree().Root.AddChild(picked);
            var polling = new SetupScreen(picked) { Close = () => { }, LastReroll = last };
            polling.Start(new[] { "--reason", "changed", "--reroll-dir", last }, standalone: false);
            picked.Size = new Vector2(680, 470);
            await Frames();
            await Press(picked, "Start");
            Check(Shown(picked).Contains("REROLL of the last build"), "setup starts with the last build's folder");
            Drop(Place(account, true));
            Poll(polling);
            await Frames(4);
            Check(Shown(picked).Contains("Steam.AppBundle") && !Shown(picked).Contains("REROLL of the last build"), "a Steam download that the player picked isn't left for the last build's folder");
            var found = All<ScrollContainer>(picked).First();
            Check(found.GetVScrollBar().MaxValue <= found.Size.Y, $"the page with Steam's long path fits the window ({found.GetVScrollBar().MaxValue} of {found.Size.Y})");
            Put(Place(account, true), whole: true);
            Poll(polling);
            await Frames();
            Check(ButtonNamed(picked, "Continue") is { Disabled: false } && Shown(picked).Contains("Steam.AppBundle"), "and is used when it is finished");
            picked.QueueFree();
            await Frames();

            // The same with a last folder that works: what the player picked instead isn't ready, but it is their choice.
            if (KnownCopy("REROLL that works") is { } works)
                foreach (bool blank in new[] { true, false })
                {
                    account++;
                    System.Environment.SetEnvironmentVariable("HOME", Path.Combine(scratch, $"account {account}"));
                    var place = Place(account, true);
                    Put(place, whole: blank);
                    if (blank)
                    {
                        var bytes = Enumerable.Repeat((byte)7, 4 << 20).ToArray();
                        Array.Clear(bytes, 2 << 20, 1 << 20);
                        File.WriteAllBytes(Path.Combine(place, "katamari_Data/resources.assets.resS"), bytes);
                    }
                    var page = new Control();
                    GetTree().Root.AddChild(page);
                    var setup = new SetupScreen(page) { Close = () => { }, LastReroll = works };
                    setup.Start(new[] { "--reason", "option", "--reroll-dir", works }, standalone: false);
                    await Frames();
                    await Press(page, "Start");
                    Drop(place);
                    await Frames();
                    Poll(setup);
                    await Frames();
                    string what = blank ? "a Steam copy with a blank part" : "a Steam download that still runs";
                    Check(Shown(page).Contains("Steam.AppBundle") && ButtonNamed(page, "Use it anyway") != null == blank && ButtonNamed(page, "Continue") is { Disabled: true },
                        $"{what}, picked over a copy that works, isn't left for that one");
                    Directory.Delete(place, true);
                    Poll(setup);
                    await Frames();
                    Check(Shown(page).Contains("REROLL that works"), "until it is gone");
                    page.QueueFree();
                    await Frames();
                }

            // The player's own choice stays, also when it lacks files.
            var chosen = Copy("REROLL chosen");
            var (own, waiting) = await Open("--reroll-dir", chosen);
            await Press(own, "Start");
            Poll(waiting);
            await Frames();
            Check(Shown(own).Contains("REROLL chosen"), "a folder that the player chose isn't left for Steam's");
            own.QueueFree();
            await Frames();
        }
        finally { RerollSearch.Windows = windows; System.Environment.SetEnvironmentVariable("HOME", home); }
    }

    /// macOS (Files and Folders) or a folder's permissions keep the app from reading the copy it was built from.
    async Task NotAllowed()
    {
        if (OperatingSystem.IsWindows() || KnownCopy("REROLL under lock") is not { } copy) return;
        var root = Built("blocked", copy, "code", "unity", "audio");
        var code = Path.Combine(copy, "katamari_Data/Managed/Assembly-CSharp.dll");
        bool windows = RerollSearch.Windows;
        try
        {
            using (var held = File.Open(code, FileMode.Open, System.IO.FileAccess.ReadWrite, FileShare.None))
                Check(Launcher.CheckGameData(root).Reason == "changed", $"a copy that Steam is writing to is still a changed one ({Launcher.CheckGameData(root).Reason})");
            foreach (bool pc in new[] { false, true })
            {
                RerollSearch.Windows = pc;
                File.SetUnixFileMode(code, UnixFileMode.None);
                var (reason, reroll, _) = Launcher.CheckGameData(root);
                Check(reason == "blocked" && reroll == copy, $"a copy that the app may not read isn't called changed ({reason})");
                var host = new Control();
                GetTree().Root.AddChild(host);
                var screen = new SetupScreen(host) { Close = () => { }, LastReroll = copy };
                screen.Start(new[] { "--reason", reason, "--reroll-dir", copy }, standalone: false);
                host.Size = new Vector2(680, 470);
                await Frames();
                Check(Shown(host).Contains("isn't allowed to read"), "setup says so first");
                await Press(host, "Start");
                await Frames(4);
                string Page() => Shown(host);
                Check(Page().Contains("REROLL under lock") && Page().Contains("isn't allowed to read") && !Page().Contains("isn't on this") && !Page().Contains("steam://"), $"{(pc ? "PC" : "Mac")}: the page names the folder, without the download guide");
                Check(Page().Contains(pc ? "permissions" : "Privacy & Security"), "and says where to allow it");
                var page = All<ScrollContainer>(host).First();
                Check(page.GetVScrollBar().MaxValue <= page.Size.Y, $"and it fits the window ({page.GetVScrollBar().MaxValue} of {page.Size.Y})");
                Poll(screen);
                await Frames();
                Check(Page().Contains("isn't allowed to read") && ButtonNamed(host, "Continue") is { Disabled: true }, "it waits");
                Drop(copy);
                await Frames();
                Check(!Page().Contains("REROLL isn't in"), "the same folder picked by hand isn't called one without REROLL");
                File.SetUnixFileMode(code, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                Poll(screen);
                await Frames();
                Check(Page().Contains("Known version") && ButtonNamed(host, "Continue") is { Disabled: false }, "once it is allowed, the copy is found without a click");
                File.SetUnixFileMode(code, UnixFileMode.None);
                var second = Path.Combine(scratch, "REROLL under lock too");
                if (!Directory.Exists(second)) { KnownCopy("REROLL under lock too"); File.SetUnixFileMode(Path.Combine(second, "katamari_Data/Managed/Assembly-CSharp.dll"), UnixFileMode.None); }
                Drop(second);
                await Frames();
                Check(Page().Contains("REROLL is in") && Page().Contains("under lock too") && !Page().Contains("REROLL isn't in"), "nor is another one, picked over a copy that works");
                host.QueueFree();
                await Frames();
                File.SetUnixFileMode(code, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        finally { RerollSearch.Windows = windows; }
    }

    /// Windows refuses to move, replace or delete a file another program has open, and to move the folder it is in.
    /// macOS doesn't, so there the file is locked (Finder's Locked) for the same refusal.
    sealed class HeldFile : IDisposable
    {
        readonly string path;
        readonly FileStream open;
        public HeldFile(string path)
        {
            this.path = path;
            if (OperatingSystem.IsWindows()) open = File.Open(Directory.Exists(path) ? Directory.GetFiles(path)[0] : path, FileMode.Open, System.IO.FileAccess.Read, FileShare.None);
            else Lock("uchg", path);
        }
        public void Dispose() { if (open != null) open.Dispose(); else Lock("nouchg", path); }
        /// Lets go by itself, as a scan does.
        public static void Briefly(string path)
        {
            var held = new HeldFile(path);
            _ = Task.Delay(500).ContinueWith(_ => held.Dispose());
        }
        public static void Lock(params string[] arguments) { using var process = System.Diagnostics.Process.Start("/usr/bin/chflags", arguments); process.WaitForExit(); }
    }

    async Task HeldFiles()
    {
        var reroll = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../local/reroll"));
        if (!Directory.Exists(Path.Combine(reroll, "katamari_Data/Managed")) || !(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()))
        {
            GD.Print("  skipped held files: no REROLL copy at local/reroll, or not Windows or a Mac");
            return;
        }
        static string Error(Action action) { try { action(); return null; } catch (Exception e) { return e.Message; } }
        const string NoEdits = """{"format":"rocknreroll-editlist/1","sources":{},"edits":[]}""", NoSources = """{"include":[],"exclude":[]}""";
        await Task.Run(() =>
        {
            // The game code, from a small assembly in place of REROLL's.
            var small = Path.Combine(scratch, "small copy");
            Directory.CreateDirectory(Path.Combine(small, "katamari_Data/Managed"));
            File.Copy(new DirectoryInfo(Path.Combine(reroll, "katamari_Data/Managed")).GetFiles("UnityEngine.*Module.dll").MinBy(file => file.Length).FullName,
                Path.Combine(small, "katamari_Data/Managed/Assembly-CSharp.dll"));
            RecoveredBuild Code() => new()
            {
                RerollDir = small, OutputDir = Path.Combine(scratch, "held code"), SourcesConfigJson = NoSources, EditListJson = NoEdits,
                AllowUnknownHash = true, Windows = true, Log = _ => { },
            };
            var build = Code();
            Check(build.Run() && File.Exists(build.DllPath), "game code is built");
            string error = null;
            File.WriteAllText(build.DllPath, "the running game's");
            using (new HeldFile(build.DllPath)) error = Error(() => Code().Run());
            Check(error != null && error.Contains("already open") && error.Contains("quit it"), $"while a running game holds its code, the build says what to do ({error})");
            Check(File.ReadAllText(build.DllPath) == "the running game's" && Directory.GetFiles(build.OutputDir, "*.new").Length == 0, "that game's code is as it was, and nothing is left beside it");
            error = Error(() => Code().Run());
            Check(error == null && new FileInfo(build.DllPath).Length > 100, $"and Try again works once it is closed ({error})");
            HeldFile.Briefly(Directory.GetFiles(build.DecompiledDir)[0]);
            error = Error(() => Code().Run());
            Check(error == null, $"old decompiled text that a scan holds for a moment is waited for ({error})");

            // The converted folders.
            var output = Path.Combine(scratch, "held dump");
            int? failures = null;
            string Dump(Action staged) => Error(() => failures = new UnityDump(Path.Combine(reroll, "katamari_Data"), output, ClassLayouts.Embedded())
            {
                WritePayloads = false, Log = line => { if (line.StartsWith("level35:")) staged(); },
            }.Run(new[] { "level35" }));
            bool Clean() => Directory.GetDirectories(output, ".dump-*").Length == 0;
            foreach (var time in new[] { "first", "second" })
            {
                error = Dump(() => HeldFile.Briefly(Path.Combine(Directory.GetDirectories(output, ".dump-*").Single(), "level35")));
                Check(error == null && failures == 0 && File.Exists(Path.Combine(output, "index.json")) && Clean(), $"a scan of a converted folder doesn't stop the {time} import ({error})");
            }
            error = Dump(() => HeldFile.Briefly(Path.Combine(output, "level35")));
            Check(error == null && Clean(), $"nor one of the folder it replaces ({error})");
            if (OperatingSystem.IsMacOS()) // Windows would refuse the move already
            {
                HeldFile.Lock("uchg", Directory.GetFiles(Path.Combine(output, "level35"))[0]);
                error = Dump(() => { });
                Check(error == null && Directory.Exists(Path.Combine(output, "level35")), $"old files that can't be deleted don't undo an import that worked ({error})");
                HeldFile.Lock("-R", "nouchg", output);
            }

            // REROLL's own code, decompiled: its text is deleted after the DLL is in place.
            if (KnownCopy("REROLL scanned") is not { } copy) return;
            var root = Path.Combine(scratch, "held import");
            var import = new GameImport(copy, root) { Code = new GameImport.CodeInputs { SourcesJson = NoSources, EditListJson = NoEdits } };
            import.Log = line => { if (line.StartsWith("[rebuild] compile:")) HeldFile.Briefly(Directory.GetFiles(Path.Combine(root, "code/decompiled"), "*.cs")[0]); };
            error = Error(() => import.Run()); // the fixture's art stops it at the next stage
            Check(GameImport.Done(root, GameImport.GameCode(copy)).Contains("code") && !Directory.Exists(Path.Combine(root, "code/decompiled")), $"a scan of the decompiled text doesn't undo the finished game code ({error})");
        });
    }

    /// An .iso with the two files setup checks, made "known" by swapping the expected hashes.
    string Disc(out Action restore)
    {
        const int Sector = 2048;
        const uint Data = 2u << 30; // FILE_01.BIN: a hole in the file, long enough to hash that the import is still running
        var image = new byte[21 * Sector];
        "\u0001CD001"u8.CopyTo(image.AsSpan(16 * Sector));
        BitConverter.TryWriteBytes(image.AsSpan(16 * Sector + 158), 18u);
        BitConverter.TryWriteBytes(image.AsSpan(16 * Sector + 166), (uint)Sector);
        int at = 18 * Sector;
        uint lba = 19;
        foreach (var name in new[] { "SYSTEM.CNF", "SLUS_210.08", "FILE_01.BIN" })
        {
            var entry = System.Text.Encoding.ASCII.GetBytes(name + ";1");
            image[at] = (byte)(34 + entry.Length + entry.Length % 2);
            BitConverter.TryWriteBytes(image.AsSpan(at + 2), lba);
            BitConverter.TryWriteBytes(image.AsSpan(at + 10), name == "FILE_01.BIN" ? Data : 7u);
            image[at + 32] = (byte)entry.Length;
            entry.CopyTo(image, at + 33);
            at += image[at];
            if (name != "FILE_01.BIN") "fixture"u8.CopyTo(image.AsSpan((int)lba * Sector));
            lba++;
        }
        var path = Path.Combine(scratch, "Katamari (USA) é.iso");
        File.WriteAllBytes(path, image);
        using (var file = File.OpenWrite(path)) file.SetLength(image.Length + (long)Data);
        var known = (Dictionary<string, string>)typeof(SetupScreen).GetField("UsDisc", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        var before = known.ToList();
        foreach (var (name, _) in before) known[name] = Convert.ToHexString(SHA256.HashData("fixture"u8)).ToLowerInvariant();
        var program = UsImport.Expected["SLUS_210.08"];
        UsImport.Expected["SLUS_210.08"] = known["SLUS_210.08"];
        restore = () => { foreach (var (name, hash) in before) known[name] = hash; UsImport.Expected["SLUS_210.08"] = program; };
        return path;
    }

    static Dictionary<string, bool> Switches(SetupScreen screen) =>
        (Dictionary<string, bool>)typeof(SetupScreen).GetField("toggles", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(screen);
    static void Step(SetupScreen screen, int step)
    {
        typeof(SetupScreen).GetField("step", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(screen, step);
        typeof(SetupScreen).GetMethod("Render", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(screen, null);
    }

    // The page looks for the files every two seconds.
    static void Poll(SetupScreen screen) =>
        typeof(SetupScreen).GetMethod("Process", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(screen, new object[] { 2.5 });

    async Task Discs()
    {
        var iso = Disc(out var restore);
        var (host, screen) = await Open("--reroll-dir", Copy("REROLL discs"));
        Step(screen, 2);
        var size = host.Size;
        host.Size = new Vector2(680, 470); // setup's own size (Launcher)
        await Frames(4);
        float right = ButtonNamed(host, "Skip for now").GetGlobalRect().End.X;
        Check(right > 400 && right <= 680, $"the disc page's buttons fit the window (end at {right} of 680)");
        host.Size = size;
        await Frames();
        var archive = Path.Combine(scratch, "Katamari (USA).7z");
        File.WriteAllText(archive, "fixture");
        Drop(archive);
        await Frames();
        Check(Shown(host).Contains(".iso") && Shown(host).Contains("Katamari (USA).7z"), "a dropped file that isn't a disc image says so");
        Drop(iso);
        await Frames();
        Check(Shown(host).Contains("Known disc"), "a dropped US disc is recognised");
        Check(!Shown(host).Contains("Katamari (USA).7z"), "and the message about the other file goes");
        Check(Switches(screen)["dub"] && Switches(screen)["voices"] && Switches(screen)["signs"], "a dropped US disc turns its extras on in Chef's choice");
        host.QueueFree();
        await Frames();
        restore();
    }

    /// Names that hold what setup's rows use for colours and bold type.
    async Task OddNames()
    {
        var iso = Disc(out var restore);
        var disc = Path.Combine(scratch, "Katamari [b](USA) [lb].iso");
        File.Move(iso, disc);
        var copy = Copy("[b]REROLL [x] [color=red]");
        var (host, screen) = await Open("--reroll-dir", copy);
        Step(screen, 1);
        Check(Shown(host).Contains(Path.GetFileName(copy)), "a REROLL folder's name is shown as it is, brackets too");
        Step(screen, 2);
        Drop(disc);
        await Frames();
        Check(Shown(host).Contains(Path.GetFileName(disc)), "so is a disc image's");
        screen.ShowSettings("US disc extras");
        await Frames();
        Check(Shown(host).Contains(Path.GetFileName(disc)), "and in Settings");
        host.QueueFree();
        await Frames();
        (host, screen) = await Open("--reroll-dir", copy);
        screen.ShowSettings("US disc extras");
        await Frames();
        Check(Shown(host).Contains("NEEDS DISC") && !Shown(host).Contains("[color"), "setup's own colours still work");
        host.QueueFree();
        await Frames();
        restore();
    }

    /// The last page at setup's own size (Launcher), in this system's font.
    Task ReadyFits(Control host, SetupScreen screen) => PageFits(host, screen, 5, "Ready to roll");

    async Task PageFits(Control host, SetupScreen screen, int step, string page)
    {
        var size = host.Size;
        host.Size = new Vector2(680, 470);
        Step(screen, step);
        await Frames(4);
        var scroll = All<ScrollContainer>(host).First();
        double high = scroll.GetVScrollBar().MaxValue;
        Check(high > 200 && scroll.Size.Y > 300 && high <= scroll.Size.Y, $"{page} fits without scrolling ({high} of {scroll.Size.Y} high)");
        host.Size = size;
        await Frames();
    }

    /// Return on "Ready" only ever goes on. Tab leads to "Back", as on every page, and Return goes back from there;
    /// the preset page is then one Return away from "Ready" again, with nothing built anew.
    async Task ReadyKeys(SetupScreen screen)
    {
        string Focused() => (GetTree().Root.GuiGetFocusOwner() as Button)?.Text;
        int At() => (int)Field(screen, "step");
        async Task Press(Key key, int times = 1)
        {
            for (int i = 0; i < times; i++)
                foreach (bool down in new[] { true, false }) Input.ParseInputEvent(new InputEventKey { Keycode = key, Pressed = down });
            Input.FlushBufferedEvents();
            await Frames();
        }
        await Frames();
        foreach (int presses in new[] { 1, 3 })
        {
            var focus = Focused();
            await Press(Key.Enter, presses);
            Check(focus == "Continue" && At() == 5, $"{presses} presses of Return on Ready, on {focus}: page {At()}, Ready to roll");
            Step(screen, 4);
            await Frames();
        }
        await Press(Key.Tab);
        var tabbed = Focused();
        await Press(Key.Enter);
        Check(tabbed == "Back" && At() == 3 && Focused() == "Build", $"Tab goes to {tabbed}, and Return there to page {At()}, on {Focused()}");
        await Press(Key.Enter);
        Check(At() == 4 && !screen.Building && Focused() == "Continue", $"and Return again to page {At()}, on {Focused()}{(screen.Building ? ", building" : "")}");
    }

    async Task AfterTheBuild()
    {
        var before = System.Environment.GetEnvironmentVariable("KATAMARI_GAME_DATA");
        var iso = Disc(out var restore);
        try
        {
            var copy = Copy("REROLL built");
            var root = Built("built", copy, "unity", "audio");
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", root);
            var (host, screen) = await Open("--reroll-dir", copy);
            Step(screen, 4);
            await Until(() => Shown(host).Contains("Ready"), 10);
            Check(Shown(host).Contains("Ready"), "a finished build shows Ready");
            await ReadyKeys(screen);
            await ReadyFits(host, screen);
            Step(screen, 2);
            Drop(iso);
            await Frames();
            Step(screen, 4);
            await Until(() => Shown(host).Contains("Ready"), 10);
            // The fixture's FILE_01.BIN is blank, so checking it must fail, and say so.
            Check(Shown(host).Contains("Couldn't add the US disc extras"), "a disc added after the build is imported, not just ticked");
            Check(Shown(host).Contains("FILE_01.BIN") && Shown(host).Contains("damaged or incomplete. The game is ready without them"), "and the message says that the disc is damaged, then that the game is ready");
            Check(ButtonNamed(host, "Try the disc again") != null, "a disc that failed can be tried again");
            ButtonNamed(host, "Try the disc again")?.EmitSignal(BaseButton.SignalName.Pressed);
            Check(screen.Building && Shown(host).Contains("Building your") && !Shown(host).Contains("Couldn't add"), "and while it is, the page doesn't say that it failed");
            await Until(() => Shown(host).Contains("Ready"), 10);
            Check(Shown(host).Contains("Couldn't add the US disc extras"), "but says so when it fails again");

            var other = Copy("REROLL other");
            Step(screen, 1);
            Drop(other);
            await Frames();
            Step(screen, 4);
            Check(screen.Building && !Shown(host).Contains("Couldn't add"), "nor while another copy is built");
            await Until(() => Shown(host).Contains("Ready"), 10);
            Check(GameImport.ReadRecord(root)["reroll"].GetValue<string>() == other, "another copy chosen after the build is the one the game uses");
            if (!OperatingSystem.IsWindows())
            {
                var locked = Path.Combine(scratch, "locked");
                Directory.CreateDirectory(locked);
                File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", Path.Combine(locked, "game-data"));
                Step(screen, 1);
                Drop(copy);
                await Frames();
                Step(screen, 4);
                await Until(() => Shown(host).Contains("The build stopped"), 10);
                Check(Shown(host).Contains(Path.Combine(locked, "game-data")), "a game data folder that can't be written is named");
                Check(!Shown(host).Contains("✗"), "and no step gets a cross for it");
            }
            host.QueueFree();
            await Frames();
        }
        finally
        {
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", before);
            restore();
        }
    }

    async Task Unsupported()
    {
        // The fixture's game code is no build setup knows, as after a Steam update.
        var (host, _) = await Open("--reroll-dir", Copy("REROLL updated"), "--reason", "changed");
        Check(Shown(host).Contains("isn't supported yet"), "opened by a REROLL update, setup says the new version isn't supported");
        Check(!Shown(host).Contains("needs rebuilding"), "and doesn't promise that a rebuild helps");
        await Press(host, "Start");
        Check(Shown(host).Contains("isn't supported yet"), "the page of an unknown version says so too");
        host.QueueFree();
        await Frames();
    }

    async Task OldExtras()
    {
        var before = System.Environment.GetEnvironmentVariable("KATAMARI_GAME_DATA");
        var import = System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT");
        UnityEngine.Application.UserRoot = Path.Combine(scratch, "old extras user");
        Directory.CreateDirectory(UnityEngine.Application.UserRoot);
        Platform.GameSettings.Set("usDub", true);
        try
        {
            var copy = Copy("REROLL extras");
            var root = Built("old extras", copy, "unity", "audio", "us");
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", root);
            async Task<(Control, SetupScreen)> Setup()
            {
                var (host, screen) = await Open("--reroll-dir", copy, "--reason", "update");
                SettingsOverlay.WireSetup(screen, () => { });
                Step(screen, 2);
                await Frames();
                return (host, screen);
            }

            var (host, screen) = await Setup();
            Check(!Shown(host).Contains("US options stay off") && !Shown(host).Contains("disc again"), "extras this version made aren't called off");
            host.QueueFree();
            await Frames();

            // An older importer made everything; the rebuild has no disc to redo the extras from.
            var record = GameImport.ReadRecord(root);
            record["version"] = GameImport.Version - 1;
            File.WriteAllText(Path.Combine(root, GameImport.RecordName), record.ToJsonString());
            (host, screen) = await Setup();
            Check(!Shown(host).Contains("US options stay off") && Shown(host).Contains("disc again"), "extras an older version made: setup says they need the disc again");
            Check(ButtonNamed(host, "Choose disc image…") != null, "and offers to add it");
            Check(Switches(screen)["dub"], "the dub that was on stays on");
            record["version"] = GameImport.Version;
            record["stages"] = new JsonArray("unity", "audio"); // as the rebuild leaves it
            File.WriteAllText(Path.Combine(root, GameImport.RecordName), record.ToJsonString());
            Step(screen, 4);
            await Until(() => Shown(host).Contains("Ready"), 10);
            Check(!Shown(host).Contains("skipped") && Shown(host).Contains("disc again"), "after the rebuild the build page still says so, not 'skipped'");
            host.QueueFree();
            await Frames();

            System.Environment.SetEnvironmentVariable("KATAMARI_IMPORT", Path.Combine(root, "cs"));
            File.WriteAllText(Path.Combine(root, "us/voices/fixture.wav"), "fixture");
            SettingsOverlay.Open("US disc extras");
            await Frames();
            Check(Shown(GetTree().Root).Contains("Needs the disc again"), "and so do the game's Settings");
            SettingsOverlay.Close();
            await Frames();
        }
        finally
        {
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", before);
            System.Environment.SetEnvironmentVariable("KATAMARI_IMPORT", import);
        }
    }

    /// The game's "Run setup again", with REROLL somewhere Steam doesn't put it; and a
    /// first run (settings.json gone) over game data that has the US extras.
    async Task RunAgain()
    {
        if (KnownCopy("REROLL elsewhere") is not { } copy) return;
        var before = System.Environment.GetEnvironmentVariable("KATAMARI_GAME_DATA");
        var window = GetTree().Root;
        UnityEngine.Application.UserRoot = Path.Combine(scratch, "run again user");
        Directory.CreateDirectory(UnityEngine.Application.UserRoot);
        try
        {
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", Built("elsewhere", copy, "unity", "audio", "us"));
            SettingsOverlay.Open("Advanced");
            await Frames();
            await Press(window, "Run setup again…");
            await Press(window, "Start");
            Check(Shown(window).Contains("REROLL elsewhere") && ButtonNamed(window, "Continue") is { Disabled: false },
                "setup run again from the game starts from the copy the game was built from");
            SettingsOverlay.Close();
            await Frames();

            // The same with its drive unplugged, and plugged in again.
            Directory.Move(copy, copy + " away");
            SettingsOverlay.Open("Advanced");
            await Frames();
            await Press(window, "Run setup again…");
            await Press(window, "Start");
            Check(Shown(window).Contains("REROLL elsewhere") && !Shown(window).Contains("isn't on this"), "run again while that copy is gone, setup names its folder");
            Directory.Move(copy + " away", copy);
            Poll((SetupScreen)typeof(SettingsOverlay).GetField("screen", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null));
            await Frames();
            Check(Shown(window).Contains("Known version") && ButtonNamed(window, "Continue") is { Disabled: false }, "and finds it when it is put back");
            SettingsOverlay.Close();
            await Frames();

            var (host, screen) = await Open("--reroll-dir", copy, "--reason", "update");
            SettingsOverlay.WireSetup(screen, () => { });
            Check(Switches(screen)["dub"], "a first run over data with the US extras has them on in Chef's choice");
            screen.Close();
            Check(Platform.GameSettings.UsDub && Platform.GameSettings.UsVoices && Platform.GameSettings.UsSigns, "and saves them on");
            host.QueueFree();
            await Frames();
        }
        finally { System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", before); }
    }

    /// A data file whose damage only shows while it is converted.
    async Task DamagedInside()
    {
        // One whose first bytes are damaged: it isn't passed over, as a file that isn't REROLL's is.
        var broken = Copy("REROLL with a damaged start");
        File.WriteAllText(Path.Combine(broken, "katamari_Data/StreamingAssets/StandaloneWindows/st1"), "XXXXXXXX, and more");
        var dump = new UnityDump(Path.Combine(broken, "katamari_Data"), Path.Combine(scratch, "dump of a damaged start"), ClassLayouts.Embedded()) { Log = _ => { } };
        int bad = dump.Run(new[] { "bundle/st1", "bundle/st1.bak" });
        Check(bad == 1 && dump.FirstFailure?.File == "st1", $"a listed file without its header fails the conversion, by name ({bad}: {dump.FirstFailure?.File ?? "no name"})");
        if (KnownCopy("REROLL damaged inside") is not { } copy) return;
        var before = System.Environment.GetEnvironmentVariable("KATAMARI_GAME_DATA");
        try
        {
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", Path.Combine(scratch, "from damaged"));
            // Starts as a bundle does, and nothing after that makes sense.
            var bundle = Path.Combine(copy, "katamari_Data/StreamingAssets/StandaloneWindows/m_10_abcde");
            File.WriteAllBytes(bundle, "UnityFS\0"u8.ToArray().Concat(new byte[] { 0, 0, 0, 6 }).Concat("5.x.x\0"u8.ToArray()).ToArray());
            var (host, screen) = await Open("--reroll-dir", copy);
            Step(screen, 4);
            await Until(() => Shown(host).Contains("The build stopped"), 60);
            var lines = Shown(host).Split('\n').ToList();
            var problem = lines.Find(l => l.StartsWith("Couldn't convert")) ?? "";
            Check(problem.Contains("m_10_abcde") && problem.Contains("ownload REROLL again"), "a file that can't be converted is named, with what to do: " + problem);
            string Mark(string row) => lines[lines.IndexOf(row) - 1];
            Check(Mark("Read art and stages") == "✗", $"and its step isn't ticked off ({Mark("Read art and stages")})");
            Check(Mark("Check your copy") == "✓" && Mark("List the sounds") == "○", $"the ones before and after are as they were ({Mark("Check your copy")} {Mark("List the sounds")})");

            // With a gap the first step finds it, before anything is converted.
            File.WriteAllBytes(bundle, "UnityFS\0"u8.ToArray().Concat(new byte[1 << 20]).ToArray());
            await Press(host, "Try again");
            await Until(() => Shown(host).Contains("m_10_abcde has a long blank part"), 20);
            lines = Shown(host).Split('\n').ToList();
            Check(Mark("Check your copy") == "✗" && Mark("Read art and stages") == "○", $"a gap fails the first step ({Mark("Check your copy")} {Mark("Read art and stages")})");
            File.Delete(bundle);
            await Press(host, "Try again");
            await Until(() => Shown(host).Contains("copy of REROLL is incomplete"), 20);
            lines = Shown(host).Split('\n').ToList();
            Check(Mark("Check your copy") == "✗" && lines.Exists(l => l.Contains("incomplete: m_10_abcde")) && ButtonNamed(host, "Use it anyway") == null, $"so does a missing file, with no way past it ({Mark("Check your copy")})");
            host.QueueFree();
            await Frames();
        }
        finally { System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", before); }
    }

    /// Setup opened with the key held, over a build with nothing known to be missing: a file is damaged inside.
    async Task RebuildEverything()
    {
        if (KnownCopy("REROLL damaged data") is not { } copy) return;
        var before = System.Environment.GetEnvironmentVariable("KATAMARI_GAME_DATA");
        try
        {
            var root = Built("damaged", copy, "unity", "audio", "us");
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", root);
            var (host, screen) = await Open("--reroll-dir", copy, "--reason", "option");
            Step(screen, 4);
            await Until(() => Shown(host).Contains("Ready"), 20);
            Check(Shown(host).Contains("already complete"), "a build with nothing to do says so");
            Check(ButtonNamed(host, "Continue") is { Disabled: false }, "and goes on as before");
            await Press(host, "Rebuild everything");
            // The fixture's files aren't REROLL's: the rebuild stops at the first stage, so it did start.
            await Until(() => Shown(host).Contains("The build stopped"), 60);
            Check(Shown(host).Contains("The build stopped"), "Rebuild everything converts the art and stages again");
            Check(GameImport.Done(root, GameImport.GameCode(copy)).SetEquals(new[] { "us" }), "from the first stage, and keeps the US disc's extras");
            Check(Launcher.CheckGameData(root).Reason == "unfinished", $"quit now, the next start carries on with it ({Launcher.CheckGameData(root).Reason})");
            Step(screen, 0);
            Check(ButtonNamed(host, "Start") != null && ButtonNamed(host, "Back to game") == null, "and the first page has no way back to a game without its data");
            host.QueueFree();
            await Frames();

            // With the disc at hand its extras are made again too.
            root = Built("damaged, with the disc", copy, "unity", "audio", "us");
            try { new GameImport(copy, root) { StartOver = true, UsDiscPath = Path.Combine(scratch, "a disc.iso") }.Run(); }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException) { }
            Check(GameImport.Done(root, GameImport.GameCode(copy)).Count == 0, "Rebuild everything with the US disc makes its extras again as well");

            // A copy that can't be built from leaves what is there.
            root = Built("damaged, no copy", copy, "unity", "audio");
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", root);
            (host, screen) = await Open("--reroll-dir", copy, "--reason", "option");
            Step(screen, 4);
            await Until(() => Shown(host).Contains("Ready"), 20);
            File.Delete(Path.Combine(copy, "katamari_Data/level7"));
            await Press(host, "Rebuild everything");
            await Until(() => Shown(host).Contains("The build stopped"), 20);
            Check(Shown(host).Contains("level7") && Launcher.CheckGameData(root).Reason == null, "an incomplete copy stops it before anything is dropped");
            Step(screen, 0);
            Check(ButtonNamed(host, "Back to game") is { Disabled: false }, "and the player can still go back to the game");
            Step(screen, 1);
            Drop(Copy("REROLL unknown, not built"));
            Step(screen, 0);
            Check(ButtonNamed(host, "Back to game") is { Disabled: false }, "also with another copy picked, which that game doesn't use");
            File.WriteAllText(Path.Combine(copy, "katamari_Data/level7"), "fixture");
            host.QueueFree();
            await Frames();
        }
        finally { System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", before); }
    }

    /// The same over a running game, which reads those files and holds its code: the next start does it.
    async Task RebuildFromTheGame()
    {
        if (KnownCopy("REROLL being played") is not { } copy) return;
        var before = System.Environment.GetEnvironmentVariable("KATAMARI_GAME_DATA");
        var window = GetTree().Root;
        UnityEngine.Application.UserRoot = Path.Combine(scratch, "rebuild user");
        Directory.CreateDirectory(UnityEngine.Application.UserRoot);
        try
        {
            var root = Built("being played", copy, "unity", "audio", "us");
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", root);
            async Task ToTheBuild()
            {
                SettingsOverlay.Open("Advanced");
                await Frames();
                await Press(window, "Run setup again…");
                Step((SetupScreen)typeof(SettingsOverlay).GetField("screen", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null), 4);
                await Until(() => Shown(window).Contains("Ready"), 20);
            }
            await ToTheBuild();
            Check(ButtonNamed(window, "Rebuild everything") == null, "the game's own files aren't replaced under it");
            await Press(window, "Rebuild at the next start");
            var code = GameImport.GameCode(copy);
            Check(Shown(window).Contains("the next time") && GameImport.Done(root, code).IsSupersetOf(GameImport.Stages), "the rebuild waits for the next start, and the page says so");
            SettingsOverlay.Close();
            await Frames();
            await ToTheBuild();
            Check(GameImport.Done(root, code).IsSupersetOf(GameImport.Stages) && ButtonNamed(window, "Rebuild at the next start") == null, "setup run again in the game leaves it for then");
            SettingsOverlay.Close();
            await Frames();
            // As a US disc added meanwhile writes the record again.
            new GameImport(copy + "/.", root).Run();
            var next = Launcher.CheckGameData(root);
            Check(next.Reason == "rebuild", $"the next start opens setup for it ({next.Reason ?? "the game"})");

            var (host, screen) = await Open("--reroll-dir", copy, "--reason", "rebuild");
            Check(Shown(host).Contains("asked"), "which says why");
            Check(ButtonNamed(host, "Back to game") is { Disabled: false }, "and still lets the player play first: the game is whole");
            Step(screen, 4);
            await Until(() => Shown(host).Contains("The build stopped"), 60);
            Check(GameImport.Done(root, code).SetEquals(new[] { "us" }), "and starts over");
            Step(screen, 0);
            await Frames();
            Check(ButtonNamed(host, "Start") != null && ButtonNamed(host, "Back to game") == null, "with no way back to a game half rebuilt");
            host.QueueFree();
            await Frames();
        }
        finally { System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", before); }
    }

    async Task ClosedWhileBuilding()
    {
        if (KnownCopy("REROLL in game") is not { } copy) return;
        var before = System.Environment.GetEnvironmentVariable("KATAMARI_GAME_DATA");
        var import = System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT");
        var iso = Disc(out var restore);
        var window = GetTree().Root;
        UnityEngine.Application.UserRoot = Path.Combine(scratch, "in game user");
        Directory.CreateDirectory(UnityEngine.Application.UserRoot);
        try
        {
            var root = Built("in game", copy, "unity", "audio");
            File.Delete(Path.Combine(root, "us/voices/manifest.json"));
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", root);
            System.Environment.SetEnvironmentVariable("KATAMARI_IMPORT", Path.Combine(root, "cs"));
            async Task RunSetupAgain()
            {
                await Press(window, "Run setup again…");
                await Press(window, "Start");
                Drop(copy);
                await Frames();
                await Press(window, "Continue");
                Drop(iso);
                await Frames();
                await Press(window, "Continue");
                await Press(window, "Build");
            }
            SettingsOverlay.Open("Advanced");
            await Frames();
            await RunSetupAgain();
            Check(Shown(window).Contains("Building your"), "setup run again from the game's Settings is importing");
            Check(GetTree().Root.GuiGetFocusOwner() is Button { Text: "Building…", Disabled: true }, "a second press on Build doesn't go back");
            SettingsOverlay.Close();
            await Frames();
            Check(!SettingsOverlay.IsOpen && !GetTree().Paused, "Settings closes and the game goes on meanwhile");
            SettingsOverlay.Open("Advanced");
            await Frames();
            bool resumed = Shown(window).Contains("Building your");
            Check(resumed, "opened again, Settings shows the import still running");
            // Before the fix, nothing stopped a second import into the same folder.
            if (!resumed) await RunSetupAgain();
            await Until(() => Shown(window).Contains("Couldn't add"), 60);
            Check(Shown(window).Contains("Couldn't add"), "and its result when it ends");

            await Press(window, "Try the disc again");
            var importing = (SetupScreen)typeof(SettingsOverlay).GetField("screen", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            SettingsOverlay.Close();
            Check(importing.Building, "the import goes on after Settings closes");
            // On the bird's options or the pause screen meanwhile.
            bool retry = !Platform.GameSettings.PauseRetry;
            Platform.GameSettings.Set("pauseRetry", retry);
            await Until(() => !importing.Building, 60);
            await Frames();
            Check(!SettingsOverlay.IsOpen && !GetTree().Paused, "an import that ends while Settings is closed doesn't open it");
            SettingsOverlay.Open();
            await Frames();
            Check(Shown(window).Contains("Couldn't add"), "a failure while it was closed shows the next time it opens");
            await Press(window, "Continue");
            await Press(window, "Settings");
            var shown = (Dictionary<string, bool>)Field(importing, "toggles");
            Check(InGame() == importing && shown["pauseretry"] == retry, $"and its Settings show a switch as it was set meanwhile (Retry {(shown["pauseretry"] ? "on" : "off")})");
            SettingsOverlay.Close();
            await Frames();
            SettingsOverlay.Open();
            await Frames();
            Check(!Shown(window).Contains("Couldn't add") && Shown(window).Contains("Preset"), "once seen, Settings opens as usual");
            SettingsOverlay.Close();
            await Frames();
        }
        finally
        {
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", before);
            System.Environment.SetEnvironmentVariable("KATAMARI_IMPORT", import);
            restore();
        }
    }

    static void Call(SetupScreen screen, string method, params object[] args) =>
        typeof(SetupScreen).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(screen, args);
    static object Field(SetupScreen screen, string field) =>
        typeof(SetupScreen).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(screen);
    static SetupScreen InGame() =>
        (SetupScreen)typeof(SettingsOverlay).GetField("screen", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);

    /// A scratch profile and game data for one check; both are put back afterwards.
    async Task With(string name, string[] stages, Func<string, string, Task> run)
    {
        var before = System.Environment.GetEnvironmentVariable("KATAMARI_GAME_DATA");
        var import = System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT");
        UnityEngine.Application.UserRoot = Path.Combine(scratch, name + " user");
        Directory.CreateDirectory(UnityEngine.Application.UserRoot);
        try
        {
            var copy = Copy("REROLL " + name);
            var root = Built(name, copy, stages);
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", root);
            System.Environment.SetEnvironmentVariable("KATAMARI_IMPORT", Path.Combine(root, "cs"));
            await run(copy, root);
        }
        finally
        {
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", before);
            System.Environment.SetEnvironmentVariable("KATAMARI_IMPORT", import);
        }
    }

    /// The game's Settings: US extras that need the disc again are imported from it; whole ones are used as they are.
    async Task DiscAgain()
    {
        var iso = Disc(out var restore);
        var window = GetTree().Root;
        try
        {
            foreach (var (what, manifest, recorded, lost) in new[] { ("left behind", true, false, false), ("cut short", false, false, false), ("in part", true, false, true), ("whole", true, true, false) })
                await With("extras " + what, recorded || lost ? new[] { "unity", "audio", "us" } : new[] { "unity", "audio" }, async (copy, root) =>
                {
                    File.WriteAllText(Path.Combine(root, "us/voices/fixture.wav"), "fixture");
                    if (!manifest) File.Delete(Path.Combine(root, "us/voices/manifest.json"));
                    if (lost) File.Delete(Path.Combine(root, "us/films/films.json"));
                    Platform.GameSettings.Set("usDub", true);
                    Platform.GameSettings.Set("usVoices", false);
                    Platform.GameSettings.Set("usSigns", true);
                    SettingsOverlay.Open("US disc extras");
                    await Frames();
                    var screen = InGame();
                    Check(Shown(window).Contains("Needs the disc again") == !recorded, $"extras {what}: Settings says {(recorded ? "nothing of the disc" : "that they need the disc again")}");
                    if (recorded)
                    {
                        await Press(window, "Remove");
                        Check(!Platform.GameSettings.UsDub, "Remove turns the dub off");
                        Call(screen, "UseDiscFile", iso);
                        await Frames();
                        Check(Platform.GameSettings.UsDub && ButtonNamed(window, "Remove") != null, "extras whole: the disc added back turns them on without an import");
                    }
                    else
                    {
                        Call(screen, "StartSetupAgain");
                        Step(screen, 2);
                        await Frames();
                        Drop(iso);
                        await Frames();
                        Check(Shown(window).Contains("Known disc") && !Shown(window).Contains("disc again"), $"extras {what}: the disc page takes the disc");
                        // The extras play on until the import: trying the presets changes them, and going back brings them back.
                        Step(screen, 3);
                        await Card(window, "Original REROLL");
                        Check(UsSaved() == (false, false, false), $"extras {what}: Original REROLL turns them off ({UsSaved()})");
                        await Card(window, "Chef's choice");
                        Check(UsSaved() == (true, false, true), $"extras {what}: and back, they are as the player had them ({UsSaved()})");
                        Step(screen, 4);
                        await Until(() => !screen.Building, 60);
                        await Frames();
                        // The fixture's FILE_01.BIN is blank, so an import that reads the disc fails, and says so.
                        Check(Shown(window).Contains("Couldn't add the US disc extras"), $"extras {what}: and the build imports it");
                        Check(UsSaved() == (true, false, true), $"extras {what}: a failed import leaves the switches alone ({UsSaved()})");
                        // What a finished import does.
                        foreach (var made in new[] { "us/voices/manifest.json", "us/films/films.json" }) File.WriteAllText(Path.Combine(root, made), "{}");
                        Imported(root);
                        Call(screen, "ApplyDisc");
                        Check(UsSaved() == (true, false, true), $"extras {what}: and so does one that worked ({UsSaved()})");
                    }
                    SettingsOverlay.Close();
                    await Frames();
                });
        }
        finally { restore(); }
    }

    static (bool Dub, bool Voices, bool Signs) UsSaved() => (Platform.GameSettings.UsDub, Platform.GameSettings.UsVoices, Platform.GameSettings.UsSigns);

    static void Imported(string root)
    {
        var record = GameImport.ReadRecord(root);
        record["stages"] = new JsonArray("unity", "audio", "us");
        File.WriteAllText(Path.Combine(root, GameImport.RecordName), record.ToJsonString());
    }

    async Task Card(Node page, string title)
    {
        All<Button>(page).First(b => b.ToggleMode && b is not CheckButton && !b.IsQueuedForDeletion() && Shown(b).Contains(title)).EmitSignal(BaseButton.SignalName.Pressed);
        await Frames();
    }

    /// US extras in use with all three switches off by the player's own hand: the disc added again leaves them off.
    async Task OffByHand()
    {
        var iso = Disc(out var restore);
        void Off() { foreach (var name in new[] { "usDub", "usVoices", "usSigns" }) Platform.GameSettings.Set(name, false); }
        try
        {
            await With("off by hand", new[] { "unity", "audio" }, async (copy, root) =>
            {
                Off();
                var (host, screen) = await Open("--reroll-dir", copy, "--reason", "update");
                SettingsOverlay.WireSetup(screen, () => { });
                Step(screen, 2);
                await Frames();
                Drop(iso);
                await Frames();
                Check(Shown(host).Contains("Known disc") && UsSaved() == (false, false, false), $"setup: switches off by hand stay off ({UsSaved()})");
                await Press(host, "Remove");
                Drop(iso);
                await Frames();
                Check(UsSaved() == (true, true, true), $"setup: a disc added after Remove turns them on ({UsSaved()})");
                host.QueueFree();
                await Frames();
            });
            // Quit in the films, the last part of the import: the voices are there, and nothing was ever turned on.
            await With("quit in the films", new[] { "unity", "audio" }, async (copy, root) =>
            {
                File.WriteAllText(Path.Combine(root, "us/voices/fixture.wav"), "fixture");
                File.Delete(Path.Combine(root, "us/films/films.json"));
                Off();
                SettingsOverlay.Open("US disc extras");
                await Frames();
                var screen = InGame();
                Call(screen, "StartSetupAgain");
                Step(screen, 2);
                await Frames();
                Drop(iso);
                await Frames();
                File.WriteAllText(Path.Combine(root, "us/films/films.json"), "{}");
                Imported(root);
                Call(screen, "ApplyDisc");
                Check(UsSaved() == (true, true, true), $"in the game, an import that was quit in its films, and is done now: {UsSaved()}");
                SettingsOverlay.Close();
                await Frames();
            });
            // The same, with the disc kept for the next start; and one that waits, taken out again.
            foreach (bool remove in new[] { false, true })
                await With("a disc that waited, " + remove, new[] { "unity", "audio" }, async (copy, root) =>
                {
                    File.WriteAllText(Path.Combine(root, "us/voices/fixture.wav"), "fixture");
                    if (!remove) File.Delete(Path.Combine(root, "us/films/films.json"));
                    Off();
                    if (remove) Platform.GameSettings.Set("usVoices", true);
                    Platform.GameSettings.Set("usDiscWaiting", iso);
                    SettingsOverlay.Open("US disc extras");
                    await Frames();
                    var screen = InGame();
                    if (remove)
                    {
                        Call(screen, "StartSetupAgain");
                        Step(screen, 2);
                        await Frames();
                        await Press(GetTree().Root, "Remove");
                        Check(UsSaved() == (false, true, false) && Platform.GameSettings.GetString("usDiscWaiting", "") == "", $"a disc that waited over extras in use, taken out: those play on, and it doesn't wait again ({UsSaved()}, '{Platform.GameSettings.GetString("usDiscWaiting", "")}')");
                    }
                    else
                    {
                        File.WriteAllText(Path.Combine(root, "us/films/films.json"), "{}");
                        Imported(root);
                        Call(screen, "ApplyDisc");
                        Check(UsSaved() == (true, true, true), $"the disc of an import that was quit in its films waited, and is imported now: {UsSaved()}");
                    }
                    SettingsOverlay.Close();
                    await Frames();
                });
            foreach (bool whole in new[] { true, false })
                await With("off in game " + whole, new[] { "unity", "audio" }, async (copy, root) =>
                {
                    File.WriteAllText(Path.Combine(root, "us/voices/fixture.wav"), "fixture");
                    var manifest = Path.Combine(root, "us/voices/manifest.json");
                    if (!whole) File.Delete(manifest);
                    Off();
                    SettingsOverlay.Open("US disc extras");
                    await Frames();
                    var screen = InGame();
                    Call(screen, "StartSetupAgain");
                    Step(screen, 2);
                    await Frames();
                    Drop(iso);
                    await Frames();
                    File.WriteAllText(manifest, "{}");
                    Imported(root);
                    Call(screen, "ApplyDisc");
                    // A first import that was cut short never turned them on: off isn't the player's choice then.
                    Check(UsSaved() == (whole ? (false, false, false) : (true, true, true)), $"in the game, {(whole ? "off by hand" : "never imported whole")}: {UsSaved()}");
                    SettingsOverlay.Close();
                    await Frames();
                });
        }
        finally { restore(); }
    }

    /// A disc added from setup's own Settings, after the build.
    async Task DiscFromReady()
    {
        var iso = Disc(out var restore);
        try
        {
            await With("ready disc", new[] { "unity", "audio" }, async (copy, root) =>
            {
                File.Delete(Path.Combine(root, "us/voices/manifest.json"));
                var (host, screen) = await Open("--reroll-dir", copy);
                SettingsOverlay.WireSetup(screen, () => { });
                Step(screen, 4);
                Check(Shown(host).Contains("Safe to quit") && !Shown(host).Contains("Keep the US disc"), "without a disc the build is safe to quit, and that is all");
                await Until(() => Shown(host).Contains("Ready"), 10);
                Step(screen, 5);
                await Press(host, "Settings");
                Call(screen, "SettingsBack");
                await Frames();
                Check((int)Field(screen, "step") == 5, "Settings, with nothing added, goes back to Ready to roll");
                await Press(host, "Settings");
                Call(screen, "UseDiscFile", iso);
                await Frames();
                Call(screen, "SettingsBack");
                Check((int)Field(screen, "step") == 4 && screen.Building, "a disc added there is built before Play");
                Check(Shown(host).Contains("Keep the US disc where it is"), "and the page says what quitting then needs");
                await Until(() => !screen.Building, 60);
                await Frames();
                Check(Shown(host).Contains("Couldn't add the US disc extras"), "from that disc");

                // What the page then says to do: the same disc, added again in Settings.
                await Press(host, "Continue");
                Check((int)Field(screen, "step") == 5, "without its extras the game is ready");
                await Press(host, "Settings");
                await Press(host, "US disc extras");
                await Press(host, "Remove");
                Call(screen, "UseDiscFile", iso);
                await Frames();
                Call(screen, "SettingsBack");
                Check((int)Field(screen, "step") == 4 && screen.Building, "a disc that failed, added again in Settings, is tried again");
                await Until(() => !screen.Building, 60);
                await Frames(10);
                Check(!screen.Building && Shown(host).Contains("Couldn't add the US disc extras"), "once");

                // The other ways into a new import: the whole of setup again, and everything built anew.
                Call(screen, "StartSetupAgain");
                Step(screen, 4);
                Check(screen.Building && !Shown(host).Contains("Couldn't add"), "setup run again doesn't show the last import's failure while it builds");
                await Until(() => !screen.Building, 60);
                await Frames(10);
                await Press(host, "Rebuild everything");
                Check(screen.Building && !Shown(host).Contains("Couldn't add"), "nor does a rebuild of everything");
                await Until(() => !screen.Building, 60);
                await Frames(10);
                host.QueueFree();
                await Frames();
            });
        }
        finally { restore(); }
    }

    /// Another disc, chosen where setup asks for the US one again.
    async Task WrongDisc()
    {
        await With("wrong disc", new[] { "unity", "audio" }, async (copy, root) =>
        {
            Platform.GameSettings.Set("usDub", true);
            var junk = Path.Combine(scratch, "Another game.iso");
            File.WriteAllText(junk, "fixture");
            var (host, screen) = await Open("--reroll-dir", copy, "--reason", "update");
            SettingsOverlay.WireSetup(screen, () => { });
            Step(screen, 2);
            await Frames();
            Drop(junk);
            await Frames();
            Check(Shown(host).Contains("Another game.iso"), "a wrong disc is named");
            Check(Shown(host).Contains("Needs the disc again") && ButtonNamed(host, "Continue") is { Disabled: false } && ButtonNamed(host, "Choose disc image…") != null,
                "and the extras in use stay, with the way on");
            Check(Platform.GameSettings.UsDub && Platform.GameSettings.Get("usDisc", true), "and stay on");
            var iso = Disc(out var restore);
            Drop(iso);
            await Frames();
            Check(Shown(host).Contains("Known disc"), "the right one is taken then");
            Check(Switches(screen)["dub"] && !Switches(screen)["voices"] && Platform.GameSettings.UsDub && !Platform.GameSettings.UsVoices, "and leaves the dub on and the voices off, as the player had them");
            restore();
            host.QueueFree();
            await Frames();
        });
    }

    /// Ready to roll says what Play does: first launch, or a save to go on with.
    async Task WhatPlayDoes()
    {
        await With("play", new[] { "unity", "audio" }, async (copy, root) =>
        {
            var (host, screen) = await Open("--reroll-dir", copy);
            SettingsOverlay.WireSetup(screen, () => { });
            await ReadyFits(host, screen);
            Check(!Shown(host).Contains("logos") && !Shown(host).Contains("last game") && Shown(host).Contains("opening film") && Shown(host).Contains("2 · Tutorial"), "without a save: the film, then the tutorial");
            var saves = Path.Combine(UnityEngine.Application.UserRoot, "Saved/SaveGames/local/Save");
            Directory.CreateDirectory(saves);
            File.WriteAllText(Path.Combine(saves, "saveDataTWO"), "fixture");
            await ReadyFits(host, screen);
            Check(!Shown(host).Contains("last game") && Shown(host).Contains("choose a game"), "with one, but no last game on record: the save screen");
            Platform.GameSettings.Set("lastSlot", 0);
            await ReadyFits(host, screen);
            Check(!Shown(host).Contains("last game") && Shown(host).Contains("choose a game"), "with an empty last slot: the save screen");
            Platform.GameSettings.Set("lastSlot", 1);
            await ReadyFits(host, screen);
            Check(Shown(host).Contains("last game") && Shown(host).Contains("Press Start") && !Shown(host).Contains("logos"), "with the last game's: that one, then the title");
            Switches(screen)["autoload"] = false;
            await ReadyFits(host, screen);
            Check(!Shown(host).Contains("last game") && Shown(host).Contains("choose a game"), "with autoload off: the save screen");
            host.QueueFree();
            await Frames();
        });
    }

    /// Own switches are "Custom" beside the presets, and trying a preset doesn't lose them.
    async Task OwnChoices()
    {
        await With("own", new[] { "unity", "audio" }, async (copy, root) =>
        {
            var window = GetTree().Root;
            string Picked() => All<Button>(window).Where(b => Shown(b).Contains("›")).Select(Shown).FirstOrDefault() ?? "";
            async Task Turn(string way)
            {
                All<Button>(window).First(b => Shown(b).Contains("›")).GrabFocus();
                foreach (bool down in new[] { true, false }) Input.ParseInputEvent(new InputEventAction { Action = way, Pressed = down });
                await Frames(3);
            }
            async Task Flip(string label)
            {
                var row = All<RichTextLabel>(window).First(l => l.GetParsedText().StartsWith(label)).GetParent();
                var button = All<CheckButton>(row).Single();
                button.ButtonPressed = !button.ButtonPressed;
                await Frames();
            }
            (bool, bool) Own() => (Platform.GameSettings.Autosave, Platform.GameSettings.PlanetMenu);
            Platform.GameSettings.Set("language", "english"); // a profile older than the switches
            SettingsOverlay.Open("Play");
            await Frames();
            Check(Picked().Contains("Chef's choice"), "a profile without switches is Chef's choice, not Custom");
            await Flip("Quick menu");
            Check(Picked().Contains("Custom"), $"a row changed by hand shows Custom ({Picked()})");
            await Flip("Quick menu");
            Check(Picked().Contains("Chef's choice"), "changed back, it is Chef's choice again");
            await Flip("Quick menu");
            SettingsOverlay.Close();
            await Frames();
            Platform.GameSettings.Set("autosave", false);

            SettingsOverlay.Open("Play");
            await Frames();
            Check(Picked().Contains("Custom") && Platform.GameSettings.Preset == "chef", "and so does the next visit");
            await Turn("ui_right");
            Check(Picked().Contains("Chef's choice") && Own() == (true, true), $"Chef's choice, picked, turns its switches on ({Own()})");
            await Turn("ui_right");
            Check(Picked().Contains("Original") && Own() == (false, false) && Platform.GameSettings.Preset == "original" && !Platform.GameSettings.SmoothMotion, "Original REROLL turns them off");
            await Turn("ui_right");
            Check(Picked().Contains("Custom") && Own() == (false, false) && Platform.GameSettings.SmoothMotion && Platform.GameSettings.Preset == "chef", "Custom brings the player's own back");
            SettingsOverlay.Close();
            await Frames();

            // Setup's cards: the one already chosen changes nothing, and neither does trying the other.
            var (host, screen) = await Open("--reroll-dir", copy, "--reason", "option");
            SettingsOverlay.WireSetup(screen, () => { });
            Step(screen, 3);
            await Frames();
            Check(Shown(host).Contains("Custom") && ButtonNamed(host, "Undo my changes") != null, "the page says the switches are the player's own");
            await PageFits(host, screen, 3, "the Preset page");
            Check(!Shown(host).Contains("Nothing else") && !Shown(host).Contains("AS SHIPPED") && Shown(host).Contains("shadow and distance blur"), "the Original REROLL card names what the port adds to it");
            await Card(host, "Chef's choice");
            Check(Own() == (false, false) && Platform.GameSettings.SmoothMotion, "the chosen card, pressed again, changes nothing");
            await Card(host, "Original REROLL");
            Check(!Platform.GameSettings.SmoothMotion && Platform.GameSettings.Preset == "original", "the other card is applied");
            await Card(host, "Chef's choice");
            Check(Own() == (false, false) && Platform.GameSettings.SmoothMotion && Platform.GameSettings.Preset == "chef", "and going back brings the own switches back");
            await Press(host, "Undo my changes");
            Check(Own() == (true, true) && Platform.GameSettings.Preset == "chef" && !Shown(host).Contains("Custom"), $"plain Chef's choice can be had too ({Own()})");
            await Press(host, "Bring them back");
            Check(Own() == (false, false) && Shown(host).Contains("Custom") && Platform.GameSettings.Preset == "chef", "and the own switches again after it");
            host.QueueFree();
            await Frames();
        });
    }
}
