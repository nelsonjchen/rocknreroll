using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KatamariReroll.Import;

/// The player's US PS2 disc (SLUS-21008): an .iso image or a mounted disc
/// folder. Files are read in place with ranged streams; nothing is copied.
public sealed class UsDisc : IDisposable
{
    const int Sector = 2048;
    readonly string path;
    readonly bool image;
    readonly Dictionary<string, (long Offset, long Size)> files = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> hashes = new(StringComparer.OrdinalIgnoreCase);

    public UsDisc(string path)
    {
        this.path = path;
        image = File.Exists(path);
        if (!image)
        {
            if (!Directory.Exists(path)) throw new FileNotFoundException("US disc not found", path);
            return;
        }
        using var stream = File.OpenRead(path);
        var pvd = ReadAt(stream, 16L * Sector, Sector);
        if (pvd[0] != 1 || Encoding.ASCII.GetString(pvd, 1, 5) != "CD001") throw new InvalidDataException("Not an ISO 9660 disc image");
        uint rootLba = BitConverter.ToUInt32(pvd, 158), rootSize = BitConverter.ToUInt32(pvd, 166);
        var dir = ReadAt(stream, (long)rootLba * Sector, (int)rootSize);
        for (int i = 0; i < dir.Length;)
        {
            int length = dir[i];
            if (length == 0) { i = (i / Sector + 1) * Sector; continue; }
            if (length < 34 || i + length > dir.Length) throw new InvalidDataException("Truncated ISO root record");
            var name = Encoding.ASCII.GetString(dir, i + 33, dir[i + 32]).Split(';')[0];
            files[name] = (BitConverter.ToUInt32(dir, i + 2) * (long)Sector, BitConverter.ToUInt32(dir, i + 10));
            i += length;
        }
    }

    public void Dispose() { }

    public bool Has(string name) => image ? files.ContainsKey(name) : File.Exists(Path.Combine(path, name));

    public Stream Open(string name)
    {
        if (!image) return File.OpenRead(Path.Combine(path, name));
        if (!files.TryGetValue(name, out var at)) throw new FileNotFoundException($"{name} is not on the disc");
        return new Window(File.OpenRead(path), at.Offset, at.Size);
    }

    public byte[] ReadAll(string name)
    {
        using var stream = Open(name);
        return ReadAt(stream, 0, checked((int)stream.Length));
    }

    /// SHA-256 of one disc file, computed once per disc.
    public string Sha256(string name)
    {
        lock (hashes)
        {
            if (hashes.TryGetValue(name, out var known)) return known;
            using var stream = Open(name);
            return hashes[name] = UsData.Hex(SHA256.HashData(stream));
        }
    }

    public static byte[] ReadAt(Stream stream, long offset, int count)
    {
        var data = new byte[count];
        stream.Position = offset;
        stream.ReadExactly(data);
        return data;
    }

    /// A read-only view of one file inside the image.
    sealed class Window : Stream
    {
        readonly Stream inner;
        readonly long start, length;
        long position;
        public Window(Stream inner, long start, long length) { this.inner = inner; this.start = start; this.length = length; }
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => position; set => position = value; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (position >= length) return 0;
            count = (int)Math.Min(count, length - position);
            inner.Position = start + position;
            int read = inner.Read(buffer, offset, count);
            position += read;
            return read;
        }
        public override long Seek(long offset, SeekOrigin origin)
        {
            position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => position + offset, _ => length + offset };
            return position;
        }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}

/// The US executable (SLUS_210.08): reads by PS2 virtual address.
public sealed class Ps2Elf
{
    public readonly byte[] Data;
    readonly List<(uint Kind, uint Offset, uint Virtual, uint Size)> segments = new();

    public Ps2Elf(byte[] data)
    {
        if (data.Length < 52 || data[0] != 0x7f || data[1] != 'E' || data[2] != 'L' || data[3] != 'F' || data[4] != 1 || data[5] != 1 || data[6] != 1)
            throw new InvalidDataException("Expected a little-endian 32-bit USA PS2 ELF");
        Data = data;
        uint offset = BitConverter.ToUInt32(data, 28);
        int stride = BitConverter.ToUInt16(data, 42), count = BitConverter.ToUInt16(data, 44);
        for (int i = 0; i < count; i++)
        {
            int at = (int)offset + i * stride;
            segments.Add((BitConverter.ToUInt32(data, at), BitConverter.ToUInt32(data, at + 4), BitConverter.ToUInt32(data, at + 8), BitConverter.ToUInt32(data, at + 16)));
        }
    }

    public ReadOnlySpan<byte> Read(long address, int length)
    {
        foreach (var (kind, offset, virt, size) in segments)
            if (kind == 1 && virt <= address && address + length <= (long)virt + size)
                return Data.AsSpan((int)(offset + address - virt), length);
        throw new InvalidDataException($"ELF address out of bounds: 0x{address:x}+{length}");
    }

    public uint U32(long address) => BitConverter.ToUInt32(Read(address, 4));
}

/// Helpers shared by the US disc stages.
public static class UsData
{
    public static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
    public static string Sha(ReadOnlySpan<byte> bytes) => Hex(SHA256.HashData(bytes));
    public static string Sha(string text) => Sha(Encoding.UTF8.GetBytes(text));
    public static string FileSha(string file) { using var s = File.OpenRead(file); return Hex(SHA256.HashData(s)); }

    /// The game's LZ resource compression (low byte: offset bits, high: length bits).
    public static byte[] ExpandLz(byte[] raw, int expected, uint param)
    {
        int offsetBits = (int)(param & 255), lengthBits = (int)(param >> 8);
        if (offsetBits is < 1 or > 16 || lengthBits is < 1 or > 8) throw new InvalidDataException("Unsupported compression parameters");
        ulong bits = 0; int available = 0, cursor = 0;
        var input = raw;
        int Take(int count)
        {
            if (available >= count)
            {
                int value = (int)(bits & ((1UL << count) - 1));
                bits >>= count; available -= count;
                return value;
            }
            int needed = count - available;
            ulong old = bits << needed;
            if (cursor + 8 > input.Length) throw new InvalidDataException("Truncated compressed stream");
            ulong next = BitConverter.ToUInt64(input, cursor);
            cursor += 8;
            bits = next >> needed; available = 64 - needed;
            return (int)(old | (next & ((1UL << needed) - 1)));
        }
        var output = new byte[expected];
        int written = 0;
        while (written < expected)
        {
            if (Take(1) != 0) output[written++] = (byte)Take(8);
            else
            {
                int distance = Take(offsetBits) + 1, length = Take(lengthBits) + 2;
                if (distance > written || written + length > expected) throw new InvalidDataException("Invalid compressed back reference");
                for (int i = 0; i < length; i++, written++) output[written] = output[written - distance];
            }
        }
        return output;
    }

    static readonly JsonSerializerOptions jsonOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// Writes JSON atomically (temp file, then rename).
    public static void WriteJson(string file, JsonNode value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        var temp = file + ".tmp";
        File.WriteAllText(temp, value.ToJsonString(jsonOptions) + "\n", new UTF8Encoding(false));
        Platform.FileRetry.Move(temp, file);
    }

    /// One serialized file of the Unity dump (cs/<group>/<file>.json.zst).
    public static JsonDocument ReadDump(string file)
    {
        // Parsed in place from one array of its size (up to 200 MB). From a
        // stream it would grow in the shared array pool, which keeps every step.
        var packed = File.ReadAllBytes(file);
        var json = new byte[ZstdSharp.Decompressor.GetDecompressedSize(packed)];
        using var zstd = new ZstdSharp.Decompressor();
        int length = zstd.Unwrap(packed, json, 0);
        return JsonDocument.Parse(json.AsMemory(0, length), new JsonDocumentOptions { MaxDepth = 512 });
    }

    public static JsonArray Array(IEnumerable<JsonNode> items) { var a = new JsonArray(); foreach (var i in items) a.Add(i); return a; }
}
