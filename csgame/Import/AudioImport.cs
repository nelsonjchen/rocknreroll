using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace KatamariReroll.Import;

/// Decodes REROLL's sound banks and music to PCM WAV and writes
/// host_manifest.json. The SoundDataPrefab
/// supplies the bank mappings (filenames are never used to infer sound IDs);
/// the original managed constructors supply mission BGM choices and channel
/// counts.
public sealed class AudioImport
{
    static readonly string[] BankFields = { "commonBank", "etcBank", "gameBank", "gameOverBank", "multiPlayer", "bgm", "select" };
    static readonly string[] GroupNames = { "CommonBank", "EtcBank", "GameBank", "GameOverBank", "MultiPlayer", "BGM", "SELECT" };
    static readonly string[] IdFields = { "commonBankID", "etcBankID", "gameBankID", "gameOverBankID", "multiPlayerID", "bgmID" };

    readonly string data, output;
    readonly ClassLayouts classes;
    readonly Dictionary<uint, byte[]> headers;
    readonly Dictionary<string, UnityFile> files = new();
    readonly Dictionary<string, string> hashes = new();
    UnitySideReader sides;
    /// False for the setup build: no WAV files; each clip's "file" is a
    /// RerollAudio locator the game decodes from REROLL's bank at runtime.
    /// The import still decodes every clip once, to check it.
    public bool WritePcm = true;
    /// Files with blank parts to use as they are, by full path (GameImport): their sounds that can't be decoded are left out.
    public HashSet<string> GapsAccepted = new();
    public Action<string> Log = Console.WriteLine;
    /// Fraction of SoundData's clip references exported so far (0..1).
    public Action<double> Progress;

    public AudioImport(string dataRoot, string unityPlayerDll, string outRoot, ClassLayouts classes)
    {
        data = Path.GetFullPath(dataRoot);
        output = outRoot;
        this.classes = classes;
        headers = FsbVorbis.SetupHeaders(unityPlayerDll);
    }

    UnityFile Open(string path) => files.TryGetValue(path, out var f) ? f : files[path] = new UnityFile(path, classes);

    string Sha(string path)
    {
        if (hashes.TryGetValue(path, out var h)) return h;
        using var stream = File.OpenRead(path);
        return hashes[path] = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public void Run()
    {
        try { RunCore(); }
        finally { foreach (var f in files.Values) f.Dispose(); }
    }

    void RunCore()
    {
        var clipDir = Path.Combine(output, "clips");
        Directory.CreateDirectory(WritePcm ? clipDir : output);

        var manager = Open(Path.Combine(data, "globalgamemanagers"));
        string prefabFile = null;
        long prefabId = 0;
        foreach (var (file, info) in manager.Objects())
        {
            if (info.TypeId != 147) continue;
            foreach (List<object> pair in manager.Read(file, info).List("m_Container"))
            {
                if (pair[0].ToString().ToLowerInvariant() != "sounddataprefab") continue;
                var pointer = (TreeDict)pair[1];
                prefabId = pointer.Long("m_PathID");
                int fileId = pointer.Int("m_FileID");
                prefabFile = fileId != 0 ? Path.Combine(data, manager.External(fileId)) : manager.Path;
            }
        }
        if (prefabFile == null) throw new InvalidDataException("SoundDataPrefab is absent from Unity ResourceManager");
        var environment = Open(prefabFile);
        var prefab = environment.Read(prefabId);
        var candidates = new List<(AssetsTools.NET.Extra.AssetsFileInstance, AssetsTools.NET.AssetFileInfo)>();
        foreach (TreeDict item in prefab.List("m_Component"))
        {
            var c = item.Dict("component");
            var found = environment.Find(c.Long("m_PathID"));
            if (found.info.TypeId == 114) candidates.Add(found);
        }
        if (candidates.Count != 1) throw new InvalidDataException("SoundDataPrefab has an unexpected component layout");
        var owner = candidates[0];
        var behaviour = environment.Read(owner.Item1, owner.Item2);
        var script = behaviour.Dict("m_Script");
        var scriptFile = script.Int("m_FileID") == 0 ? environment : Open(Path.Combine(data, environment.External(script.Int("m_FileID"))));
        if (scriptFile.Read(script.Long("m_PathID"))["m_ClassName"]?.ToString() != "SoundData")
            throw new InvalidDataException("SoundDataPrefab component is not SoundData");
        var schema = DecodeSoundData(environment.Raw(owner.Item1, owner.Item2));

        var assemblyFile = Path.Combine(data, "Managed/Assembly-CSharp.dll");
        List<long> missionBgms, channelCounts;
        using (var assembly = AssemblyDefinition.ReadAssembly(assemblyFile))
        {
            missionBgms = IntInitializer(assembly, "GameManager", "s8BgmTbl");
            channelCounts = IntInitializer(assembly, "SoundController", "channelCount");
        }
        string sourceHash = Sha(prefabFile);
        var clips = new TreeDict();
        var unavailable = new List<object>();

        int references = ((List<string>)schema["bgmName"]).Count, exported = 0;
        for (int g = 0; g < BankFields.Length; g++)
            if (GroupNames[g] != "BGM")
                foreach (var (_, pathId) in (List<(int, long)>)schema[BankFields[g]]) if (pathId != 0) references++;

        TreeDict Export(UnityFile source, long pathId)
        {
            Progress?.Invoke(Math.Min(1.0, (double)++exported / references));
            var name = Path.GetFileName(source.Path);
            var key = $"{name}:{ObjectId.Text(pathId)}";
            if (clips[key] is TreeDict existing) return existing;
            var (file, info) = source.Find(pathId);
            if (info.TypeId != 83) throw new InvalidDataException($"SoundData points to class {info.TypeId} rather than AudioClip");
            var clip = source.Read(file, info);
            var resource = clip.Dict("m_Resource");
            FsbVorbis.Pcm pcm;
            try
            {
                pcm = FsbVorbis.Decode(source.Resource(resource.Str("m_Source"), resource.Long("m_Offset"), resource.Long("m_Size")), headers);
                double seconds = Convert.ToDouble(clip["m_Length"]);
                if (pcm.Rate != clip.Int("m_Frequency") || pcm.Channels != clip.Int("m_Channels"))
                    throw new InvalidDataException($"Decoded sample format differs for {clip.Str("m_Name")}");
                if (Math.Abs((double)pcm.Frames / pcm.Rate - seconds) > 0.1)
                    throw new InvalidDataException($"Decoded duration differs for {clip.Str("m_Name")}");
            }
            catch (Exception e)
            {
                var bankFile = source.ResourceFile(resource.Str("m_Source"));
                if (e is not FsbVorbis.MissingSetupHeaderException && !(GameImport.Damaged(e) && GapsAccepted.Contains(Path.GetFullPath(bankFile))))
                    throw new InvalidDataException(GameImport.CantConvert(Path.GetFileName(bankFile), e), e);
                unavailable.Add(new TreeDict { new("name", clip.Str("m_Name")), new("source", name), new("path_id", pathId), new("reason", e.Message) });
                Log($"skipped {clip.Str("m_Name")}: {e.Message}");
                return null;
            }
            var label = Regex.Replace(clip.Str("m_Name"), "[^A-Za-z0-9_.-]", "_");
            var filename = $"{Path.GetFileNameWithoutExtension(name)}_{ObjectId.Text(pathId)}_{label}.wav";
            // The WAV's bytes as they are written, without building the file in memory.
            var header = FsbVorbis.WavHeader(pcm);
            var samples = MemoryMarshal.AsBytes(pcm.Samples.AsSpan());
            int wavBytes = header.Length + samples.Length;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            sha.AppendData(header);
            sha.AppendData(samples);
            string clipFile;
            if (WritePcm)
            {
                using var wav = File.Create(Path.Combine(clipDir, filename));
                wav.Write(header);
                wav.Write(samples);
                clipFile = "clips/" + filename;
            }
            else
            {
                sides ??= new UnitySideReader(data, classes);
                clipFile = RerollAudio.Locator(sides.Group(source.Path), resource.Str("m_Source"), resource.Long("m_Offset"), resource.Long("m_Size"), wavBytes);
            }
            var record = new TreeDict
            {
                new("name", clip.Str("m_Name")), new("file", clipFile), new("path_id", pathId),
                new("source", name), new("source_sha256", source.Path == prefabFile ? sourceHash : Sha(source.Path)),
                new("sha256", Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant()), new("bytes", (long)wavBytes),
                new("seconds", clip["m_Length"]), new("frames", (long)pcm.Frames),
                new("sample_rate", (long)pcm.Rate), new("channels", (long)pcm.Channels),
            };
            clips.Add(new(key, record));
            return record;
        }

        var banks = new TreeDict();
        for (int g = 0; g < BankFields.Length; g++)
        {
            if (GroupNames[g] == "BGM") continue; // SoundData.GetClip takes BGM from bgmName bundles.
            var records = new List<object>();
            foreach (var (fileId, pathId) in (List<(int, long)>)schema[BankFields[g]])
            {
                if (pathId == 0) { records.Add(null); continue; }
                var source = fileId != 0 ? Open(Path.Combine(data, environment.External(fileId))) : environment;
                records.Add(Export(source, pathId));
            }
            banks.Add(new(GroupNames[g], records));
        }
        var bgms = new List<object>();
        var bgmNames = (List<string>)schema["bgmName"];
        for (int i = 0; i < bgmNames.Count; i++)
        {
            var name = bgmNames[i];
            var record = new TreeDict { new("id", (long)i), new("name", name), new("bundle", name.ToLowerInvariant()), new("clip", null) };
            var bundle = Open(Path.Combine(data, "StreamingAssets/StandaloneWindows", name.ToLowerInvariant()));
            var match = bundle.Objects().First(o => o.info.TypeId == 83 && bundle.Read(o.file, o.info).Str("m_Name") == name);
            record.RemoveAt(3);
            record.Add(new("clip", Export(bundle, match.info.PathId)));
            bgms.Add(record);
            Log($"bgm {i} {name}");
        }

        var cri = new TreeDict();
        foreach (var f in IdFields) cri.Add(new(f, ((List<string>)schema[f]).Cast<object>().ToList()));
        var manifest = new TreeDict
        {
            new("format_version", 1L), new("source", prefabFile), new("source_sha256", sourceHash),
            new("sound_data_path_id", owner.Item2.PathId), new("assembly_sha256", Sha(assemblyFile)),
            new("channel_names", new List<object> { "BGM", "SE", "VOICE1" }), new("channel_counts", channelCounts.Cast<object>().ToList()),
            new("banks", banks), new("bgm", bgms), new("mission_bgm_ids", missionBgms.Cast<object>().ToList()),
            new("cri_ids", cri),
            new("native_callback", new TreeDict
            {
                new("bank", "GameBank"), new("channel", "SE"), new("loop", false), new("pan_applied", false),
                new("default_pitch", 1.0), new("voice_min_id", 120L),
                new("voice_pitch_by_stage", new TreeDict { new("2", 1.0666), new("3", 1.1333) }),
                new("suppress_during_gameclear", true),
            }),
            new("clips", clips),
        };
        if (unavailable.Count > 0) manifest.Add(new("unavailable", unavailable));
        var path = Path.Combine(output, "host_manifest.json");
        using (var stream = File.Create(path + ".tmp"))
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            TreeJson.Write(w, manifest);
        Platform.FileRetry.Move(path + ".tmp", path);
        Log($"{clips.Count} clips, {unavailable.Count} unavailable -> {path}");
    }

    /// SoundData's serialized fields after the MonoBehaviour base (28 bytes + name).
    static Dictionary<string, object> DecodeSoundData(byte[] payload)
    {
        int offset = 28;
        int Count()
        {
            int value = BitConverter.ToInt32(payload, offset);
            offset += 4;
            if (value < 0 || value > 10000) throw new InvalidDataException($"Invalid SoundData length {value}");
            return value;
        }
        string Str()
        {
            int count = Count();
            var value = Encoding.UTF8.GetString(payload, offset, count);
            offset = (offset + count + 3) & ~3;
            return value;
        }
        List<(int, long)> Pointers()
        {
            int count = Count();
            var result = new List<(int, long)>();
            for (int i = 0; i < count; i++) result.Add((BitConverter.ToInt32(payload, offset + i * 12), BitConverter.ToInt64(payload, offset + i * 12 + 4)));
            offset += count * 12;
            return result;
        }
        List<string> Strings() { int n = Count(); var r = new List<string>(); for (int i = 0; i < n; i++) r.Add(Str()); return r; }

        Str();
        var result = new Dictionary<string, object>();
        foreach (var name in BankFields) result[name] = Pointers();
        result["bgmName"] = Strings();
        foreach (var name in IdFields) result[name] = Strings();
        if (offset != payload.Length) throw new InvalidDataException($"SoundData schema consumed {offset}/{payload.Length} bytes");
        return result;
    }

    /// A CLR InitializeArray field initializer in the owner's constructor; other IL layouts are refused.
    static List<long> IntInitializer(AssemblyDefinition assembly, string ownerName, string fieldName)
    {
        var owner = assembly.MainModule.Types.First(t => t.Name == ownerName);
        var field = owner.Fields.First(f => f.Name == fieldName);
        var ctor = owner.Methods.First(m => m.Name == ".ctor");
        var code = ctor.Body.Instructions;
        int store = code.ToList().FindIndex(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Resolve() == field);
        if (store < 5) throw new InvalidDataException($"Unsupported {ownerName}.{fieldName} initializer");
        var seq = code.Skip(store - 5).Take(5).ToList();
        if (seq[1].OpCode != OpCodes.Newarr || seq[2].OpCode != OpCodes.Dup || seq[3].OpCode != OpCodes.Ldtoken || seq[4].OpCode != OpCodes.Call)
            throw new InvalidDataException($"Unsupported {ownerName}.{fieldName} initializer");
        int count = seq[0].OpCode.Code switch
        {
            Code.Ldc_I4 => (int)seq[0].Operand,
            Code.Ldc_I4_S => (sbyte)seq[0].Operand,
            Code.Ldc_I4_0 => 0, Code.Ldc_I4_1 => 1, Code.Ldc_I4_2 => 2, Code.Ldc_I4_3 => 3, Code.Ldc_I4_4 => 4,
            Code.Ldc_I4_5 => 5, Code.Ldc_I4_6 => 6, Code.Ldc_I4_7 => 7, Code.Ldc_I4_8 => 8,
            _ => throw new InvalidDataException("Initializer length is not a constant"),
        };
        if (((MethodReference)seq[4].Operand).Name != "InitializeArray") throw new InvalidDataException("Initializer does not call InitializeArray");
        var initial = ((FieldReference)seq[3].Operand).Resolve().InitialValue;
        var values = new List<long>();
        for (int i = 0; i < count; i++) values.Add(BitConverter.ToInt32(initial, i * 4));
        return values;
    }
}
