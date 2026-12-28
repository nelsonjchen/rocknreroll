using System;
using System.Collections.Generic;
using System.IO;

namespace KatamariReroll.Import;

/// CRI USM films: splits a .usm into its MPEG-1 video elementary stream and
/// its ADX audio, and decodes the ADX to 16-bit PCM.
public static class UsmFilm
{
    public sealed class Streams
    {
        public byte[] Video;
        public byte[] Audio;
    }

    /// Chunks: fourcc, big-endian size, then a header whose byte 1 is the
    /// payload offset, bytes 2-3 the padding and byte 7's low bits the kind
    /// (0 data, 1 header, 2 section end, 3 seek).
    public static Streams Demux(byte[] usm)
    {
        var video = new MemoryStream();
        var audio = new MemoryStream();
        int pos = 0;
        while (pos + 8 <= usm.Length)
        {
            uint fourcc = BitConverter.ToUInt32(usm, pos);
            int size = (usm[pos + 4] << 24) | (usm[pos + 5] << 16) | (usm[pos + 6] << 8) | usm[pos + 7];
            int body = pos + 8;
            if (size <= 0 || body + size > usm.Length) break;
            int payload = usm[body + 1];
            int padding = (usm[body + 2] << 8) | usm[body + 3];
            int kind = usm[body + 7] & 3;
            if (kind == 0 && size - payload - padding > 0)
            {
                var span = usm.AsSpan(body + payload, size - payload - padding);
                if (fourcc == 0x56465340) video.Write(span);        // "@SFV"
                else if (fourcc == 0x41465340) audio.Write(span);   // "@SFA"
            }
            pos = body + size;
        }
        return new Streams { Video = video.ToArray(), Audio = audio.ToArray() };
    }

    /// False for a film that breaks off: its last chunk doesn't fit, or it goes on as
    /// blank space. A file that isn't a .usm film inside is taken as it is. REROLL's
    /// films end in a mark; one put in their place may not, so its chunks are followed.
    public static bool Whole(Stream film)
    {
        Span<byte> head = stackalloc byte[8], tail = stackalloc byte[64];
        long at = 0, length = film.Length;
        film.Position = 0;
        if (film.ReadAtLeast(head, 8, throwOnEndOfStream: false) < 8 || !head.StartsWith("CRID"u8)) return true;
        film.Position = Math.Max(0, length - tail.Length);
        if (tail[..film.ReadAtLeast(tail, tail.Length, throwOnEndOfStream: false)].IndexOf("#CONTENTS END"u8) >= 0) return true;
        while (at + 8 <= length)
        {
            film.Position = at;
            film.ReadExactly(head);
            long size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(head[4..]);
            if (size == 0) break;
            at += 8 + size;
        }
        return at <= length && length - at < 4096; // a little padding is no hole
    }

    /// The ADX audio of a .usm file, read without loading the video (only
    /// chunk headers and audio payloads are read). Empty when it has none.
    public static byte[] ReadAudio(string usmPath)
    {
        using var file = new FileStream(usmPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024);
        var audio = new MemoryStream();
        var head = new byte[16];
        while (file.Read(head, 0, 8) == 8)
        {
            uint fourcc = BitConverter.ToUInt32(head, 0);
            long size = ((long)head[4] << 24) | ((long)head[5] << 16) | ((long)head[6] << 8) | head[7];
            long body = file.Position;
            if (size < 8 || body + size > file.Length) break;
            if (fourcc == 0x41465340) // "@SFA"
            {
                file.ReadExactly(head, 8, 8);
                int payload = head[9];
                int padding = (head[10] << 8) | head[11];
                int kind = head[15] & 3;
                long length = size - payload - padding;
                if (kind == 0 && length > 0 && payload >= 8)
                {
                    file.Position = body + payload;
                    var bytes = new byte[length];
                    file.ReadExactly(bytes);
                    audio.Write(bytes);
                }
            }
            file.Position = body + size;
        }
        return audio.ToArray();
    }

    /// Decodes standard (type 3, 4-bit, 18-byte frame) CRI ADX.
    public static FsbVorbis.Pcm DecodeAdx(byte[] adx)
    {
        if (adx.Length < 0x14 || adx[0] != 0x80 || adx[1] != 0x00) throw new InvalidDataException("Not ADX");
        int dataOffset = ((adx[2] << 8) | adx[3]) + 4;
        int encoding = adx[4];
        int frameSize = adx[5];
        int bits = adx[6];
        int channels = adx[7];
        int rate = BE32(adx, 8);
        int total = BE32(adx, 12);
        int cutoff = (adx[16] << 8) | adx[17];
        if (encoding != 3 || bits != 4 || frameSize != 18) throw new InvalidDataException($"Unsupported ADX encoding {encoding}/{bits}/{frameSize}");

        // Prediction coefficients from the high-pass cutoff (CRI's fixed formula).
        double a = Math.Sqrt(2.0) - Math.Cos(2.0 * Math.PI * cutoff / rate);
        double b = Math.Sqrt(2.0) - 1.0;
        double c = (a - Math.Sqrt((a + b) * (a - b))) / b;
        int coef1 = (int)MathF.Round((float)(c * 8192.0), MidpointRounding.ToEven);
        int coef2 = (int)MathF.Round((float)(-(c * c) * 4096.0), MidpointRounding.ToEven);

        var samples = new short[(long)total * channels];
        var hist1 = new int[channels];
        var hist2 = new int[channels];
        const int perFrame = 32;
        int frames = (total + perFrame - 1) / perFrame;
        for (int f = 0; f < frames; f++)
        {
            for (int ch = 0; ch < channels; ch++)
            {
                int at = dataOffset + (f * channels + ch) * frameSize;
                if (at + frameSize > adx.Length) break;
                int scale = (adx[at] << 8) | adx[at + 1];
                if ((scale & 0x8000) != 0) break; // end-of-stream marker
                for (int i = 0; i < perFrame; i++)
                {
                    int sampleIndex = f * perFrame + i;
                    if (sampleIndex >= total) break;
                    int nibble = adx[at + 2 + i / 2];
                    nibble = (i & 1) == 0 ? nibble >> 4 : nibble & 0xF;
                    if (nibble >= 8) nibble -= 16;
                    int prediction = (coef1 * hist1[ch] + coef2 * hist2[ch]) >> 12;
                    int sample = Math.Clamp(nibble * scale + prediction, short.MinValue, short.MaxValue);
                    hist2[ch] = hist1[ch];
                    hist1[ch] = sample;
                    samples[(long)sampleIndex * channels + ch] = (short)sample;
                }
            }
        }
        return new FsbVorbis.Pcm { Channels = channels, Rate = rate, Frames = total, Samples = samples };
    }

    static int BE32(byte[] d, int i) => (d[i] << 24) | (d[i + 1] << 16) | (d[i + 2] << 8) | d[i + 3];
}
