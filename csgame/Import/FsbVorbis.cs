// ModeBlockFlags follows FFmpeg's libavcodec/vorbis_parser.c. Copyright (c) 2012 Justin Ruggles
// (LGPL-2.1-or-later, in csgame/Licenses/THIRD-PARTY-NOTICES.txt).
// Changes: rewritten in C#, for the block flags alone, reading the header in place instead of a reversed copy.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KatamariReroll.Import;

/// Decodes REROLL's AudioClips: FMOD FSB5 banks holding Vorbis packets
/// without their setup header. FMOD keeps the setup headers in a table keyed
/// by CRC-32; they are read from the player's own UnityPlayer.dll.
public static partial class FsbVorbis
{
    /// Setup headers in UnityPlayer.dll, by CRC-32 of the header.
    public static Dictionary<uint, byte[]> SetupHeaders(string unityPlayerDll)
    {
        var d = File.ReadAllBytes(unityPlayerDll);
        int pe = BitConverter.ToInt32(d, 0x3C);
        int sections = BitConverter.ToUInt16(d, pe + 6);
        int optional = BitConverter.ToUInt16(d, pe + 20);
        ulong imageBase = BitConverter.ToUInt64(d, pe + 24 + 24);
        var found = new Dictionary<uint, byte[]>();
        var spans = new List<(uint va, uint vsize, uint raw, uint rsize)>();
        for (int i = 0; i < sections; i++)
        {
            int s = pe + 24 + optional + i * 40;
            spans.Add((BitConverter.ToUInt32(d, s + 12), BitConverter.ToUInt32(d, s + 8), BitConverter.ToUInt32(d, s + 20), BitConverter.ToUInt32(d, s + 16)));
        }
        long FileOffset(ulong pointer)
        {
            if (pointer < imageBase) return -1;
            ulong rva = pointer - imageBase;
            foreach (var (va, vsize, raw, rsize) in spans)
                if (rva >= va && rva < va + Math.Min(vsize, rsize)) return (long)(rva - va + raw);
            return -1;
        }
        foreach (var (va, vsize, raw, rsize) in spans)
        {
            for (long at = raw; at + 16 <= raw + rsize && at + 16 <= d.Length; at += 4)
            {
                ulong pointer = BitConverter.ToUInt64(d, (int)at);
                uint size = BitConverter.ToUInt32(d, (int)at + 8);
                if (size < 64 || size > 65536) continue;
                long offset = FileOffset(pointer);
                if (offset < 0 || offset + size > d.Length) continue;
                if (d[offset] != 5 || Encoding.ASCII.GetString(d, (int)offset + 1, 6) != "vorbis") continue;
                uint crc = BitConverter.ToUInt32(d, (int)at + 12);
                var header = d.AsSpan((int)offset, (int)size).ToArray();
                if (Crc32(header) == crc) found[crc] = header;
            }
        }
        // FMOD's second table holds headers that differ from a shared one only
        // in a short slot. Each 32-byte entry is {slot bytes ptr, final size,
        // crc} then {shared header ptr, slot offset, slot length}: the header
        // is the shared header's first `final size` bytes with the slot bytes
        // written at the slot offset. All 84 entries in REROLL's DLL rebuild to
        // their CRC (BGM 22 b23_shopdemo needs one of them).
        foreach (var (va, vsize, raw, rsize) in spans)
        {
            for (long at = raw; at + 32 <= raw + rsize && at + 32 <= d.Length; at += 4)
            {
                uint final = BitConverter.ToUInt32(d, (int)at + 8);
                uint slotAt = BitConverter.ToUInt32(d, (int)at + 24);
                uint slotLength = BitConverter.ToUInt32(d, (int)at + 28);
                if (final < 64 || final > 65536 || slotLength == 0 || slotLength > 256 || slotAt + slotLength > final) continue;
                uint crc = BitConverter.ToUInt32(d, (int)at + 12);
                if (found.ContainsKey(crc)) continue;
                long slot = FileOffset(BitConverter.ToUInt64(d, (int)at));
                long shared = FileOffset(BitConverter.ToUInt64(d, (int)at + 16));
                if (slot < 0 || shared < 0 || shared + final > d.Length || slot + slotLength > d.Length) continue;
                if (d[shared] != 5 || Encoding.ASCII.GetString(d, (int)shared + 1, 6) != "vorbis") continue;
                var header = d.AsSpan((int)shared, (int)final).ToArray();
                d.AsSpan((int)slot, (int)slotLength).CopyTo(header.AsSpan((int)slotAt));
                if (Crc32(header) == crc) found[crc] = header;
            }
        }
        return found;
    }

    public sealed class Pcm
    {
        public int Channels, Rate, Frames;
        public short[] Samples;
    }

    public sealed class MissingSetupHeaderException : Exception
    {
        public readonly uint Crc;
        public MissingSetupHeaderException(uint crc) : base($"Vorbis setup header {crc:x8} is not in UnityPlayer.dll") { Crc = crc; }
    }

    static readonly int[] Frequencies = { 4000, 8000, 11000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 96000 };

    /// One FSB5 Vorbis sample: its format, FMOD's setup header and the raw
    /// audio packets.
    sealed class Sample
    {
        public int Channels, Rate, Frames;
        public byte[] Setup;
        /// Where each packet lies in the bank.
        public List<(int At, int Length)> Packets;
    }

    public static Pcm Decode(byte[] fsb, Dictionary<uint, byte[]> headers)
    {
        var sample = Parse(fsb, headers);
        int channels = sample.Channels, rate = sample.Rate, frames = sample.Frames;
        var packets = sample.Packets;
        long size = 0;
        foreach (var (_, length) in packets) size += 27 + length / 255 + 1 + length;
        var stream = new byte[HeaderPages(sample, default).At + size];
        var ogg = HeaderPages(sample, stream);
        for (int i = 0; i < packets.Count; i++)
            ogg.Page(fsb, packets, i, i + 1, i == packets.Count - 1 ? (ulong)frames : ulong.MaxValue, eos: i == packets.Count - 1);

        using var reader = new NVorbis.VorbisReader(new MemoryStream(stream), true);
        var samples = new short[(long)frames * channels];
        var buffer = new float[4096 * channels];
        long written = 0;
        int read;
        while (written < samples.Length && (read = reader.ReadSamples(buffer, 0, buffer.Length)) > 0)
            for (int i = 0; i < read && written < samples.Length; i++) samples[written++] = ToPcm16(buffer[i]);
        return new Pcm { Channels = channels, Rate = rate, Frames = frames, Samples = samples };
    }

    /// The sample as a standard Ogg Vorbis stream, for a player that decodes
    /// as it plays (Godot's AudioStreamOggVorbis): FMOD's packets in pages of
    /// about 4 KB, each page with its granule position, so the stream can
    /// seek and knows its length. The last page ends at `Frames`.
    public static byte[] Ogg(byte[] fsb, Dictionary<uint, byte[]> headers, out int frames)
    {
        var sample = Parse(fsb, headers);
        frames = sample.Frames;
        var ogg = new byte[Ogg(fsb, sample, default)];
        Ogg(fsb, sample, ogg);
        return ogg;
    }

    public delegate T Reader<T>(ReadOnlySpan<byte> ogg);

    /// Ogg() handed to `read` in memory that is given back at once. Music
    /// banks are up to 97 MB, and a managed array that size stays until the
    /// next full collection.
    public static unsafe T ReadOgg<T>(ReadOnlySpan<byte> fsb, Dictionary<uint, byte[]> headers, Reader<T> read)
    {
        var sample = Parse(fsb, headers);
        int size = Ogg(fsb, sample, default);
        void* memory = System.Runtime.InteropServices.NativeMemory.Alloc((nuint)size);
        try
        {
            var ogg = new Span<byte>(memory, size);
            Ogg(fsb, sample, ogg);
            return read(ogg);
        }
        finally { System.Runtime.InteropServices.NativeMemory.Free(memory); }
    }

    /// Writes the stream to `output`; an empty one only measures it.
    static int Ogg(ReadOnlySpan<byte> fsb, Sample sample, Span<byte> output)
    {
        int frames = sample.Frames;
        var blockFlags = ModeBlockFlags(sample.Setup);
        int modeBits = blockFlags.Length <= 1 ? 0 : 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)(blockFlags.Length - 1));
        var ogg = HeaderPages(sample, output);
        int first = 0, lacing = 0, bytes = 0, previous = -1;
        long granule = 0;
        var packets = sample.Packets;
        for (int i = 0; i < packets.Count; i++)
        {
            var (at, length) = packets[i];
            int mode = modeBits == 0 ? 0 : (fsb[at] >> 1) & ((1 << modeBits) - 1);
            int block = blockFlags[mode] ? 2048 : 256; // FMOD's blocksizes (IdHeader)
            int laces = length / 255 + 1;
            // A page's granule is the sample count after its last packet.
            // The last packet gets a page of its own: a decoder trims the end
            // to `frames` only on a page after the first audio page.
            if (i > first && (lacing + laces > 255 || bytes + length > 4096 || i == packets.Count - 1))
            {
                ogg.Page(fsb, packets, first, i, (ulong)Math.Min(granule, frames));
                first = i; lacing = 0; bytes = 0;
            }
            if (previous >= 0) granule += (previous + block) / 4;
            previous = block;
            lacing += laces; bytes += length;
        }
        if (granule < frames || granule - frames > 2048)
            throw new InvalidDataException($"Vorbis packets give {granule} samples for {frames} frames");
        ogg.Page(fsb, packets, first, packets.Count, (ulong)frames, eos: true);
        return ogg.At;
    }

    static OggWriter HeaderPages(Sample sample, Span<byte> output)
    {
        var ogg = new OggWriter(output);
        var id = IdHeader(sample.Channels, sample.Rate);
        ogg.Page(id, new() { (0, id.Length) }, 0, 1, 0, bos: true);
        var comment = CommentHeader();
        var headers = new byte[comment.Length + sample.Setup.Length];
        comment.CopyTo(headers, 0); sample.Setup.CopyTo(headers, comment.Length);
        ogg.Page(headers, new() { (0, comment.Length), (comment.Length, sample.Setup.Length) }, 0, 2, 0);
        return ogg;
    }

    /// Each Vorbis mode's block flag, read backwards from the end of the setup
    /// header without parsing the codebooks before it. The way and its checks are
    /// FFmpeg's (vorbis_parser.c, see the top of this file).
    internal static bool[] ModeBlockFlags(byte[] setup)
    {
        int length = setup.Length;
        long total = (long)length * 8, at = 0;
        int Bit() { int b = (setup[length - 1 - (int)(at >> 3)] >> (7 - (int)(at & 7))) & 1; at++; return b; }
        int Bits(int count) { int v = 0; for (int i = 0; i < count; i++) v = (v << 1) | Bit(); return v; }
        long framing = -1;
        while (total - at > 97) if (Bit() == 1) { framing = at; break; }
        if (framing < 0) throw new InvalidDataException("Vorbis setup header has no framing bit");
        int modes = 0, lastModes = 0;
        while (total - at >= 97)
        {
            if (Bits(8) > 63 || Bits(16) != 0 || Bits(16) != 0) break;
            Bit();
            if (++modes > 64) break;
            long saved = at;
            if (Bits(6) + 1 == modes) lastModes = modes;
            at = saved;
        }
        if (lastModes == 0 || lastModes > 63) throw new InvalidDataException("Vorbis setup header modes not found");
        var flags = new bool[lastModes];
        at = framing;
        for (int i = lastModes - 1; i >= 0; i--) { at += 40; flags[i] = Bit() == 1; }
        return flags;
    }

    static Sample Parse(ReadOnlySpan<byte> fsb, Dictionary<uint, byte[]> headers)
    {
        var sample = ParseHead(fsb, headers, out int start, out int end);
        end = Math.Min(fsb.Length, end);
        var packets = sample.Packets = new List<(int At, int Length)>();
        for (int p = start; p + 2 <= end;)
        {
            int length = BitConverter.ToUInt16(fsb[p..]);
            if (length == 0) break;
            if (p + 2 + length > fsb.Length) throw new InvalidDataException("FSB5 packet runs past the bank");
            packets.Add((p + 2, length));
            p += 2 + length;
        }
        return sample;
    }

    /// How much of a bank ParseHead needs: `fsb` holds at least its first 28 bytes.
    static int HeadSize(ReadOnlySpan<byte> fsb) =>
        (BitConverter.ToInt32(fsb[4..]) == 0 ? 0x40 : 0x3C) + BitConverter.ToInt32(fsb[12..]) + BitConverter.ToInt32(fsb[16..]);

    /// The bank's one sample without its packets, which lie between `start` and `end`.
    static Sample ParseHead(ReadOnlySpan<byte> fsb, Dictionary<uint, byte[]> headers, out int start, out int end)
    {
        if (Encoding.ASCII.GetString(fsb[..4]) != "FSB5") throw new InvalidDataException("Not an FSB5 bank");
        int version = BitConverter.ToInt32(fsb[4..]);
        int count = BitConverter.ToInt32(fsb[8..]);
        int dataSize = BitConverter.ToInt32(fsb[20..]);
        int mode = BitConverter.ToInt32(fsb[24..]);
        if (mode != 15) throw new InvalidDataException($"FSB5 codec {mode} is not Vorbis");
        if (count != 1) throw new InvalidDataException($"Expected one sample, found {count}");
        int headerSize = version == 0 ? 0x40 : 0x3C;
        int pos = headerSize;
        ulong raw = BitConverter.ToUInt64(fsb[pos..]);
        pos += 8;
        bool next = (raw & 1) != 0;
        int rate = Frequencies[(int)((raw >> 1) & 0xF)];
        int channels = ((raw >> 5) & 3) switch { 0 => 1, 1 => 2, 2 => 6, _ => 8 };
        long dataOffset = (long)((raw >> 7) & 0x7FFFFFF) << 5;
        int frames = (int)((raw >> 34) & 0x3FFFFFFF);
        uint crc = 0;
        while (next)
        {
            uint chunk = BitConverter.ToUInt32(fsb[pos..]);
            pos += 4;
            next = (chunk & 1) != 0;
            int size = (int)((chunk >> 1) & 0xFFFFFF);
            int type = (int)((chunk >> 25) & 0x7F);
            if (type == 1) channels = fsb[pos];
            else if (type == 2) rate = BitConverter.ToInt32(fsb[pos..]);
            else if (type == 11) crc = BitConverter.ToUInt32(fsb[pos..]);
            pos += size;
        }
        if (!headers.TryGetValue(crc, out var setup)) throw new MissingSetupHeaderException(crc);
        int dataStart = HeadSize(fsb);
        (start, end) = (dataStart + (int)dataOffset, dataStart + dataSize);
        return new Sample { Channels = channels, Rate = rate, Frames = frames, Setup = setup };
    }

    internal static short ToPcm16(float value)
    {
        int s = (int)MathF.Round(value * 32768f);
        return (short)Math.Clamp(s, short.MinValue, short.MaxValue);
    }

    /// The PCM as a WAV file, in one array of the final size (REROLL's longest
    /// music is 281 MB).
    public static byte[] Wav(Pcm pcm)
    {
        var header = WavHeader(pcm);
        var wav = new byte[header.Length + pcm.Samples.Length * 2];
        header.CopyTo(wav, 0);
        Buffer.BlockCopy(pcm.Samples, 0, wav, header.Length, pcm.Samples.Length * 2);
        return wav;
    }

    /// Wav's bytes before the samples.
    public static byte[] WavHeader(Pcm pcm) => WavHeader(pcm.Channels, pcm.Rate, pcm.Samples.Length);
    public static byte[] WavHeader(int channels, int rate, long samples)
    {
        int bytes = checked((int)(samples * 2));
        var wav = new byte[44];
        var w = new BinaryWriter(new MemoryStream(wav));
        w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + bytes); w.Write(Encoding.ASCII.GetBytes("WAVE"));
        w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)1); w.Write((short)channels);
        w.Write(rate); w.Write(rate * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16);
        w.Write(Encoding.ASCII.GetBytes("data")); w.Write(bytes);
        return wav;
    }

    static byte[] IdHeader(int channels, int rate)
    {
        var b = new MemoryStream();
        var w = new BinaryWriter(b);
        w.Write((byte)1); w.Write(Encoding.ASCII.GetBytes("vorbis")); w.Write(0); w.Write((byte)channels); w.Write(rate);
        w.Write(0); w.Write(0); w.Write(0);
        w.Write((byte)0xB8); // blocksizes 256 and 2048 (FMOD's)
        w.Write((byte)1);
        return b.ToArray();
    }

    static byte[] CommentHeader()
    {
        var vendor = Encoding.ASCII.GetBytes("rocknreroll");
        var b = new MemoryStream();
        var w = new BinaryWriter(b);
        w.Write((byte)3); w.Write(Encoding.ASCII.GetBytes("vorbis")); w.Write(vendor.Length); w.Write(vendor); w.Write(0); w.Write((byte)1);
        return b.ToArray();
    }

    /// Writes Ogg pages one after another into `output`, or with an empty one
    /// only counts their bytes (At).
    ref struct OggWriter
    {
        readonly Span<byte> output;
        int sequence;
        public int At;

        public OggWriter(Span<byte> output) { this.output = output; sequence = 0; At = 0; }

        /// One page of packets[first..end], which lie in `data`.
        public void Page(ReadOnlySpan<byte> data, List<(int At, int Length)> packets, int first, int end, ulong granule, bool bos = false, bool eos = false)
        {
            int laces = 0, body = 0;
            for (int i = first; i < end; i++) { laces += packets[i].Length / 255 + 1; body += packets[i].Length; }
            if (laces > 255) throw new InvalidDataException("Ogg page too large");
            int size = 27 + laces + body;
            if (!output.IsEmpty)
            {
                var page = output.Slice(At, size);
                page[..27].Clear();
                "OggS"u8.CopyTo(page);
                page[5] = (byte)((bos ? 2 : 0) | (eos ? 4 : 0));
                BitConverter.TryWriteBytes(page[6..], granule);
                BitConverter.TryWriteBytes(page[14..], 1);
                BitConverter.TryWriteBytes(page[18..], sequence);
                page[26] = (byte)laces;
                int lace = 27, to = 27 + laces;
                for (int i = first; i < end; i++)
                {
                    var (at, length) = packets[i];
                    data.Slice(at, length).CopyTo(page[to..]);
                    to += length;
                    for (; length >= 255; length -= 255) page[lace++] = 255;
                    page[lace++] = (byte)length;
                }
                BitConverter.TryWriteBytes(page[22..], OggCrc(page));
            }
            sequence++;
            At += size;
        }
    }

    // 16 bytes at a time: the checksum was most of a song's start. OggTable[k * 256 + b] is byte b's part
    // of it with k bytes behind it.
    static readonly uint[] OggTable = BuildOgg();
    static uint[] BuildOgg()
    {
        var t = new uint[16 * 256];
        for (uint i = 0; i < 256; i++)
        {
            uint r = i << 24;
            for (int k = 0; k < 8; k++) r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1;
            t[i] = r;
        }
        for (int i = 256; i < t.Length; i++) t[i] = (t[i - 256] << 8) ^ t[t[i - 256] >> 24];
        return t;
    }
    internal static uint OggCrc(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<uint> t = OggTable;
        uint crc = 0;
        for (; data.Length >= 16; data = data[16..])
        {
            uint a = crc ^ BinaryPrimitives.ReadUInt32BigEndian(data), b = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
            uint c = BinaryPrimitives.ReadUInt32BigEndian(data[8..]), d = BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
            crc = t[0xF00 + (int)(a >> 24)] ^ t[0xE00 + (int)(a >> 16 & 0xFF)] ^ t[0xD00 + (int)(a >> 8 & 0xFF)] ^ t[0xC00 + (int)(a & 0xFF)]
                ^ t[0xB00 + (int)(b >> 24)] ^ t[0xA00 + (int)(b >> 16 & 0xFF)] ^ t[0x900 + (int)(b >> 8 & 0xFF)] ^ t[0x800 + (int)(b & 0xFF)]
                ^ t[0x700 + (int)(c >> 24)] ^ t[0x600 + (int)(c >> 16 & 0xFF)] ^ t[0x500 + (int)(c >> 8 & 0xFF)] ^ t[0x400 + (int)(c & 0xFF)]
                ^ t[0x300 + (int)(d >> 24)] ^ t[0x200 + (int)(d >> 16 & 0xFF)] ^ t[0x100 + (int)(d >> 8 & 0xFF)] ^ t[(int)(d & 0xFF)];
        }
        foreach (var b in data) crc = (crc << 8) ^ t[(int)((crc >> 24) ^ b)];
        return crc;
    }

    static readonly uint[] Table = BuildCrc32();
    static uint[] BuildCrc32()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint r = i;
            for (int k = 0; k < 8; k++) r = (r & 1) != 0 ? (r >> 1) ^ 0xEDB88320 : r >> 1;
            t[i] = r;
        }
        return t;
    }
    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (var b in data) crc = (crc >> 8) ^ Table[(crc ^ b) & 0xFF];
        return ~crc;
    }
}
