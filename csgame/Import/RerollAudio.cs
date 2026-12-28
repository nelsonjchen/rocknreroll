using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;

namespace KatamariReroll.Import;

/// Sound read from the player's REROLL files at runtime, for a setup build
/// that didn't write WAV files (AudioImport.WritePcm false). A clip's
/// host_manifest.json "file" is then a locator naming its FSB5 bank inside
/// REROLL's data: Scheme + dump group + "|" + resource + "|" + offset + "|"
/// + size + "|" + WAV bytes. Wav() decodes it exactly as AudioImport did, so
/// the result matches the file a full import writes.
public static class RerollAudio
{
    public const string Scheme = "reroll-audio:";

    static readonly ConcurrentDictionary<string, Lazy<Dictionary<uint, byte[]>>> headers = new(StringComparer.Ordinal);

    public static bool IsLocator(string path) => path != null && path.StartsWith(Scheme, StringComparison.Ordinal);

    public static string Locator(string group, string resource, long offset, long size, long wavBytes) =>
        Scheme + group + "|" + resource + "|" + offset + "|" + size + "|" + wavBytes;

    static string[] Parts(string locator)
    {
        var parts = locator.Substring(Scheme.Length).Split('|');
        if (parts.Length != 5) throw new FormatException(locator);
        return parts;
    }

    /// Whether REROLL's files can supply the banks of dump group `group`.
    public static bool HasBank(string dataRoot, string group) => dataRoot != null &&
        File.Exists(UnitySideReader.For(dataRoot).SourcePath(group)) && File.Exists(UnityPlayer(dataRoot));

    static string UnityPlayer(string dataRoot) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataRoot)), "UnityPlayer.dll");

    /// The decoded WAV's size, known from the import.
    public static long WavBytes(string locator) => long.Parse(Parts(locator)[4]);

    /// The clip as a WAV file's bytes.
    public static byte[] Wav(string dataRoot, string locator)
    {
        var parts = Parts(locator);
        var bank = UnitySideReader.For(dataRoot).ReadResource(parts[0], parts[1], long.Parse(parts[2]), long.Parse(parts[3]));
        return FsbVorbis.Wav(FsbVorbis.Decode(bank, SetupHeaders(dataRoot)));
    }

    /// The clip as an Ogg Vorbis stream (FsbVorbis.Ogg), for decoding while
    /// it plays: no full decode before the first sample.
    public static byte[] Ogg(string dataRoot, string locator)
    {
        var parts = Parts(locator);
        var bank = UnitySideReader.For(dataRoot).ReadResource(parts[0], parts[1], long.Parse(parts[2]), long.Parse(parts[3]));
        return FsbVorbis.Ogg(bank, SetupHeaders(dataRoot), out _);
    }

    /// Ogg() handed to `read` without managed arrays of the bank's size (FsbVorbis.ReadOgg).
    public static unsafe T ReadOgg<T>(string dataRoot, string locator, FsbVorbis.Reader<T> read)
    {
        var parts = Parts(locator);
        int size = checked((int)long.Parse(parts[3]));
        var headers = SetupHeaders(dataRoot);
        void* memory = System.Runtime.InteropServices.NativeMemory.Alloc((nuint)size);
        try
        {
            var bank = new Span<byte>(memory, size);
            UnitySideReader.For(dataRoot).ReadResource(parts[0], parts[1], long.Parse(parts[2]), bank);
            return FsbVorbis.ReadOgg(bank, headers, read);
        }
        finally { System.Runtime.InteropServices.NativeMemory.Free(memory); }
    }

    /// The song in REROLL's bank, read a little at a time while it plays.
    internal static FsbVorbis.Song OpenSong(string dataRoot, string locator)
    {
        var parts = Parts(locator);
        long at = long.Parse(parts[2]);
        return FsbVorbis.Song.Open((offset, to) => UnitySideReader.For(dataRoot).ReadResource(parts[0], parts[1], at + offset, to),
            int.Parse(parts[3]), SetupHeaders(dataRoot));
    }

    /// FMOD's Vorbis setup headers from REROLL's UnityPlayer.dll, read once.
    /// Call early on a worker so the first sound doesn't wait for it. A failed
    /// read (a moved or unreadable REROLL folder) is not cached: the next call
    /// tries again.
    public static Dictionary<uint, byte[]> SetupHeaders(string dataRoot) => headers.GetOrAdd(dataRoot, root =>
        new Lazy<Dictionary<uint, byte[]>>(() => FsbVorbis.SetupHeaders(UnityPlayer(root)),
            System.Threading.LazyThreadSafetyMode.PublicationOnly)).Value;
}
