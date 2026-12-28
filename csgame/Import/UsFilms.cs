using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KatamariReroll.Import;

/// The US film dub: the
/// English audio of the US PS2 films, played over REROLL's own .usm picture.
///
/// FILE_00.BIN holds the PS2 films as 48 PSS sequences. This stage reads it
/// once, keeps each dubbed film's audio stream as it is on the disc (an SShd
/// header and PSX ADPCM, 38 MB for all 45), and checks that decoding it and
/// applying the recorded alignment gives the PCM
/// that us-film-dub.json records. The film
/// player decodes the track when a dubbed film loads.
///
///   us/films/NN.sshd     the disc's audio stream for REROLL film NN
///   us/films/films.json  alignment, frame order and REROLL file checks
public sealed class UsFilms
{
    public const int FormatVersion = 1;
    public const string ManifestName = "films.json";
    /// In the manifest: the films without a dub, as REROLL's own file was missing or another one, and that file's length.
    const string LeftOut = "left_out";
    public Action<string> Log = Console.WriteLine;
    public Action<double> Progress;
    /// REROLL's StreamingAssets/Movies, whose .usm files the dub plays over.
    public string RerollMovies;

    public sealed class Film
    {
        public string Stem;
        public int Sequence, OffsetSamples, OutputSamples;
        public string SshdSha256, AlignedPcmSha256, RerollUsmSha256;
        public int[] Frames;
    }

    public static (JsonObject Root, Dictionary<string, Film> Films) Facts()
    {
        using var stream = typeof(UsFilms).Assembly.GetManifestResourceStream("us-film-dub.json")
            ?? throw new InvalidDataException("us-film-dub.json is missing from the app");
        var root = JsonNode.Parse(stream) as JsonObject ?? throw new InvalidDataException("us-film-dub.json is not an object");
        var films = new Dictionary<string, Film>();
        foreach (var (stem, node) in root["films"].AsObject())
            films[stem] = Parse(stem, node.AsObject());
        return (root, films);
    }

    public static Film Parse(string stem, JsonObject entry) => new()
    {
        Stem = stem,
        Sequence = entry["sequence"]?.GetValue<int>() ?? -1,
        OffsetSamples = Required(entry, "offset_samples", stem),
        OutputSamples = Required(entry, "output_samples", stem),
        SshdSha256 = entry["sshd_sha256"]?.GetValue<string>(),
        AlignedPcmSha256 = entry["aligned_pcm_sha256"]?.GetValue<string>(),
        RerollUsmSha256 = entry["reroll_usm_sha256"]?.GetValue<string>(),
        Frames = entry["frames"] is JsonArray frames ? frames.ToInts() : null,
    };

    static int Required(JsonObject entry, string key, string stem) =>
        entry[key]?.GetValue<int>() ?? throw new FormatException($"US film {stem}: {key} is missing");

    public void Run(UsDisc disc, string outDir)
    {
        var (facts, films) = Facts();
        var discFile = facts["disc_file"].GetValue<string>();
        if (disc.Sha256(discFile) != facts["disc_file_sha256"].GetValue<string>())
            throw new InvalidDataException($"{discFile} doesn't match the US Katamari Damacy disc's films. {UsImport.Damaged}");
        var bySequence = new Dictionary<int, Film>();
        foreach (var film in films.Values) bySequence[film.Sequence] = film;

        Directory.CreateDirectory(outDir);
        var (manifest, leftOut) = (new JsonObject(), new JsonObject());
        int sequence = 0;
        using (var stream = disc.Open(discFile))
        {
            var reader = new PssReader(stream);
            for (; reader.More; sequence++)
            {
                var audio = reader.NextSequence(bySequence.ContainsKey(sequence));
                Progress?.Invoke(0.9 * stream.Position / stream.Length);
                if (!bySequence.TryGetValue(sequence, out var film)) continue;
                var entry = Import(film, audio, outDir);
                if (entry != null) manifest[film.Stem] = entry;
                else leftOut[film.Stem] = JsonValue.Create(Length(RerollMovies, film.Stem));
            }
        }
        if (sequence != facts["sequences"].GetValue<int>())
            throw new InvalidDataException($"{discFile} has {sequence} film sequences, not {facts["sequences"]}");
        var record = new JsonObject
        {
            ["format_version"] = JsonValue.Create(FormatVersion),
            ["films"] = manifest,
            [LeftOut] = leftOut,
        };
        var path = Path.Combine(outDir, ManifestName);
        File.WriteAllText(path + ".tmp", record.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Platform.FileRetry.Move(path + ".tmp", path);
        Log($"[us films] {manifest.Count} of {films.Count} films dubbed");
        Progress?.Invoke(1);
    }

    /// -1: there is no such film.
    static long Length(string movies, string stem) => new FileInfo(Path.Combine(movies, stem + ".usm")) is { Exists: true } file ? file.Length : -1;

    /// One of the films left out of the dub is another file by now: the disc given again may bring it in. One that can't be
    /// found says nothing: REROLL may only have moved.
    public static bool LeftOutChanged(string us, string movies)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(Path.Combine(us, "films", ManifestName)))?[LeftOut] is JsonObject films
                && System.Linq.Enumerable.Any(films, film => Length(movies, film.Key) is > 0 and var now && now != film.Value.GetValue<long>());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return false; }
    }

    /// The import found no film that it could dub.
    public static bool None(string us)
    {
        try { return JsonNode.Parse(File.ReadAllText(Path.Combine(us, "films", ManifestName)))?["films"] is JsonObject { Count: 0 }; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return false; }
    }

    JsonObject Import(Film film, byte[] audio, string outDir)
    {
        if (UsData.Hex(SHA256.HashData(audio)) != film.SshdSha256)
            throw new InvalidDataException($"US film {film.Stem}: the disc's audio stream differs from the measured one");
        var aligned = Aligned(audio, film.OffsetSamples, film.OutputSamples);
        var hash = UsData.Hex(SHA256.HashData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(aligned.AsSpan())));
        if (hash != film.AlignedPcmSha256)
            throw new InvalidDataException($"US film {film.Stem}: the decoded dub differs from the measured one");
        // The dub is timed to this REROLL file's picture: skip films whose
        // .usm differs (the original audio then plays).
        var usm = Path.Combine(RerollMovies, film.Stem + ".usm");
        if (!File.Exists(usm)) { Log($"[us films] {film.Stem}: REROLL has no {film.Stem}.usm"); return null; }
        string usmHash;
        using (var input = File.OpenRead(usm)) usmHash = UsData.Hex(SHA256.HashData(input));
        if (usmHash != film.RerollUsmSha256) { Log($"[us films] {film.Stem}: REROLL's {film.Stem}.usm differs; keeping its own audio"); return null; }

        // Through a temporary file, so an interrupted import never leaves a
        // truncated track under the real name.
        var sshd = Path.Combine(outDir, film.Stem + ".sshd");
        File.WriteAllBytes(sshd + ".tmp", audio);
        Platform.FileRetry.Move(sshd + ".tmp", sshd);
        var entry = new JsonObject
        {
            ["file"] = JsonValue.Create(film.Stem + ".sshd"),
            ["sshd_sha256"] = JsonValue.Create(film.SshdSha256),
            ["offset_samples"] = JsonValue.Create(film.OffsetSamples),
            ["output_samples"] = JsonValue.Create(film.OutputSamples),
            ["aligned_pcm_sha256"] = JsonValue.Create(film.AlignedPcmSha256),
            ["reroll_usm_sha256"] = JsonValue.Create(film.RerollUsmSha256),
            ["reroll_usm_bytes"] = JsonValue.Create(new FileInfo(usm).Length),
        };
        if (film.Frames != null)
        {
            var frames = new JsonArray();
            foreach (var f in film.Frames) frames.Add(JsonValue.Create(f));
            entry["frames"] = frames;
        }
        return entry;
    }

    // --- Audio -------------------------------------------------------------------

    /// Decodes an SShd stream to interleaved stereo 48 kHz PCM (decode_sshd).
    public static short[] DecodeSshd(ReadOnlySpan<byte> audio)
    {
        if (audio.Length < 40 || !audio[..4].SequenceEqual("SShd"u8) || !audio[32..36].SequenceEqual("SSbd"u8))
            throw new InvalidDataException("Missing SShd/SSbd audio header");
        int headerSize = BitConverter.ToInt32(audio[4..]), codec = BitConverter.ToInt32(audio[8..]),
            rate = BitConverter.ToInt32(audio[12..]), channels = BitConverter.ToInt32(audio[16..]),
            interleave = BitConverter.ToInt32(audio[20..]), size = BitConverter.ToInt32(audio[36..]);
        if ((codec, rate, channels, interleave) != (16, 48000, 2, 4096))
            throw new InvalidDataException("Unsupported SShd layout (expected 48 kHz stereo PSX ADPCM / 4096)");
        var body = audio[40..];
        if (headerSize != size + 32 || body.Length != size || size % (channels * 16) != 0 || size % (interleave * channels) != 0)
            throw new InvalidDataException("SShd body size is truncated or unbalanced");
        // De-interleave each channel into one block run: ADPCM history carries
        // across interleave cuts.
        var left = new byte[size / 2];
        var right = new byte[size / 2];
        for (int start = 0, at = 0; start < size; start += interleave * 2, at += interleave)
        {
            body.Slice(start, interleave).CopyTo(left.AsSpan(at));
            body.Slice(start + interleave, interleave).CopyTo(right.AsSpan(at));
        }
        var l = UsVoices.DecodeAdpcm(left);
        var r = UsVoices.DecodeAdpcm(right);
        var pcm = new short[l.Length * 2];
        for (int i = 0; i < l.Length; i++) { pcm[2 * i] = l[i]; pcm[2 * i + 1] = r[i]; }
        return pcm;
    }

    /// The dub as it plays: decoded, then moved by `offset` samples (positive
    /// pads the head with silence) and cut or padded to `samples` (align_audio).
    public static short[] Aligned(ReadOnlySpan<byte> sshd, int offset, int samples)
    {
        var pcm = DecodeSshd(sshd);
        int frames = pcm.Length / 2;
        var result = new short[samples * 2];
        int sourceStart = Math.Max(0, -offset), targetStart = Math.Max(0, offset);
        int copied = Math.Max(0, Math.Min(frames - sourceStart, samples - targetStart));
        if (copied > 0) pcm.AsSpan(sourceStart * 2, copied * 2).CopyTo(result.AsSpan(targetStart * 2));
        return result;
    }

    // --- PSS ---------------------------------------------------------------------

    /// Walks FILE_00.BIN's PSS sequences in order (demux_sequence), keeping
    /// the private-stream audio. Each sequence starts on a 2048-byte boundary.
    sealed class PssReader
    {
        readonly Stream stream;
        readonly byte[] header = new byte[14];
        byte[] packet = new byte[65536 + 6];
        long cursor;

        public PssReader(Stream stream) { this.stream = stream; }
        public bool More => cursor < stream.Length;

        void Read(byte[] into, int count)
        {
            stream.Position = cursor;
            stream.ReadExactly(into, 0, count);
        }

        public byte[] NextSequence(bool keep)
        {
            var audio = new MemoryStream();
            long start = cursor;
            while (cursor + 4 <= stream.Length)
            {
                Read(header, 4);
                if (header[0] != 0 || header[1] != 0 || header[2] != 1) throw new InvalidDataException($"Invalid PSS packet at 0x{cursor:x}");
                int sid = header[3];
                if (sid == 0xB9)
                {
                    if (audio.Length == 0 && keep) throw new InvalidDataException("PSS sequence has no audio");
                    cursor = (cursor + 4 + 2047) / 2048 * 2048;
                    return audio.ToArray();
                }
                if (sid == 0xBA)
                {
                    Read(header, 14);
                    cursor += 14 + (header[13] & 7);
                    continue;
                }
                Read(header, 6);
                int length = (header[4] << 8) | header[5];
                long end = cursor + 6 + length;
                if (end > stream.Length) throw new InvalidDataException("Truncated PSS packet");
                if (sid == 0xBD && keep)
                {
                    Read(packet, 6 + length);
                    int payload = 9 + packet[8];
                    if (payload + 4 > 6 + length || packet[payload] != 0xFF || packet[payload + 1] != 0xA1 || packet[payload + 2] != 0 || packet[payload + 3] != 0)
                        throw new InvalidDataException("Unknown PSS audio substream");
                    audio.Write(packet, payload + 4, 6 + length - payload - 4);
                }
                cursor = end;
            }
            throw new InvalidDataException($"PSS sequence at 0x{start:x} has no program end");
        }
    }
}

static class JsonArrayExtensions
{
    public static int[] ToInts(this JsonArray array)
    {
        var result = new int[array.Count];
        for (int i = 0; i < array.Count; i++) result[i] = array[i]?.GetValue<int>() ?? throw new FormatException("null frame number");
        return result;
    }
}
