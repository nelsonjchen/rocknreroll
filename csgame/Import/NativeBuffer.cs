using System;
using System.IO;
using System.Runtime.InteropServices;

namespace KatamariReroll.Import;

/// A growing byte buffer outside the managed heap, for one very large
/// document. A MemoryStream of that size leaves a copy behind each time it
/// grows and another for ToArray, and the garbage collector keeps them all for
/// a while. Here pages never written cost nothing and Dispose gives everything
/// back at once.
///
/// macOS's malloc keeps large freed blocks, written pages and all, so there the
/// buffer reserves address space for the largest document from the system and
/// never grows. Windows and Linux return large blocks as they are freed.
public sealed unsafe class NativeBuffer : Stream
{
    byte* start;
    nuint capacity;
    int length;

    public NativeBuffer(int capacity = 1 << 20)
    {
        this.capacity = Reserves ? int.MaxValue : (nuint)capacity;
        if (!Reserves) { start = (byte*)NativeMemory.Alloc(this.capacity); return; }
        const int readWrite = 1 | 2, privateAnonymous = 0x0002 | 0x1000;
        var mapped = mmap(0, this.capacity, readWrite, privateAnonymous, -1, 0);
        if (mapped == -1) throw new OutOfMemoryException();
        start = (byte*)mapped;
    }

    static bool Reserves => OperatingSystem.IsMacOS();
    [DllImport("libc")] static extern nint mmap(nint address, nuint length, int protection, int flags, int file, long offset);
    [DllImport("libc")] static extern int munmap(nint address, nuint length);

    /// What was written so far.
    public ReadOnlySpan<byte> Bytes => new(start, length);
    /// The unwritten rest of the block.
    public Span<byte> Free => new(start + length, (int)capacity - length);

    public override void Write(ReadOnlySpan<byte> bytes)
    {
        int end = checked(length + bytes.Length);
        if ((nuint)end > capacity) // never when Reserves
        {
            var grown = (nuint)Math.Min(int.MaxValue, Math.Max(end, (long)capacity * 3 / 2));
            start = (byte*)NativeMemory.Realloc(start, grown);
            capacity = grown;
        }
        bytes.CopyTo(new Span<byte>(start + length, bytes.Length));
        length = end;
    }
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    protected override void Dispose(bool disposing)
    {
        if (!Reserves) NativeMemory.Free(start);
        else if (start != null) munmap((nint)start, capacity);
        start = null;
        capacity = 0;
        length = 0;
        base.Dispose(disposing);
    }
    ~NativeBuffer() => Dispose(false);

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => length;
    public override long Position { get => length; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
