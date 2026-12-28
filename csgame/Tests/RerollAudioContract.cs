using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;

namespace KatamariReroll.Tests;

/// Sound streamed from REROLL's banks (Import.RerollAudio), as a setup build
/// plays it: every clip of a graph-only manifest (KATAMARI_AUDIO, as
/// setup's import writes it) loads into Godot's AudioStreamOggVorbis with
/// its original length, decodes audio, and long banks seek. KATAMARI_DATA is
/// REROLL's katamari_Data. Headless, Dummy audio.
public partial class RerollAudioContract : Node
{
    public override void _Ready()
    {
        int failures = 0, clips = 0;
        try
        {
            var data = System.Environment.GetEnvironmentVariable("KATAMARI_DATA") ?? throw new Exception("KATAMARI_DATA is required");
            var root = System.Environment.GetEnvironmentVariable("KATAMARI_AUDIO") ?? throw new Exception("KATAMARI_AUDIO is required");
            // A failed UnityPlayer.dll read (REROLL folder moved or unreadable)
            // is not cached for the session: once the file is back, it loads.
            var moved = Path.Combine(Path.GetTempPath(), $"katamari-reroll-moved-{Guid.NewGuid():N}");
            var movedData = Path.Combine(moved, "katamari_Data");
            Directory.CreateDirectory(movedData);
            try
            {
                bool failedFirst = false;
                try { Import.RerollAudio.SetupHeaders(movedData); } catch (IOException) { failedFirst = true; }
                File.Copy(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(data)), "UnityPlayer.dll"), Path.Combine(moved, "UnityPlayer.dll"));
                var recovered = Import.RerollAudio.SetupHeaders(movedData);
                if (!failedFirst || recovered == null || recovered.Count == 0)
                {
                    failures++;
                    GD.PrintErr($"[reroll-audio] setup headers after a failed read: first failed {failedFirst}, then {recovered?.Count ?? -1} headers");
                }
                else GD.Print($"[reroll-audio] setup headers retry after a failed read: {recovered.Count} headers");
            }
            finally { Directory.Delete(moved, true); }
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "host_manifest.json")));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double slowest = 0;
            foreach (var clip in manifest.RootElement.GetProperty("clips").EnumerateObject())
            {
                clips++;
                var c = clip.Value;
                var locator = c.GetProperty("file").GetString();
                if (!Import.RerollAudio.IsLocator(locator)) throw new Exception($"{clip.Name} is not a locator");
                long frames = c.GetProperty("frames").GetInt64();
                int rate = c.GetProperty("sample_rate").GetInt32();
                var one = System.Diagnostics.Stopwatch.StartNew();
                var stream = Import.RerollAudio.ReadOgg(data, locator, ogg => AudioStreamOggVorbis.LoadFromBuffer(ogg));
                slowest = Math.Max(slowest, one.Elapsed.TotalSeconds);
                double expected = (double)frames / rate;
                // GetLength is a float: half a sample, or float precision for long banks.
                bool lengthOk = stream != null && Math.Abs(stream.GetLength() - expected) <= Math.Max(0.5 / rate, expected * 1.2e-7);
                // Decode the opening second: some audio, not silence or a failed stream.
                var playback = stream?.InstantiatePlayback();
                playback?.Start(0);
                var mixed = playback?.MixAudio(1, (int)Math.Min(frames, 44100));
                bool audible = mixed != null && mixed.Any(v => Math.Abs(v.X) + Math.Abs(v.Y) > 1e-4f);
                bool seekOk = true;
                if (frames > rate * 60L && playback != null)
                {
                    playback.Seek(expected / 2);
                    seekOk = playback.MixAudio(1, 4410).Any(v => Math.Abs(v.X) + Math.Abs(v.Y) > 1e-4f);
                }
                if (!lengthOk || !audible || !seekOk)
                {
                    failures++;
                    GD.PrintErr($"[reroll-audio] {clip.Name}: length {stream?.GetLength():F6} s for {expected:F6} s, audible {audible}, seek {seekOk}");
                }
            }
            GD.Print($"[reroll-audio] {clips} clips, {failures} failed, {clock.Elapsed.TotalSeconds:F1} s, slowest load {slowest:F2} s");
        }
        catch (Exception e)
        {
            failures++;
            GD.PrintErr($"[reroll-audio] {e}");
        }
        GetTree().Quit(failures == 0 && clips > 0 ? 0 : 1);
    }
}
