using System;
using System.Threading;
using Godot;
using KatamariReroll.Import;

namespace KatamariReroll.Host;

/// One playing of a song that stays in REROLL's bank: a thread of its own decodes it into Godot's buffer, whose
/// six seconds outlast any pause of the game or the collector. The first half second is ready before it starts.
sealed class SongFeed
{
    // Rounded up to 2^18 frames by Godot: 2 MB, and 5.9 s at 44.1 kHz.
    const float BufferSeconds = 4;
    const int Block = 8192;

    /// What a player plays while a feed fills it. One serves every voice of the song.
    public static AudioStreamGenerator Stream(FsbVorbis.Song song) =>
        new() { MixRateMode = AudioStreamGenerator.AudioStreamGeneratorMixRate.Custom, MixRate = song.Rate, BufferLength = BufferSeconds };

    readonly FsbVorbis.Song song;
    readonly long from;
    readonly ManualResetEvent attached = new(false), stopped = new(false);
    readonly Action whenReady;
    readonly Thread thread;
    AudioStreamGeneratorPlayback playback;
    volatile bool ready;
    long end = -1;

    public readonly bool Loop;
    public readonly float From;
    /// Decoded far enough to start.
    public bool Ready => ready;
    /// Nothing of it runs any more.
    public bool Gone => !thread.IsAlive;

    public SongFeed(FsbVorbis.Song song, float seconds, bool loop, Action whenReady)
    {
        (this.song, From, Loop, this.whenReady) = (song, seconds, loop, whenReady);
        from = (long)((double)seconds * song.Rate);
        from = loop ? from % song.Frames : Math.Min(from, song.Frames);
        thread = new Thread(Run) { IsBackground = true, Name = "song", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    /// The player has just started, and plays what this feed decodes.
    public void Attach(AudioStreamPlayer player)
    {
        playback = (AudioStreamGeneratorPlayback)player.GetStreamPlayback();
        attached.Set();
    }

    /// Where the song is, from how long its player has played.
    public float Position(double played)
    {
        double at = from + played * song.Rate;
        return (float)((Loop ? at % song.Frames : Math.Min(at, song.Frames)) / song.Rate);
    }

    /// Played to its end; a song that loops has none.
    public bool Over(double played) => Volatile.Read(ref end) is >= 0 and var last && played * song.Rate >= last;

    public void Stop() => stopped.Set();
    public void Join() => thread.Join();

    /// REROLL's files can't be read just now.
    public bool Behind => behind;
    /// How long its player has played, told while it is Behind: that much of the song is over, heard or not.
    public void Heard(double played) => Volatile.Write(ref heard, played);
    volatile bool behind;
    double heard;

    void Run()
    {
        try
        {
            var frames = new Frames(song, Loop, from);
            var first = new System.Collections.Generic.List<Vector2[]>();
            while (first.Count < 3 && Read(frames, new Vector2[Block]) is { } block) first.Add(block);
            Tell();
            if (WaitHandle.WaitAny(new WaitHandle[] { attached, stopped }) != 0) return;
            long given = 0;
            foreach (var block in first) given += Give(block);
            var buffer = new Vector2[Block];
            while (!Stopped)
            {
                if (Read(frames, buffer) is not { } next)
                {
                    // Six seconds are decoded. After them it is silent, and goes on from where it would be.
                    stopped.WaitOne(1000);
                    long missed = (long)(Volatile.Read(ref heard) * song.Rate) - given;
                    if (missed > 0) { frames.Skip(missed); given += missed; }
                    continue;
                }
                if (next.Length == 0) { Volatile.Write(ref end, given); return; }
                given += Give(next);
            }
        }
        catch (Exception e)
        {
            // Damaged: silence, as with a song that cannot be read at all.
            Console.Error.WriteLine($"[audio] song stopped: {e.Message}");
            if (!Loop) Volatile.Write(ref end, 0);
            Tell();
        }
        finally { Render.EngineValues.DisposeOnMain(playback); }
    }

    /// Null when REROLL's files can't be read (its drive went away).
    Vector2[] Read(Frames frames, Vector2[] to)
    {
        try
        {
            var next = frames.Next(to);
            behind = false;
            return next;
        }
        catch (Exception e) when (Data.UnreadFiles.Unreadable(e))
        {
            if (!behind) Console.Error.WriteLine($"[audio] song waits: {e.Message}");
            if (!Loop) Volatile.Write(ref end, song.Frames - from); // it ends on time all the same
            behind = true;
            return null;
        }
    }

    /// The song's frames in order. A read that failed loses none of them.
    internal sealed class Frames(FsbVorbis.Song song, bool loop, long at)
    {
        readonly float[] pcm = new float[Block * song.Channels];
        FsbVorbis.Song.Decoder decoder;

        internal void Skip(long frames) { at += frames; decoder = null; }

        /// `to` filled, or less at the end.
        internal Vector2[] Next(Vector2[] to)
        {
            if (!loop && at >= song.Frames) return Array.Empty<Vector2>();
            try
            {
                decoder ??= song.Decode(loop ? at % song.Frames : at);
                var next = SongFeed.Next(song, loop, ref decoder, pcm, to);
                at += next.Length;
                return next;
            }
            catch { decoder = null; throw; }
        }
    }

    void Tell()
    {
        ready = true;
        if (whenReady != null) Callable.From(whenReady).CallDeferred();
    }

    bool Stopped => stopped.WaitOne(0);

    int Give(Vector2[] frames)
    {
        while (!Stopped && playback.GetFramesAvailable() < frames.Length) stopped.WaitOne(50);
        if (!Stopped && frames.Length > 0) playback.PushBuffer(frames);
        return frames.Length;
    }

    /// `to` filled with the next frames, going round at the end of a song that loops. Shorter only at the end.
    internal static Vector2[] Next(FsbVorbis.Song song, bool loop, ref FsbVorbis.Song.Decoder decoder, float[] pcm, Vector2[] to)
    {
        int count = 0, channels = song.Channels;
        bool restarted = false;
        while (count < to.Length)
        {
            int got = decoder.Read(pcm.AsSpan(0, (to.Length - count) * channels));
            if (got == 0)
            {
                if (!loop || restarted) break;
                decoder = song.Decode();
                restarted = true;
                continue;
            }
            restarted = false;
            for (int i = 0; i < got; i++) to[count++] = new Vector2(pcm[i * channels], pcm[i * channels + channels - 1]);
        }
        return count == to.Length ? to : to[..count];
    }
}
