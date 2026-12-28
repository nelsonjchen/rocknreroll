using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Godot;
using KatamariReroll.Data;
using KatamariReroll.Host.Render;
using KatamariReroll.Import;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// REROLL's files on a drive that goes away for a moment and comes back (headless). Needs KATAMARI_DATA (REROLL's
/// katamari_Data), of which it copies one small bundle.
///   Godot --headless --audio-driver Dummy --path csgame res://Tests/side_reader_contract.tscn
/// - A bundle that was open before is read again, however many handles were lost; what isn't in it still fails.
/// - macOS: the same with a disk image that is pulled out and attached again.
/// - A model or picture whose file couldn't be read is there once it can be: for scripts, the drawing and, from the next
///   Retry, rays.
/// - While the whole folder is gone, a level's props don't each try their own model every second.
public partial class SideReaderContract : Node
{
    int checks, failed;
    void Check(bool ok, string label)
    {
        checks++;
        if (!ok) failed++;
        GD.Print((ok ? "  ok " : "  FAIL ") + label);
    }

    const string Bundle = "ouji01", Group = "bundle__" + Bundle;
    static string Try(Action work) { try { work(); return null; } catch (Exception e) { return e.GetType().Name; } }

    public override void _Ready()
    {
        var reroll = System.Environment.GetEnvironmentVariable("KATAMARI_DATA");
        var scratch = Path.Combine(Path.GetTempPath(), "side-reader-" + Guid.NewGuid().ToString("N"));
        try
        {
            string Folder(string data) => Directory.CreateDirectory(Path.Combine(data, "StreamingAssets", "StandaloneWindows")).FullName;
            var data = Path.Combine(scratch, "katamari_Data");
            var file = Path.Combine(Folder(data), Bundle);
            File.Copy(Path.Combine(reroll, "StreamingAssets", "StandaloneWindows", Bundle), file);
            var meshes = Meshes(file);
            Check(meshes.Count > 0, $"{Bundle} has {meshes.Count} models");

            var reader = new UnitySideReader(data);
            LostHandles(reader, meshes[0].Path);
            if (OperatingSystem.IsMacOS()) PulledOut(scratch, Path.GetDirectoryName(data), meshes[0].Path, reader.Read(meshes[0].Path));
            U.Application.DataRoot = data;
            Models(UnitySideReader.For(data), file, meshes);
            Away(UnitySideReader.For(data), data, meshes);
            Picture();
        }
        catch (Exception e) { failed++; GD.PrintErr(e); }
        finally { try { Directory.Delete(scratch, true); } catch (Exception) { } }
        GD.Print($"side-reader-contract: {(failed == 0 ? "PASS" : "FAIL")} {checks - failed}/{checks}");
        GetTree().Quit(failed == 0 ? 0 : 1);
    }

    /// Each model of the bundle: its locator and the layout the importer writes for it.
    static List<(string Path, JsonElement Layout)> Meshes(string file)
    {
        var found = new List<(string, JsonElement)>();
        var classes = ClassLayouts.Embedded();
        var manager = new AssetsManager();
        var bundle = manager.LoadBundleFile(file, true);
        for (int i = 0; i < bundle.file.BlockAndDirInfo.DirectoryInfos.Count; i++)
        {
            if (!bundle.file.IsAssetsFile(i)) continue;
            var inst = manager.LoadAssetsFileFromBundle(bundle, i, false);
            foreach (var info in inst.file.AssetInfos.Where(info => info.TypeId == 43))
            {
                var d = (TreeDict)UnityDump.ReadChecked(UnityDump.TreeFor(classes, inst.file, info), UnityDump.ReadObject(inst, info));
                var layout = UnityDump.Side("Mesh", d, null, (_, _) => new("ref", ""));
                using var text = new MemoryStream();
                using (var writer = new Utf8JsonWriter(text)) TreeJson(writer, layout);
                found.Add((UnitySideReader.Locator(Group, inst.name, info.PathId.ToString(), "mesh"), JsonDocument.Parse(text.ToArray()).RootElement));
            }
        }
        manager.UnloadAll();
        return found;
    }

    static void TreeJson(Utf8JsonWriter writer, object value)
    {
        switch (value)
        {
            case TreeDict dict:
                writer.WriteStartObject();
                foreach (var (key, item) in dict) { writer.WritePropertyName(key); TreeJson(writer, item); }
                writer.WriteEndObject();
                break;
            case string text: writer.WriteStringValue(text); break;
            case System.Collections.IEnumerable list:
                writer.WriteStartArray();
                foreach (var item in list) TreeJson(writer, item);
                writer.WriteEndArray();
                break;
            case null: writer.WriteNullValue(); break;
            case float or double: writer.WriteNumberValue(Convert.ToDouble(value)); break;
            default: writer.WriteNumberValue(Convert.ToInt64(value)); break;
        }
    }

    /// Several readers at once, so that the bundle has several handles.
    static void Together(UnitySideReader reader, string locator)
    {
        using var together = new Barrier(4);
        var threads = Enumerable.Range(0, 4).Select(_ => new Thread(() => { for (int i = 0; i < 10; i++) { together.SignalAndWait(); reader.Read(locator); } })).ToArray();
        foreach (var thread in threads) thread.Start();
        foreach (var thread in threads) thread.Join();
    }

    void LostHandles(UnitySideReader reader, string locator)
    {
        var whole = reader.Read(locator);
        Together(reader, locator);
        int open = reader.Handles(Group).Idle;
        reader.Lose(Group);
        byte[] again = null;
        var threw = Try(() => again = reader.Read(locator));
        Check(open > 1 && again != null && again.AsSpan().SequenceEqual(whole), $"{open} handles lost their file: the model is read again ({threw ?? "no exception"})");
        for (int i = 0; i < 20; i++) threw ??= Try(() => Together(reader, locator));
        Check(threw == null && reader.Handles(Group).Idle is > 0 and <= 8, $"and many readers go on ({reader.Handles(Group).Idle} handles)");

        int before = reader.Handles(Group).Idle;
        for (int i = 0; i < 10; i++) threw = Try(() => reader.ReadResource(Group, "nothing.resS", 0, 1));
        Check(threw == nameof(FileNotFoundException) && reader.Handles(Group).Idle == before, $"a file that isn't in the bundle still says so, and costs no handle ({threw}, {before} and {reader.Handles(Group).Idle})");
    }

    void PulledOut(string scratch, string source, string locator, byte[] whole)
    {
        static bool Disk(params string[] args)
        {
            var start = new System.Diagnostics.ProcessStartInfo("/usr/bin/hdiutil") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var run = System.Diagnostics.Process.Start(start);
            var (said, wrong) = (run.StandardOutput.ReadToEndAsync(), run.StandardError.ReadToEndAsync());
            run.WaitForExit();
            if (run.ExitCode != 0) GD.Print($"  hdiutil {args[0]}: {wrong.Result.Trim()}");
            return run.ExitCode == 0;
        }
        string image = Path.Combine(scratch, "drive.dmg"), drive = Directory.CreateDirectory(Path.Combine(scratch, "drive")).FullName;
        bool Attach() => Disk("attach", image, "-nobrowse", "-readonly", "-mountpoint", drive);
        if (!Disk("create", image, "-srcfolder", source, "-format", "UDRO", "-fs", "HFS+", "-quiet") || !Attach()) { Check(false, "the disk image could not be made"); return; }
        try
        {
            var reader = new UnitySideReader(Path.Combine(drive, "katamari_Data"));
            Together(reader, locator);
            int open = reader.Handles(Group).Idle;
            reader.ForgetBlocks();
            Check(Disk("detach", drive, "-force"), $"a drive with {open} open handles on it is pulled out");
            Check(Try(() => reader.Read(locator)) is { } gone, "while it is away, a read fails");
            Check(Attach(), "it is back");
            byte[] again = null;
            var threw = Try(() => again = reader.Read(locator));
            Check(again != null && again.AsSpan().SequenceEqual(whole), $"and the model is read again ({threw ?? "no exception"})");
        }
        finally { Disk("detach", drive, "-force"); }
    }

    /// The bundle is out of reach while the models are first needed, and back afterwards.
    void Models(UnitySideReader reader, string file, List<(string Path, JsonElement Layout)> meshes)
    {
        U.Mesh Mesh() => new() { source = new MeshSource(meshes[0].Path, meshes[0].Layout), loadArrays = MeshArrays.Load };
        U.Mesh read = Mesh(), hit = Mesh(), warmed = Mesh(), drawn = Mesh();
        var prop = new U.GameObject("prop");
        prop.AddComponent<U.MeshFilter>().sharedMesh = drawn;
        var draw = new RendererBridge(prop.AddComponent<U.MeshRenderer>(), GetTree().Root.World3D.Scenario);
        U.Physics.active.Clear();
        var world = new HostPhysics.QueryWorld();
        var body = new U.GameObject("body");
        var collider = body.AddComponent<U.MeshCollider>();
        collider.sharedMesh = hit;

        var away = file + ".away";
        reader.Lose(Group);
        File.Move(file, away);
        var threwFor = Try(() => _ = read.vertices);
        Check(threwFor == null && read.vertices.Length == 0, $"a model that can't be read is empty for the script that asks, which goes on ({threwFor ?? "no exception"})");
        threwFor = Try(() => MeshBridge.Build(drawn, warm: true));
        Check(threwFor == null && drawn.godotMesh == null, $"and for what builds it ahead, so that the frame goes on ({threwFor ?? "no exception"})");
        for (int i = 0; i < 3; i++) Hit(new(0, 0, 0), new(1, 0, 0), new(0, 1, 0));
        Try(() => MeshBridge.Build(warmed, warm: true));
        for (int frame = 0; frame < 3; frame++) Try(() => draw.Flush(1, Array.Empty<U.Light>()));
        // The see-through hole's plane, which MeshWarm asks for while the level is built.
        var hole = new U.GameObject("hole").AddComponent<U.MeshRenderer>();
        hole.gameObject.AddComponent<U.MeshFilter>().sharedMesh = Mesh();
        hole.sharedMaterial = new U.Material(U.Shader.Find("Stencil/WriteStencil")) { mainTexture = U.Texture2D.whiteTexture };
        bool Opens() { PinHoleBridge.Publish(new[] { hole }, layer => 1u << layer); return PinHoleBridge.PublishedRenderer == hole; }
        threwFor = Try(() => PinHoleBridge.Prepare(hole));
        Check(threwFor == null && !Opens(), $"a see-through hole without its plane stays shut ({threwFor ?? "no exception"})");
        File.Move(away, file);
        SideFiles.Forget();
        Thread.Sleep(1200);

        Check(read.vertices.Length > 0 && MeshBridge.Build(read).GetSurfaceCount() > 0, $"readable again: the model a script asked for has its {read.vertices.Length} points and is drawn ({MeshBridge.Build(read).GetSurfaceCount()} surfaces)");
        Check(MeshBridge.Build(warmed).GetSurfaceCount() > 0, "one that was to be built ahead is there");
        Check(Opens(), "the see-through hole opens");
        U.Object.DestroyImmediate(hole.gameObject);
        PinHoleBridge.Publish(Array.Empty<U.Renderer>(), layer => 1u << layer);
        Try(() => draw.Flush(1, Array.Empty<U.Light>()));
        Check(draw.PublishedResources.Length > 0, "a prop that was to be drawn shows");
        Check(Hit(read.vertices[read.triangles[0]], read.vertices[read.triangles[1]], read.vertices[read.triangles[2]]), "a ray hits the one it went through, on the same collider");
        U.Object.DestroyImmediate(body);
        collider = new U.GameObject("body, after Retry").AddComponent<U.MeshCollider>();
        collider.sharedMesh = hit; // the level's model is kept
        var points = read.vertices;
        var corners = read.triangles;
        Check(Hit(points[corners[0]], points[corners[1]], points[corners[2]]), "and after Retry a ray hits the one it went through");
        draw.Dispose();
        // One that was destroyed, and its drawing with it, is no error for a prop that still names it.
        MeshBridge.Build(drawn).Dispose();
        U.Object.DestroyImmediate(drawn, true);
        var late = new U.GameObject("late prop");
        late.AddComponent<U.MeshFilter>().sharedMesh = drawn;
        var lateDraw = new RendererBridge(late.AddComponent<U.MeshRenderer>(), GetTree().Root.World3D.Scenario);
        var threw = Try(() => lateDraw.Flush(1, Array.Empty<U.Light>()));
        Check(threw == null && lateDraw.PublishedResources.Length == 0, $"a prop whose model was destroyed draws nothing ({threw ?? "no exception"})");
        lateDraw.Dispose();
        // One that can never be read is no drive that is away: an error, once a second.
        var damaged = new U.Mesh { source = new MeshSource(meshes[0].Path[..meshes[0].Path.LastIndexOf('|')], meshes[0].Layout), loadArrays = MeshArrays.Load };
        int errors = 0;
        for (int frame = 0; frame < 10; frame++) if (Try(() => MeshBridge.Build(damaged)) != null) errors++;
        Check(errors == 1, $"a model that can never be read fails once, not in each of ten frames ({errors})");

        // At the middle of the first triangle, from its front.
        bool Hit(U.Vector3 a, U.Vector3 b, U.Vector3 c)
        {
            var (middle, normal) = ((a + b + c) / 3, U.Vector3.Cross(b - a, c - a).normalized);
            var hits = new U.RaycastHit[8];
            int count = 0;
            Try(() => count = world.Raycast(middle + normal * .01f, -normal, 1, -1, U.QueryTriggerInteraction.Ignore, hits));
            return hits.Take(count).Any(found => found.collider == collider);
        }
    }

    /// The whole folder is gone while a level's props ask for their models each second: a few trials, not one for each.
    void Away(UnitySideReader reader, string data, List<(string Path, JsonElement Layout)> meshes)
    {
        const int Props = 400;
        SideFiles.Forget(); reader.Lose(Group);
        Directory.Move(data, data + ".away");
        var draws = Enumerable.Range(0, Props).Select(i =>
        {
            var prop = new U.GameObject("prop " + i);
            prop.AddComponent<U.MeshFilter>().sharedMesh = new() { source = new MeshSource(meshes[0].Path, meshes[0].Layout), loadArrays = MeshArrays.Load };
            return new RendererBridge(prop.AddComponent<U.MeshRenderer>(), GetTree().Root.World3D.Scenario);
        }).ToArray();
        int tried = 0, game = System.Environment.CurrentManagedThreadId;
        void Count(object _, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e) { if (System.Environment.CurrentManagedThreadId == game && e.Exception is IOException or ObjectDisposedException) tried++; }
        void Frames(double seconds) { for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < seconds; Thread.Sleep(15)) foreach (var draw in draws) draw.Flush(1, Array.Empty<U.Light>()); }
        AppDomain.CurrentDomain.FirstChanceException += Count;
        try { Frames(3.5); } finally { AppDomain.CurrentDomain.FirstChanceException -= Count; }
        Check(tried <= 20, $"REROLL's folder is gone for 3.5 s: {Props} props cost the game's thread {tried} failures");
        Check(draws.All(draw => draw.PublishedResources.Length == 0), "none is drawn");
        Directory.Move(data + ".away", data);
        Frames(3.5);
        Check(draws.All(draw => draw.PublishedResources.Length > 0), $"it is back: {draws.Count(draw => draw.PublishedResources.Length > 0)} of {Props} are drawn");
        foreach (var draw in draws) draw.Dispose();
    }

    void Picture()
    {
        int asked = 0;
        var made = ImageTexture.CreateFromImage(Image.CreateEmpty(8, 8, false, Image.Format.Rgba8));
        var picture = new U.Texture2D(8, 8) { godotTexture = null, makeLater = () => ++asked == 1 ? throw new IOException("away") : made };
        var threw = Try(() => _ = picture.godotTexture);
        Check(threw == null && picture.godotTexture == null && asked == 1, $"a picture that can't be read is empty, no error for what draws it, and not asked for again at once ({threw ?? "no exception"})");
        Thread.Sleep(1200);
        Check(ReferenceEquals(picture.godotTexture, made) && ReferenceEquals(picture.godotTexture, made) && asked == 2, "later it is made, once");
    }
}
