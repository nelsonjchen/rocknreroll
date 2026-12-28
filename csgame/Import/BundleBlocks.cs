using System;
using System.IO;
using AssetsTools.NET;

namespace KatamariReroll.Import;

/// The data of an LZ4 bundle, unpacked a block at a time as it is read, like
/// AssetsTools' LZ4BlockStream, but into arrays that it uses again. That one
/// makes two new ones for each block, large enough for only a full collection to
/// take them back: a mission that reads its props' meshes while it plays grew by
/// 100 MB a second. One thread at a time.
public sealed class BundleBlocks : Stream
{
    const int Kept = 23; // As many as LZ4BlockStream.
    readonly Stream file;
    readonly AssetBundleBlockInfo[] infos;
    readonly long[] packedAt, unpackedAt;
    readonly byte[][] blocks = new byte[Kept][];
    readonly int[] held = new int[Kept];
    byte[] packed = Array.Empty<byte>();
    int next;

    public BundleBlocks(Stream file, long start, AssetBundleBlockInfo[] infos)
    {
        this.file = file;
        this.infos = infos;
        packedAt = new long[infos.Length + 1];
        unpackedAt = new long[infos.Length + 1];
        packedAt[0] = start;
        for (int i = 0; i < infos.Length; i++)
        {
            packedAt[i + 1] = packedAt[i] + infos[i].CompressedSize;
            unpackedAt[i + 1] = unpackedAt[i] + infos[i].DecompressedSize;
        }
        Array.Fill(held, -1);
    }

    internal bool Holding => Array.Exists(held, index => index >= 0);

    /// The file is gone, as after its drive was unplugged (for tests).
    internal void Lose() { Forget(); file.Dispose(); }

    /// Lets go of what is unpacked.
    public void Forget()
    {
        Array.Clear(blocks);
        Array.Fill(held, -1);
        packed = Array.Empty<byte>();
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => unpackedAt[^1];
    public override long Position { get; set; }
    public override long Seek(long offset, SeekOrigin origin) =>
        Position = offset + (origin == SeekOrigin.Begin ? 0 : origin == SeekOrigin.Current ? Position : Length);
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> to)
    {
        int read = 0;
        while (to.Length > 0 && Position >= 0 && Position < Length)
        {
            int index = Array.BinarySearch(unpackedAt, Position);
            if (index < 0) index = ~index - 1;
            var from = Block(index)[(int)(Position - unpackedAt[index])..];
            int size = Math.Min(from.Length, to.Length);
            from[..size].CopyTo(to);
            to = to[size..];
            read += size;
            Position += size;
        }
        return read;
    }

    ReadOnlySpan<byte> Block(int index)
    {
        int size = (int)infos[index].DecompressedSize, slot = Array.IndexOf(held, index);
        if (slot >= 0) return blocks[slot].AsSpan(0, size);
        slot = next;
        next = (next + 1) % Kept;
        held[slot] = -1; // Until it is whole.
        if (blocks[slot] == null || blocks[slot].Length < size) blocks[slot] = new byte[size];
        var block = blocks[slot].AsSpan(0, size);
        file.Position = packedAt[index];
        int type = infos[index].GetCompressionType();
        if (type == 0) file.ReadExactly(block);
        else if (type is 2 or 3)
        {
            int length = (int)infos[index].CompressedSize;
            if (packed.Length < length) packed = new byte[Math.Max(length, size)];
            file.ReadExactly(packed, 0, length);
            Unpack(packed.AsSpan(0, length), block);
        }
        else throw new InvalidDataException("a bundle's block is not LZ4");
        held[slot] = index;
        return block;
    }

    /// One LZ4 block, which must fill `to` exactly.
    public static void Unpack(ReadOnlySpan<byte> from, Span<byte> to)
    {
        int at = 0, end = 0;
        while (true)
        {
            int token = from[at++], literals = token >> 4;
            if (literals == 15) literals += More(from, ref at);
            from.Slice(at, literals).CopyTo(to[end..]);
            at += literals;
            end += literals;
            if (at == from.Length) break; // The last sequence is literals only.
            int back = from[at] | from[at + 1] << 8;
            at += 2;
            int length = token & 15;
            if (length == 15) length += More(from, ref at);
            length += 4;
            if (back == 0 || back > end) throw new InvalidDataException("a bundle's block is damaged");
            // A match may run into what it has just written.
            for (var match = to.Slice(end - back, length + back); length > 0;)
            {
                int size = Math.Min(back, length);
                match[..size].CopyTo(match.Slice(back, size));
                match = match[size..];
                length -= size;
                end += size;
            }
        }
        if (end != to.Length) throw new InvalidDataException("a bundle's block is cut short");
    }

    static int More(ReadOnlySpan<byte> from, ref int at)
    {
        int sum = 0, value;
        do sum += value = from[at++]; while (value == 255);
        return sum;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) file.Dispose(); }
}
