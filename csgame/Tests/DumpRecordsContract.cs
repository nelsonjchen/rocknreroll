using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Data;

namespace KatamariReroll.Tests;

/// Dump files between loads (DumpRecords): packed, every record still reads as it did, and a record
/// taken before stays whole. Headless. With KATAMARI_DUMP_COMPARE=1 it also compares every record of
/// every imported file (KATAMARI_IMPORT) with the file parsed in one piece; that takes minutes.
public partial class DumpRecordsContract : Node
{
    int checks, failures;

    void Check(bool passed, string what)
    {
        checks++;
        if (passed) return;
        failures++;
        GD.PrintErr($"[dump-records] FAIL {what}");
    }

    public override void _Ready()
    {
        var root = Directory.CreateTempSubdirectory("dump-records").FullName;
        try { Authored(root); Broken(root); Emitters(root); }
        catch (Exception e) { Check(false, e.ToString()); }
        finally { Directory.Delete(root, true); }
        if (System.Environment.GetEnvironmentVariable("KATAMARI_DUMP_COMPARE") == "1") CompareImport(System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT"));
        GD.Print($"[dump-records] {(failures == 0 ? "PASS" : "FAIL")} {checks} checks, {failures} failed");
        GetTree().Quit(failures == 0 ? 0 : 1);
    }

    /// Emitters with the same data share one copy, without the modules that are off. A clip finds its data when it is asked.
    void Emitters(string root)
    {
        static JsonElement Emitter(int on, string size) => JsonDocument.Parse($$"""
            {"m_GameObject":{"m_PathID":"{{on}}"},"lengthInSec":5.0,"InitialModule":{"enabled":false,"size3D":true},"EmissionModule":{"enabled":false,"m_Bursts":[1]},
            "SizeModule":{"enabled":true,"curve":{{size}} },"ColorModule":{"enabled":false,"gradient":[1,2,3]},"SubModule":{"enabled":false},"moveWithTransform":0}
            """).RootElement;
        object first = ParticleLoader.Shared(Emitter(1, "[1.50]")), second = ParticleLoader.Shared(Emitter(2, "[1.50]")), other = ParticleLoader.Shared(Emitter(1, "[1.5]"));
        Check(ReferenceEquals(first, second), "two emitters with the same data do not share it");
        Check(!ReferenceEquals(first, other), "emitters with different data share it");
        Check(((JsonElement)first).GetRawText() == """{"lengthInSec":5.0,"InitialModule":{"enabled":false,"size3D":true},"EmissionModule":{"enabled":false,"m_Bursts":[1]},"SizeModule":{"enabled":true,"curve":[1.50] },"moveWithTransform":0}""",
            "an emitter's data is not what the host reads: " + first);
        GC.KeepAlive(second);

        var file = Store(root, """{"objects":[""" + Record(3) + """],"externals":[]}""").Load("scene");
        var late = new DumpRecord(file, 3);
        file.RuntimeObjects.Pack();
        file.RuntimeObjects.Unload();
        Check(file.RuntimeObjects.Size().Open == 0 && late.Data.GetRawText() == SerializedFileData.Data(file.RuntimeObjects[3]).GetRawText()
            && late.Data.GetProperty("list").GetArrayLength() == 3, "a record read late differs");
    }

    static string Record(int i) => i % 7 == 0
        ? $$"""{"d":{"m_Skin":[ 1, {{i}} ],"m_BindPose":[{"x":3}],"m_BakedConvexCollisionMesh":[8],"keep":[{{i}}]},"id":"{{i}}","t":"Mesh","c":43}"""
        : $$"""{"id":"{{i}}", "c":{{(i == 5 ? 142 : 114)}},"t":"MonoBehaviour","d":{"m_Name":"caf\u00e9 {{i}} ],[ \" , ","m_Skin":[{{i}}],"list":[{{string.Join(",", Enumerable.Range(0, i % 50))}}] } }""";

    static DumpStore Store(string root, string text)
    {
        Directory.CreateDirectory(Path.Combine(root, "g"));
        File.WriteAllText(Path.Combine(root, "index.json"), """{"sources":{"s":{"group":"g","files":["scene"]}}}""");
        using var compressor = new ZstdSharp.Compressor();
        File.WriteAllBytes(Path.Combine(root, "g/scene.json.zst"), compressor.Wrap(Encoding.UTF8.GetBytes(text)).ToArray());
        return new DumpStore(root);
    }

    void Authored(string root)
    {
        const int count = 6000;
        // Written with spaces and in an odd order, as an importer may.
        var store = Store(root, """{ "name":"x", "objects":[{"id":"9","t":"Old","c":1}], "objects" : [ """ + string.Join(" ,\n", Enumerable.Range(1, count).Select(Record)) + """ ], "externals":["archive:/CAB-1/CAB-1", "b"] }""");
        int before = DumpRecords.ParsedBlocks;
        var file = store.Load("scene");
        var records = file.RuntimeObjects;
        Check(file.Externals.SequenceEqual(new[] { "CAB-1", "b" }), "the externals differ");
        Check(records.Count == count && file.Order.SequenceEqual(Enumerable.Range(1, count).Select(i => (long)i)), "the records or their order differ");
        Check(records.Size().Blocks > 4 && DumpRecords.ParsedBlocks - before == records.Size().Blocks, "the file is not in blocks, or they are not counted");
        Check(records.ClassId(5) == 142 && records.ClassId(7) == 43 && records.ClassId(-1) == 0, "a record's class is wrong");
        for (int i = 1; i <= count; i++)
        {
            var record = records[i];
            if (i % 7 != 0) { if (record.GetRawText() != Record(i)) { Check(false, $"record {i} differs"); break; } continue; }
            var data = SerializedFileData.Data(record);
            if (data.GetProperty("m_Skin").GetArrayLength() != 0 || data.GetProperty("m_BindPose").GetArrayLength() != 0
                || data.GetProperty("m_BakedConvexCollisionMesh").GetArrayLength() != 0 || data.GetProperty("keep")[0].GetInt32() != i) { Check(false, $"mesh {i} differs"); break; }
            if (i % 700 == 0) Check(file.Objects[i].GetRawText() == Record(i), $"mesh {i}'s whole record differs");
        }
        Check(Slack(records[1]) == 0, "a token index holds unused room");

        var raw = Enumerable.Range(1, count).Select(i => records[i].GetRawText()).ToArray();
        var held = records[count];
        var same = records[3];
        Check(records[3].Equals(same), "a record is another one within a load");
        store.Unload();
        Check(records.Size().Open == records.Size().Blocks, "a file was let go before it was packed");
        store.Pack().Wait();
        long text = records.Size().Text;
        Check(records[3].Equals(same), "packing alone changed a record");
        Check(store.Unload() == text && records.Size() is { Open: 0, Text: 0 } size && size.Packed * 4 < text, "the parsed form is still held");
        Check(held.GetRawText() == Record(count), "a record in use lost its text");
        Check(records.ClassId(5) == 142 && records.ContainsKey(4) && records.Size().Open == 0, "asking for a class parsed a block");
        before = DumpRecords.ParsedBlocks;
        Check(records[4].GetRawText() == raw[3] && records.Size().Open == 1 && DumpRecords.ParsedBlocks == before + 1, "one record opened more than its block, or uncounted");
        Check(!records.TryGetValue(count + 1, out _), "a record that is not there was found");
        Check(Enumerable.Range(1, count).All(i => records[i].GetRawText() == raw[i - 1]), "a record differs after it was packed");

        // Readers on other threads while the game's thread lets go: they get whole records.
        bool stop = false; int wrong = 0;
        var readers = Enumerable.Range(0, 4).Select(seed => Task.Run(() =>
        {
            var random = new Random(seed);
            while (!Volatile.Read(ref stop)) { int i = random.Next(1, count + 1); if (records[i].GetRawText() != raw[i - 1]) Interlocked.Increment(ref wrong); }
        })).ToArray();
        for (int i = 0; i < 300; i++) { store.Pack().Wait(); store.Unload(); }
        Volatile.Write(ref stop, true);
        Task.WaitAll(readers);
        Check(wrong == 0, $"{wrong} records read wrong while blocks were let go");
    }

    static int Slack(JsonElement record)
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var parent = typeof(JsonElement).GetField("_parent", any).GetValue(record);
        var index = parent.GetType().GetField("_parsedData", any).GetValue(parent);
        return ((byte[])index.GetType().GetField("_data", any).GetValue(index)).Length - (int)index.GetType().GetProperty("Length", any).GetValue(index);
    }

    void Broken(string root)
    {
        foreach (var (text, what) in new[]
        {
            ("""{"externals":[],"objects":[{"id":"1","t":"A"},{"id":"2","t":"B"]}""", "a cut record"),
            ("""{"externals":[],"objects":[{"id":"1","t":"A"}]""", "a cut file"),
            ("""{"externals":[],"objects":[{"id":"one","t":"A"}]}""", "a wrong id"),
            ("""{"externals":[],"objects":[{"t":"A"}]}""", "no id"),
            ("""{"externals":[],"objects":[{"id":"1","t":"A"}]} x""", "text after the end"),
            ("""{"objects":[]}""", "no externals"),
        })
        {
            bool threw = false;
            try { Store(root, text).Load("scene"); } catch (Exception) { threw = true; }
            Check(threw, $"a file with {what} loads");
        }
        Check(Store(root, """{"externals":[],"objects":[]}""").Load("scene").Order.Count == 0, "a file without records does not load");
    }

    void CompareImport(string root)
    {
        var store = new DumpStore(root); int files = 0; long records = 0;
        foreach (var path in Directory.EnumerateFiles(root, "*.json.zst", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(path)[..^".json.zst".Length];
            if (!store.Has(name)) continue;
            using var decompressor = new ZstdSharp.Decompressor { };
            using var whole = JsonDocument.Parse(decompressor.Unwrap(File.ReadAllBytes(path)).ToArray());
            var file = store.Load(name);
            store.Pack().Wait(); store.Unload();
            var objects = whole.RootElement.GetProperty("objects"); int at = 0; bool same = objects.GetArrayLength() == file.Order.Count;
            foreach (var expected in objects.EnumerateArray())
            {
                if (!same) break;
                long id = long.Parse(expected.GetProperty("id").GetString()); var record = file.RuntimeObjects[id];
                same = file.Order[at++] == id && file.RuntimeObjects.ClassId(id) == SerializedFileData.ClassId(expected);
                if (SerializedFileData.Type(expected) != "Mesh") same &= record.GetRawText() == expected.GetRawText();
                else foreach (var field in SerializedFileData.Data(expected).EnumerateObject())
                    same &= field.Name is "m_BakedTriangleCollisionMesh" or "m_BakedConvexCollisionMesh" or "m_Skin" or "m_BindPose" || SerializedFileData.Data(record).GetProperty(field.Name).GetRawText() == field.Value.GetRawText();
                records++;
            }
            Check(same, $"{name} differs from the file in one piece");
            store.Forget(name); files++;
        }
        GD.Print($"[dump-records] compared {files} files, {records} records");
    }
}
