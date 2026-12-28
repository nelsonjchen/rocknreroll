using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Data;
using KatamariReroll.Host;
using KatamariReroll.Host.UsMode;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// How loud the mix is: REROLL's one-channel sounds reach each speaker at .7071 of their
/// samples, two-channel ones whole. Measured on the Master bus's own samples, under Dummy.
public partial class OneChannelLevelContract : Node
{
    const float Half = .70710678f;
    NativeAudioBackend backend;
    AudioEffectCapture capture;
    int checks;
    void Check(bool ok, string label) { checks++; if (!ok) throw new Exception(label); }
    public override void _Process(double delta) => backend?.Tick(delta);
    async Task Frame() => await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

    /// The energy that reaches each speaker from `play` until `busy` is over.
    async Task<(double Left, double Right)> Energy(Action play, Func<bool> busy)
    {
        double left = 0, right = 0; int quiet = 0;
        bool Drain()
        {
            bool heard = false;
            foreach (var s in capture.GetBuffer(capture.GetFramesAvailable())) { left += s.X * s.X; right += s.Y * s.Y; heard |= s != Vector2.Zero; }
            return heard;
        }
        capture.ClearBuffer(); play();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // Until the driver has mixed a tenth of a second after it.
        while (quiet < 4410)
        {
            Check(clock.Elapsed.TotalSeconds < 60, "The sound ends");
            await Frame();
            int ready = capture.GetFramesAvailable();
            if (busy()) { Drain(); quiet = 0; }
            else quiet = Drain() ? 0 : quiet + ready;
        }
        Check(capture.GetDiscardedFrames() == 0, "Nothing of the mix is lost");
        return (left, right);
    }
    /// Its level in each speaker, against the same stream played by Godot alone.
    async Task Level(string label, float expected, AudioStream stream, float pitch, Action play, Func<bool> busy)
    {
        var plain = new AudioStreamPlayer { Stream = stream, PitchScale = pitch };
        AddChild(plain);
        var whole = await Energy(() => plain.Play(), () => plain.Playing);
        plain.QueueFree();
        var heard = await Energy(play, busy);
        Check(whole.Left > 1e-3, $"{label}: there is a sound to measure");
        double left = Math.Sqrt(heard.Left / whole.Left), right = Math.Sqrt(heard.Right / whole.Right);
        GD.Print($"{label}: left {left:F4} right {right:F4}, expected {expected:F4}");
        if (Math.Abs(left - expected) > .005 || Math.Abs(right - expected) > .005) wrong.Add(label);
        checks++;
    }
    readonly List<string> wrong = new();

    static U.AudioClip Tone(int channels)
    {
        const int rate = 44100, frames = rate / 4;
        var data = new byte[frames * channels * 2];
        for (int i = 0; i < frames; i++)
            for (int c = 0; c < channels; c++)
                BitConverter.TryWriteBytes(data.AsSpan((i * channels + c) * 2), (short)(8000 * Math.Sin(i * Math.Tau * 440 / rate)));
        return new() { name = $"tone {channels}", length = .25f, frequency = rate, samples = frames, channels = channels,
            godotStream = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = rate, Stereo = channels == 2, Data = data } };
    }

    public override async void _Ready()
    {
        AudioServer.SetBusMute(0, true); // an effect comes before the bus's own mute
        try
        {
            Check(AudioServer.GetDriverName() == "Dummy", "This contract requires the Dummy audio driver");
            AudioServer.AddBusEffect(0, capture = new AudioEffectCapture { BufferLength = 20 });
            U.AudioSource.backend = backend = new NativeAudioBackend(this);
            var source = new U.GameObject("effect").AddComponent<U.AudioSource>();
            source.playOnAwake = false;
            U.AudioClip one = Tone(1), two = Tone(2);
            async Task Played(string label, U.AudioClip clip, float expected, float pitch = 1, float volume = 1)
            {
                source.clip = clip; source.pitch = pitch; source.volume = volume;
                Check(backend.Load(clip) != null, $"{label} decodes");
                await Level(label, expected, backend.Load(clip), pitch, source.Play, () => source.isPlaying);
                source.pitch = source.volume = 1;
            }
            await Played("one channel", one, Half);
            await Played("two channels", two, 1);
            await Played("one channel, at pitch 2 and half volume", one, Half / 2, 2, .5f);
            // It is the clip that sounds that counts, not the source's own.
            source.clip = two;
            await Level("a one-channel one-shot on a two-channel source", Half, one.godotStream, 1, () => source.PlayOneShot(one), () => source.isPlaying);
            source.clip = one;
            await Level("a two-channel one-shot on a one-channel source", 1, two.godotStream, 1, () => source.PlayOneShot(two), () => source.isPlaying);
            source.clip = two;
            bool Previewing() => backend.PreviewPlayer is { Playing: true };
            await Level("the Settings panel's click", Half, one.godotStream, 2, () => backend.Preview(source, one, 0, 5, 2, 1), Previewing);
            await Level("the Settings panel's music", 1, two.godotStream, 1, () => backend.Preview(source, two, 0, 5), Previewing);
            // The mixer's volumes still count on top.
            var mixer = new U.Audio.AudioMixer(); mixer.SetFloat("VolumeSE", -6.0206f);
            source.outputAudioMixerGroup = new U.Audio.AudioMixerGroup { name = "SE", audioMixer = mixer };
            await Played("one channel, effects at half", one, Half / 2);
            source.outputAudioMixerGroup = null;

            // REROLL's own, from its banks.
            U.Application.DataRoot = System.Environment.GetEnvironmentVariable("KATAMARI_DATA") ?? throw new Exception("KATAMARI_DATA is required");
            var import = System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT") ?? throw new Exception("KATAMARI_IMPORT is required");
            var store = new DumpStore(import); var loader = new AudioClipLoader(import);
            U.AudioClip Retail(string group, string name)
            {
                var file = store.Load(store.FilesOfGroup(group).Single());
                var record = file.Objects.Values.First(r => SerializedFileData.Type(r) == "AudioClip" && SerializedFileData.Data(r).GetProperty("m_Name").GetString() == name);
                return loader.Create(file, record, SerializedFileData.Data(record));
            }
            foreach (var name in new[] { "common02", "common04", "select_011", "game35" }) await Played(name, Retail("resources.assets", name), Half);
            await Played("tutorial_01", Retail("sharedassets23.assets", "tutorial_01"), Half);
            foreach (var name in new[] { "commonLong", "select_020" }) await Played(name, Retail("resources.assets", name), 1);
            // A US pickup voice (always one channel) in a slot of REROLL's, as the game chooses it.
            var wav = Path.Combine(Path.GetTempPath(), $"katamari-one-channel-{Guid.NewGuid():N}.wav");
            try
            {
                Check(((AudioStreamWav)Tone(1).godotStream).SaveToWav(wav) == Error.Ok, "A voice file to play");
                var table = new Dictionary<(int, int), VoiceReplacementTable.BankClip> { [(VoiceReplacementTable.MissionBank(1), 120)] = new(wav, one.samples, one.frequency) };
                var voice = VoiceReplacements.Select(table, new Dictionary<(int, int), U.AudioClip>(), 1, 120, two);
                Check(voice != two, "The US voice is chosen");
                await Played("a US pickup voice", voice, Half);
            }
            finally { File.Delete(wav); }
            Check(wrong.Count == 0, "Wrong level: " + string.Join("; ", wrong));
            GD.Print(JsonSerializer.Serialize(new { checks, passed = true, scope = "Level in each speaker of one- and two-channel sounds" }));
            GetTree().Quit(0);
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally { backend?.Dispose(); U.AudioSource.backend = null; }
    }
}
