using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

namespace KatamariReroll.Import;

/// Whether a REROLL folder holds every file the import and the game read
/// (reroll-files.txt: names only, for the one game-code build setup accepts).
/// Of the DLLs beside the game code it lists those that code refers to, directly
/// or through another, and those with scripts of the scenes: the decompiler
/// writes other text without them, and doesn't say why.
/// Steam's downloads arrive file by file, and an import only sees the files
/// that are there, so without this a partial copy builds without an error and
/// the game later fails on the first stage or film it lacks.
public static class RerollCopy
{
    const string Data = "katamari_Data/";

    static readonly Lazy<string[]> files = new(() =>
    {
        using var stream = typeof(RerollCopy).Assembly.GetManifestResourceStream("reroll-files.txt")
            ?? throw new InvalidOperationException("reroll-files.txt is not embedded");
        return new StreamReader(stream).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    });

    static readonly Lazy<string[]> unitySources = new(() => files.Value
        .Where(f => Path.GetExtension(f) is not (".resS" or ".resource" or ".usm" or ".dll"))
        .Select(f => f[Data.Length..].Replace("StreamingAssets/StandaloneWindows/", "bundle/")).ToArray());

    /// The files UnityDump converts, as cs/index.json names them.
    public static IReadOnlyList<string> UnitySources => unitySources.Value;

    /// The lengths of the art, stage and sound files, as one short text. The converted data says where in them each
    /// thing is, so it no longer fits when a mod or an update writes one anew. Not their contents or dates: this is
    /// read at every start, and copying REROLL elsewhere may change its dates. (A new file of exactly the same length is not noticed.)
    public static string Lengths(string rerollDir) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", files.Value
        .Where(f => Path.GetExtension(f) is not (".usm" or ".dll"))
        .Select(f => new FileInfo(Path.Combine(rerollDir, f)) is { Exists: true } file ? $"{f} {file.Length}" : f))))).ToLowerInvariant();

    /// What Lengths leaves out, and nothing converts, but the game reads as it plays: the films, and UnityPlayer.dll, without which
    /// no sound can be decoded. Those that are gone or cut short. This too is read at every start.
    public static List<string> NotPlayable(string rerollDir) => files.Value
        .Where(f => Path.GetExtension(f) is ".usm" or ".dll" && !Present(Path.Combine(rerollDir, f), false, out _)).ToList();

    /// Not still (partly) the blank space a download reserved, nor cut short. For the game code: its hash only says that it isn't the known one.
    public static bool Whole(string path) => Present(path, true, out bool gap) && !gap;

    /// Missing: files that are absent, still the empty or zeroed space a download reserved, or cut short; nothing can
    /// use them. Gaps: files with a long blank part, by full path; that is a download which stopped, or a mod that means it.
    /// `thorough` looks for gaps in every file, which takes seconds; otherwise only in the raw data.
    public static (List<string> Missing, List<string> Gaps) Look(string rerollDir, bool thorough = false)
    {
        var (missing, gaps) = (new List<string>(), new List<string>());
        foreach (var file in files.Value)
        {
            var path = Path.GetFullPath(Path.Combine(rerollDir, file));
            if (!Present(path, thorough, out bool gap)) missing.Add(file);
            else if (gap) gaps.Add(path);
        }
        return (missing, gaps);
    }

    static bool Present(string path, bool thorough, out bool gap)
    {
        gap = false;
        try
        {
            // Unbuffered: the reads are far apart, and the page that waits for a download repeats them.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0);
            Span<byte> head = stackalloc byte[64];
            head = head[..stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false)];
            // Raw texture and sound data has no header, so it may start with zeros.
            bool raw = Path.GetExtension(path) is ".resS" or ".resource";
            if (raw ? !HasData(stream) : !head[..Math.Min(4, head.Length)].ContainsAnyExcept((byte)0)) return false;
            if (ClaimedLength(head) > stream.Length || Path.GetExtension(path) == ".usm" && !UsmFilm.Whole(stream) || CutLibrary(head, stream)) return false;
            gap = (raw || thorough) && HasHole(stream);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// Anything but zeros at one of the places from start to end: five, or more in a long file, so that each chunk of a download has one.
    static bool HasData(Stream stream)
    {
        Span<byte> sample = stackalloc byte[4096];
        long places = Math.Max(5, stream.Length / HoleBlock + 1);
        for (long i = 0; i < places; i++)
        {
            stream.Position = Math.Max(0, stream.Length - sample.Length) * i / (places - 1);
            if (sample[..stream.ReadAtLeast(sample, sample.Length, throwOnEndOfStream: false)].ContainsAnyExcept((byte)0)) return true;
        }
        return false;
    }

    /// The model: a download fetches chunks of 1 MiB in any order into space it reserved, and one that
    /// never came leaves zeros, which the converter takes for art. Every such gap holds a whole block of
    /// this size wherever it starts; the longest run of zeros in REROLL's own files is 296 KiB. The last
    /// chunk is as short as the file leaves it, but no file of REROLL's ends in this much nothing.
    const int HoleBlock = 512 * 1024, HoleEnd = 64 * 1024;

    static bool HasHole(Stream stream)
    {
        Span<byte> sample = stackalloc byte[4096];
        byte[] block = null;
        for (long at = 0; at + HoleBlock <= stream.Length; at += HoleBlock)
        {
            stream.Position = at + HoleBlock / 2;
            stream.ReadExactly(sample);
            if (sample.ContainsAnyExcept((byte)0)) continue;
            stream.Position = at;
            stream.ReadExactly(block ??= new byte[HoleBlock]);
            if (!block.AsSpan().ContainsAnyExcept((byte)0)) return true;
        }
        if (stream.Length < HoleEnd) return false;
        stream.Position = stream.Length - HoleEnd;
        var end = (block ?? new byte[HoleEnd]).AsSpan(0, HoleEnd);
        stream.ReadExactly(end);
        return !end.ContainsAnyExcept((byte)0);
    }

    /// A Windows program or library that ends before its last section does, or in its headers.
    static bool CutLibrary(ReadOnlySpan<byte> head, Stream stream)
    {
        if (!head.StartsWith("MZ"u8)) return false;
        stream.Position = 0;
        try
        {
            using var library = new PEReader(stream, PEStreamOptions.LeaveOpen);
            return library.PEHeaders.SectionHeaders.Any(section => (long)section.PointerToRawData + section.SizeOfRawData > stream.Length);
        }
        catch (BadImageFormatException) { return true; }
    }

    /// The file's length as its Unity header gives it; 0 for other files.
    static long ClaimedLength(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith("UnityFS\0"u8))
        {
            // Signature, format, two version texts, length.
            int at = 12;
            for (int text = 0; text < 2; text++)
            {
                int end = head[at..].IndexOf((byte)0);
                if (end < 0) return 0;
                at += end + 1;
            }
            return at + 8 <= head.Length ? BinaryPrimitives.ReadInt64BigEndian(head[at..]) : 0;
        }
        // A serialized file: metadata size, length, format (17 in REROLL's Unity).
        return head.Length >= 16 && BinaryPrimitives.ReadUInt32BigEndian(head[8..]) == 17 ? BinaryPrimitives.ReadUInt32BigEndian(head[4..]) : 0;
    }

    /// "3 files are missing or incomplete, such as m_08_abcd"
    public static string Describe(IReadOnlyList<string> missing) =>
        (missing.Count == 1 ? "1 file is missing or incomplete: " : $"{missing.Count} files are missing or incomplete, such as ") + Path.GetFileName(missing[0]);

    /// "m_08_abcd has a long blank part"
    public static string DescribeGaps(IReadOnlyList<string> gaps) =>
        gaps.Count == 1 ? $"{Path.GetFileName(gaps[0])} has a long blank part" : $"{gaps.Count} files have long blank parts, such as {Path.GetFileName(gaps[0])}";
}
