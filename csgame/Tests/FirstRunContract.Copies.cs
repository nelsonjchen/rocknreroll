using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Import;
using KatamariReroll.Setup;

namespace KatamariReroll.Tests;

/// REROLL copies that are damaged, half downloaded or gone, after a first good build as well as before one; the
/// pages that ask for another; and what an import that was stopped leaves behind.
public partial class FirstRunContract
{
    const string Bundles = "katamari_Data/StreamingAssets/StandaloneWindows", Managed = "katamari_Data/Managed", GameCode = Managed + "/Assembly-CSharp.dll";
    static readonly string RealReroll = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "../local/reroll"));

    static void Edit(string root, Action<JsonObject> change)
    {
        var record = GameImport.ReadRecord(root);
        change(record);
        File.WriteAllText(Path.Combine(root, GameImport.RecordName), record.ToJsonString());
    }
    static string Stopped(GameImport import)
    {
        try { import.Run(); return null; }
        catch (Exception e) { return $"{e.GetType().Name}: {e.Message}"; }
    }
    static void Blanked(string path, int from, int length)
    {
        using var file = File.OpenWrite(path);
        file.Position = from;
        file.Write(new byte[length]);
    }
    static bool CanGoOn(Node page) => ButtonNamed(page, "Continue") is { Disabled: false };

    /// REROLL downloaded again after a good build, and the download stopped: every file has its length, one has a hole.
    async Task DownloadedAgain()
    {
        if (KnownCopy("REROLL built once") is not { } copy || KnownCopy("REROLL downloaded again") is not { } moved) return;
        const int MB = 1 << 20;
        string In(string dir) => Path.Combine(dir, Bundles, "m_10_abcde");
        var bundle = "UnityFS\0"u8.ToArray().Concat(new byte[] { 0, 0, 0, 6 }).Concat("5.x.x\0"u8.ToArray()).Concat("2018.1.9f2\0"u8.ToArray())
            .Concat(new byte[] { 0, 0, 0, 0, 0, 0x40, 0, 0 }).Concat(Enumerable.Repeat((byte)7, 4 * MB)).Take(4 * MB).ToArray();
        foreach (var dir in new[] { copy, moved }) File.WriteAllBytes(In(dir), bundle);
        var root = Built("built once", copy, "unity", "audio");
        Edit(root, record => record["files"] = RerollCopy.Lengths(copy));
        string Folder() => GameImport.ReadRecord(root)["reroll"].GetValue<string>();

        Blanked(In(moved), 2 * MB, MB);
        var (missing, gaps) = RerollCopy.Look(moved);
        Check(missing.Count == 0 && gaps.Count == 0 && RerollCopy.Lengths(moved) == RerollCopy.Lengths(copy), "a bundle with a hole looks whole at a glance");
        var why = Stopped(new GameImport(moved, root));
        Check(why?.StartsWith("GapsException") == true && why.Contains("m_10_abcde"), $"a copy downloaded again with a hole in a stage is stopped, though everything was built before ({why ?? "taken"})");
        Check(Folder() == copy, "and the record still names the copy that worked");

        var before = System.Environment.GetEnvironmentVariable("KATAMARI_GAME_DATA");
        try
        {
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", root);
            var (host, screen) = await Open("--reroll-dir", moved, "--reason", "moved");
            Step(screen, 4);
            await Until(() => Shown(host).Contains("Ready") || Shown(host).Contains("The build stopped"), 20);
            Check(Shown(host).Contains("The build stopped") && Shown(host).Contains("m_10_abcde") && ButtonNamed(host, "Use it anyway") != null, "the build page says so and asks");
            host.QueueFree();
            await Frames();
        }
        finally { System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", before); }

        var agreed = new GameImport(moved, root) { GapsAccepted = { Path.GetFullPath(In(moved)) } };
        Check(Stopped(agreed) == null && agreed.WasComplete && Folder() == moved, "a modded one that is meant to be like that goes on");
        var again = new GameImport(moved, root);
        Check(Stopped(again) == null && again.WasComplete, "and isn't asked about again");
        // The same folder, downloaded over what was there.
        Blanked(In(copy), MB, MB);
        Edit(root, record => { record["reroll"] = copy; record.Remove("gapsAccepted"); });
        why = Stopped(new GameImport(copy, root));
        Check(why?.StartsWith("GapsException") == true, $"nor is the folder the build was made from taken with a hole ({why ?? "taken"})");
        File.WriteAllBytes(In(copy), bundle);
        var whole = new GameImport(copy, root);
        Check(Stopped(whole) == null && whole.WasComplete, "whole again, it is used as it is");
    }

    /// What the game plays straight from REROLL's folder, gone or cut short after setup.
    async Task FilmsGone()
    {
        if (KnownCopy("REROLL without films") is not { } copy) return;
        var root = Built("without films", copy, "unity", "audio");
        Edit(root, record => record["files"] = RerollCopy.Lengths(copy));
        string Reason() => Launcher.CheckGameData(root).Reason;
        Check(Reason() == null, "a whole copy starts the game");
        byte[] Chunk(string name, string text) => System.Text.Encoding.ASCII.GetBytes(name + "\0\0\0" + (char)64 + text.PadRight(64, '.'));
        var cut = Chunk("CRID", "fixture").Concat(Chunk("@SFV", "#CONTENTS END   ===============")).ToArray()[..^60];
        foreach (var (file, bytes, what) in new[]
        {
            ("katamari_Data/StreamingAssets/Movies/03.usm", null, "a film is gone"), ("katamari_Data/StreamingAssets/Movies/03.usm", cut, "a film breaks off"),
            ("UnityPlayer.dll", null, "UnityPlayer.dll is gone, without which there is no sound"), ("UnityPlayer.dll", new byte[4096], "UnityPlayer.dll is still blank"),
        })
        {
            var path = Path.Combine(copy, file);
            if (bytes == null) File.Delete(path); else File.WriteAllBytes(path, bytes);
            Check(Reason() != null, $"setup opens when {what} ({Reason() ?? "the game"})");
            File.WriteAllText(path, "fixture");
            Check(Reason() == null, "and not when it is back");
        }
        Directory.Delete(Path.Combine(copy, "katamari_Data/StreamingAssets/Movies"), true);
        var before = System.Environment.GetEnvironmentVariable("KATAMARI_GAME_DATA");
        try
        {
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", root);
            var (host, screen) = await Open("--reroll-dir", copy, "--reason", Reason() ?? "none");
            host.Size = new Vector2(680, 470); // setup's own size (Launcher)
            await Frames(4);
            Check(Shown(host).Contains("missing") && !Shown(host).Contains("needs a rebuild") && !Shown(host).Contains("then a rebuild"), "without REROLL's films setup says that files are missing, not that something is rebuilt");
            Check(ButtonNamed(host, "Back to game") is { Disabled: false }, "and the player can still play without them");
            var page = All<ScrollContainer>(host).First();
            Check(page.GetVScrollBar().MaxValue <= page.Size.Y, $"it fits the window ({page.GetVScrollBar().MaxValue} of {page.Size.Y})");
            await Press(host, "Start");
            Check(Shown(host).Contains("This copy is incomplete") && !CanGoOn(host), "the next page names what is incomplete");
            foreach (var film in Files.Where(f => f.EndsWith(".usm")))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(copy, film)));
                File.WriteAllText(Path.Combine(copy, film), "fixture");
            }
            Poll(screen);
            await Frames();
            Check(CanGoOn(host), "and goes on when they are back");
            host.QueueFree();
            await Frames();
        }
        finally { System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", before); }
        if (!Directory.Exists(RealReroll)) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var real = (IReadOnlyList<string>)typeof(RerollCopy).GetMethod("NotPlayable")?.Invoke(null, new object[] { RealReroll });
        Check(real is { Count: 0 }, $"REROLL's own films and program are whole, in {clock.Elapsed.TotalMilliseconds:F0} ms at every start");
    }

    /// Steam has made the game's code file and not written all of it: that isn't another version of REROLL.
    async Task CodeStillBlank()
    {
        if (KnownCopy("REROLL half downloaded") is not { } copy) return;
        var code = Path.Combine(copy, GameCode);
        var whole = File.ReadAllBytes(code);
        var others = Files.Where(f => f.Contains("StandaloneWindows/m_")).Take(3).ToList();
        byte[] Hole(int from, int length) { var bytes = whole.ToArray(); Array.Clear(bytes, from, length); return bytes; }
        foreach (var (bytes, alone, what) in new[]
        {
            (new byte[1 << 20], false, "blank, with others missing"), (new byte[1 << 20], true, "blank, and all else there"), (Array.Empty<byte>(), true, "empty"),
            (Hole(0, 1 << 20), true, "without its first piece"), (Hole(1 << 20, whole.Length - (1 << 20)), true, "without its last piece"), (whole[..(1 << 20)], true, "cut short"),
        })
        {
            File.WriteAllBytes(code, bytes);
            foreach (var other in others) if (alone) File.WriteAllText(Path.Combine(copy, other), "fixture"); else File.Delete(Path.Combine(copy, other));
            var (host, screen) = await Open("--reroll-dir", copy, "--reason", "changed");
            Check(!Shown(host).Contains("isn't supported"), $"game code {what}: setup doesn't open with a new version of REROLL");
            await Press(host, "Start");
            var page = Shown(host);
            Check(page.Contains("This copy is incomplete") && page.Contains("If Steam is still downloading, wait") && !page.Contains("nsupported") && !page.Contains("isn't supported") && !CanGoOn(host), $"game code {what}: the page says to wait for the download");
            File.WriteAllBytes(code, whole);
            foreach (var other in others) File.WriteAllText(Path.Combine(copy, other), "fixture");
            Poll(screen);
            await Frames();
            Check(CanGoOn(host) && Shown(host).Contains("Known version"), "    and goes on when it is written");
            host.QueueFree();
            await Frames();
        }
    }

    /// A bad copy somewhere else than Steam's folders, deleted for a new download while setup waits.
    async Task ChosenCopyDeleted()
    {
        if (KnownCopy("REROLL to download") is not { } good) return;
        var (windows, home) = (RerollSearch.Windows, System.Environment.GetEnvironmentVariable("HOME"));
        try
        {
            RerollSearch.Windows = false;
            foreach (bool downloaded in new[] { true, false })
            {
                var account = Path.Combine(scratch, "deleting " + downloaded);
                System.Environment.SetEnvironmentVariable("HOME", account);
                var place = Path.Combine(account, "Library/Application Support/Steam/Steam.AppBundle/Steam/Contents/MacOS/steamapps/content/app_848350/depot_848351");
                void Download()
                {
                    foreach (var file in Directory.GetFiles(good, "*", SearchOption.AllDirectories))
                    {
                        var to = Path.Combine(place, Path.GetRelativePath(good, file));
                        Directory.CreateDirectory(Path.GetDirectoryName(to));
                        File.Copy(file, to);
                    }
                }
                var bad = KnownCopy("REROLL cut short " + downloaded);
                var film = Path.Combine(bad, "katamari_Data/StreamingAssets/Movies/03.usm");
                File.Delete(film);
                var (host, screen) = await Open();
                await Press(host, "Start");
                Drop(bad);
                await Frames();
                Poll(screen);
                await Frames();
                Check(Shown(host).Contains("This copy is incomplete") && Shown(host).Contains("REROLL cut short"), "a chosen copy that lacks a file is named, and stays while it is there");
                Directory.Move(bad, bad + " away");
                if (downloaded) Download();
                Poll(screen);
                await Frames();
                if (!downloaded)
                {
                    Check(Shown(host).Contains("isn't on this Mac") && !Shown(host).Contains("Found your copy"), "deleted, the page asks where REROLL is again");
                    // It was on a drive that is back now.
                    Directory.Move(bad + " away", bad);
                    Poll(screen);
                    await Frames();
                    Check(Shown(host).Contains("REROLL cut short"), "    the same folder is found when it comes back");
                    Directory.Move(bad, bad + " away");
                    // Emptied, but still there: Finder's own file in it, or a window open on it.
                    File.WriteAllText(Path.Combine(Directory.CreateDirectory(bad).FullName, ".DS_Store"), "fixture");
                    Poll(screen);
                    await Frames();
                    Check(!Shown(host).Contains("Found your copy"), "    nor does the page stay with a folder that was emptied");
                    Download();
                    Poll(screen);
                    await Frames();
                }
                Check(Shown(host).Contains("Steam download") && CanGoOn(host), $"and Steam's new download is found by itself ({(downloaded ? "at once" : "later")})");
                host.QueueFree();
                await Frames();
            }
        }
        finally { RerollSearch.Windows = windows; System.Environment.SetEnvironmentVariable("HOME", home); }
    }

    /// Setup opened with the key held at the first start of another version of the app: only the code is rebuilt, and the art may be what is wrong.
    async Task RebuildAfterAnUpdate()
    {
        if (KnownCopy("REROLL updated and damaged") is not { } copy) return;
        const string NoEdits = """{"format":"rocknreroll-editlist/1","sources":{},"edits":[]}""", NoSources = """{"include":[],"exclude":[]}""";
        var before = System.Environment.GetEnvironmentVariable("KATAMARI_GAME_DATA");
        try
        {
            var root = Built("updated and damaged", copy, "code", "unity", "audio");
            Edit(root, record => record["codeKey"] = "another version's");
            System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", root);
            var (host, screen) = await Open("--reroll-dir", copy, "--reason", "option");
            screen.CodeInputs = () => new() { SourcesJson = NoSources, EditListJson = NoEdits };
            screen.OldCodeFrom = copy;
            host.Size = new Vector2(680, 470);
            Check(Shown(host).Contains("its page can rebuild everything"), "with the key held, setup promises that everything can be rebuilt");
            Step(screen, 4);
            await Until(() => ButtonNamed(host, "Continue") is { Disabled: false } || Shown(host).Contains("The build stopped"), 60);
            await Frames(4);
            Check(Shown(host).Contains("Ready") && ButtonNamed(host, "Rebuild everything") != null, "after an update that rebuilt the code, the page offers it");
            Check(!Shown(host).Contains("already complete"), "and doesn't say that nothing was converted");
            var page = All<ScrollContainer>(host).First();
            Check(page.GetVScrollBar().MaxValue <= page.Size.Y, $"it fits the window ({page.GetVScrollBar().MaxValue} of {page.Size.Y})");
            if (ButtonNamed(host, "Rebuild everything") != null)
            {
                await Press(host, "Rebuild everything");
                await Until(() => Shown(host).Contains("The build stopped"), 60);
                Check(!GameImport.Done(root, GameImport.GameCode(copy)).Overlaps(GameImport.Stages), "pressed, the art and the sounds are converted again");
            }
            host.QueueFree();
            await Frames();

            // That build's game code, damaged later: as long as it was, with nothing in it, or cut short (a power cut, a bad disk).
            root = Built("code damaged later", copy, "unity", "audio");
            var inputs = new GameImport.CodeInputs { SourcesJson = NoSources, EditListJson = NoEdits };
            Check(Stopped(new GameImport(copy, root) { Code = inputs }) == null && Launcher.CheckGameData(root, inputs.Key).Reason == null, "game code just built starts the game");
            var dll = Path.Combine(root, "code/Recovered.dll");
            var good = File.ReadAllBytes(dll);
            foreach (var (bytes, what) in new[] { (new byte[good.Length], "blank"), (good[..(good.Length / 2)], "cut short") })
            {
                File.WriteAllBytes(dll, bytes);
                Check(Launcher.CheckGameData(root, inputs.Key).Reason != null, $"setup opens for game code that is {what} ({Launcher.CheckGameData(root, inputs.Key).Reason ?? "the game"})");
            }
            Check(Stopped(new GameImport(copy, root) { Code = inputs }) == null && File.ReadAllBytes(dll).Length == good.Length && Launcher.CheckGameData(root, inputs.Key).Reason == null, "and builds it again");
            Check(Stopped(new GameImport(copy, root)) == null && Launcher.CheckGameData(root, inputs.Key).Reason == null, "an import that leaves the code alone keeps it");
            File.WriteAllBytes(dll, new byte[good.Length]);
            Check(Stopped(new GameImport(copy + "/.", root)) == null && Launcher.CheckGameData(root, inputs.Key).Reason != null, "but doesn't take a damaged one for good");
        }
        finally { System.Environment.SetEnvironmentVariable("KATAMARI_GAME_DATA", before); }
    }

    /// One of the DLLs beside REROLL's game code is bad: the decompiler then writes other text, and says nothing.
    async Task DamagedLibraries()
    {
        if (KnownCopy("REROLL with a bad library") is not { } copy) return;
        foreach (var dll in Directory.GetFiles(Path.Combine(RealReroll, Managed), "*.dll")) File.Copy(dll, Path.Combine(copy, Managed, Path.GetFileName(dll)), overwrite: true);
        File.Copy(Path.Combine(RealReroll, "UnityPlayer.dll"), Path.Combine(copy, "UnityPlayer.dll"), overwrite: true);
        Check(RerollCopy.Look(copy).Missing.Count == 0, "REROLL's own libraries are whole");
        var library = Path.Combine(copy, Managed, "UnityEngine.CoreModule.dll");
        var whole = File.ReadAllBytes(library);
        foreach (int length in new[] { whole.Length / 2, 300 })
        {
            File.WriteAllBytes(library, whole[..length]);
            Check(RerollCopy.Look(copy).Missing.SingleOrDefault()?.EndsWith("UnityEngine.CoreModule.dll") == true, $"a library cut to {length} bytes is one that the copy lacks");
        }
        // As long as it was, and nothing in it can be found.
        var damaged = whole.ToArray();
        int metadata = damaged.AsSpan().IndexOf("BSJB"u8);
        Array.Fill(damaged, (byte)0x5a, metadata, 64);
        File.WriteAllBytes(library, damaged);
        var project = ProjectSettings.GlobalizePath("res://");
        var log = new List<string>();
        var import = new GameImport(copy, Path.Combine(scratch, "bad library"))
        {
            Code = new() { SourcesJson = File.ReadAllText(Path.Combine(project, "recovered-sources.json")), EditListJson = File.ReadAllText(Path.Combine(project, "patches/recovered.editlist.json")) },
            Log = log.Add,
        };
        string why = null;
        await Task.Run(() => { try { import.Run(); } catch (Exception e) { why = GameImport.Reason(e); } });
        Check(why != null && why.Contains("damaged") && why.Contains("ownload REROLL again") && !why.Contains(".cs"), $"a damaged library is REROLL's copy at fault, with what to do: {(why?.Length > 300 ? why[..300] : why)}");
        Check(log.Any(line => line.Contains("KatamariPauseController.cs")), "and the log has the files that differ");
    }

    /// A mod's file with other capital letters, where the disk doesn't tell them apart.
    void OtherCapitals()
    {
        var real = Path.Combine(RealReroll, Bundles, "ouji01");
        var reroll = Path.Combine(scratch, "REROLL capitals");
        var folder = Directory.CreateDirectory(Path.Combine(reroll, Bundles)).FullName;
        Directory.CreateDirectory(Path.Combine(reroll, "katamari_Data/Resources"));
        if (!File.Exists(real)) { GD.Print("  skipped capitals: no REROLL copy at local/reroll"); return; }
        File.Copy(real, Path.Combine(folder, "Ouji01"));
        File.Copy(real, Path.Combine(folder, "ouji01.bak"));
        if (!File.Exists(Path.Combine(folder, "ouji01"))) { GD.Print("  skipped capitals: this disk tells them apart"); return; }
        var output = Path.Combine(scratch, "capitals");
        string error = null;
        int failures = 0;
        try { failures = new UnityDump(Path.Combine(reroll, "katamari_Data"), output, ClassLayouts.Embedded()) { WritePayloads = false, Log = _ => { } }.Run(); }
        catch (Exception e) { error = e.Message; }
        var sources = error == null ? string.Join(", ", JsonNode.Parse(File.ReadAllText(Path.Combine(output, "index.json")))["sources"].AsObject().Select(s => s.Key)) : error;
        Check(failures == 0 && sources == "bundle/ouji01", $"a bundle named Ouji01 is converted as ouji01, without the backup beside it ({sources})");
    }

    /// What imports that were quit or killed left goes before the next one needs the room; what may be a last copy stays.
    void AbandonedDumps()
    {
        var real = Path.Combine(RealReroll, Bundles, "ouji01");
        if (!File.Exists(real)) { GD.Print("  skipped abandoned dumps: no REROLL copy at local/reroll"); return; }
        var reroll = Path.Combine(scratch, "REROLL abandoned");
        Directory.CreateDirectory(Path.Combine(reroll, Bundles));
        Directory.CreateDirectory(Path.Combine(reroll, "katamari_Data/Resources"));
        File.Copy(real, Path.Combine(reroll, Bundles, "ouji01"));
        var bad = Path.Combine(reroll, Bundles, "st1");
        File.WriteAllBytes(bad, "UnityFS\0"u8.ToArray().Concat(new byte[] { 0, 0, 0, 6 }).Concat("5.x.x\0"u8.ToArray()).ToArray());
        var output = Path.Combine(scratch, "abandoned");
        string Left(string name, bool publishing = false)
        {
            var dir = Directory.CreateDirectory(Path.Combine(output, ".dump-" + name)).FullName;
            File.WriteAllText(Path.Combine(dir, ".in-use"), "");
            File.WriteAllText(Path.Combine(dir, "converted"), "fixture");
            if (publishing) Directory.CreateDirectory(Path.Combine(dir, ".previous/st1"));
            return dir;
        }
        var (quit, killed, held) = (Left("quit"), Left("killed", publishing: true), Left("held"));
        int Run() => new UnityDump(Path.Combine(reroll, "katamari_Data"), output, ClassLayouts.Embedded()) { WritePayloads = false, Log = _ => { } }.Run();
        using (File.Open(Path.Combine(held, ".in-use"), FileMode.Open, System.IO.FileAccess.Write, FileShare.None))
        {
            Check(Run() == 1, "an import that fails (as on a full disk)");
            Check(!Directory.Exists(quit), "has cleared what one that was quit had left");
            Check(Directory.Exists(killed), "but not what one killed while it replaced files may hold the last copy of");
            Check(Directory.Exists(held), "nor what another one is writing");
        }
        File.Delete(bad);
        Check(Run() == 0 && !Directory.Exists(killed) && !Directory.Exists(held), "once an import has worked, they all go");
    }

    /// A film that a mod had changed when the disc was imported has no dub. The clean film back, the disc can bring it.
    async Task FilmsLeftOut()
    {
        const string Film = "02", Movies = "katamari_Data/StreamingAssets/Movies";
        await With("film left out", new[] { "unity", "audio", "us" }, (copy, root) =>
        {
            var usm = Path.Combine(copy, Movies, Film + ".usm");
            var list = Path.Combine(root, "us/films/films.json");
            if (OS.GetEnvironment("KATAMARI_US_DISC") is { Length: > 0 } disc && File.Exists(disc) && Directory.Exists(RealReroll))
            {
                foreach (var file in Directory.GetFiles(Path.Combine(RealReroll, Movies), "*.usm"))
                {
                    var link = Path.Combine(copy, Movies, Path.GetFileName(file));
                    File.Delete(link);
                    if (link != usm) File.CreateSymbolicLink(link, file);
                }
                File.WriteAllText(usm, "a mod's film");
                using var us = new UsDisc(disc);
                new UsFilms { RerollMovies = Path.Combine(copy, Movies), Log = _ => { } }.Run(us, Path.GetDirectoryName(list));
                var films = JsonNode.Parse(File.ReadAllText(list))["films"].AsObject();
                Check(films.Count == 44 && !films.ContainsKey(Film), $"the disc's import leaves a changed film without its dub ({films.Count} have one)");
            }
            else
            {
                GD.Print("  without the US disc (KATAMARI_US_DISC): the list as an import writes it");
                File.WriteAllText(usm, "a mod's film");
                File.WriteAllText(list, $$"""{"format_version":1,"films":{},"left_out":{"{{Film}}":{{new FileInfo(usm).Length}} } }""");
            }
            Check(!GameImport.UsExtrasNeedDisc(root), "while the mod's film stays, the disc isn't asked for");
            Directory.Move(copy, copy + " moved");
            Check(!GameImport.UsExtrasNeedDisc(root), "nor when REROLL was moved or its drive is away");
            Directory.Move(copy + " moved", copy);
            // Another copy, with REROLL's own film, and the disc in one go.
            var built = File.ReadAllText(Path.Combine(root, GameImport.RecordName));
            var clean = Copy("REROLL film its own again");
            File.WriteAllText(Path.Combine(clean, Movies, Film + ".usm"), "REROLL's own film, as it was");
            var both = new GameImport(clean, root) { UsDiscPath = Path.Combine(scratch, "no disc.iso") };
            Check(Stopped(both) == null && both.UsError != null, $"a copy that has the film, chosen together with the disc: the disc is read ({both.UsError ?? "not read"})");
            File.WriteAllText(Path.Combine(root, GameImport.RecordName), built);
            File.Delete(usm);
            Check(!GameImport.UsExtrasNeedDisc(root), "nor while there is none: the disc couldn't bring its dub either");
            File.WriteAllText(usm, "REROLL's own film, as it was");
            Check(GameImport.UsExtrasNeedDisc(root), "with another film in its place, it is");
            var import = new GameImport(copy, root) { UsDiscPath = Path.Combine(scratch, "no disc.iso") };
            Check(Stopped(import) == null && import.UsError != null, $"and the disc, added again, is read ({import.UsError ?? "not read"})");
            Check(Launcher.CheckGameData(root).Reason == null, "the game starts all the same");
            return Task.CompletedTask;
        });
    }

    /// "Use my disc drive": two discs at once, and one that macOS doesn't let the app read.
    async Task DiscDrives()
    {
        var iso = Disc(out var restore);
        var volumes = SetupScreen.DiscVolumes;
        string Volume(string name, bool us)
        {
            var dir = Directory.CreateDirectory(Path.Combine(scratch, "volumes", name)).FullName;
            File.WriteAllText(Path.Combine(dir, "SYSTEM.CNF"), us ? "fixture" : "another game's");
            if (us) File.WriteAllText(Path.Combine(dir, "SLUS_210.08"), "fixture");
            return dir;
        }
        try
        {
            string other = Volume("ANOTHER GAME", false), second = Volume("A SECOND GAME", false), katamari = Volume("KATAMARI", true), empty = Directory.CreateDirectory(Path.Combine(scratch, "volumes/NO DISC")).FullName;
            await With("disc drives", new[] { "unity", "audio" }, async (copy, root) =>
            {
                File.Delete(Path.Combine(root, "us/voices/manifest.json"));
                async Task<string> Pick(params string[] tops)
                {
                    SetupScreen.DiscVolumes = () => tops.ToList();
                    var (host, screen) = await Open("--reroll-dir", copy);
                    SettingsOverlay.WireSetup(screen, () => { });
                    host.Size = new Vector2(680, 470);
                    Step(screen, 2);
                    await Frames();
                    await Press(host, "Use my disc drive");
                    await Frames(4);
                    var shown = Shown(host);
                    var page = All<ScrollContainer>(host).First();
                    Check(page.GetVScrollBar().MaxValue <= page.Size.Y, $"the disc page fits the window ({page.GetVScrollBar().MaxValue} of {page.Size.Y})");
                    host.QueueFree();
                    await Frames();
                    return shown;
                }
                Check((await Pick(empty, other, second, katamari)).Contains("Known disc"), "the US disc is found behind another game's");
                var shown = await Pick(empty, other, second);
                Check(shown.Contains("ANOTHER GAME") && shown.Contains("isn't the US"), "with only other games', the first is named");
                Check((await Pick(empty)).Contains("no PS2 disc in a drive"), "with none, the page says so");
                if (OperatingSystem.IsWindows()) return;
                foreach (var file in new[] { "SYSTEM.CNF", "SLUS_210.08" }) File.SetUnixFileMode(Path.Combine(katamari, file), UnixFileMode.None);
                shown = await Pick(empty, katamari);
                Check(shown.Contains("isn't allowed to read") && !shown.Contains("Couldn't read this disc"), "a disc that the app may not read isn't called unreadable");
                Check(shown.Contains(RerollSearch.Windows ? "permissions" : "Privacy & Security"), "and the page says where to allow it");
                foreach (var file in new[] { "SYSTEM.CNF", "SLUS_210.08" }) File.SetUnixFileMode(Path.Combine(katamari, file), UnixFileMode.UserRead | UnixFileMode.UserWrite);
                // One that is damaged: the folder in the image goes on past its end.
                var broken = Path.Combine(scratch, "Broken.iso");
                var image = new byte[17 * 2048];
                "\u0001CD001"u8.CopyTo(image.AsSpan(16 * 2048));
                BitConverter.TryWriteBytes(image.AsSpan(16 * 2048 + 158), 18u);
                BitConverter.TryWriteBytes(image.AsSpan(16 * 2048 + 166), 2048u);
                File.WriteAllBytes(broken, image);
                var (page, setup) = await Open("--reroll-dir", copy);
                Step(setup, 2);
                Drop(broken);
                await Frames();
                Check(Shown(page).Contains("Couldn't read this disc"), "a damaged one still is");
                page.QueueFree();
                await Frames();
            });
        }
        finally { SetupScreen.DiscVolumes = volumes; restore(); }
    }

    /// An import from the game's Settings that was quit in its last part, the films, after a preset had saved the US switches off.
    async Task QuitInTheFilms()
    {
        var iso = Disc(out var restore);
        try
        {
            await With("quit in the films", new[] { "unity", "audio" }, async (copy, root) =>
            {
                File.WriteAllText(Path.Combine(root, "us/voices/fixture.wav"), "fixture");
                File.Delete(Path.Combine(root, "us/films/films.json"));
                foreach (var name in new[] { "usDub", "usVoices", "usSigns" }) Platform.GameSettings.Set(name, false);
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
                Check(UsSaved() == (true, true, true), $"an import quit in its films never turned the extras on; the next one does ({UsSaved()})");
                SettingsOverlay.Close();
                await Frames();
            });
        }
        finally { restore(); }
    }

    /// The first page's link to REROLL's store page, without a mouse.
    async Task StoreLink()
    {
        var (host, _) = await Open("--reason", "first");
        host.Size = new Vector2(680, 470);
        await Frames(4);
        var link = All<LinkButton>(host).Single();
        async Task<Control> After(string way)
        {
            foreach (bool down in new[] { true, false }) Input.ParseInputEvent(new InputEventAction { Action = way, Pressed = down });
            Input.FlushBufferedEvents();
            await Frames(3);
            return GetTree().Root.GuiGetFocusOwner();
        }
        Check(GetTree().Root.GuiGetFocusOwner() is Button { Text: "Start" }, "the first page starts on Start");
        var up = await After("ui_up");
        Check(up == link, $"Up from there goes to the store page's link ({(up as Button)?.Text ?? up?.GetClass()})");
        Check(await After("ui_down") is Button { Text: "Start" }, "and Down back to Start");
        host.QueueFree();
        await Frames();
    }

    /// Another copy chosen while an import runs in the game, and the panel closed before that ends.
    async Task AnotherCopyWhileBuilding()
    {
        if (KnownCopy("REROLL old place") is not { } first || KnownCopy("REROLL new place") is not { } second) return;
        var iso = Disc(out var restore);
        var window = GetTree().Root;
        try
        {
            foreach (bool chosen in new[] { true, false })
                await With("new place " + chosen, new[] { "unity", "audio" }, async (_, root) =>
                {
                    Edit(root, record => { record["reroll"] = first; record["gameCode"] = GameImport.GameCode(first); });
                    File.Delete(Path.Combine(root, "us/voices/manifest.json"));
                    SettingsOverlay.Open("Advanced");
                    await Frames();
                    var screen = InGame();
                    await Press(window, "Run setup again…");
                    await Press(window, "Start");
                    await Press(window, "Continue");
                    Drop(iso);
                    await Frames();
                    await Press(window, "Continue");
                    await Press(window, "Build");
                    Check(screen.Building, "an import runs in the game");
                    await Press(window, "Back");
                    await Press(window, "Back");
                    await Press(window, "Remove"); // so that it ends with nothing to say
                    if (chosen)
                    {
                        await Press(window, "Back");
                        Drop(second);
                        await Frames();
                        await Press(window, "Continue");
                    }
                    await Press(window, "Skip for now");
                    await Press(window, "Build");
                    Check(screen.Building && Shown(window).Contains("Building"), "    and still does when the build page shows again");
                    SettingsOverlay.Close();
                    await Until(() => !screen.Building, 60);
                    await Frames();
                    SettingsOverlay.Open();
                    await Frames();
                    if (chosen)
                    {
                        Check(InGame() == screen && Shown(window).Contains("Check your copy"), "a copy chosen meanwhile: Settings opens on its build");
                        await Until(() => !screen.Building, 60);
                        await Frames();
                        Check(GameImport.ReadRecord(root)["reroll"].GetValue<string>() == second, $"and the game uses it ({Path.GetFileName(GameImport.ReadRecord(root)["reroll"].GetValue<string>())})");
                    }
                    else Check(Shown(window).Contains("Preset") && !Shown(window).Contains("Check your copy"), "nothing chosen: Settings opens as usual");
                    SettingsOverlay.Close();
                    await Frames();
                });
        }
        finally { restore(); }
    }

    /// The file chooser stays open while a pad walks on to the last page; then a file is picked in it.
    async Task PickedLate()
    {
        var iso = Disc(out var restore);
        try
        {
            await With("picked late", new[] { "unity", "audio" }, async (copy, root) =>
            {
                File.Delete(Path.Combine(root, "us/voices/manifest.json"));
                var (host, screen) = await Open("--reroll-dir", copy);
                SettingsOverlay.WireSetup(screen, () => { });
                async Task ToTheEnd()
                {
                    await Press(host, ButtonNamed(host, "Skip for now") != null ? "Skip for now" : "Continue");
                    await Press(host, "Build");
                    await Until(() => CanGoOn(host), 20);
                    await Press(host, "Continue");
                    Check(Shown(host).Contains("Ready to roll"), "with the chooser still open, a pad gets to the last page");
                }
                Step(screen, 2);
                await Frames();
                await Press(host, "Choose disc image…");
                var chooser = (FileDialog)Field(screen, "chooser");
                await ToTheEnd();
                chooser.EmitSignal(FileDialog.SignalName.FileSelected, iso);
                await Frames();
                Check(!Shown(host).Contains("Ready to roll") && Shown(host).Contains("Known disc"), "a disc picked then is shown on its page");
                await Press(host, "Continue");
                await Press(host, "Build");
                Check(screen.Building, "and imported before Play");
                await Until(() => !screen.Building, 60);
                await Frames();

                Step(screen, 1);
                await Frames();
                await Press(host, "Choose another…");
                chooser = (FileDialog)Field(screen, "chooser");
                Step(screen, 5);
                await Frames();
                chooser.EmitSignal(FileDialog.SignalName.DirSelected, Copy("REROLL picked late"));
                await Frames();
                Check(Shown(host).Contains("REROLL picked late"), "so is another copy of REROLL");
                host.QueueFree();
                await Frames();
            });
        }
        finally { restore(); }
    }
}
