using System;
using System.Collections.Generic;
using System.IO;
using StreamDecoder = NVorbis.StreamDecoder;
using DataPacket = NVorbis.DataPacket;
using NVorbis.Contracts;

namespace KatamariReroll.Import;

public static partial class FsbVorbis
{
    internal delegate void BankReader(int offset, Span<byte> to);

    /// A bank's sample that is never in memory as a whole: decoders read it as they go. The longest song's
    /// packets are 97 MB, and Godot's own Ogg stream holds them all.
    internal sealed class Song
    {
        readonly BankReader read;
        readonly byte[] id, comment, setup;
        readonly bool[] blockFlags;
        readonly int start, end;
        public readonly int Channels, Rate, Frames;

        Song(BankReader read, Sample sample, int start, int end)
        {
            (this.read, this.start, this.end) = (read, start, end);
            (Channels, Rate, Frames) = (sample.Channels, sample.Rate, sample.Frames);
            (id, comment, setup) = (IdHeader(Channels, Rate), CommentHeader(), sample.Setup);
            blockFlags = ModeBlockFlags(setup);
        }

        public static Song Open(BankReader read, int size, Dictionary<uint, byte[]> headers)
        {
            var head = new byte[Math.Min(size, 0x40)];
            read(0, head);
            if (!head.AsSpan().StartsWith("FSB5"u8)) throw new InvalidDataException("Not an FSB5 bank");
            head = new byte[Math.Min(size, HeadSize(head))];
            read(0, head);
            var sample = ParseHead(head, headers, out int start, out int end);
            // A file cut short fails here, not in the middle of the song.
            if (end > size) throw new InvalidDataException($"FSB5 bank of {size} bytes has samples up to {end}");
            read(end - 1, new byte[1]);
            return new Song(read, sample, start, end);
        }

        /// Reads the song from frame `from`.
        public Decoder Decode(long from = 0) => new(this, from);

        public sealed class Decoder : IPacketProvider
        {
            readonly Song song;
            readonly byte[] window = new byte[1 << 16];
            readonly Packet packet = new();
            StreamDecoder vorbis;
            int at, windowAt, windowLength, headers;
            bool peeked;
            long frame;

            internal Decoder(Song song, long from)
            {
                this.song = song;
                at = song.start;
                long skip = from <= 0 ? 0 : SkipTo(from);
                vorbis = new StreamDecoder(this) { ClipSamples = false };
                var dropped = new float[2048 * song.Channels];
                while (skip > 0)
                {
                    int got = vorbis.Read(dropped, 0, (int)Math.Min(dropped.Length, skip * song.Channels)) / song.Channels;
                    if (got == 0) break;
                    skip -= got; frame += got;
                }
            }

            /// The next frames, channel after channel; 0 at the song's end.
            public int Read(Span<float> samples)
            {
                int frames = (int)Math.Min(samples.Length / song.Channels, song.Frames - frame), done = 0;
                while (done < frames)
                {
                    int got = vorbis.Read(samples[(done * song.Channels)..], 0, (frames - done) * song.Channels) / song.Channels;
                    if (got == 0) break;
                    done += got;
                }
                frame += done;
                return done;
            }

            // Finds the packets whose sound holds frame `from`, by the frames that the packets' first bytes give.
            // A packet's sound begins halfway into the one before it. The decoder starts one packet earlier still:
            // its first sound begins later than that (448 frames) when a short block follows a long one.
            long SkipTo(long from)
            {
                int previous = -1, last = at, before = at;
                long lost = 0;
                while (Next(out int body, out int length))
                {
                    int block = song.Block(Byte(body)), here = at;
                    if (previous >= 0)
                    {
                        long sound = (previous + block) / 4;
                        if (frame + sound > from)
                        {
                            at = before; frame += lost;
                            return from - frame;
                        }
                        frame += sound;
                        lost = (previous > block ? (previous - block) / 4 : 0) - sound;
                    }
                    (previous, before, last) = (block, last, here);
                    at = body + length;
                }
                throw new InvalidDataException($"The song has no frame {from}");
            }

            bool Next(out int body, out int length)
            {
                (body, length) = (at + 2, 0);
                if (at + 2 > song.end) return false;
                length = Byte(at) | Byte(at + 1) << 8;
                if (length != 0 && body + length > song.end) throw new InvalidDataException("FSB5 packet runs past the bank");
                return length != 0;
            }

            byte Byte(int offset)
            {
                if (offset < windowAt || offset >= windowAt + windowLength) Fill(offset);
                return window[offset - windowAt];
            }

            void Fill(int offset)
            {
                windowLength = 0; // nothing, if the read fails
                int length = Math.Min(window.Length, song.end - offset);
                song.read(offset, window.AsSpan(0, length));
                (windowAt, windowLength) = (offset, length);
            }

            public bool CanSeek => false;
            public int StreamSerial => 1;
            public long GetGranuleCount() => song.Frames;
            public long SeekTo(long granulePos, int preRoll, GetPacketGranuleCount getPacketGranuleCount) => throw new NotSupportedException();

            public IPacket PeekNextPacket()
            {
                if (peeked) return packet;
                if (headers < 3) packet.Start(headers == 0 ? song.id : headers == 1 ? song.comment : song.setup);
                else
                {
                    if (!Next(out int body, out int length)) return null;
                    if (body < windowAt || body + length > windowAt + windowLength) Fill(body);
                    packet.Start(window.AsMemory(body - windowAt, length));
                }
                peeked = true;
                return packet;
            }

            public IPacket GetNextPacket()
            {
                if (PeekNextPacket() == null) return null;
                peeked = false;
                if (headers < 3) headers++;
                else at += 2 + packet.TotalBytes;
                return packet;
            }
        }

        int Block(byte first)
        {
            int modeBits = blockFlags.Length <= 1 ? 0 : 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)(blockFlags.Length - 1));
            return blockFlags[modeBits == 0 ? 0 : (first >> 1) & ((1 << modeBits) - 1)] ? 2048 : 256; // FMOD's blocksizes (IdHeader)
        }

        // One for all: the decoder is done with a packet before it asks for the next.
        sealed class Packet : DataPacket
        {
            ReadOnlyMemory<byte> data;
            int next;
            public int TotalBytes => data.Length;
            public void Start(ReadOnlyMemory<byte> bytes) { data = bytes; Reset(); }
            protected override int TotalBits => data.Length * 8;
            protected override int ReadNextByte() => next < data.Length ? data.Span[next++] : -1;
            public override void Reset() { next = 0; base.Reset(); }
        }
    }
}
