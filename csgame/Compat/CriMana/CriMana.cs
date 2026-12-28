using System;
using UnityEngine;

// CRI Mana movie playback surface used by Reroll (UIMoviePlayer and the
// King event), backed by the host's Godot video player over the movies the
// importer transcoded from the retail .usm files.
namespace CriMana
{
    /// Host video playback. `path` is the original "Movies/<name>.usm".
    public interface IMovieBackend
    {
        void Load(Player player, string path);
        void Start(Player player);
        void Stop(Player player);
        void Pause(Player player, bool paused);
        void SetVolume(Player player, float volume);
        /// Playback position in microseconds; -1 when nothing is playing.
        long GetTime(Player player);
        /// Called once per frame to advance status.
        Player.Status Poll(Player player);
    }

    public sealed class Player
    {
        public enum Status { Stop, Dechead, WaitPrep, Prep, Ready, Playing, PlayEnd, Error, StopProcessing, ReadyForRendering }

        public static IMovieBackend backend;
        /// The film started last.
        internal static Player Latest { get; private set; }

        Status status_ = Status.Stop;
        internal object hostData;
        int stoppedFrame = -1;

        public Status status
        {
            get
            {
                if (backend != null && status_ is Status.Playing or Status.Prep or Status.WaitPrep or Status.Dechead)
                    status_ = backend.Poll(this);
                // CRI's decoder takes a moment to stop. REROLL's film loops use it: the
                // click for a skip sounds only while the film still counts as playing.
                return status_ == Status.Stop && stoppedFrame == Time.frameCount ? Status.StopProcessing : status_;
            }
        }

        internal UnityEngine.UI.RawImage Target { get; set; }

        public object HostData { get => hostData; set => hostData = value; }
        public string file { get; private set; }
        public bool isPaused { get; private set; }
        public float volume { get; private set; } = 1f;
        public bool loop { get; set; }

        public bool SetFile(object binder, string moviePath)
        {
            file = moviePath;
            status_ = Status.Stop;
            stoppedFrame = -1;
            if (backend == null)
            {
                status_ = Status.Error;
                return false;
            }
            backend.Load(this, moviePath);
            status_ = backend.Poll(this);
            return status_ != Status.Error;
        }

        public void Start()
        {
            if (backend == null || file == null)
            {
                status_ = Status.Error;
                return;
            }
            Latest = this;
            backend.Start(this);
            stoppedFrame = -1;
            status_ = backend.Poll(this);
        }

        public void Stop()
        {
            backend?.Stop(this);
            if (status_ is Status.Dechead or Status.WaitPrep or Status.Prep or Status.Ready or Status.Playing) stoppedFrame = Time.frameCount;
            status_ = Status.Stop;
        }

        public void Pause(bool sw)
        {
            isPaused = sw;
            backend?.Pause(this, sw);
        }

        public void SetVolume(float volume)
        {
            this.volume = volume;
            backend?.SetVolume(this, volume);
        }

        public long GetTime() => backend?.GetTime(this) ?? -1;

        internal void Finished() => status_ = Status.PlayEnd;
    }
}

/// CRI's uGUI movie component: draws into its serialized RawImage target.
public class CriManaMovieControllerForUI : MonoBehaviour
{
    [SerializeField] string _moviePath;
    public string moviePath { get => _moviePath; set => _moviePath = value; }
    [SerializeField] bool _loop;
    public bool loop { get => _loop; set => _loop = value; }
    [SerializeField] public bool playOnStart;
    [SerializeField] public bool restartOnEnable = true;
    [SerializeField] Material _material;
    public Material material { get => _material; set => _material = value; }

    readonly CriMana.Player player_ = new();

    // Retail controllers reference a RawImage on another GameObject.
    [SerializeField] public UnityEngine.UI.RawImage target;
    public CriMana.Player player
    {
        get { player_.Target = target; return player_; }
    }

    void Start()
    {
        player_.loop = loop;
        if (playOnStart && !string.IsNullOrEmpty(moviePath))
        {
            player.SetFile(null, moviePath);
            player.Start();
        }
    }

    void OnDisable() => player_.Pause(true);

    void OnEnable()
    {
        if (player_.isPaused) player_.Pause(false);
    }

    void OnDestroy() => player_.Stop();

    public void Play() => player.Start();
    public void Stop() => player_.Stop();
    public void Pause(bool sw) => player_.Pause(sw);
}

public class CriManaMovieMaterial : CriManaMovieControllerForUI { }
