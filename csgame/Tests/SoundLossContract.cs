using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Import;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// The only sound output goes away for a while (a headset switched off, monitor speakers unplugged)
/// and comes back. Godot then mixes nothing and every player stands still. Here the Dummy driver's
/// thread is held up inside a mix, which stops the players in the same way; no real device is lost.
/// KATAMARI_DATA (REROLL), KATAMARI_AUDIO (importer audio --refs). Headless, Dummy audio.
public partial class SoundLossContract : Node
{
    /// Plays silence, and holds up whoever mixes it until the time in Engine's "holdup". GDScript, as C# has no _mix.
    const string Holdup = """
        extends AudioStream
        class Playback extends AudioStreamPlayback:
            func _start(_from): pass
            func _is_playing(): return true
            func _mix(_buffer, _rate, frames):
                while Time.get_ticks_msec() < Engine.get_meta("holdup", 0): OS.delay_msec(2)
                return frames
        func _instantiate_playback(): return Playback.new()
        """;
    static AudioStream HoldupStream()
    {
        var script = new GDScript { SourceCode = Holdup };
        if (script.Reload() != Error.Ok) throw new Exception("The holdup script does not load");
        return (AudioStream)script.New().AsGodotObject();
    }

    readonly System.Collections.Generic.List<string> failed = new();
    int checks;
    void Check(bool ok, string label) { checks++; GD.Print($"  {(ok ? "ok" : "FAIL")} {label}"); if (!ok) failed.Add(label); }
    async Task Frame() => await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    async Task Until(Func<bool> done, string label, double seconds = 20)
    {
        var limit = DateTime.UtcNow.AddSeconds(seconds);
        while (!done()) { if (DateTime.UtcNow > limit) throw new TimeoutException(label); await Frame(); }
    }
    static double Now => Time.GetTicksUsec() / 1e6;
    async Task Wait(double seconds) { var end = Now + seconds; while (Now < end) await Frame(); }
    static ulong back;
    static void Lose(double seconds) => Engine.Singleton.SetMeta("holdup", back = Time.GetTicksMsec() + (ulong)(seconds * 1000));
    static bool Lost => Time.GetTicksMsec() < back;

    NativeAudioBackend backend;
    public override void _Process(double delta) => backend?.Tick(delta);

    static U.AudioClip Clip(float seconds) => new()
    {
        name = "contract PCM", length = seconds, frequency = 8000, samples = (int)(8000 * seconds), channels = 2,
        godotStream = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 8000, Stereo = true, Data = new byte[(int)(8000 * seconds) * 4] },
    };
    static U.AudioSource Source(U.AudioClip clip, bool loop = false)
    {
        var source = new U.GameObject("source").AddComponent<U.AudioSource>();
        source.clip = clip; source.loop = loop;
        return source;
    }
    async Task<double> Ends(U.AudioSource source, double started, double limit)
    {
        while (source.isPlaying && Now - started < limit) await Frame();
        return Now - started;
    }

    async Task Voices(string data, string locator)
    {
        U.AudioSource.backend = backend = new NativeAudioBackend(this);
        // The King's line, music and effects.
        var music = Source(Clip(30), true); var line = Source(Clip(4)); var held = Source(Clip(4)); var fast = Source(Clip(8));
        var effects = Source(null); var effect = Clip(.4f);
        var pcm = new byte[(int)(8000 * .4f) * 4];
        for (int i = 1; i < pcm.Length; i += 2) pcm[i] = 0x19; // a fifth of full scale: twenty at once are four times that
        ((AudioStreamWav)effect.godotStream).Data = pcm;
        fast.pitch = 2;
        await Frame(); // no clip is made while the mix is held up
        music.Play(); line.Play(); held.Play(); fast.Play();
        double started = Now;
        await Wait(.5);
        held.Pause(); await Wait(.2);
        float paused = held.time;
        Lose(8);
        await Wait(.3);
        float musicAt = music.time;
        Check(music.isPlaying, "The output is gone and the music counts as playing");
        for (int i = 0; i < 20; i++) { effects.PlayOneShot(effect); await Wait(.1); }
        Check(music.time == musicAt, "Nothing moves on");
        double lineTook = await Ends(line, started, 7), fastTook = await Ends(fast, started, 7);
        Check(lineTook is > 3.9 and < 5, $"A 4 s line ends by itself without an output: {lineTook:0.0} s");
        Check(fastTook is > 3.9 and < 5, $"So does 8 s of sound at double speed: {fastTook:0.0} s");
        await Wait(1);
        int waiting = GetChildren().OfType<AudioStreamPlayer>().Count(p => p.Stream == effect.godotStream && !p.IsQueuedForDeletion());
        Check(!effects.isPlaying && waiting == 0, $"{waiting} effects of the silent time wait to sound at once");
        Check(!held.isPlaying && held.time == paused, "What is paused stays where it is");
        Check(Lost, "All that without an output");
        await Until(() => !Lost, "The output comes back");
        float peak = 0;
        void Peak() => peak = Math.Max(peak, Mathf.DbToLinear(AudioServer.GetBusPeakVolumeLeftDb(0, 0)));
        await Until(() => { Peak(); return music.time > musicAt + .5f; }, "Music goes on");
        Check(peak < .3, $"Without a burst of the effects it missed: {peak:0.00} of full scale");
        Check(music.isPlaying, "The music is back");
        effects.PlayOneShot(effect);
        line.Play(); started = Now;
        peak = 0;
        await Until(() => { Peak(); return line.time > 1; }, "A new line plays");
        Check(peak is > .15f and < .3f, $"A new effect is heard: {peak:0.00} of full scale");
        Check(line.time - (Now - started) < .2, "And the next line and effects play as ever");
        lineTook = await Ends(line, started, 8);
        Check(lineTook is > 3.8 and < 5.2 && !effects.isPlaying, $"To their end: {lineTook:0.0} s");
        held.UnPause(); started = Now;
        Check(held.isPlaying, "The paused sound goes on");
        double heldTook = await Ends(held, started, 8);
        Check(heldTook > 4 - paused - .3 && heldTook < 5.2 - paused, $"With all that was left of it: {heldTook:0.0} s of {4 - paused:0.0}");

        // Back before the end: each goes on from where it would be by now, so its ending is heard, and on time.
        held.Stop(); held.time = 0; fast.time = 0;
        line.Play(); fast.Play(); started = Now;
        await Wait(.5); Lose(2);
        await Wait(.1);
        held.Play(); double late = Now;
        await Until(() => !Lost, "Back again");
        await Wait(.3);
        Check(line.isPlaying && Math.Abs(line.time - (Now - started)) < .25, $"A line goes on where it would be: {line.time:0.0} s after {Now - started:0.0}");
        Check(Math.Abs(fast.time - 2 * (Now - started)) < .5, $"So does one at double speed: {fast.time:0.0} s after {Now - started:0.0}");
        Check(Math.Abs(held.time - (Now - late)) < .25, $"And one that began in the gap: {held.time:0.0} s after {Now - late:0.0}");
        float heardTo = 0;
        while (line.isPlaying && Now - started < 8) { heardTo = line.time; await Frame(); }
        lineTook = Now - started;
        Check(lineTook is > 3.8 and < 4.5 && heardTo > 3.8, $"It ends on time: {lineTook:0.0} s, heard to {heardTo:0.0}");
        lineTook = await Ends(held, late, 8);
        Check(lineTook is > 3.8 and < 4.5, $"The later one too: {lineTook:0.0} s");
        // A short hitch cuts nothing.
        line.Play(); started = Now;
        await Wait(.5); Lose(.6);
        lineTook = await Ends(line, started, 8);
        Check(lineTook is > 4.4 and < 5.4, $"After 0.6 s without mixing it is heard whole: {lineTook:0.0} s");

        // The credits' song: a long one, decoded from REROLL's bank while it plays.
        var song = RerollAudio.OpenSong(data, locator);
        var clip = new U.AudioClip { name = "fed", importedPath = locator, samples = song.Frames, channels = song.Channels, frequency = song.Rate, length = (float)song.Frames / song.Rate };
        var credits = Source(clip);
        credits.Play();
        await Until(() => credits.time > .1f, "The song plays");
        started = Now - credits.time;
        await Wait(.5); Lose(2); await Until(() => !Lost, "Back again"); await Wait(.5);
        Check(credits.isPlaying && Math.Abs(credits.time - (Now - started)) < .25, $"The song goes on where it would be: {credits.time:0.0} s after {Now - started:0.0}");
        credits.time = clip.length - 12; // the feed is 6 s ahead: it has not met the end
        await Until(() => credits.time > clip.length - 11.5f, "Near its end");
        started = Now;
        Lose(16);
        double took = await Ends(credits, started, 15);
        Check(took is > 11 and < 13 && Lost, $"The credits' song ends without an output: {took:0.0} s of 11.5");
        Check(credits.time == 0, "And is at its start again");
        await Until(() => !Lost, "The output comes back");
        credits.time = 0; credits.Play();
        await Until(() => credits.time > .5f, "The song plays again");
        backend.Dispose(); backend = null; U.AudioSource.backend = null;
    }

    async Task Films(string movies)
    {
        // Two gaps, then a pause that begins without an output and ends with one.
        var film = FilmPlayer.Open(Path.Combine(movies, "event_op.usm"), false, 1f) ?? throw new Exception("event_op did not open");
        AddChild(film);
        var sound = film.GetNode<AudioStreamPlayer>("FilmAudio");
        double Late() => film.Position - sound.GetPlaybackPosition();
        film.Play();
        await Until(() => film.Position > 1, "The film plays");
        Check(Math.Abs(Late()) < .15, $"Picture and sound together: {Late():0.00} s");
        for (int i = 0; i < 2; i++)
        {
            Lose(2); await Wait(1.5);
            Check(Late() > 1 && film.Position > 2, $"The picture runs on without an output: {Late():0.00} s");
            await Until(() => !Lost, "The output comes back"); await Wait(.3);
            Check(sound.Playing && Math.Abs(Late()) < .15, $"The sound is with the picture again: {Late():0.00} s late");
        }
        Lose(1.5); await Wait(1);
        film.Paused = true;
        double stopped = film.Position;
        await Until(() => !Lost, "The output comes back"); await Wait(.5);
        Check(film.Position == stopped, "A paused film stands");
        film.Paused = false; await Wait(.4);
        Check(sound.Playing && Math.Abs(Late()) < .15, $"The sound is with the picture after the pause: {Late():0.00} s late");
        // The device returns when the film's sound is over but the picture is not.
        double left = sound.Stream.GetLength();
        film.Close(); film.QueueFree();

        var pcm = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 8000, Data = new byte[16000 * 2] };
        film = FilmPlayer.Open(Path.Combine(movies, "event_op.usm"), false, 1f, Task.FromResult(pcm));
        AddChild(film);
        sound = film.GetNode<AudioStreamPlayer>("FilmAudio");
        film.Play();
        await Until(() => film.Position > .5, "The film plays");
        Lose(3); await Until(() => !Lost, "The output comes back"); await Wait(.3);
        Check(!sound.Playing && film.Position > 3, $"Sound of a film whose sound is over by now stays away ({sound.GetPlaybackPosition():0.0} s)");
        film.Close(); film.QueueFree();
        GD.Print($"[sound-loss] film sound {left:0} s");
    }

    public override async void _Ready()
    {
        try
        {
            if (AudioServer.GetDriverName() != "Dummy") throw new Exception("Use the Dummy audio driver");
            string Need(string name) => System.Environment.GetEnvironmentVariable(name) ?? throw new Exception($"{name} is required");
            string data = Need("KATAMARI_DATA");
            U.Application.DataRoot = data;
            AudioServer.SetBusMute(0, false); // its level is read; the Dummy driver is heard nowhere
            Engine.MaxFps = 60;
            using var refs = JsonDocument.Parse(File.ReadAllText(Path.Combine(Need("KATAMARI_AUDIO"), "host_manifest.json")));
            string locator = refs.RootElement.GetProperty("clips").EnumerateObject().Where(c => c.Name.StartsWith("b22_tyutorial3:", StringComparison.Ordinal))
                .Select(c => c.Value.GetProperty("file").GetString()).Single();
            var holdup = new AudioStreamPlayer { Name = "Holdup", Stream = HoldupStream(), ProcessMode = ProcessModeEnum.Always };
            Engine.Singleton.SetMeta("holdup", 0);
            AddChild(holdup); holdup.Play();
            await Wait(.3);
            await Voices(data, locator);
            await Films(Path.Combine(data, "StreamingAssets", "Movies"));
            holdup.Free();
            if (failed.Count > 0) throw new Exception($"{failed.Count} of {checks} checks failed: {string.Join("; ", failed)}");
            GD.Print($"SOUND_LOSS_CONTRACT_PASS {checks}");
            GetTree().Quit(0);
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally { U.AudioSource.backend = null; }
    }
}
