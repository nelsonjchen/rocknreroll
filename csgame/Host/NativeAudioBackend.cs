using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Native decoded-PCM playback for the recovered SoundController. Muting is
/// solely output gain: it never freezes the clock or fabricates completion.
public sealed class NativeAudioBackend : U.IAudioBackend, IDisposable
{
    sealed class Voice
    {
        public U.AudioSource Source;
        public AudioStreamPlayer Player;
        public double Delay;
        public bool Pending, Paused, OneShot, Loop;
        /// Its file could not be read when it was to start.
        public bool Late;
        public U.AudioClip Clip;
        public float Scale;
        /// Of a long song from REROLL's bank.
        public SongFeed Feed;
        /// Where such a song goes on, after a jump inside it.
        public float? Resume;
        /// What it has missed for want of a sound output since it started or was last moved.
        public SoundLoss Loss;
        // The values Configure last gave the player, so unchanged ones are not
        // written again every frame (each write is an engine call). Reset
        // wherever the player's stream or playback state changes.
        public float WrittenDb = float.NaN, WrittenPitch = float.NaN;
        public bool? WrittenPaused;
        public void SetPaused(bool paused)
        {
            if (WrittenPaused == paused) return;
            // Godot resumes every pausable player when the SceneTree unpauses (the
            // Settings panel closing); one the game paused must sit that out.
            // The mode goes first: changing it under a paused tree resumes too.
            if (paused) Player.ProcessMode = Node.ProcessModeEnum.Always;
            Player.StreamPaused = paused; WrittenPaused = paused;
            if (!paused) Player.ProcessMode = Node.ProcessModeEnum.Inherit;
        }
        public void Restarted() { WrittenPaused = null; }
    }
    // "Volume" + mixer group parameter, built once per group name.
    static readonly Dictionary<string, string> volumeParameters = new(StringComparer.Ordinal);
    static string VolumeParameter(string groupName)
    {
        if (volumeParameters.TryGetValue(groupName, out var parameter)) return parameter;
        var name = groupName switch { "VOICE" => "Voice", "MOVIE" => "Movie", _ => groupName };
        return volumeParameters[groupName] = "Volume" + name;
    }
    readonly Node host;
    readonly List<Voice> voices = new();
    readonly HashSet<U.AudioClip> missing = new();
    // Those whose file couldn't be read, as when REROLL's drive is away. Asked for again when they are to
    // sound, but none of them within a second of the last failure.
    readonly HashSet<U.AudioClip> away = new();
    long askAgain;
    // Imported music banks are hundreds of MB of PCM, and AudioStreamWav copies
    // its data on Duplicate. Share one stream per clip and loop mode (a second
    // copy only if a clip is ever played both ways) instead of one per voice.
    // A setup build's clips are Ogg Vorbis streams from REROLL's banks instead
    // (Import.RerollAudio), decoded as they play.
    readonly Dictionary<(U.AudioClip Clip, bool Loop), AudioStream> streams = new();
    readonly HashSet<U.AudioClip> baseAssigned = new();
    // The long songs of a desktop's REROLL are not read into memory: each voice has a feed that decodes
    // from the bank. What Godot plays, and `streams` holds, is then an empty AudioStreamGenerator.
    readonly System.Collections.Concurrent.ConcurrentDictionary<AudioStream, Import.FsbVorbis.Song> songs = new();
    readonly List<SongFeed> feeds = new();
    SongFeed Feed(AudioStream stream, float from, bool loop, Action whenReady = null)
    {
        if (stream == null || !songs.TryGetValue(stream, out var song)) return null;
        feeds.RemoveAll(f => f.Gone);
        var feed = new SongFeed(song, from, loop, whenReady);
        feeds.Add(feed);
        return feed;
    }
    AudioStream Stream(U.AudioClip clip, bool loop) => Stream(clip, loop, out _);
    AudioStream Stream(U.AudioClip clip, bool loop, out bool pending)
    {
        pending = false;
        if (streams.TryGetValue((clip, loop), out var cached)) { if (banks.Contains(clip)) TouchBank(clip); return cached; }
        if (Load(clip, out pending) is not { } original) return null;
        bool copy = !baseAssigned.Add(clip) && !songs.ContainsKey(original);
        if (Trace) GD.Print($"[audio] stream {clip.name} loop={loop} copy={copy} frame {Engine.GetProcessFrames()}");
        var stream = copy ? (AudioStream)original.Duplicate() : original;
        switch (stream)
        {
            case AudioStreamWav wav:
                wav.LoopMode = loop ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled;
                wav.LoopBegin = 0; wav.LoopEnd = (int)Math.Round(wav.GetLength() * wav.MixRate);
                break;
            case AudioStreamOggVorbis ogg:
                ogg.Loop = loop; ogg.LoopOffset = 0;
                break;
        }
        return streams[(clip, loop)] = stream;
    }
    readonly Func<string, AudioStream> decode;
    bool disposed;
    public NativeAudioBackend(Node host) : this(host, null) { }

    // Kept: each left-out options argument and name is otherwise one more object for the
    // finalizer thread (Render/EngineValues.cs). Read only, from the loading threads too.
    static readonly Godot.Collections.Dictionary defaultImport = new();
    static readonly StringName playerName = "OriginalAudio";

    /// A WAV file, a clip streamed from REROLL's bank (Import.RerollAudio), or that stream as a file (a phone's or headset's songs).
    AudioStream Load(string path) => Fed(path) ? Song(path) : Import.RerollAudio.IsLocator(path)
        ? Import.RerollAudio.ReadOgg(U.Application.DataRoot, path, ogg => AudioStreamOggVorbis.LoadFromBuffer(ogg))
        : IsOgg(path) ? AudioStreamOggVorbis.LoadFromFile(path) : AudioStreamWav.LoadFromFile(path, defaultImport);
    // A phone or headset plays its own Ogg files, and stays as it was.
    static bool Fed(string path) => !OperatingSystem.IsAndroid() && Import.RerollAudio.IsLocator(path) && Import.RerollAudio.WavBytes(path) >= BackgroundLoadBytes;
    AudioStream Song(string path)
    {
        var song = Import.RerollAudio.OpenSong(U.Application.DataRoot, path);
        var stream = SongFeed.Stream(song);
        songs[stream] = song;
        return stream;
    }
    static bool IsOgg(string path) => path.EndsWith(".ogg", StringComparison.Ordinal);

    static bool Available(string path) => Import.RerollAudio.IsLocator(path) || File.Exists(path);
    /// The clip's size as a WAV, in whichever form it is.
    static long Size(U.AudioClip clip) => Import.RerollAudio.IsLocator(clip.importedPath) ? Import.RerollAudio.WavBytes(clip.importedPath)
        : IsOgg(clip.importedPath) ? 2L * clip.samples * clip.channels : new FileInfo(clip.importedPath).Length;
    internal NativeAudioBackend(Node host, Func<string, AudioStream> decode)
    {
        this.host = host;
        this.decode = decode ?? Load;
    }
    internal static bool Trace;

    // Music banks take most of a second to read and copy; load those on a
    // worker so the frame never stalls. Their voices wait (still "playing" to
    // the game, like a delayed start) until the samples are ready.
    internal const long BackgroundLoadBytes = 16 << 20;
    readonly Dictionary<U.AudioClip, System.Threading.Tasks.Task<AudioStream>> loading = new();
    // Banks stay resident while recently used (hub, King, stage and result music
    // alternate); older idle ones are released so a session does not keep
    // every decoded bank (about 2.3 GB in total).
    const int ResidentBanks = 4;
    readonly List<U.AudioClip> banks = new();
    void TouchBank(U.AudioClip clip)
    {
        banks.Remove(clip); banks.Add(clip);
        TrimBanks(clip);
    }
    /// Releases the least recently used banks beyond ResidentBanks that no
    /// voice plays. A busy one (BGM playing since it was touched) is passed
    /// over, not counted against the limit, so the idle ones behind it go.
    void TrimBanks(U.AudioClip keep)
    {
        for (int i = 0; i < banks.Count && banks.Count > ResidentBanks; i++)
        {
            var old = banks[i];
            if (ReferenceEquals(old, keep) || voices.Exists(v => ReferenceEquals(v.Clip, old))) continue;
            banks.RemoveAt(i--);
            if (HeldStream(old) is { } held) songs.TryRemove(held, out _);
            streams.Remove((old, false)); streams.Remove((old, true)); baseAssigned.Remove(old);
            if (old) old.godotStream = null;
            if (Trace) GD.Print($"[audio] released bank {old?.name}");
        }
    }
    public AudioStream Load(U.AudioClip clip) => Load(clip, out _);
    AudioStream Load(U.AudioClip clip, out bool pending)
    {
        pending = false;
        if (disposed) return null;
        if (!clip) return null;
        if (clip.godotStream != null) return clip.godotStream;
        // UnloadAudioData (SoundData.OnDisable, a new BGM) drops the clip's
        // stream while the shared streams still hold its samples: take those
        // back rather than decoding and keeping a second copy.
        if (HeldStream(clip) is { } held) return clip.godotStream = held;
        if (loading.TryGetValue(clip, out var task))
        {
            if (!task.IsCompleted) { pending = true; return null; }
            return Adopt(clip, task);
        }
        // A clip that is not imported or is damaged stays silent for the
        // session: logged once, never retried on every play.
        if (missing.Contains(clip) || away.Contains(clip) && System.Environment.TickCount64 < askAgain) return null;
        if (clip.importedPath == null || !Available(clip.importedPath))
        {
            if (missing.Add(clip)) U.Debug.LogError($"Imported audio missing for {clip.name}; build the game data again.");
            return null;
        }
        try
        {
            if (Size(clip) >= BackgroundLoadBytes)
            {
                string path = clip.importedPath, wav = clip.importedWav;
                if (Trace) GD.Print($"[audio] background load {clip.name} frame {Engine.GetProcessFrames()}");
                var asked = System.Diagnostics.Stopwatch.StartNew();
                float length = clip.length;
                loading[clip] = System.Threading.Tasks.Task.Run(() =>
                {
                    double waited = asked.Elapsed.TotalMilliseconds;
                    var stream = wav == null ? Whole(path, length) : BankOrWav(path, wav, length);
                    if (Trace) GD.Print($"[audio] loaded {Path.GetFileName(path)} waited {waited:F0} ms, took {asked.Elapsed.TotalMilliseconds - waited:F0} ms, {stream?.GetType().Name}");
                    return stream;
                });
                pending = true; return null;
            }
            if ((clip.importedWav == null ? Whole(clip.importedPath, clip.length) : BankOrWav(clip.importedPath, clip.importedWav, clip.length)) is { } stream)
            {
                away.Remove(clip);
                return clip.godotStream = stream;
            }
            DecodeFailed(clip, null);
        }
        catch (Exception e) { DecodeFailed(clip, e); }
        return null;
    }
    /// The decoded file. Godot plays an Ogg file that was cut short as a shorter song: that one is refused.
    AudioStream Whole(string path, float length)
    {
        var stream = decode(path);
        if (stream == null || !IsOgg(path) || Math.Abs(stream.GetLength() - length) < .1) return stream;
        throw new InvalidDataException($"{stream.GetLength():F1} s of {length:F1} s");
    }
    /// REROLL's bank or its Ogg file, or the WAV of the same song when that cannot be read (a cut or
    /// updated file, a disk that went away).
    AudioStream BankOrWav(string bank, string wav, float length)
    {
        try { if (Whole(bank, length) is { } stream) return stream; }
        catch (Exception e) when (File.Exists(wav)) { GD.Print($"[audio] {bank}: {e.Message}; playing {wav}"); }
        return File.Exists(wav) ? decode(wav) : null;
    }
    AudioStream HeldStream(U.AudioClip clip) =>
        streams.TryGetValue((clip, false), out var held) || streams.TryGetValue((clip, true), out held) ? held : null;
    /// Takes a finished background decode: a bank joins the resident set
    /// (TouchBank bounds it), a failure marks the clip missing or away.
    AudioStream Adopt(U.AudioClip clip, System.Threading.Tasks.Task<AudioStream> task)
    {
        loading.Remove(clip);
        if (!task.IsCompletedSuccessfully || task.Result == null)
        {
            DecodeFailed(clip, task.Exception?.GetBaseException());
            return null;
        }
        away.Remove(clip);
        TouchBank(clip);
        return clip.godotStream = task.Result;
    }
    void DecodeFailed(U.AudioClip clip, Exception e)
    {
        if (Data.UnreadFiles.Unreadable(e))
        {
            askAgain = System.Environment.TickCount64 + 1000;
            if (away.Add(clip)) U.Debug.LogWarning($"Audio of {clip.name} ({clip.importedPath}) could not be read: {e.Message}");
            return;
        }
        if (missing.Add(clip)) U.Debug.LogError($"Audio decode failed for {clip.name} ({clip.importedPath}): {e?.Message ?? "no stream"}; it stays silent.");
    }
    internal int PendingDecodes => loading.Count;
    internal int ResidentBankCount => banks.Count;
    readonly List<U.AudioClip> finishedDecodes = new();
    /// Background decodes whose voices were stopped before they finished
    /// (a skipped scene's music) are taken as soon as they complete, so
    /// none is held outside the ResidentBanks limit.
    void AdoptFinishedDecodes()
    {
        if (loading.Count == 0) return;
        foreach (var pair in loading) if (pair.Value.IsCompleted) finishedDecodes.Add(pair.Key);
        foreach (var clip in finishedDecodes) Adopt(clip, loading[clip]);
        finishedDecodes.Clear();
    }

    public void Play(U.AudioSource source, double delaySeconds, U.AudioClip oneShot = null, float scale = 1)
    {
        if (!source || !source.gameObject.activeInHierarchy) return;
        bool shot = oneShot != null;
        if (!shot) StopMain(source);
        var clip = shot ? oneShot : source.clip;
        // Loop flags belong to each voice; a source playing a clip once must not
        // change a second source which loops the same samples.
        bool loop = !shot && source.loop;
        var stream = Stream(clip, loop, out bool loadingStream);
        if (stream == null && !loadingStream && !Waits(clip, loop)) return;
        var player = new AudioStreamPlayer { Stream = stream, Name = playerName };
        var voice = new Voice { Source = source, Player = player, OneShot = shot, Loop = loop, Clip = clip, Scale = scale, Delay = delaySeconds, Pending = true };
        voice.Feed = Feed(stream, From(voice), loop);
        voices.Add(voice);
        if (!shot) source.hostData = voice;
        host.AddChild(player);
        player.Finished += () => Finish(voice);
        Configure(voice);
        if (delaySeconds <= 0 && stream != null) Start(voice);
    }

    /// What loops plays as soon as its file can be read: nobody asks for a level's song a second time. Nor for the
    /// credits', which plays once and for minutes: it goes on from where it would be by then. An effect would only be late.
    bool Waits(U.AudioClip clip, bool loop, double waited = 0) => away.Contains(clip) && (loop || clip.length >= 60 && waited < clip.length);

    static float From(Voice voice) => voice.Resume ?? (voice.OneShot ? 0 : voice.Source.cursor);
    void Start(Voice voice)
    {
        float from = From(voice);
        if (voice.Feed is { } feed)
        {
            if (feed.From != from || feed.Loop != voice.Loop)
            {
                feed.Stop();
                feed = voice.Feed = Feed(voice.Player.Stream, from, voice.Loop);
            }
            if (!feed.Ready) return; // a few ms; Tick asks again
        }
        voice.Pending = false; voice.Resume = null;
        voice.Player.Play(from);
        voice.Loss = new(LossAfter);
        voice.Feed?.Attach(voice.Player);
        voice.Restarted();
    }
    /// A fed song goes on from another place, as soon as its new feed is ready.
    void Jump(Voice voice, float seconds)
    {
        voice.Resume = seconds;
        if (voice.Pending) return;
        voice.Pending = true; voice.Delay = 0;
        voice.Feed.Stop();
        voice.Feed = Feed(voice.Player.Stream, seconds, voice.Loop);
        voice.Player.Stop(); voice.Restarted();
    }
    const double LossAfter = 1;
    /// What plays once also ends when nobody can hear it (the credits wait for their song), and
    /// a silent time's effects don't all sound at once when the output is back. What isn't over
    /// by then goes on from where it would be, so its ending is heard, and on time.
    bool OverUnheard(Voice voice)
    {
        bool back = voice.Loss.Back(voice.Player.GetPlaybackPosition());
        if (voice.Loss.Missed == 0) return false;
        double at = Position(voice) + voice.Loss.Missed * voice.WrittenPitch;
        if (at >= voice.Clip.length) return true;
        if (back) Move(voice, (float)at);
        return false;
    }
    void Finish(Voice voice)
    {
        if (!voices.Remove(voice)) return;
        if (ReferenceEquals(voice.Source.hostData, voice)) { voice.Source.hostData = null; voice.Source.cursor = 0; }
        voice.Feed?.Stop();
        voice.Player.Stop(); voice.Player.QueueFree();
    }
    void StopMain(U.AudioSource source)
    {
        // Play restarts the main voice at the explicitly assigned seek point.
        var cursor = source.cursor;
        if (source.hostData is Voice voice) Finish(voice);
        source.cursor = cursor;
    }
    public void Stop(U.AudioSource source)
    {
        for (int i = voices.Count - 1; i >= 0; i--) if (ReferenceEquals(voices[i].Source, source)) Finish(voices[i]);
        source.cursor = 0;
    }
    public void Destroy(U.AudioSource source) => Stop(source);
    public void Pause(U.AudioSource source, bool paused)
    {
        foreach (var voice in voices)
            if (ReferenceEquals(voice.Source, source)) { voice.Paused = paused; voice.SetPaused(Held(voice)); }
    }
    public bool IsPlaying(U.AudioSource source)
    {
        foreach (var voice in voices)
            if (ReferenceEquals(voice.Source, source) && !voice.Paused && (voice.Pending || voice.Player.Playing)) return true;
        return false;
    }
    public float Position(U.AudioSource source) => source.hostData is not Voice voice ? source.cursor
        : voice.Pending ? voice.Resume ?? source.cursor : Position(voice);
    static float Position(Voice voice)
    {
        float played = voice.Player.GetPlaybackPosition();
        return voice.Feed?.Position(played) ?? played;
    }
    public void Seek(U.AudioSource source, float seconds)
    {
        if (source.hostData is Voice voice) Move(voice, seconds);
    }
    void Move(Voice voice, float seconds)
    {
        if (voice.Feed != null) Jump(voice, seconds);
        else if (!voice.Pending) { voice.Player.Seek(seconds); voice.Loss = new(LossAfter); }
    }

    static bool Held(Voice voice) => voice.Paused || (U.AudioListener.pause && !voice.Source.ignoreListenerPause) || voice.Source.pitch == 0;
    // Unity plays a one-channel sound in the middle by constant power: each speaker gets .7071 of
    // it, where Godot gives each the whole. Two-channel sounds are whole in both. Nothing in REROLL
    // is played to a side or in 3D (every source has pan 0 and spatial blend 0).
    const float OneChannelGain = .70710678f;
    /// `clip` is the one that sounds: a one-shot's or a preview's need not be the source's.
    static float Decibels(U.AudioSource source, U.AudioClip clip, float scale, float? volume = null)
    {
        float gain = source.mute ? 0 : Math.Max(0, volume ?? source.volume) * scale * Math.Max(0, U.AudioListener.volume);
        if (clip.channels == 1) gain *= OneChannelGain;
        var group = source.outputAudioMixerGroup;
        var mixer = group?.audioMixer;
        float db = gain > 0 ? 20 * MathF.Log10(gain) : -80;
        if (mixer != null)
        {
            if (mixer.GetFloat("VolumeMaster", out var master)) db += master;
            var name = group.name;
            if (name != null && name != "Master" && mixer.GetFloat(VolumeParameter(name), out var channel)) db += channel;
        }
        return Math.Max(-80, db);
    }

    // The Settings panel stops the SceneTree and every voice with it. A volume
    // changed there is heard on a player of its own, so the game's voices keep
    // their place and their pause.
    AudioStreamPlayer preview;
    int previews;
    SongFeed previewFeed;
    /// Plays `clip` as `source` would now, from `from`, for up to `seconds`; again while it sounds only sets its volume.
    public void Preview(U.AudioSource source, U.AudioClip clip, float from, double seconds, float pitch = 1, float? volume = null)
    {
        if (source == null || clip == null || Stream(clip, source.loop) is not { } stream) return;
        if (preview == null) host.AddChild(preview = new AudioStreamPlayer { Name = "VolumePreview", ProcessMode = Node.ProcessModeEnum.Always });
        preview.VolumeDb = Decibels(source, clip, 1, volume);
        preview.PitchScale = pitch;
        bool fed = songs.ContainsKey(stream);
        if (fed && (previewFeed == null || preview.Stream != stream))
        {
            previewFeed?.Stop();
            preview.Stream = stream;
            SongFeed feed = null;
            feed = previewFeed = Feed(stream, from, source.loop, () => { if (feed != previewFeed) return; preview.Play(); feed.Attach(preview); });
        }
        else if (!fed && (!preview.Playing || preview.Stream != stream))
        {
            // A song still on its way must not start this one again, nor feed it.
            previewFeed?.Stop(); previewFeed = null;
            preview.Stream = stream; preview.Play(from);
        }
        int now = ++previews;
        host.GetTree().CreateTimer(seconds).Timeout += () => { if (now == previews) StopPreview(); };
    }
    public void StopPreview()
    {
        previews++;
        previewFeed?.Stop(); previewFeed = null;
        if (GodotObject.IsInstanceValid(preview)) { preview.Stop(); preview.QueueFree(); }
        preview = null;
    }
    internal AudioStreamPlayer PreviewPlayer => preview;

    void Configure(Voice voice)
    {
        var source = voice.Source;
        float db = Decibels(source, voice.Clip, voice.Scale);
        if (db != voice.WrittenDb) { voice.Player.VolumeDb = db; voice.WrittenDb = db; }
        float pitch = Math.Clamp(source.pitch, .01f, 3f);
        if (pitch != voice.WrittenPitch) { voice.Player.PitchScale = pitch; voice.WrittenPitch = pitch; }
        bool held = Held(voice);
        voice.SetPaused(held);
        if (voice.Player.Stream == null) return;
        if (voice.Feed != null)
        {
            if (voice.OneShot || voice.Loop == source.loop) return;
            float at = voice.Pending ? 0 : Position(voice);
            voice.Loop = source.loop;
            if (!voice.Pending) Jump(voice, at);
        }
        else if (!voice.OneShot && voice.Loop != source.loop && Stream(voice.Clip, source.loop) is { } other)
        {
            // Switch to the clip's other shared stream at the same sample.
            voice.Loop = source.loop;
            // Setting Stream stops the player, paused or not (Playing is false
            // while paused): restart a live voice, and a paused one paused.
            bool live = voice.Player.HasStreamPlayback(); float position = live ? voice.Player.GetPlaybackPosition() : 0;
            voice.Player.Stream = other; voice.Restarted();
            if (live) { voice.Player.Play(position); voice.SetPaused(held); }
        }
    }

    public void Tick(double delta)
    {
        for (int i = voices.Count - 1; i >= 0; i--)
        {
            var voice = voices[i];
            if (!voice.Source || !voice.Source.gameObject.activeInHierarchy) { Finish(voice); continue; }
            if (voice.Player.Stream == null)
            {
                if (Stream(voice.Clip, voice.Loop, out bool stillLoading) is { } ready)
                {
                    if (voice.Late && !voice.Loop) voice.Resume = From(voice) + (float)Math.Max(0, -voice.Delay);
                    voice.Player.Stream = ready; voice.Feed = Feed(ready, From(voice), voice.Loop); voice.Restarted();
                }
                else if (!stillLoading && !Waits(voice.Clip, voice.Loop, From(voice) - voice.Delay)) { Finish(voice); continue; }
                else
                {
                    voice.Late |= !stillLoading;
                    // Still loading: count the requested delay down meanwhile,
                    // as a loaded voice would (once a frame, not while paused).
                    if (!Held(voice)) voice.Delay -= delta;
                    continue;
                }
            }
            Configure(voice);
            if (voice.Feed is { Behind: true } behind && !voice.Pending) behind.Heard(voice.Player.GetPlaybackPosition());
            // Godot's generator never ends by itself.
            if (voice.Feed is { Loop: false } feed && !voice.Pending && feed.Over(voice.Player.GetPlaybackPosition())) { Finish(voice); continue; }
            if (!voice.Loop && !voice.Pending && !Held(voice) && OverUnheard(voice)) { Finish(voice); continue; }
            // Held, not the written pause: a stream swap resets that cache.
            if (voice.Pending && !Held(voice))
            {
                voice.Delay -= delta;
                if (voice.Delay <= 0) Start(voice);
            }
        }
        AdoptFinishedDecodes();
        if (banks.Count > ResidentBanks) TrimBanks(null);
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        StopPreview();
        while (voices.Count > 0) Finish(voices[^1]);
        // LoadFromFile constructs Godot resources on workers. SceneTree.Quit
        // can arrive in the very frame Result2 starts its music; those workers
        // must finish before the host returns control to Godot's teardown.
        // They do not dispatch to the main thread, so joining here is safe.
        foreach (var task in loading.Values)
        {
            try { task.GetAwaiter().GetResult()?.Dispose(); }
            catch (Exception e) { GD.PushWarning($"Audio decode failed during shutdown: {e.Message}"); }
        }
        foreach (var feed in feeds) feed.Join();
        feeds.Clear();
        loading.Clear();
        missing.Clear(); away.Clear(); streams.Clear(); songs.Clear(); baseAssigned.Clear();
        banks.Clear();
    }
}
