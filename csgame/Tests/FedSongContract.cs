using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Godot;
using KatamariReroll.Host;
using KatamariReroll.Import;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// A desktop's long songs, decoded from REROLL's bank while they play (Host/SongFeed.cs), against the same song
/// decoded whole and against Godot's own Ogg stream of it. KATAMARI_DATA (REROLL), KATAMARI_AUDIO (the import's
/// sound manifest). Headless, Dummy audio.
public partial class FedSongContract : Node
{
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

    static bool Same(Vector2[] got, FsbVorbis.Pcm whole, long from)
    {
        for (int i = 0; i < got.Length; i++)
        {
            long at = (from + i) % whole.Frames * whole.Channels;
            if (FsbVorbis.ToPcm16(got[i].X) != whole.Samples[at] || FsbVorbis.ToPcm16(got[i].Y) != whole.Samples[at + whole.Channels - 1]) return false;
        }
        return true;
    }

    public override async void _Ready()
    {
        try
        {
            string Need(string name) => System.Environment.GetEnvironmentVariable(name) ?? throw new Exception($"{name} is required");
            string data = Need("KATAMARI_DATA");
            U.Application.DataRoot = data;
            using var refs = JsonDocument.Parse(File.ReadAllText(Path.Combine(Need("KATAMARI_AUDIO"), "host_manifest.json")));
            var songs = refs.RootElement.GetProperty("clips").EnumerateObject().Select(c => (c.Name, Locator: c.Value.GetProperty("file").GetString()))
                .Where(c => RerollAudio.IsLocator(c.Locator) && RerollAudio.WavBytes(c.Locator) >= NativeAudioBackend.BackgroundLoadBytes).ToArray();
            Check(songs.Length > 10, $"REROLL has {songs.Length} long songs");
            foreach (var (name, each) in songs)
            {
                var opened = RerollAudio.OpenSong(data, each);
                Check(opened.Channels is 1 or 2 && FsbVorbis.WavHeader(1, 1, 0).Length + 2L * opened.Channels * opened.Frames == RerollAudio.WavBytes(each), $"{name} has the frames of the import");
            }

            string locator = songs.Single(c => c.Name.StartsWith("b22_tyutorial3:", StringComparison.Ordinal)).Locator;
            var packed = Bank(data, locator);
            UnitySideReader.For(data).ForgetBlocks();
            Check(packed.AsSpan().SequenceEqual(Bank(data, locator)), "A bundle's unpacked blocks let go, it reads the same");
            Handles(data, locator);
            Blocks(Path.Combine(data, "StreamingAssets", "StandaloneWindows"));
            var whole = FsbVorbis.Decode(packed, RerollAudio.SetupHeaders(data));
            var song = RerollAudio.OpenSong(data, locator);
            var pcm = new float[5000 * song.Channels];
            foreach (long from in new[] { 0, 1, 127, 128, 577, 1000, 1500, 2048, 3000, 44100, 1234567, song.Frames / 2, song.Frames - 6000L, song.Frames - 1L })
            {
                var decoder = song.Decode(from);
                long at = from;
                for (int i = 0; i < 4; i++)
                {
                    var got = SongFeed.Next(song, true, ref decoder, pcm, new Vector2[5000]);
                    Check(got.Length == 5000 && Same(got, whole, at), $"From frame {from}, block {i} is the song's, round its end too");
                    at += got.Length;
                }
            }
            var last = song.Decode(song.Frames - 6000);
            int left = 0;
            for (int i = 0; i < 3; i++) left += SongFeed.Next(song, false, ref last, pcm, new Vector2[5000]).Length;
            Check(left == 6000, "A song that does not loop ends at its last frame");

            // Godot mixes the same sound from it as from its own Ogg stream.
            using (var ogg = RerollAudio.ReadOgg(data, locator, bytes => AudioStreamOggVorbis.LoadFromBuffer(bytes)))
            {
                AudioStreamPlayback theirs = ogg.InstantiatePlayback();
                using var generator = SongFeed.Stream(song);
                Check(generator.MixRate == whole.Rate, "At the song's own rate");
                var ours = (AudioStreamGeneratorPlayback)generator.InstantiatePlayback();
                theirs.Start(0); ours.Start(0);
                Check(ours.GetFramesAvailable() > 4 * whole.Rate, "More than four seconds ahead");
                var decoder = song.Decode();
                ours.PushBuffer(SongFeed.Next(song, true, ref decoder, new float[100000 * song.Channels], new Vector2[100000]));
                var a = theirs.MixAudio(1, 90000); var b = ours.MixAudio(1, 90000);
                // Its first 128 frames were asked for before anything was there.
                float apart = 0, loud = 0;
                for (int i = 200; i < 90000; i++) { apart = Math.Max(apart, (b[i] - a[i - 128]).Length()); loud = Math.Max(loud, a[i].Length()); }
                Check(loud > .05f && apart < .001f, $"The same samples as Godot's own decoder: {apart} apart, {loud} loud");
            }

            await Away(data, locator, whole);

            NativeAudioBackend backend;
            NativeAudioBackend Open() { U.AudioSource.backend = backend = new NativeAudioBackend(this); return backend; }
            U.AudioClip Clip() => new() { name = "fed", importedPath = locator, samples = song.Frames, channels = song.Channels, frequency = song.Rate, length = (float)song.Frames / song.Rate };
            using var watch = new DisposeWatch();
            backend = Open();
            var music = new U.GameObject("music").AddComponent<U.AudioSource>();
            music.clip = Clip(); music.loop = true; music.Play();
            Check(music.isPlaying, "It counts as playing at once");
            await Until(backend, () => music.time > .1f, "It plays");
            Check(music.clip.godotStream is AudioStreamGenerator, "Not held in memory");
            music.time = music.clip.length - .3f;
            Check(Math.Abs(music.time - (music.clip.length - .3f)) < .01f && music.isPlaying, "A jump shows at once");
            await Until(backend, () => music.time < 5, "It goes round at its end");
            Check(music.isPlaying, "It plays on after its end");
            music.time = 20;
            await Until(backend, () => music.time > 20, "Jump inside the song");
            async Task Wait(double seconds) { var end = DateTime.UtcNow.AddSeconds(seconds); await Until(backend, () => DateTime.UtcNow > end, "Wait"); }
            music.Pause(); await Wait(.3);
            float held = music.time; await Wait(.5);
            Check(!music.isPlaying && music.time == held, "Pause holds it");
            music.UnPause(); await Until(backend, () => music.time > held, "It goes on from there");
            Check(music.time < held + 1, "Without a jump");
            music.Stop(); music.Play(); // Retry
            Check(music.isPlaying && backend.PendingDecodes == 0 && music.time < 1, "Played again, it is at its start");
            var asked = System.Diagnostics.Stopwatch.StartNew();
            await Until(backend, () => music.time > 0, "It starts again");
            GD.Print($"[song] again after {asked.ElapsedMilliseconds} ms");
            backend.Preview(music, music.clip, 10, 1);
            await Until(backend, () => backend.PreviewPlayer is { Playing: true } p && p.GetPlaybackPosition() > 0, "The volume preview plays it");
            await Until(backend, () => backend.PreviewPlayer == null, "And stops");
            // Settings: the Sound Effects slider moves before the Music slider's example is decoded far enough to start.
            var click = new U.AudioClip { name = "click", godotStream = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 44100, Data = new byte[44100] }, samples = 22050, channels = 1, frequency = 44100, length = .5f };
            int thrown = 0;
            void Thrown(object _, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e) { if (e.Exception is InvalidCastException) thrown++; }
            AppDomain.CurrentDomain.FirstChanceException += Thrown;
            backend.Preview(music, music.clip, 10, 1);
            backend.Preview(music, click, 0, 1);
            await Wait(.4);
            AppDomain.CurrentDomain.FirstChanceException -= Thrown;
            Check(thrown == 0 && backend.PreviewPlayer is { } clicks && clicks.Stream == click.godotStream, $"The song that was on its way leaves the click alone ({thrown} exceptions)");
            backend.Preview(music, music.clip, 10, 1);
            await Until(backend, () => backend.PreviewPlayer is { Playing: true, Stream: AudioStreamGenerator } p && p.GetPlaybackPosition() > 0, "Back on the Music slider the song plays");
            await Until(backend, () => backend.PreviewPlayer == null, "And stops again");
            music.time = music.clip.length - 1; await Wait(.2);
            music.loop = false;
            await Until(backend, () => !music.isPlaying, "No longer looping, it ends");
            Check(music.time == 0, "And is at its start again");
            music.loop = true; music.Play(); await Until(backend, () => music.time > .5f, "It plays again");
            backend.Dispose();
            Check(!music.isPlaying, "Closing ends its feeds");
            Open(); music.clip = Clip(); music.Play(); backend.Dispose();
            Check(backend.PendingDecodes == 0 && !music.isPlaying, "Closing waits for the load");
            var shared = DisposeWatch.Elsewhere.Where(name => name == nameof(AudioStreamGeneratorPlayback)).ToArray();
            Check(shared.Length == 0, $"A feed's thread disposed {shared.Length} playbacks that Godot's mixer may still hold");
            GD.Print($"FED_SONG_CONTRACT_PASS {checks}");
            GetTree().Quit(0);
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally { U.AudioSource.backend = null; }
    }

    // REROLL's drive is away while a song plays.
    async Task Away(string data, string locator, FsbVorbis.Pcm whole)
    {
        var parts = locator[RerollAudio.Scheme.Length..].Split('|');
        bool away = false, once = false;
        int failed = 0;
        var song = FsbVorbis.Song.Open((offset, to) =>
        {
            if (System.Threading.Volatile.Read(ref once)) { once = false; throw new IOException("away once"); }
            if (System.Threading.Volatile.Read(ref away)) { System.Threading.Interlocked.Increment(ref failed); throw new IOException("away"); }
            UnitySideReader.For(data).ReadResource(parts[0], parts[1], long.Parse(parts[2]) + offset, to);
        }, int.Parse(parts[3]), RerollAudio.SetupHeaders(data));
        async Task Until(Func<bool> done, string label, double seconds = 20)
        {
            var limit = DateTime.UtcNow.AddSeconds(seconds);
            while (!done()) { if (DateTime.UtcNow > limit) throw new TimeoutException(label); await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }
            checks++;
        }
        foreach (bool loops in new[] { true, false })
        {
            const int blocks = 150;
            long start = song.Frames - (loops ? 60 : 140) * 8000L - 1234, at = start;
            var frames = new SongFeed.Frames(song, loops, start);
            bool same = true;
            int lost = 0;
            for (int i = 0; same && i < blocks; i++)
            {
                System.Threading.Volatile.Write(ref once, i % 5 == 0); // the next piece of the file
                Vector2[] got;
                while (true) try { got = frames.Next(new Vector2[8000]); break; } catch (IOException) { lost++; }
                same = got.Length == (loops ? 8000 : Math.Clamp(song.Frames - at, 0, 8000)) && Same(got, whole, at);
                at += got.Length;
            }
            once = false;
            Check(same && lost > 2 && at == (loops ? start + blocks * 8000 : song.Frames), $"Frame for frame the same song although {lost} reads failed (loops {loops}, from {start} to {at}, same {same})");
        }

        using var stream = SongFeed.Stream(song);
        var player = new AudioStreamPlayer { Stream = stream };
        AddChild(player);
        var feed = new SongFeed(song, 0, true, null);
        await Until(() => feed.Ready, "The song is ready");
        player.Play(); feed.Attach(player);
        away = true;
        await Until(() => failed > 0, "Its next piece is not there");
        await Until(() => player.GetPlaybackPosition() > 1, "It plays what it has");
        Check(!feed.Gone, "The song waits for REROLL's drive");
        Check(failed < 10, $"and doesn't ask all the time ({failed} reads)");
        away = false;
        int before = failed;
        await Until(() => player.GetPlaybackPosition() > 9, "It plays on after the drive is back");
        Check(!feed.Gone && failed == before && ((AudioStreamGeneratorPlayback)player.GetStreamPlayback()).GetSkips() <= 1, "without a gap, as its buffer outlasted that");
        away = true;
        await Until(() => failed > before, "It is away again");
        var stopping = System.Diagnostics.Stopwatch.StartNew();
        feed.Stop(); feed.Join();
        Check(stopping.ElapsedMilliseconds < 500, $"Stopped meanwhile, it ends at once ({stopping.ElapsedMilliseconds} ms)");

        // It is away for longer than the six seconds, from before the song starts, and the song ends once.
        failed = 0;
        long from = song.Frames - 8L * song.Rate;
        player.Stop();
        feed = new SongFeed(song, (float)from / song.Rate, false, null);
        await Until(() => feed.Ready, "A song starts although it can't be read");
        player.Play(); feed.Attach(player);
        async Task Plays(double to) => await Until(() => { double at = player.GetPlaybackPosition(); if (feed.Behind) feed.Heard(at); return at > to; }, $"It counts on in silence to {to}");
        await Plays(3);
        Check(feed.Behind && !feed.Over(player.GetPlaybackPosition()) && failed is > 1 and < 8, $"and waits meanwhile ({failed} reads)");
        away = false;
        await Plays(5);
        var sounds = (AudioStreamGeneratorPlayback)player.GetStreamPlayback();
        int silent = sounds.GetSkips();
        await Plays(7.5);
        Check(sounds.GetSkips() == silent && !feed.Over(player.GetPlaybackPosition()), "It sounds on");
        await Until(() => feed.Gone, "Its last frame is given");
        Check(!feed.Over(7.9) && feed.Over(8.1), "and it is over at the time the song ends");
        feed.Stop(); feed.Join();
        player.QueueFree();
    }

    // Readers at once open a handle each, and none keeps what it unpacked.
    void Handles(string data, string locator)
    {
        var reader = UnitySideReader.For(data);
        string group = locator[RerollAudio.Scheme.Length..].Split('|')[0];
        using (var together = new System.Threading.Barrier(4))
        {
            var threads = Enumerable.Range(0, 4).Select(_ => new System.Threading.Thread(() => { for (int i = 0; i < 20; i++) { together.SignalAndWait(); Bank(data, locator); } })).ToArray();
            foreach (var thread in threads) thread.Start();
            foreach (var thread in threads) thread.Join();
        }
        var before = reader.Handles(group);
        reader.ForgetBlocks();
        var after = reader.Handles(group);
        Check(before.Idle > 1 && before.Holding == before.Idle, $"{before.Holding} of {before.Idle} handles hold blocks");
        Check(after.Idle == before.Idle && after.Holding == 0, $"{after.Holding} of {after.Idle} handles still hold blocks");
        GD.Print($"[fed-song] {before.Idle} handles let go");
    }

    // Every bundle's data reads as AssetsTools' own stream reads it, in one go and here and there.
    void Blocks(string folder)
    {
        int bundles = 0;
        var random = new Random(1);
        foreach (var path in Directory.EnumerateFiles(folder))
        {
            using (var head = File.OpenRead(path)) if (head.ReadByte() != 'U' || head.ReadByte() != 'n') continue;
            var manager = new AssetsManager();
            var bundle = manager.LoadBundleFile(path, false).file;
            if (bundle.DataReader.BaseStream is LZ4BlockStream theirs)
            {
                bundles++;
                using var ours = new BundleBlocks(File.OpenRead(path), theirs.BaseOffset, bundle.BlockAndDirInfo.BlockInfos);
                byte[] a = new byte[1 << 20], b = new byte[1 << 20];
                bool same = ours.Length == theirs.Length;
                for (int i = 0; same && i < ours.Length / a.Length + 30; i++)
                {
                    long at = (long)i * a.Length;
                    if (at >= ours.Length) at = random.NextInt64(ours.Length);
                    int size = (int)Math.Min(at == (long)i * a.Length ? a.Length : random.Next(1, 200_000), ours.Length - at);
                    theirs.Position = ours.Position = at;
                    if (i % 10 == 5) ours.Forget();
                    int read = theirs.Read(a, 0, size);
                    same = read == size && ours.Read(b, 0, size) == size && a.AsSpan(0, size).SequenceEqual(b.AsSpan(0, size)) && ours.Position == at + size;
                }
                if (!same) Check(false, $"{Path.GetFileName(path)} is unpacked differently");
            }
            manager.UnloadAll();
        }
        Check(bundles > 20, $"{bundles} LZ4 bundles read as AssetsTools reads them");
        GD.Print($"[fed-song] {bundles} bundles unpacked the same");
        bool threw = false;
        try { BundleBlocks.Unpack(new byte[] { 0x10, 1, 9, 0, 0 }, new byte[8]); } catch (InvalidDataException) { threw = true; }
        Check(threw, "A damaged block is not read");
    }

    static byte[] Bank(string data, string locator)
    {
        var parts = locator[RerollAudio.Scheme.Length..].Split('|');
        return UnitySideReader.For(data).ReadResource(parts[0], parts[1], long.Parse(parts[2]), long.Parse(parts[3]));
    }
}
