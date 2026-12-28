using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Import;
using FrameProfile = UnityEngine.FrameProfile;

namespace KatamariReroll.Host;

/// Plays one of REROLL's .usm films as it is: the MPEG-1 video is decoded a
/// few frames ahead on a worker thread (FilmDecoder), the ADX audio is decoded
/// to PCM once at load (UsmFilm) and played by an AudioStreamPlayer on the
/// Master bus. The film clock advances with process delta, like Godot's
/// VideoStreamPlayer, so fixed-step capture runs stay deterministic.
public partial class FilmPlayer : Node
{
    const int Depth = 3;

    FilmDecoder decoder;
    readonly object gate = new();
    readonly Queue<(byte[] Pixels, double Time)> ready = new();
    readonly Stack<byte[]> free = new();
    Thread worker;
    bool stopping, videoEnded, damaged;
    double lastQueuedTime = -1;
    double frameDuration;
    // Presentation frame i shows source frame frames[i] (non-decreasing: the
    // US dub's trim-and-hold retimes), or null to show every frame as decoded.
    int[] frames;

    AudioStreamPlayer audio;
    SoundLoss loss;
    Image image;
    ImageTexture texture;
    byte[] pending;
    double clock;
    bool playing;
    // The process frame, time (Time.GetTicksUsec) and frame delta Play was called at,
    // and whether every step since had that same delta.
    ulong playFrame, playedAt;
    double playDelta;
    bool sameDelta;
    // When the last step was (Time.GetTicksUsec), and how long the frame before it took in seconds.
    ulong steppedAt;
    double lastFrame;
    bool paused;
    float volume = 1f;

    public bool Loop;
    public bool Ended { get; private set; }
    public bool Damaged => damaged;
    /// The picture follows a US dub's frame order (contract tests).
    internal bool Retimed => frames != null;
    public double Position => clock;
    public Texture2D Texture => texture;
    /// The last uploaded frame's pixels (contract tests).
    internal Image Frame => image;
    /// The worker has done all a step to this time can show: its frame waits, or the film has none left (contract tests).
    internal bool Decoded(double time) { lock (gate) return videoEnded || lastQueuedTime + frameDuration > time; }

    /// Null when the film can't be opened (missing file or decoder library).
    public static FilmPlayer Open(string usmPath, bool loop, float volume) => Open(usmPath, loop, volume, null);

    /// `preparedAudio` replaces the film's own track (an ending film prepared
    /// ahead, or the US dub); `frames` retimes the picture (see `frames`).
    internal static FilmPlayer Open(string usmPath, bool loop, float volume, Task<AudioStreamWav> preparedAudio, int[] frames = null) =>
        Open(FilmDecoder.Open(usmPath), usmPath, loop, volume, preparedAudio, frames);

    internal static FilmPlayer Open(FilmDecoder decoder, string usmPath, bool loop, float volume,
        Task<AudioStreamWav> preparedAudio, int[] frames)
    {
        if (decoder == null) return null;
        var film = new FilmPlayer { Name = "FilmPlayback", decoder = decoder, Loop = loop, volume = volume, frames = frames };
        film.frameDuration = decoder.FrameRate > 0 ? 1.0 / decoder.FrameRate : 1.0 / 30;
        try
        {
            var stream = preparedAudio == null ? ReadAudio(usmPath) : preparedAudio.GetAwaiter().GetResult();
            if (stream != null)
            {
                stream.LoopMode = loop ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled;
                film.audio = new AudioStreamPlayer { Name = "FilmAudio", Stream = stream, VolumeDb = Mathf.LinearToDb(volume) };
                film.AddChild(film.audio);
            }
        }
        catch (Exception e)
        {
            // Any failure (a damaged ADX header overflows) plays the film silent: a load
            // that threw would leave REROLL's movie script waiting for an end that never comes.
            GD.PushWarning($"[film] {usmPath}: audio unreadable ({e.Message}); playing without sound");
        }
        for (int i = 0; i < Depth; i++)
        {
            var pixels = new byte[decoder.Width * decoder.Height * 4];
            pixels.AsSpan().Fill(0xFF); // the decoder leaves alpha untouched
            film.free.Push(pixels);
        }
        film.worker = new Thread(film.Decode) { Name = "FilmDecode", IsBackground = true };
        film.worker.Start();
        return film;
    }

    // Like a streamed audio bank, a film's unpublished sample resource can
    // be decoded on a worker. Player nodes and playback remain on the game thread.
    internal static AudioStreamWav ReadAudio(string usmPath)
    {
        var adx = UsmFilm.ReadAudio(usmPath);
        if (adx.Length == 0) return null;
        var pcm = UsmFilm.DecodeAdx(adx);
        if (pcm.Channels is not (1 or 2))
            throw new System.IO.InvalidDataException($"{pcm.Channels}-channel audio is not supported");
        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = pcm.Rate,
            Stereo = pcm.Channels == 2,
            Data = MemoryMarshal.AsBytes(pcm.Samples.AsSpan()).ToArray(),
            LoopBegin = 0,
            LoopEnd = pcm.Frames,
        };
    }

    /// The US dub's track (Import/UsFilms): the disc's stream, decoded and aligned.
    internal static AudioStreamWav ReadDubAudio(string sshdPath, UsFilms.Film film)
    {
        var pcm = UsFilms.Aligned(System.IO.File.ReadAllBytes(sshdPath), film.OffsetSamples, film.OutputSamples);
        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = 48000,
            Stereo = true,
            Data = MemoryMarshal.AsBytes(pcm.AsSpan()).ToArray(),
            LoopBegin = 0,
            LoopEnd = film.OutputSamples,
        };
    }

    void Decode()
    {
        if (frames != null) { DecodeRetimed(); return; }
        double loopOffset = 0, lastTime = 0;
        while (true)
        {
            byte[] pixels;
            lock (gate)
            {
                while (!stopping && free.Count == 0) Monitor.Wait(gate);
                if (stopping) return;
                pixels = free.Pop();
            }
            int result = decoder.Decode(pixels, out double time);
            if (result == 1)
            {
                lastTime = time;
                lock (gate)
                {
                    ready.Enqueue((pixels, time + loopOffset));
                    lastQueuedTime = time + loopOffset;
                }
                continue;
            }
            if (result == 0 && Loop && lastQueuedTime >= 0)
            {
                decoder.Rewind();
                loopOffset += lastTime + frameDuration;
                lock (gate) free.Push(pixels);
                continue;
            }
            lock (gate)
            {
                free.Push(pixels);
                videoEnded = true;
                damaged = result < 0;
            }
            return;
        }
    }

    void DecodeRetimed()
    {
        // Decode source frames in order into `source` and copy the one each
        // presentation frame names; holds repeat it, trims skip ahead.
        var source = new byte[decoder.Width * decoder.Height * 4];
        source.AsSpan().Fill(0xFF);
        double loopOffset = 0;
        int decoded = -1;
        for (int i = 0; ; i++)
        {
            if (i == frames.Length)
            {
                if (!Loop) break;
                decoder.Rewind();
                decoded = -1;
                loopOffset += frames.Length * frameDuration;
                i = 0;
            }
            int result = 1;
            while (decoded < frames[i] && (result = decoder.Decode(source, out _)) == 1) decoded++;
            if (result != 1)
            {
                lock (gate) { videoEnded = true; damaged = result < 0; }
                return;
            }
            byte[] pixels;
            lock (gate)
            {
                while (!stopping && free.Count == 0) Monitor.Wait(gate);
                if (stopping) return;
                pixels = free.Pop();
            }
            source.AsSpan().CopyTo(pixels);
            lock (gate)
            {
                double time = i * frameDuration + loopOffset;
                ready.Enqueue((pixels, time));
                lastQueuedTime = time;
            }
        }
        lock (gate) videoEnded = true;
    }

    /// Longest film-clock step one frame may take (seconds). A longer delta means the
    /// app was suspended or stalled: the picture moves to the playing, unlooped audio,
    /// which ran through a stall but stopped with the app (Android backgrounding), never
    /// back and never past the time the frame took (RealStep). Without such audio it steps MaxStep.
    internal const double MaxStep = .25;

    internal static double Advance(double clock, double delta, double? audioPosition)
    {
        if (delta <= MaxStep) return clock + delta;
        return audioPosition is double audioAt ? Math.Clamp(audioAt, clock, clock + delta) : clock + MaxStep;
    }

    /// A film's first steps. Their deltas also hold what came just before Play, above
    /// all the film's own load, but the sound starts at Play: the clock follows the time
    /// since then. (The load itself can't be subtracted:
    /// Godot caps long deltas and holds back up to a physics tick for later frames, so a
    /// step may be that long whatever its delta.)
    internal static double FirstStep(double clock, double delta, double sincePlay) =>
        Math.Clamp(sincePlay - clock, 0, Math.Max(delta, 1.0 / 30));

    /// Godot gives a frame no more than its 8 physics ticks, 0.23 to 0.3 s here, however long it took.
    const double LongDelta = .2;

    /// The time a frame's step stands for: after a stall the real one, so that the picture can move all the way to the
    /// sound. `frame` and `before`: how long this frame and the last really took; a stall that came before this node's
    /// step is in the last one, but its delta comes with this one.
    internal static double RealStep(double step, double delta, double frame, double before) =>
        delta > LongDelta ? Math.Max(step, Math.Max(frame, before)) : step;

    public void Play()
    {
        playing = true;
        clock = 0;
        loss = new(MaxStep);
        playFrame = paused ? 0 : Engine.GetProcessFrames();
        playedAt = steppedAt = Time.GetTicksUsec();
        lastFrame = 0;
        playDelta = GetProcessDeltaTime();
        sameDelta = true;
        audio?.Play();
        if (paused && audio != null) audio.StreamPaused = true;
    }

    public bool Paused
    {
        get => paused;
        set
        {
            paused = value;
            if (value) playFrame = 0; // the time since Play no longer tells where the sound is
            if (audio != null) audio.StreamPaused = value;
        }
    }

    public float Volume
    {
        get => volume;
        set
        {
            volume = value;
            if (audio != null) audio.VolumeDb = Mathf.LinearToDb(value);
        }
    }

    public override void _EnterTree() => RenderingServer.FramePreDraw += UploadPending;

    public override void _Process(double delta)
    {
        ulong now = Time.GetTicksUsec();
        double frame = (now - steppedAt) / 1e6, before = lastFrame, step = delta;
        (steppedAt, lastFrame) = (now, frame);
        if (!playing || paused || Ended) return;
        if (Engine.GetProcessFrames() - playFrame <= 10)
        {
            // Fixed-step runs (--fixed-fps, Movie Maker) have one delta and keep their game time.
            sameDelta &= delta == playDelta;
            if (!sameDelta) step = FirstStep(clock, delta, (now - playedAt) / 1e6);
        }
        clock = Advance(clock, RealStep(step, delta, frame, before), !Loop && audio != null && audio.Playing && !audio.StreamPaused ? audio.GetPlaybackPosition() : null);
        if (!Loop && audio != null && audio.Playing && loss.Back(audio.GetPlaybackPosition())) Rejoin();
        lock (gate)
        {
            while (ready.Count > 0 && ready.Peek().Time <= clock)
            {
                if (pending != null)
                {
                    free.Push(pending);
                    Monitor.Pulse(gate);
                }
                pending = ready.Dequeue().Pixels;
            }
            if (videoEnded && ready.Count == 0 && clock >= lastQueuedTime + frameDuration) Ended = true;
        }
        // Publish the first frame for the movie backend. Low-processor
        // mode also needs an update to request a draw when output is visible.
        if (pending != null && (texture == null ||
            OS.LowProcessorUsageMode && RenderingServer.RenderLoopEnabled &&
            (DisplayServer.WindowCanDraw() || DisplayServer.HasAdditionalOutputs())))
            UploadPending();
    }

    /// The sound output is back: the picture ran on without it, and the sound goes on from there.
    void Rejoin()
    {
        if (clock < audio.Stream.GetLength()) audio.Seek((float)clock);
        else audio.Stop();
    }

    internal void UploadPending()
    {
        // The movie clock can advance when Godot skips drawing, such as
        // while the window is occluded. Keep only the newest due frame so
        // uploads only enter the staging pool when Godot can submit them.
        var show = pending;
        if (show == null) return;
        pending = null;

        long mark = FrameProfile.Enabled ? FrameProfile.Now : 0;
        if (image == null)
            image = Image.CreateFromData(decoder.Width, decoder.Height, false, Image.Format.Rgba8, show);
        else
            image.SetData(decoder.Width, decoder.Height, false, Image.Format.Rgba8, show);
        if (mark != 0) { FrameProfile.Section("film.image", mark); mark = FrameProfile.Now; }

        if (texture == null)
            texture = ImageTexture.CreateFromImage(image);
        else
            texture.Update(image);
        if (mark != 0) FrameProfile.Section("film.texture", mark);
        lock (gate)
        {
            free.Push(show);
            Monitor.Pulse(gate);
        }
    }

    public void Close()
    {
        lock (gate)
        {
            stopping = true;
            pending = null;
            Monitor.PulseAll(gate);
        }
        worker?.Join();
        worker = null;
        decoder?.Dispose();
        decoder = null;
        audio?.Stop();
        playing = false;
    }

    public override void _ExitTree()
    {
        RenderingServer.FramePreDraw -= UploadPending;
        Close();
    }
}
