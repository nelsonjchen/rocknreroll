using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using CriMana;
using DefineEnum;
using MoviePlayer = CriMana.Player;
using Godot;
using U = UnityEngine;
using UnityEngine.SceneManagement;

namespace KatamariReroll.Host;

/// Plays REROLL's films. The player's own .usm files play directly
/// (FilmPlayer: MPEG-1 video and ADX audio, no conversion step); the US dub
/// swaps in the disc's English track (us/films). Imported Theora files still
/// play with Godot's decoder where they are chosen: an older import's US dub
/// films (us/movies), and data that has no .usm films (KATAMARI_MOVIES).
/// The hidden player owns playback only; the original Canvas/RawImage owns
/// presentation.
public sealed class NativeMovieBackend : IMovieBackend, IDisposable
{
    sealed class Playback
    {
        public VideoStreamPlayer Node;
        public FilmPlayer Film;
        public U.UI.RawImage Target;
        public U.Texture Texture;
        public MoviePlayer.Status State;
        public U.Color? AuthoredColor;
    }
    readonly Node host;
    readonly string movieRoot;
    readonly string usmRoot;
    readonly Dictionary<MoviePlayer, Playback> players = new();
    record MovieSource(string Imported, string Usm, bool UseUsm, Import.UsFilms.Film Dub, string DubPath);
    record PreparedFilm(MovieSource Source, FilmDecoder Decoder, Task<AudioStreamWav> Audio);
    record ResultFilm(string Stem, bool UsDub, Task<PreparedFilm> Work);
    ResultFilm resultFilm;
    // The ending's film (20 or 21), read ahead at UI_Star with the US dub setting
    // of that moment, kept through the Ending scene's load (same record as a result film).
    ResultFilm endingFilm;
    readonly List<Task> retiredFilms = new();

    internal static bool Trace;
    internal static NativeMovieBackend Current;
    /// Wide preview: whether a film is playing into this image (its pillarbox bars show only then).
    internal bool IsPlayingInto(U.UI.RawImage target)
    {
        foreach (var playback in players.Values)
            if (playback.Target == target && playback.State == MoviePlayer.Status.Playing) return true;
        return false;
    }
    /// `usmRoot`: the retail StreamingAssets/Movies folder. `movieRoot`: imported
    /// Theora films (US dub selection and the fallback).
    public NativeMovieBackend(Node host, string movieRoot, string usmRoot)
    {
        this.host = host;
        this.movieRoot = movieRoot;
        this.usmRoot = usmRoot;
        Current = this;
        SceneManager.sceneLoaded += PrepareReadAheads;
    }

    void PrepareReadAheads(Scene scene, LoadSceneMode mode)
    {
        if (mode != LoadSceneMode.Single) return;
        if (resultFilm != null)
        {
            Retire(resultFilm);
            resultFilm = null;
        }
        if (scene.name == "Ending") return;
        if (endingFilm != null)
        {
            Retire(endingFilm);
            endingFilm = null;
        }
        if (scene.name != "UI_Star" || !StarSky.endingMode || usmRoot == null || EndingController.skipMovieMode) return;
        var work = SingletonMonoBehaviour<GlobalWork>.Instance;
        if (work?.siMission == null) return;
        // EndingController selects 20 for the first Moon, 21 for all-clear.
        string stem = GlobalManager.IsAllClear(work) ? "21" : "20";
        if (!File.Exists(Path.Combine(usmRoot, stem + ".usm"))) return;
        // The whole film, with the US dub when it is on (its check hashes the
        // disc track, its read decodes it): none of that waits on the main thread.
        bool usDub = Platform.GameSettings.UsDub;
        endingFilm = new(stem, usDub, Task.Run(() => ReadFilm(stem, usDub)));
    }

    void Retire(ResultFilm film)
    {
        retiredFilms.RemoveAll(work => work.IsCompletedSuccessfully);
        retiredFilms.Add(film.Work.ContinueWith(ReleasePreparedFilm, TaskScheduler.Default));
    }

    // Fixed result-film IDs. Moon replays choose theirs by the result (MoonReplayFilm).
    public static string ResultFilmStem(GAMEINFO_MIS mission) => mission switch
    {
        GAMEINFO_MIS.GAMEINFO_MIS_02 => "03",
        GAMEINFO_MIS.GAMEINFO_MIS_03 => "05",
        GAMEINFO_MIS.GAMEINFO_MIS_04 => "04",
        GAMEINFO_MIS.GAMEINFO_MIS_05 => "06",
        GAMEINFO_MIS.GAMEINFO_MIS_06 => "07",
        GAMEINFO_MIS.GAMEINFO_MIS_07 => "08",
        GAMEINFO_MIS.GAMEINFO_MIS_08 => "09",
        GAMEINFO_MIS.GAMEINFO_MIS_09 => "10",
        GAMEINFO_MIS.GAMEINFO_MIS_11 => "11",
        GAMEINFO_MIS.GAMEINFO_MIS_12 => "12",
        GAMEINFO_MIS.GAMEINFO_MIS_14 => "13",
        GAMEINFO_MIS.GAMEINFO_MIS_15 => "14",
        GAMEINFO_MIS.GAMEINFO_MIS_16 => "15",
        GAMEINFO_MIS.GAMEINFO_MIS_17 => "16",
        GAMEINFO_MIS.GAMEINFO_MIS_18 => "17",
        GAMEINFO_MIS.GAMEINFO_MIS_19 => "18",
        GAMEINFO_MIS.GAMEINFO_MIS_21 => "19",
        _ => null,
    };

    /// The result is set up: the star or stardust question, if there was one, is answered.
    public static void PrepareResultFilm(GAMEINFO_MIS mission)
    {
        if (MoviePlayer.backend is not NativeMovieBackend) return;
        var stem = mission == GAMEINFO_MIS.GAMEINFO_MIS_10
            ? MoonReplayFilm(SingletonMonoBehaviour<GlobalWork>.Instance, ResultController.choseToCreateAStarDust)
            : ResultFilmStem(mission);
        if (stem != null) PrepareFilm(stem);
    }

    /// The film ResultController's MoviePlayerUpdater will choose for a Moon made
    /// again, or null for the first one (its film is the ending's). The result's
    /// items are entered as caught only after this. Advisory: Load reads whatever
    /// film the game then asks for.
    internal static string MoonReplayFilm(GlobalWork work, bool dust)
    {
        if (work.siMission[10].u16ClearCount <= 1) return null;
        if (dust) return "30";
        foreach (int cousin in new[] { 563, 580, 590, 592 })
            if (work.siGame.u8SwMonoCatch[cousin] == 0 &&
                !(work.dicCollectedProps[0].TryGetValue(cousin, out int caught) && caught > 0))
                return work.u32MoonMaxSize >= 500000 ? "26" : "25";
        if (work.u8CurrentClearLevel == GI_CLEVEL.GI_CLEVEL_D) return "29";
        // REROLL's PLAYER_1, as a literal so the names-only stub needn't carry the constants of its class.
        return work.siMission[10].u32ClearSize <= work.katamariDiameterInt[0] ? "28" : "27";
    }

    /// Reads a film ahead of its Load. True when Load will not have to wait for it.
    public static bool PrepareFilm(string stem)
    {
        if (MoviePlayer.backend is not NativeMovieBackend backend) return true;
        bool usDub = Platform.GameSettings.UsDub;
        if (backend.resultFilm is { } read && (read.Stem != stem || read.UsDub != usDub))
        {
            backend.Retire(read);
            backend.resultFilm = null;
        }
        backend.resultFilm ??= new(stem, usDub, Task.Run(() => backend.ReadFilm(stem, usDub)));
        return backend.resultFilm.Work.IsCompleted;
    }

    MovieSource ResolveMovie(string stem, bool usDub)
    {
        var filename = stem + ".ogv";
        var imported = UsMode.MovieSelection.Select(movieRoot, filename, usDub);
        var usm = usmRoot == null ? null : Path.Combine(usmRoot, stem + ".usm");
        bool hasUsm = usm != null && File.Exists(usm);
        // The US dub plays the disc's English track over REROLL's own picture.
        string dubPath = null;
        var dub = hasUsm ? UsMode.MovieSelection.SelectFilm(movieRoot, usm, stem, usDub, out dubPath) : null;
        bool importedDub = dub == null && imported != Path.Combine(movieRoot, filename);
        return new(imported, usm, hasUsm && !importedDub, dub, dubPath);
    }

    PreparedFilm ReadFilm(string stem, bool usDub)
    {
        var source = ResolveMovie(stem, usDub);
        var decoder = source.UseUsm ? FilmDecoder.Open(source.Usm) : null;
        if (decoder == null) return new(source, null, null);
        var (audio, dub) = ReadSoundtrack(source.Usm, source.Dub, source.DubPath);
        return new(source with { Dub = dub }, decoder, audio);
    }

    /// A film's track: the US dub, or REROLL's own when the dub can't be read after
    /// its check (then with REROLL's timing too: the dub's frame order belongs to its
    /// track). A failed read of REROLL's own track is a faulted task, which
    /// FilmPlayer.Open reports and plays without sound.
    static (Task<AudioStreamWav> Audio, Import.UsFilms.Film Dub) ReadSoundtrack(string usm, Import.UsFilms.Film dub, string dubPath)
    {
        if (dub != null)
        {
            try { return (Task.FromResult(FilmPlayer.ReadDubAudio(dubPath, dub)), dub); }
            catch (Exception e) { GD.PushWarning($"[film] US dub {dubPath}: {e.Message}; playing REROLL's own track"); }
        }
        try { return (Task.FromResult(FilmPlayer.ReadAudio(usm)), null); }
        catch (Exception e) { return (Task.FromException<AudioStreamWav>(e), null); }
    }

    static void ReleasePreparedFilm(Task<PreparedFilm> work)
    {
        if (work.IsFaulted) { _ = work.Exception; return; }
        var prepared = work.GetAwaiter().GetResult();
        prepared.Decoder?.Dispose();
        if (prepared.Audio is { IsCompletedSuccessfully: true } audio) audio.Result?.Dispose();
        else _ = prepared.Audio?.Exception;
    }

    public void Load(MoviePlayer player, string path)
    {
        Stop(player);
        var state = new Playback { Target = player.Target, State = MoviePlayer.Status.Error };
        players[player] = state;
        var stem = Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));
        bool usDub = Platform.GameSettings.UsDub;
        PreparedFilm prepared = null;
        double waited = 0;
        // A read-ahead (a result film, or the ending's) is used only for the same film and dub setting.
        bool Matches(ResultFilm read) => read != null && read.Stem == stem && read.UsDub == usDub;
        var pending = Matches(resultFilm) ? resultFilm : Matches(endingFilm) ? endingFilm : null;
        if (pending != null)
        {
            if (pending == resultFilm) resultFilm = null; else endingFilm = null;
            long wait = System.Diagnostics.Stopwatch.GetTimestamp();
            // A failed read-ahead leaves the normal load path available.
            try { prepared = pending.Work.GetAwaiter().GetResult(); }
            catch (Exception e) { GD.PushWarning($"Preparing film {stem}: {e.Message}"); }
            waited = System.Diagnostics.Stopwatch.GetElapsedTime(wait).TotalMilliseconds;
        }
        var (imported, usm, useUsm, dub, dubPath) = prepared?.Source ?? ResolveMovie(stem, usDub);
        if (useUsm)
        {
            // The track is read only once the picture opens, so a film that can't open
            // leaves no read behind it.
            var decoder = prepared != null ? prepared.Decoder : FilmDecoder.Open(usm);
            FilmPlayer film = null;
            if (decoder != null)
            {
                Task<AudioStreamWav> audio = null;
                if (prepared != null) audio = prepared.Audio;
                else if (dub != null) (audio, dub) = ReadSoundtrack(usm, dub, dubPath);
                film = FilmPlayer.Open(decoder, usm, player.loop, player.volume, audio, dub?.Frames);
            }
            if (film != null)
            {
                if (Trace) GD.Print($"[movie] load {path} -> {usm}{(prepared != null ? $" (read ahead, waited {waited:F1} ms)" : "")}{(dub != null ? " + US dub" + (dub.Frames != null ? " (retimed)" : "") : "")} target={(player.Target ? player.Target.name : "none")}");
                film.Paused = player.isPaused;
                host.AddChild(film);
                state.Film = film;
                state.State = MoviePlayer.Status.Ready;
                return;
            }
            U.Debug.LogError($"Movie could not be opened: {usm}");
        }
        if (!File.Exists(imported))
        {
            U.Debug.LogError($"Movie missing: {usm ?? stem + ".usm"} (and no imported {imported}).");
            return;
        }
        if (Trace) GD.Print($"[movie] load {path} -> {imported} target={(player.Target ? player.Target.name : "none")}");
        var stream = new VideoStreamTheora { File = imported };
        var node = new VideoStreamPlayer { Name = "MoviePlayback", Visible = false, Expand = true, Stream = stream, Volume = player.volume, Loop = player.loop, Paused = player.isPaused };
        host.AddChild(node);
        state.Node = node;
        state.State = MoviePlayer.Status.Ready;
        node.Finished += () => state.State = MoviePlayer.Status.PlayEnd;
    }

    public void Start(MoviePlayer player)
    {
        if (!players.TryGetValue(player, out var state))
        {
            Load(player, player.file);
            state = players[player];
        }
        if (state.Film != null)
        {
            state.Film.Paused = player.isPaused;
            state.Film.Loop = player.loop;
            state.Film.Play();
            state.State = MoviePlayer.Status.Playing;
            if (Trace) GD.Print($"[movie] start {player.file} paused={player.isPaused}");
            Publish(state);
            return;
        }
        if (state.Node == null) return;
        state.Node.Paused = player.isPaused;
        state.Node.Loop = player.loop;
        state.Node.Play();
        state.State = MoviePlayer.Status.Playing;
        if (Trace) GD.Print($"[movie] start {player.file} paused={player.isPaused} texture={state.Node.GetVideoTexture() != null}");
        Publish(state);
    }

    static void Publish(Playback state)
    {
        var texture = state.Film != null ? state.Film.Texture : state.Node.GetVideoTexture();
        if (texture == null || state.Target == null) return;
        state.Texture ??= U.Texture2D.FromGodot("MovieFrame", texture);
        state.Texture.godotTexture = texture;
        state.Texture.width = texture.GetWidth();
        state.Texture.height = texture.GetHeight();
        // Imported Unity textures have bottom-first rows; decoder frames have
        // Godot's top-first rows. Reverse the RawImage sampling once.
        state.Target.uvRect = new U.Rect(0, 1, 1, -1);
        state.Target.texture = state.Texture;
        state.Target.enabled = true;
        // CRI's UI movie controller draws frames with its own movie material,
        // which ignores the RawImage colour: the intro's target is opaque black
        // and Result2's is transparent white. Show frames untinted and opaque;
        // parent CanvasGroup fades still apply.
        state.AuthoredColor ??= state.Target.color;
        state.Target.color = U.Color.white;
    }

    public void Stop(MoviePlayer player)
    {
        if (!players.Remove(player, out var state)) return;
        if (state.Target != null && state.Target.texture == state.Texture)
        {
            state.Target.texture = null;
            state.Target.enabled = false;
            if (state.AuthoredColor is { } authored) state.Target.color = authored;
        }
        if (state.Film != null)
        {
            state.Film.Close();
            state.Film.QueueFree();
        }
        if (state.Node != null)
        {
            state.Node.Stop();
            state.Node.Stream = null;
            state.Node.QueueFree();
        }
        if (state.Texture != null) U.Object.Destroy(state.Texture);
    }
    public void Pause(MoviePlayer player, bool paused)
    {
        if (!players.TryGetValue(player, out var state)) return;
        if (state.Film != null) state.Film.Paused = paused;
        if (state.Node != null) state.Node.Paused = paused;
    }
    public void SetVolume(MoviePlayer player, float volume)
    {
        if (!players.TryGetValue(player, out var state)) return;
        if (state.Film != null) state.Film.Volume = volume;
        if (state.Node != null) state.Node.Volume = volume;
    }
    public long GetTime(MoviePlayer player)
    {
        if (!players.TryGetValue(player, out var state) || state.State is not (MoviePlayer.Status.Playing or MoviePlayer.Status.PlayEnd)) return -1;
        if (state.Film != null) return (long)(state.Film.Position * 1_000_000);
        return state.Node != null ? (long)(state.Node.StreamPosition * 1_000_000) : -1;
    }
    public MoviePlayer.Status Poll(MoviePlayer player)
    {
        if (!players.TryGetValue(player, out var state)) return MoviePlayer.Status.Stop;
        if (state.State == MoviePlayer.Status.Playing)
        {
            if (state.Film is { Ended: true }) state.State = MoviePlayer.Status.PlayEnd;
            Publish(state);
        }
        return state.State;
    }
    public void Dispose()
    {
        SceneManager.sceneLoaded -= PrepareReadAheads;
        if (resultFilm != null) ReleasePreparedFilm(resultFilm.Work);
        resultFilm = null;
        if (endingFilm != null) ReleasePreparedFilm(endingFilm.Work);
        endingFilm = null;
        // The worker may create a Godot audio resource. Finish releasing any
        // retired preparation before the engine tears down its resource APIs.
        foreach (var work in retiredFilms) work.GetAwaiter().GetResult();
        retiredFilms.Clear();
        foreach (var player in new List<MoviePlayer>(players.Keys)) Stop(player);
    }
}
