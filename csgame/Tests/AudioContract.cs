using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Data;
using KatamariReroll.Host;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Real native decoder/playback tests, including when the output is muted.
public partial class AudioContract : Node
{
    NativeAudioBackend backend;
    int checks;
    void Check(bool ok, string label) { checks++; if (!ok) throw new Exception(label); }
    async Task Wait(double seconds) => await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
    async Task Frame() => await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    async Task Until(Func<bool> done, string label)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done()) { Check(clock.Elapsed.TotalSeconds < 60, label); await Frame(); }
        checks++;
    }
    // On a busy Mac the audio driver mixes late and frames come late, so nothing here goes
    // by the wall clock: a silent voice of its own tells how much sound has been mixed.
    AudioStreamPlayer ruler;
    double Heard => ruler.GetPlaybackPosition();
    async Task Mixed(double seconds)
    {
        var from = Heard;
        await Until(() => Heard - from >= seconds, "The audio driver mixes");
        await Frame(); await Frame(); // and the backend has been ticked
    }
    /// The voice lasted that much sound; its end is only seen on a later frame.
    bool Took(double from, double seconds) => Heard - from > seconds - .1 && Heard - from < seconds + 1.5;
    /// Played on from there since `from`, by no more than was mixed meanwhile.
    bool From(U.AudioSource source, double start, double from) => source.time is var at && at > start && at < start + Heard - from + .1;
    static AudioStreamWav Silence(int seconds) => new() { Format = AudioStreamWav.FormatEnum.Format8Bits, MixRate = 8000, Data = new byte[8000 * seconds] };
    static U.AudioClip Clip(float seconds) => new()
    {
        name = "contract PCM", length = seconds, frequency = 8000, samples = (int)(8000 * seconds), channels = 2,
        godotStream = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 8000, Stereo = true, Data = new byte[(int)(8000 * seconds) * 4] },
    };
    /// The player's Sound switch, in a launch that turned the sound on.
    void SwitchedOff()
    {
        var (before, optIn) = (U.Application.UserRoot, AudioOutput.SavedOptIn);
        U.Application.UserRoot = Path.Combine(Path.GetTempPath(), $"katamari-audio-{Guid.NewGuid():N}");
        try
        {
            var row = OptionsPage.Play.Rows().Single(r => r.Label == OptionsPage.SoundLabel);
            var panel = new Setup.SetupScreen(null);
            Setup.SettingsOverlay.Wire(panel);
            AudioOutput.Configure(new[] { "--enable-audio" });
            Check(row.Get() == 1, "The Sound row says ON when the launch turned it on");
            row.Set(0);
            Check(AudioServer.IsBusMute(0) && row.Get() == 0 && panel.LoadSetting("sound") == false, "The Sound row turns it off again");
            row.Set(1);
            Check(!AudioServer.IsBusMute(0) && row.Get() == 1, "And on");
            AudioOutput.Configure(new[] { "--enable-audio" });
            panel.SaveSetting("sound", false);
            Check(AudioServer.IsBusMute(0) && row.Get() == 0, "So does the Settings panel's switch");
            AudioOutput.Configure(new[] { "--enable-audio" });
            Check(AudioServer.IsBusMute(0) && row.Get() == 0, "And stays off at the next launch with the option");
            panel.SaveSetting("sound", false); // as a preset saves every switch, as it shows them
            Check(row.Get() == 0, "And when a preset is picked");
            // Android's file, from an install made with sound on, stays on the phone.
            Directory.CreateDirectory(U.Application.UserRoot);
            AudioOutput.SavedOptIn = Path.Combine(U.Application.UserRoot, "audio.cfg");
            File.WriteAllText(AudioOutput.SavedOptIn, "[audio]\nenabled=true\n");
            AudioOutput.Configure(Array.Empty<string>());
            Check(row.Get() == 1, "The phone's saved opt-in starts with sound");
            row.Set(0);
            AudioOutput.Configure(Array.Empty<string>());
            Check(row.Get() == 0 && AudioServer.IsBusMute(0), "Sound turned off stays off at the next launch");
        }
        finally
        {
            if (Directory.Exists(U.Application.UserRoot)) Directory.Delete(U.Application.UserRoot, true);
            (U.Application.UserRoot, AudioOutput.SavedOptIn) = (before, optIn);
            AudioOutput.Configure(Array.Empty<string>());
        }
    }
    double ticked;
    public override void _Process(double delta) { ticked += delta; backend?.Tick(delta); }
    public override async void _Ready()
    {
        AudioServer.SetBusMute(0, true);
        backend = new NativeAudioBackend(this); U.AudioSource.backend = backend;
        try
        {
            // Toggle only the output bus under Dummy audio, before any voices.
            // Preserve capture authorization even when a caller asks for audio.
            Check(AudioServer.GetDriverName() == "Dummy", "Audio contract requires the Dummy audio driver");
            var capture = System.Environment.GetEnvironmentVariable("KATAMARI_CAPTURE_NO_FOCUS");
            try
            {
                System.Environment.SetEnvironmentVariable("KATAMARI_CAPTURE_NO_FOCUS", null);
                AudioOutput.Configure(Array.Empty<string>());
                Check(AudioServer.IsBusMute(0), "A development run is muted unless it asks for audio");
                AudioOutput.Configure(new[] { "--enable-audio" });
                Check(!AudioServer.IsBusMute(0), "Explicit standalone audio opt-in enables the output bus");
                SwitchedOff();
                System.Environment.SetEnvironmentVariable("KATAMARI_CAPTURE_NO_FOCUS", "1");
                AudioOutput.Configure(new[] { "--enable-audio" });
                Check(AudioServer.IsBusMute(0), "Capture mode enforces mute despite audio opt-in");
            }
            finally
            {
                System.Environment.SetEnvironmentVariable("KATAMARI_CAPTURE_NO_FOCUS", capture);
                AudioServer.SetBusMute(0, true);
            }
            AddChild(ruler = new AudioStreamPlayer { Name = "Ruler", Stream = Silence(1200), ProcessMode = ProcessModeEnum.Always });
            ruler.Play();
            var clip = Clip(.2f); var four = Clip(4); var minute = Clip(60);
            var source = new U.GameObject("audio contract").AddComponent<U.AudioSource>(); source.clip = four;
            source.Play(); Check(source.isPlaying, "Play begins a native voice");
            await Until(() => source.time > .01f, "Muted playback advances its clock");
            source.Pause(); var pausedAt = source.time;
            await Mixed(.12); Check(!source.isPlaying && Math.Abs(source.time - pausedAt) < .025f, "Pause preserves position");
            var from = Heard; source.UnPause(); Check(source.isPlaying, "UnPause resumes existing voice");
            await Until(() => !source.isPlaying, "A clip played once ends");
            Check(source.time == 0, "Natural completion releases SoundController's time-or-playing gate");
            Check(Took(from, 4 - pausedAt), "It plays the rest of the clip at its own speed");
            source.UnPause(); Check(!source.isPlaying, "UnPause does not restart a finished clip");
            source.clip = clip; source.loop = true; source.Play(); await Mixed(.5);
            Check(source.isPlaying && source.time < .24f, "Loop survives multiple clip lengths");
            source.Stop(); Check(!source.isPlaying && source.time == 0, "Stop resets both status and clock");
            // A delay counts the time the backend is ticked with.
            source.clip = minute; source.loop = false; var deadline = ticked + .2; source.PlayDelayed(.2f);
            var delayed = GetChildren().OfType<AudioStreamPlayer>().Last();
            await Frame();
            for (; ticked < deadline - .001; await Frame())
                Check(source.isPlaying && source.time == 0 && !delayed.Playing, "Scheduled playback waits before decoding");
            while (ticked < deadline + .001) await Frame();
            Check(delayed.Playing, "Delayed playback starts at its deadline");
            await Until(() => source.time > 0, "Delayed playback starts after its deadline"); source.Stop();
            deadline = ticked + .25; source.PlayDelayed(.2f); await Frame();
            source.Stop(); while (ticked < deadline) await Frame();
            await Mixed(.05); Check(!source.isPlaying && source.time == 0, "Stop cancels delayed playback");
            from = Heard; source.time = 30; source.Play(); await Until(() => source.time != 30, "Playback after a seek advances");
            Check(From(source, 30, from), "Explicit seek applied at Play"); source.Stop();
            source.PlayOneShot(clip); Check(source.isPlaying, "One-shot contributes to isPlaying");
            source.PlayOneShot(clip); source.Stop(); Check(!source.isPlaying, "Stop retires all overlapping voices");
            source.loop = true; source.Play(); await Until(() => source.time > 0, "Music starts");
            U.AudioListener.pause = true; await Mixed(.07);
            var listenerAt = source.time; await Mixed(.15);
            Check(Math.Abs(source.time - listenerAt) < .025f, "Listener pause freezes audio");
            U.AudioListener.pause = false; source.Stop();
            // The Settings panel pauses the SceneTree over the pause screen, whose BGM is already paused.
            source.Play(); await Until(() => source.time > 0, "Music starts again"); source.Pause(); await Mixed(.1);
            var heldAt = source.time;
            GetTree().Paused = true; await Mixed(.1); GetTree().Paused = false; await Mixed(.15);
            Check(!source.isPlaying && Math.Abs(source.time - heldAt) < .001f, "Music paused by the game stays paused after the Settings panel closes");
            source.UnPause(); await Until(() => source.time != heldAt, "And resumes with the game");
            Check(source.isPlaying, "And is playing again");
            // The same, with the pause arriving while the panel is already open.
            GetTree().Paused = true; source.Pause(); await Mixed(.1); heldAt = source.time;
            await Mixed(.3); Check(source.time == heldAt, "Music paused under the open Settings panel stops");
            GetTree().Paused = false; await Mixed(.3); Check(source.time == heldAt, "And stays paused after the panel closes");
            // A volume changed on the panel is heard there, from the music's place, and leaves the paused music alone.
            var panelMixer = new U.Audio.AudioMixer(); var bgm = new U.Audio.AudioMixerGroup { name = "BGM" };
            panelMixer.AddGroup("Master/BGM", bgm); source.outputAudioMixerGroup = bgm;
            GetTree().Paused = true; panelMixer.SetFloat("VolumeBGM", -12);
            backend.Preview(source, source.clip, source.time, 30);
            await Until(() => backend.PreviewPlayer.GetPlaybackPosition() > heldAt, "A new volume sounds while the Settings panel is open");
            Check(backend.PreviewPlayer is { Playing: true } heard && Math.Abs(heard.VolumeDb + 12) < .01f, "At that volume");
            panelMixer.SetFloat("VolumeBGM", -24); backend.Preview(source, source.clip, source.time, 30); await Frame();
            Check(Math.Abs(backend.PreviewPlayer.VolumeDb + 24) < .01f, "And follows the slider");
            source.volume = .25f; backend.Preview(source, source.clip, source.time, .3, volume: 1);
            Check(Math.Abs(backend.PreviewPlayer.VolumeDb + 24) < .01f && source.volume == .25f, "The effects example doesn't take the last effect's own volume");
            source.volume = 1;
            // Both timers count the same frames.
            await Wait(.5); Check(backend.PreviewPlayer == null && source.time == heldAt, "Then stops, with the game's music still where it was");
            GetTree().Paused = false; source.outputAudioMixerGroup = null;
            source.UnPause();
            source.gameObject.SetActive(false);
            Check(!source.isPlaying && source.time == 0, "Inactive object stops its audio");
            source.gameObject.SetActive(true);
            Check(source.isPlaying, "Play-on-awake restarts on object reactivation"); source.Stop();
            source.loop = false; source.pitch = 2; source.clip = four;
            from = Heard; source.Play(); await Until(() => !source.isPlaying, "A clip at pitch two ends");
            Check(Took(from, 2), "Original menu pitch-two playback completes in half the clip duration");
            var mixer = new U.Audio.AudioMixer(); mixer.SetFloat("VolumeMaster", -6); mixer.SetFloat("VolumeBGM", -12);
            source.outputAudioMixerGroup = new U.Audio.AudioMixerGroup { name = "BGM", audioMixer = mixer };
            source.volume = .5f; source.Play(); await Frame(); await Frame();
            Check(Math.Abs(GetChildren().OfType<AudioStreamPlayer>().Last().VolumeDb - (-24.0206f)) < .01f, "Original master, channel and source gains combine");
            Check(AudioServer.IsBusMute(0), "Playback never enables audible output"); source.Stop();

            // SoundController seeks a stage's music right after Play, while its bank still decodes.
            using (var release = new System.Threading.ManualResetEventSlim())
            {
                var bankPath = Path.Combine(Path.GetTempPath(), $"katamari-audio-seek-{Guid.NewGuid():N}.wav");
                using (var file = File.Create(bankPath)) file.SetLength(16 << 20); // a bank by its size; `decode` never reads it
                var own = backend;
                backend = new NativeAudioBackend(this, _ => { release.Wait(); return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 8000, Data = new byte[160000] }; });
                U.AudioSource.backend = backend;
                try
                {
                    var music = new U.GameObject("bank contract").AddComponent<U.AudioSource>();
                    music.clip = new U.AudioClip { name = "bank", importedPath = bankPath, length = 10 };
                    music.Play(); music.time = 5; await Frame(); await Frame();
                    Check(music.isPlaying && music.time == 5 && backend.PendingDecodes == 1, "A bank still decoding keeps the seek");
                    from = Heard; release.Set(); await Until(() => backend.PendingDecodes == 0, "The bank decodes"); await Until(() => music.time != 5, "The decoded bank advances");
                    Check(music.isPlaying && From(music, 5, from), "The decoded bank starts at the seek");
                }
                finally { release.Set(); backend.Dispose(); File.Delete(bankPath); backend = own; U.AudioSource.backend = own; }
            }

            var root = System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT");
            if (!string.IsNullOrEmpty(root))
            {
                var store = new DumpStore(root); var loader = new AudioClipLoader(root);
                var file = store.Load(store.FilesOfGroup("bundle__b08_staffroll").Single());
                var record = file.Objects.Values.Single(r => SerializedFileData.Type(r) == "AudioClip");
                var retail = loader.Create(file, record, SerializedFileData.Data(record));
                Check(retail.importedPath != null && File.Exists(retail.importedPath), "Retail staff song resolves by serialized source/path ID");
                // A bank this large decodes on a worker.
                var decoded = backend.Load(retail);
                await Until(() => decoded != null || backend.PendingDecodes == 0 || (decoded = backend.Load(retail)) != null, "The staff song's decode ends");
                decoded ??= backend.Load(retail);
                Check(decoded != null && Math.Abs(decoded.GetLength() - retail.length) < .001, "Retail staff song PCM duration matches original metadata");
                // The TutorialC lesson's own sounds (TutorialSE) are not in SoundData's banks.
                U.Application.DataRoot = System.Environment.GetEnvironmentVariable("KATAMARI_DATA") ?? throw new Exception("KATAMARI_DATA is required");
                var lesson = store.Load(store.FilesOfGroup("sharedassets23.assets").Single());
                var sounds = lesson.Objects.Values.Where(r => SerializedFileData.Type(r) == "AudioClip").Select(r => loader.Create(lesson, r, SerializedFileData.Data(r))).ToArray();
                Check(sounds.Length == 6 && sounds.All(c => backend.Load(c) is { } s && Math.Abs(s.GetLength() - c.length) < .001), "The tutorial lesson's six sounds decode from REROLL's bank");
            }
            GD.Print(JsonSerializer.Serialize(new { checks, passed = true, scope = "Muted native audio playback and optional original staff-song binding" }));
            GetTree().Quit(0);
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally { U.AudioListener.pause = false; backend.Dispose(); U.AudioSource.backend = null; }
    }
}
