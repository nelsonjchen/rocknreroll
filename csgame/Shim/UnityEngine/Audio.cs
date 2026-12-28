// SPDX-License-Identifier: MIT
using System;

namespace UnityEngine.Audio
{
    public class AudioMixer : Object
    {
        readonly System.Collections.Generic.Dictionary<string, float> floats = new();
        /// Groups with their mixer paths ("Master", "Master/BGM"), set on import.
        internal readonly System.Collections.Generic.List<(string path, AudioMixerGroup group)> groups = new();
        /// Exposed-parameter changes for the host's bus volumes.
        public static event Action<AudioMixer, string, float> floatChanged;

        public AudioMixerGroup outputAudioMixerGroup { get; set; }

        public bool SetFloat(string name, float value)
        {
            floats[name] = value;
            floatChanged?.Invoke(this, name, value);
            return true;
        }

        public bool GetFloat(string name, out float value) => floats.TryGetValue(name, out value);
        public bool ClearFloat(string name) => floats.Remove(name);

        public AudioMixerGroup[] FindMatchingGroups(string subPath)
        {
            var found = new System.Collections.Generic.List<AudioMixerGroup>();
            foreach (var (path, group) in groups)
                if (string.IsNullOrEmpty(subPath) || path.IndexOf(subPath, StringComparison.OrdinalIgnoreCase) >= 0) found.Add(group);
            return found.ToArray();
        }

        internal void AddGroup(string path, AudioMixerGroup group)
        {
            group.audioMixer = this;
            groups.Add((path, group));
        }
        public AudioMixerSnapshot FindSnapshot(string name) => new() { name = name };
    }

    public class AudioMixerGroup : Object
    {
        public AudioMixer audioMixer { get; internal set; }
    }

    public class AudioMixerSnapshot : Object
    {
        public void TransitionTo(float timeToReach) { }
    }
}

namespace UnityEngine
{
    public enum AudioRolloffMode { Logarithmic, Linear, Custom }

    public sealed class AudioClip : Object
    {
        [NonSerialized] public Godot.AudioStream godotStream;
        [NonSerialized] public string importedPath;
        /// An older import's WAV of the same sound, for when importedPath (REROLL's bank) cannot be read.
        [NonSerialized] public string importedWav;
        public float length { get; internal set; }
        public int samples { get; internal set; }
        public int channels { get; internal set; }
        public int frequency { get; internal set; }
        public bool LoadAudioData() => AudioSource.backend?.Load(this) != null;
        public bool UnloadAudioData() { godotStream = null; return true; }
    }

    public interface IAudioBackend
    {
        Godot.AudioStream Load(AudioClip clip);
        void Play(AudioSource source, double delaySeconds, AudioClip oneShot = null, float scale = 1f);
        void Stop(AudioSource source);
        void Pause(AudioSource source, bool paused);
        bool IsPlaying(AudioSource source);
        float Position(AudioSource source);
        void Seek(AudioSource source, float seconds);
        void Destroy(AudioSource source);
    }

    /// Original SoundController sources use native playback, including while
    /// the output bus is muted. Completion must remain observable by gameplay.
    public sealed class AudioSource : HostedBehaviour
    {
        public static IAudioBackend backend;
        [NonSerialized] public object hostData;
        [NonSerialized] internal float cursor;

        public AudioClip clip { get; set; }
        public float volume { get; set; } = 1f;
        public float pitch { get; set; } = 1f;
        public bool loop { get; set; }
        public bool mute { get; set; }
        public bool playOnAwake { get; set; } = true;
        public float spatialBlend { get; set; }
        public float panStereo { get; set; }
        public float time { get => backend?.Position(this) ?? cursor; set { cursor = Math.Max(0, value); backend?.Seek(this, cursor); } }
        public int priority { get; set; } = 128;
        public float minDistance { get; set; } = 1f;
        public float maxDistance { get; set; } = 500f;
        public AudioRolloffMode rolloffMode { get; set; }
        public Audio.AudioMixerGroup outputAudioMixerGroup { get; set; }
        public bool isPlaying => backend?.IsPlaying(this) ?? false;
        public bool ignoreListenerPause { get; set; }

        public void Play() => backend?.Play(this, 0);
        // Unity's obsolete overload expresses delay in samples at 44.1 kHz.
        public void Play(ulong delay) => backend?.Play(this, delay / 44100.0);
        public void PlayDelayed(float delay) => backend?.Play(this, Math.Max(0, delay));
        public void PlayOneShot(AudioClip clip) => PlayOneShot(clip, 1f);
        public void PlayOneShot(AudioClip clip, float volumeScale) => backend?.Play(this, 0, clip, Math.Max(0, volumeScale));
        public void Stop() { backend?.Stop(this); cursor = 0; }
        public void Pause() => backend?.Pause(this, true);
        public void UnPause() => backend?.Pause(this, false);
        public static void PlayClipAtPoint(AudioClip clip, Vector3 position) => PlayClipAtPoint(clip, position, 1);
        public static void PlayClipAtPoint(AudioClip clip, Vector3 position, float volume)
        {
            if (!clip) return;
            var go = new GameObject("One shot audio"); go.transform.position = position;
            var source = go.AddComponent<AudioSource>(); source.clip = clip; source.volume = volume; source.Play();
            PlayerLoop.AddTicker(() => { if (source && source.isPlaying) return true; Object.Destroy(go); return false; });
        }
        internal override void HostEnable() { if (playOnAwake && clip) Play(); }
        internal override void HostDisable() { if (!gameObject.activeInHierarchy) Stop(); }
        internal override void HostDestroy() => backend?.Destroy(this);
    }

    public sealed class AudioListener : Behaviour
    {
        public static float volume { get; set; } = 1f;
        public static bool pause { get; set; }
    }
}
