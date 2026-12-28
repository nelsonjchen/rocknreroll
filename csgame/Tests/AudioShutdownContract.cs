using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Exercise the decoder/engine lifetime boundary without a mission or retail data.
public partial class AudioShutdownContract : Node
{
    public override void _Ready()
    {
        string path = Path.Combine(Path.GetTempPath(), $"katamari-audio-shutdown-{Guid.NewGuid():N}.wav");
        int checks = 0;
        static bool Near(float a, float b) => Math.Abs(a - b) < 1;
        void Check(bool ok, string label) { checks++; if (!ok) throw new Exception(label); }
        try
        {
            Check(DisplayServer.GetName() == "headless" && AudioServer.GetDriverName() == "Dummy", "Use headless Dummy audio");
            AudioServer.SetBusMute(0, true);
            const int bytes = 16 * 1024 * 1024;
            using (var file = File.Create(path))
            using (var wav = new BinaryWriter(file))
            {
                wav.Write("RIFF"u8); wav.Write(bytes + 36); wav.Write("WAVEfmt "u8);
                wav.Write(16); wav.Write((short)1); wav.Write((short)1);
                wav.Write(8000); wav.Write(16000); wav.Write((short)2); wav.Write((short)16);
                wav.Write("data"u8); wav.Write(bytes); file.SetLength(bytes + 44L);
            }

            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            using var finished = new ManualResetEventSlim();
            using var disposing = new ManualResetEventSlim();
            AudioStreamWav decoded = null;
            var backend = new NativeAudioBackend(this, filename =>
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Decoder release");
                try { return decoded = AudioStreamWav.LoadFromFile(filename); }
                finally { finished.Set(); }
            });
            var clip = new U.AudioClip { name = "shutdown bank", importedPath = path };
            Check(backend.Load(clip) == null, "Large bank loads asynchronously");
            Check(entered.Wait(TimeSpan.FromSeconds(10)), "Decoder entered before shutdown");
            var shutdown = Task.Run(() => { disposing.Set(); backend.Dispose(); });
            bool returnedBeforeDecoder;
            try
            {
                Check(disposing.Wait(TimeSpan.FromSeconds(10)), "Shutdown entered");
                returnedBeforeDecoder = shutdown.Wait(100);
            }
            finally { release.Set(); }
            Check(finished.Wait(TimeSpan.FromSeconds(10)), "Decoder completed under live engine services");
            Check(shutdown.Wait(TimeSpan.FromSeconds(10)), "Shutdown completes after decoder release");
            Check(!returnedBeforeDecoder, "Shutdown cannot return while a decoder can still call Godot");
            Check(decoded != null && !GodotObject.IsInstanceValid(decoded), "Unpublished decoded resource is disposed before shutdown returns");
            Check(backend.Load(clip) == null, "Retired backend cannot start another decoder");
            backend.Dispose();

            // Every outstanding task must be drained, even when another failed.
            int completions = 0;
            var failing = new NativeAudioBackend(this, _ =>
            {
                Interlocked.Increment(ref completions);
                throw new IOException("intentional decoder failure");
            });
            for (int i = 0; i < 3; i++) failing.Load(new U.AudioClip { importedPath = path });
            failing.Dispose();
            Check(completions == 3, "Faulted decoder does not leave other tasks running");
            failing.Dispose();

            // A bank whose voice is stopped before its background decode ends
            // (a skipped scene's music) is taken by the next Tick, not held in
            // the pending set until that clip is requested again.
            var source = new U.GameObject("abandoned decode").AddComponent<U.AudioSource>();
            using var abandonRelease = new ManualResetEventSlim();
            int abandonDecodes = 0;
            var abandon = new NativeAudioBackend(this, filename =>
            {
                Interlocked.Increment(ref abandonDecodes);
                abandonRelease.Wait(TimeSpan.FromSeconds(10));
                return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 8000, Data = new byte[64] };
            });
            var bank = new U.AudioClip { name = "abandoned bank", importedPath = path };
            source.clip = bank;
            abandon.Play(source, 0);
            Check(abandon.IsPlaying(source), "Voice waits on its background decode");
            Check(abandon.PendingDecodes == 1, "Bank decodes in the background");
            abandon.Stop(source);
            abandon.Tick(0);
            Check(abandon.PendingDecodes == 1, "An unfinished decode is kept for shutdown to join");
            abandonRelease.Set();
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (abandon.PendingDecodes > 0 && DateTime.UtcNow < deadline) { Thread.Sleep(5); abandon.Tick(0); }
            Check(abandon.PendingDecodes == 0, "Stopped voice's finished decode is not held as pending");
            Check(bank.godotStream != null, "Finished orphan decode joins the bounded resident banks");
            abandon.Play(source, 0);
            Check(abandonDecodes == 1 && abandon.PendingDecodes == 0, "Replaying the bank reuses the adopted decode");
            abandon.Stop(source);
            abandon.Dispose();

            // A failed background decode is logged once, marks the clip
            // missing and is not restarted for every waiting voice.
            int failedDecodes = 0;
            var failedBank = new NativeAudioBackend(this, _ => { Interlocked.Increment(ref failedDecodes); throw new IOException("intentional bank failure"); });
            var failedClip = new U.AudioClip { name = "failed bank", importedPath = path };
            source.clip = failedClip;
            failedBank.Play(source, 0);
            deadline = DateTime.UtcNow.AddSeconds(10);
            while (failedBank.PendingDecodes > 0 && DateTime.UtcNow < deadline) { Thread.Sleep(5); failedBank.Tick(0); }
            Check(!failedBank.IsPlaying(source), "Voice of a failed bank ends");
            failedBank.Play(source, 0); failedBank.Tick(0);
            Check(failedDecodes == 1 && failedBank.PendingDecodes == 0 && !failedBank.IsPlaying(source), "Failed bank is not decoded again");
            failedBank.Dispose();

            // An older import has the song as a WAV too: a bank that cannot be read plays that.
            string bankOfRerolls = Import.RerollAudio.Locator("gone", "gone", 0, 1, NativeAudioBackend.BackgroundLoadBytes);
            foreach (bool throws in new[] { true, false })
            {
                var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
                var older = new NativeAudioBackend(this, file =>
                {
                    asked.Enqueue(file);
                    if (file == path) return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 8000, Data = new byte[64000] };
                    return throws ? throw new IOException("intentional cut bank") : null;
                });
                source.clip = new U.AudioClip { name = "cut bank", importedPath = bankOfRerolls, importedWav = path };
                older.Play(source, 0);
                deadline = DateTime.UtcNow.AddSeconds(10);
                while (older.PendingDecodes > 0 && DateTime.UtcNow < deadline) { Thread.Sleep(5); older.Tick(0); }
                Check(older.IsPlaying(source) && asked.Count == 2, $"The WAV plays when its bank cannot be read (throws {throws})");
                older.Stop(source); older.Dispose();
            }

            // A synchronous decode failure (moved or unreadable REROLL folder)
            // is contained: Play does not throw into game scripts, the clip
            // stays silent and is not decoded again on every play.
            string small = Path.Combine(Path.GetTempPath(), $"katamari-audio-small-{Guid.NewGuid():N}.wav");
            File.WriteAllBytes(small, new byte[64]);
            try
            {
                int syncDecodes = 0;
                var broken = new NativeAudioBackend(this, _ => { syncDecodes++; throw new DirectoryNotFoundException("intentional moved folder"); });
                var brokenClip = new U.AudioClip { name = "moved clip", importedPath = small };
                source.clip = brokenClip;
                bool threw = false;
                try { broken.Play(source, 0); broken.Play(source, 0, brokenClip); broken.Play(source, 0); }
                catch (Exception) { threw = true; }
                Check(!threw, "Synchronous decode failure does not throw out of Play");
                Check(!broken.IsPlaying(source), "Failed clip plays silence");
                Check(syncDecodes == 1, "Failed clip is marked missing, not decoded on every play");
                int nullDecodes = 0;
                var nullDecoder = new NativeAudioBackend(this, _ => { nullDecodes++; return null; });
                source.clip = new U.AudioClip { name = "null clip", importedPath = small };
                nullDecoder.Play(source, 0); nullDecoder.Play(source, 0);
                Check(nullDecodes == 1 && !nullDecoder.IsPlaying(source), "A decoder returning no stream counts as a failure");
                broken.Dispose(); nullDecoder.Dispose();
            }
            finally { File.Delete(small); }

            // REROLL's drive is away for a moment: what was first asked for then sounds once it is back, and a
            // looping song comes back by itself. A sound that is damaged is not decoded again.
            File.WriteAllBytes(small, new byte[64]);
            try
            {
                bool away = true, damaged = false;
                int asked = 0;
                var drive = new NativeAudioBackend(this, _ =>
                {
                    Interlocked.Increment(ref asked);
                    if (damaged) throw new InvalidDataException("intentional damage");
                    return away ? throw new DirectoryNotFoundException("intentional drive away")
                        : new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 8000, Data = new byte[8000 * 2 * 20] };
                });
                U.AudioSource Source(string name, string file, bool loop)
                {
                    var made = new U.GameObject(name).AddComponent<U.AudioSource>();
                    (made.clip, made.loop) = (new U.AudioClip { name = name, importedPath = file }, loop);
                    return made;
                }
                void Settle() { for (int i = 0; i < 20; i++) { drive.Tick(0); Thread.Sleep(2); } }
                U.AudioSource voice = Source("away voice", small, false), other = Source("another voice", small, false), song = Source("away song", path, true), jingle = Source("away jingle", path, false);
                drive.Play(voice, 0); drive.Play(other, 0); drive.Play(song, 0); drive.Play(jingle, 0);
                Settle();
                Check(!drive.IsPlaying(voice) && !drive.IsPlaying(jingle), "What can't be read is silent");
                bool waits = drive.IsPlaying(song);
                int before = asked;
                drive.Play(voice, 0); drive.Play(other, 0); Settle();
                Check(asked == before && before <= 4, $"and nothing is asked for in every frame ({before} and {asked} reads)");
                Thread.Sleep(1100);
                away = false;
                Settle();
                Check(!drive.IsPlaying(jingle), "A short one is not played late");
                drive.Play(voice, 0); drive.Play(jingle, 0); Settle();
                Check(drive.IsPlaying(voice), "A sound sounds again once REROLL's drive is back");
                Check(drive.IsPlaying(jingle) && jingle.clip.godotStream != null, "so does a long one");
                Check(waits, "A song that loops waits for its file");
                Check(drive.IsPlaying(song) && song.clip.godotStream != null, "and the song plays without being asked for again");
                // The credits' song plays once, is minutes long, and is asked for once.
                away = true;
                U.AudioSource credits = Source("away credits", path, false), over = Source("away credits, over", path, false);
                (credits.clip.length, over.clip.length) = (90, 90);
                drive.Play(credits, 0); Settle();
                Check(drive.IsPlaying(credits), "A song of minutes that plays once waits for its file");
                drive.Tick(5); Thread.Sleep(1100); away = false; Settle();
                Check(drive.IsPlaying(credits) && credits.clip.godotStream != null && Near(drive.Position(credits), 5), $"and goes on from where it would be ({drive.Position(credits):0.0} s)");
                away = true; Thread.Sleep(1100);
                drive.Play(over, 0); Settle();
                bool held = drive.IsPlaying(over);
                drive.Tick(91); Settle();
                Check(held && !drive.IsPlaying(over), "but not after its end");
                damaged = true; before = asked;
                var broken = Source("damaged voice", small, false);
                drive.Play(broken, 0); Thread.Sleep(1100); drive.Play(broken, 0);
                Check(asked == before + 1 && !drive.IsPlaying(broken), "A damaged one is decoded once and stays silent");
                drive.Dispose();
            }
            finally { File.Delete(small); }

            // Rules from spec/audio.qnt, each failing on the code before it.
            AudioStreamWav Long() => new() { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 8000, Data = new byte[8000 * 2 * 20] };
            void Drain(NativeAudioBackend b)
            {
                var until = DateTime.UtcNow.AddSeconds(10);
                while (b.PendingDecodes > 0 && DateTime.UtcNow < until) { Thread.Sleep(2); b.Tick(0); }
                Check(b.PendingDecodes == 0, "Background decodes finish");
            }
            AudioStreamPlayer PlayerOf(Node voices) => voices.GetChildCount() > 0 ? voices.GetChild<AudioStreamPlayer>(voices.GetChildCount() - 1) : null;
            File.WriteAllBytes(small, new byte[64]);
            try
            {
                // pausedStaysPaused: a paused voice whose source's loop flag
                // changes swaps to the other shared stream still paused, and
                // UnPause resumes it (it used to be left with no playback).
                var swapHost = new Node(); AddChild(swapHost);
                var swap = new NativeAudioBackend(swapHost, _ => Long());
                var swapSource = new U.GameObject("paused swap").AddComponent<U.AudioSource>();
                swapSource.clip = new U.AudioClip { name = "swap clip", importedPath = small };
                swap.Play(swapSource, 0); swap.Tick(0);
                var swapPlayer = PlayerOf(swapHost);
                Check(swapPlayer != null && swapPlayer.Playing, "Swap voice plays");
                swap.Pause(swapSource, true);
                swapSource.loop = true; swap.Tick(0);
                Check(swapPlayer.HasStreamPlayback() && swapPlayer.StreamPaused && !swapPlayer.Playing, "A paused voice stays paused across a loop swap");
                swap.Pause(swapSource, false); swap.Tick(0);
                Check(swapPlayer.Playing && swap.IsPlaying(swapSource), "The swapped voice resumes on UnPause");
                swap.Stop(swapSource);

                // A paused voice still waiting on its delay does not start
                // when the swap resets the written pause.
                swapSource.loop = false;
                swap.Play(swapSource, .5); swap.Pause(swapSource, true);
                var waitingPlayer = PlayerOf(swapHost);
                swapSource.loop = true; swap.Tick(1);
                Check(!waitingPlayer.HasStreamPlayback(), "A paused delayed voice does not start on a loop swap");
                swap.Pause(swapSource, false); swap.Tick(1);
                Check(waitingPlayer.Playing, "It starts once unpaused");
                swap.Dispose();

                // delayKept: a delayed voice waiting on its bank counts its
                // delay once a frame, and not while paused.
                var delayHost = new Node(); AddChild(delayHost);
                using var delayRelease = new ManualResetEventSlim();
                using var delayDone = new ManualResetEventSlim();
                var delayed = new NativeAudioBackend(delayHost, _ => { delayRelease.Wait(TimeSpan.FromSeconds(10)); try { return Long(); } finally { delayDone.Set(); } });
                var delaySource = new U.GameObject("delayed bank").AddComponent<U.AudioSource>();
                delaySource.clip = new U.AudioClip { name = "delayed bank", importedPath = path };
                delayed.Play(delaySource, .5);
                delayed.Tick(.2);
                delayRelease.Set(); Check(delayDone.Wait(TimeSpan.FromSeconds(10)), "Delayed bank decoded");
                Thread.Sleep(20); delayed.Tick(.2);
                var delayPlayer = PlayerOf(delayHost);
                Check(delayPlayer.Stream != null && !delayPlayer.HasStreamPlayback(), "The frame a bank arrives counts the delay once (.5 - .2 - .2 left)");
                delayed.Tick(.15);
                Check(delayPlayer.HasStreamPlayback(), "The delayed voice starts once its delay has passed");
                delayed.Stop(delaySource); delayed.Dispose();

                using var pausedRelease = new ManualResetEventSlim();
                var pausedHost = new Node(); AddChild(pausedHost);
                var pausedDelay = new NativeAudioBackend(pausedHost, _ => { pausedRelease.Wait(TimeSpan.FromSeconds(10)); return Long(); });
                var pausedSource = new U.GameObject("paused delayed bank").AddComponent<U.AudioSource>();
                pausedSource.clip = new U.AudioClip { name = "paused delayed bank", importedPath = path };
                pausedDelay.Play(pausedSource, .5);
                pausedDelay.Pause(pausedSource, true);
                pausedDelay.Tick(1); pausedDelay.Tick(1);
                pausedRelease.Set(); Drain(pausedDelay);
                pausedDelay.Pause(pausedSource, false); pausedDelay.Tick(.1);
                Check(!PlayerOf(pausedHost).HasStreamPlayback(), "A paused voice's delay does not run out while its bank loads");
                pausedDelay.Stop(pausedSource); pausedDelay.Dispose();

                // bankBound: idle banks go beyond the limit even when an
                // older one is busy, and once its voice ends.
                int bankDecodes = 0;
                var banked = new NativeAudioBackend(this, _ => { Interlocked.Increment(ref bankDecodes); return Long(); });
                var bgm = new U.GameObject("long BGM").AddComponent<U.AudioSource>();
                var bankClips = new U.AudioClip[5];
                for (int i = 0; i < bankClips.Length; i++) bankClips[i] = new U.AudioClip { name = $"bank {i}", importedPath = path };
                bgm.clip = bankClips[0]; banked.Play(bgm, 0); Drain(banked); banked.Tick(0);
                Check(banked.IsPlaying(bgm) && bankClips[0].godotStream != null, "Busy bank resident");
                for (int i = 1; i < bankClips.Length; i++) { banked.Load(bankClips[i]); Drain(banked); }
                Check(banked.ResidentBankCount == 4 && bankClips[1].godotStream == null && bankClips[0].godotStream != null,
                    $"An older busy bank does not keep an idle one beyond the limit ({banked.ResidentBankCount} resident)");
                banked.Stop(bgm); banked.Tick(0);
                Check(banked.ResidentBankCount <= 4, "Banks are trimmed to the limit once the busy one's voice ends");
                var crowd = new NativeAudioBackend(this, _ => Long());
                var crowdSources = new U.AudioSource[5];
                for (int i = 0; i < crowdSources.Length; i++)
                {
                    crowdSources[i] = new U.GameObject($"crowd {i}").AddComponent<U.AudioSource>();
                    crowdSources[i].clip = new U.AudioClip { name = $"crowd bank {i}", importedPath = path };
                    crowd.Play(crowdSources[i], 0); Drain(crowd);
                }
                crowd.Tick(0);
                Check(crowd.ResidentBankCount == 5, "Five playing banks stay resident");
                foreach (var crowdSource in crowdSources) crowd.Stop(crowdSource);
                crowd.Tick(0);
                Check(crowd.ResidentBankCount == 4, $"The next Tick trims idle banks to the limit ({crowd.ResidentBankCount} resident)");
                crowd.Dispose();

                // oneCopy: UnloadAudioData then LoadAudioData (SoundData's
                // OnDisable and Awake) takes back the stream voices share
                // instead of decoding the bank again.
                bgm.clip = bankClips[4]; banked.Play(bgm, 0); banked.Tick(0); banked.Stop(bgm);
                int before = bankDecodes;
                var shared = bankClips[4].godotStream;
                bankClips[4].UnloadAudioData();
                banked.Load(bankClips[4]);
                Check(bankDecodes == before && banked.PendingDecodes == 0 && ReferenceEquals(bankClips[4].godotStream, shared), "Reloading an unloaded bank reuses its held stream");
                int smallDecodes = 0;
                var smallBackend = new NativeAudioBackend(this, _ => { smallDecodes++; return Long(); });
                var smallSource = new U.GameObject("small reload").AddComponent<U.AudioSource>();
                smallSource.clip = new U.AudioClip { name = "small reload", importedPath = small };
                smallBackend.Play(smallSource, 0); smallBackend.Stop(smallSource);
                smallSource.clip.UnloadAudioData(); smallBackend.Load(smallSource.clip);
                Check(smallDecodes == 1, "Reloading an unloaded clip reuses its held stream");
                banked.Dispose(); smallBackend.Dispose();
            }
            finally { File.Delete(small); }
            GD.Print($"AUDIO_SHUTDOWN_CONTRACT_PASS {checks} (shutdown joins, abandoned and failed decodes, spec/audio.qnt rules)");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
        finally { File.Delete(path); }
    }
}
