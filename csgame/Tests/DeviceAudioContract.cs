using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Data;
using KatamariReroll.Host;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// A phone's or headset's songs: Ogg files in place of the import's WAVs, with no
/// REROLL files beside them. Played through the game's own loader and backend, with a small song of the
/// player's: KATAMARI_DATA (REROLL), KATAMARI_AUDIO (the import's sound manifest), KATAMARI_IMPORT. Headless, Dummy audio.
public partial class DeviceAudioContract : Node
{
    const string Song = "b22_tyutorial3";
    int checks;
    void Check(bool ok, string label) { checks++; if (!ok) throw new Exception(label); }

    async Task Until(NativeAudioBackend backend, Func<bool> done, string label)
    {
        var limit = DateTime.UtcNow.AddSeconds(20);
        while (!done())
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException(label);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            backend.Tick(GetProcessDeltaTime());
        }
        checks++;
    }

    public override async void _Ready()
    {
        string root = Path.Combine(Path.GetTempPath(), $"katamari-device-audio-{Guid.NewGuid():N}");
        try
        {
            string Need(string name) => System.Environment.GetEnvironmentVariable(name) ?? throw new Exception($"{name} is required");
            string data = Need("KATAMARI_DATA"), import = Need("KATAMARI_IMPORT");
            string key, locator;
            using (var refs = JsonDocument.Parse(File.ReadAllText(Path.Combine(Need("KATAMARI_AUDIO"), "host_manifest.json"))))
            {
                var clip = refs.RootElement.GetProperty("clips").EnumerateObject().Single(c => c.Name.StartsWith(Song + ":", StringComparison.Ordinal));
                (key, locator) = (clip.Name, clip.Value.GetProperty("file").GetString());
            }
            var clips = Path.Combine(root, "reroll/audio/clips");
            Directory.CreateDirectory(clips);
            string wav = Path.Combine(clips, Song + ".wav"), ogg = Path.Combine(clips, Song + ".ogg");
            File.WriteAllText(Path.Combine(root, "reroll/audio/host_manifest.json"),
                JsonSerializer.Serialize(new { clips = new Dictionary<string, object> { [key] = new { file = $"clips/{Song}.wav" } } }));
            var whole = Import.RerollAudio.Ogg(data, locator);
            File.WriteAllBytes(ogg, whole);
            System.Environment.SetEnvironmentVariable("KATAMARI_AUDIO", Path.Combine(root, "reroll/audio"));
            U.Application.DataRoot = Path.Combine(root, "retail"); // as on a device: not there
            var store = new DumpStore(import);
            var file = store.Load(store.FilesOfGroup("bundle__" + Song).Single());
            var record = file.Objects.Values.Single(r => SerializedFileData.Type(r) == "AudioClip");
            U.AudioClip Clip() => new AudioClipLoader(import).Create(file, record, SerializedFileData.Data(record));
            NativeAudioBackend backend;
            NativeAudioBackend Open() { U.AudioSource.backend = backend = new NativeAudioBackend(this); return backend; }
            backend = Open();
            var music = new U.GameObject("music").AddComponent<U.AudioSource>();

            // Only the Ogg, as the device has it.
            music.clip = Clip(); music.loop = true;
            music.Play();
            Check(music.isPlaying && backend.PendingDecodes == 1, "The song loads off the main thread, and counts as playing");
            await Until(backend, () => music.time > .1f, "The song plays from its Ogg file");
            Check(backend.ResidentBankCount == 1, "It counts as one of the songs kept");
            var stream = (AudioStreamOggVorbis)music.clip.godotStream;
            Check(stream.Loop && stream.LoopOffset == 0, "It loops from its start");
            // The same audio as a desktop build's, which makes the Ogg in memory.
            U.Application.DataRoot = data;
            using (var desktop = Import.RerollAudio.ReadOgg(data, locator, bytes => AudioStreamOggVorbis.LoadFromBuffer(bytes)))
            {
                Check(desktop.GetLength() == stream.GetLength() && Math.Abs(stream.GetLength() - music.clip.length) < .001, "Its length is the desktop's");
                AudioStreamPlayback a = desktop.InstantiatePlayback(), b = stream.InstantiatePlayback();
                a.Start(0); b.Start(0);
                bool same = true;
                for (int i = 0; i < 20; i++) same &= a.MixAudio(1, 44100).SequenceEqual(b.MixAudio(1, 44100));
                Check(same, "Its samples are the desktop's");
            }
            U.Application.DataRoot = Path.Combine(root, "retail");

            music.time = music.clip.length - .3f;
            await Until(backend, () => music.time > music.clip.length - .3f, "Seek");
            await Until(backend, () => music.time < 5, "It goes round at its end");
            Check(music.isPlaying, "It plays on after its end");
            music.time = 20;
            await Until(backend, () => music.time > 20, "Seek inside the song");
            music.Pause();
            async Task Wait(double seconds) { var end = DateTime.UtcNow.AddSeconds(seconds); await Until(backend, () => DateTime.UtcNow > end, "Wait"); }
            await Wait(.3); // the block being mixed ends first
            float held = music.time;
            await Wait(.5);
            Check(!music.isPlaying && music.time == held, "Pause holds it");
            music.UnPause();
            await Until(backend, () => music.time > held, "It goes on from there");
            music.Stop(); music.Play(); // Retry
            Check(music.isPlaying && backend.PendingDecodes == 0 && music.time < 5, "Played again, it starts at once and at its start");
            backend.Preview(music, music.clip, 10, 1);
            await Until(backend, () => backend.PreviewPlayer is { Playing: true } p && p.GetPlaybackPosition() > 10, "The volume preview plays it");
            backend.Dispose();

            // The game closes in the frame the song starts to load.
            music.clip = Clip(); Open(); music.Play();
            Check(backend.PendingDecodes == 1, "Loading when the game closes");
            backend.Dispose();
            Check(backend.PendingDecodes == 0 && !music.isPlaying, "Closing waits for the load");

            async Task<AudioStream> Played(string label)
            {
                music.clip = Clip(); Open(); music.Play();
                await Until(backend, () => backend.PendingDecodes == 0, label);
                backend.Tick(0);
                var played = music.isPlaying ? music.clip.godotStream : null;
                backend.Dispose();
                return played;
            }
            // A file cut short, first alone, then with its WAV beside it (a device filled before).
            File.WriteAllBytes(ogg, whole[..(whole.Length / 2)]);
            Check(await Played("A cut file") == null, "A cut song does not play as a shorter one");
            File.WriteAllBytes(ogg, new byte[4096]);
            Check(await Played("An unreadable file") == null, "An unreadable song is silent and the game goes on");
            File.WriteAllBytes(wav, Import.RerollAudio.Wav(data, locator));
            Check(await Played("An unreadable file with its WAV") is AudioStreamWav, "The WAV plays in its place");
            File.WriteAllBytes(ogg, whole);
            Check(await Played("Both") is AudioStreamOggVorbis, "With both, the small one plays");
            File.Delete(ogg);
            Check(await Played("Only the WAV") is AudioStreamWav, "A device filled before plays its WAV");
            GD.Print($"DEVICE_AUDIO_CONTRACT_PASS {checks}");
            GetTree().Quit(0);
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally { U.AudioSource.backend = null; if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
