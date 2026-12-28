// SPDX-License-Identifier: MIT
using System;

namespace UnityEngine
{
    // Immutable imported module payloads are shared like other engine assets;
    // runtime particle state remains private to each instantiated component.
    internal sealed class RenderSourceData : Object
    {
        [NonSerialized] internal readonly object Value;
        internal RenderSourceData(object value) { Value = value; }
    }
    public enum ParticleSystemSimulationSpace { Local, World, Custom }
    public enum ParticleSystemScalingMode { Hierarchy, Local, Shape }
    public enum ParticleSystemStopBehavior { StopEmittingAndClear, StopEmitting }
    public enum ParticleSystemCurveMode { Constant, Curve, TwoCurves, TwoConstants }
    public enum ParticleSystemStopAction { None, Disable, Destroy, Callback }
    public enum ParticleSystemGradientMode { Color, Gradient, TwoColors, TwoGradients, RandomColor }

    [Serializable]
    public struct MinMaxCurve
    {
        public ParticleSystemCurveMode mode;
        public float constantMin, constantMax, curveMultiplier;
        public AnimationCurve curveMin, curveMax;

        public MinMaxCurve(float constant) : this() { mode = ParticleSystemCurveMode.Constant; constantMin = constantMax = constant; curveMultiplier = 1f; }
        public MinMaxCurve(float min, float max) : this() { mode = ParticleSystemCurveMode.TwoConstants; constantMin = min; constantMax = max; curveMultiplier = 1f; }
        public MinMaxCurve(float multiplier, AnimationCurve curve) : this() { mode = ParticleSystemCurveMode.Curve; curveMultiplier = multiplier; curveMax = curve; }

        public float constant { get => constantMax; set { constantMin = constantMax = value; mode = ParticleSystemCurveMode.Constant; } }
        public AnimationCurve curve { get => curveMax; set => curveMax = value; }

        public float Evaluate(float time) => Evaluate(time, 1f);

        public float Evaluate(float time, float lerpFactor) => mode switch
        {
            ParticleSystemCurveMode.Constant => constantMax,
            ParticleSystemCurveMode.TwoConstants => Mathf.Lerp(constantMin, constantMax, lerpFactor),
            ParticleSystemCurveMode.Curve => (curveMax?.Evaluate(time) ?? 0f) * curveMultiplier,
            _ => Mathf.Lerp(curveMin?.Evaluate(time) ?? 0f, curveMax?.Evaluate(time) ?? 0f, lerpFactor) * curveMultiplier,
        };

        public static implicit operator MinMaxCurve(float constant) => new(constant);
    }

    [Serializable]
    public struct MinMaxGradient
    {
        public ParticleSystemGradientMode mode;
        public Color colorMin, colorMax;
        public Gradient gradientMin, gradientMax;

        public MinMaxGradient(Color color) : this() { mode = ParticleSystemGradientMode.Color; colorMin = colorMax = color; }
        public MinMaxGradient(Color min, Color max) : this() { mode = ParticleSystemGradientMode.TwoColors; colorMin = min; colorMax = max; }
        public MinMaxGradient(Gradient gradient) : this() { mode = ParticleSystemGradientMode.Gradient; gradientMax = gradient; }

        public Color color { get => colorMax; set { colorMin = colorMax = value; mode = ParticleSystemGradientMode.Color; } }
        public Gradient gradient { get => gradientMax; set => gradientMax = value; }

        public Color Evaluate(float time) => Evaluate(time, 1f);

        public Color Evaluate(float time, float lerpFactor) => mode switch
        {
            ParticleSystemGradientMode.Color => colorMax,
            ParticleSystemGradientMode.TwoColors => Color.Lerp(colorMin, colorMax, lerpFactor),
            ParticleSystemGradientMode.TwoGradients => Color.Lerp(gradientMin?.Evaluate(Mathf.Clamp01(time)) ?? Color.white, gradientMax?.Evaluate(Mathf.Clamp01(time)) ?? Color.white, lerpFactor),
            _ => gradientMax?.Evaluate(Mathf.Clamp01(time)) ?? Color.white,
        };

        public static implicit operator MinMaxGradient(Color color) => new(color);
        public static implicit operator MinMaxGradient(Gradient gradient) => new(gradient);
    }

    /// Particle playback state; the host renders it with GPUParticles3D.
    public sealed partial class ParticleSystem : Component
    {
        [NonSerialized] public object hostData;
        [NonSerialized] internal int version;
        [NonSerialized] internal int playbackRevision, pendingEmission;
        [NonSerialized] internal Action<int> emitCallback;
        [NonSerialized] bool stopNotificationArmed;
        [NonSerialized] internal bool stopNotificationPending;
        /// Serialized module data, kept for the host's particle renderer.
        [SerializeField] RenderSourceData m_RenderSource;
        public object source { get => m_RenderSource?.Value; set => m_RenderSource = value == null ? null : new RenderSourceData(value); }

        [SerializeField] internal MainState m_Main = new();
        [SerializeField] internal EmissionState m_Emission = new();
        // Resolved engine references participate in normal hierarchy cloning.
        // Keeping a loader closure outside this state would target the prefab
        // or disappear entirely when the original game instantiates an effect.
        [SerializeField] internal SubEmitterBinding[] m_SubEmitters = Array.Empty<SubEmitterBinding>();
        /// The space of a Custom simulation; beside the sub-emitters for the same reason.
        [SerializeField] internal Transform m_CustomSimulationSpace;
        [Serializable]
        internal struct SubEmitterBinding
        {
            public ParticleSystem emitter;
            public int type, properties;
        }

        [Serializable]
        internal sealed class MainState
        {
            public float duration = 5f, simulationSpeed = 1f, gravityModifierValue;
            public bool loop = true, playOnAwake = true, prewarm;
            public MinMaxCurve startLifetime = 5f, startSpeed = 5f, startSize = 1f, startRotation = 0f, startDelay = 0f, gravityModifier = 0f;
            public MinMaxGradient startColor = Color.white;
            public int maxParticles = 1000;
            public ParticleSystemSimulationSpace simulationSpace;
            public ParticleSystemScalingMode scalingMode = ParticleSystemScalingMode.Local;
            public bool useUnscaledTime;
            public ParticleSystemStopAction stopAction;
        }

        [Serializable]
        internal sealed class EmissionState
        {
            public bool enabled = true;
            public MinMaxCurve rateOverTime = 10f, rateOverDistance = 0f;
        }

        public bool isPlaying { get; private set; }
        public bool isPaused { get; private set; }
        public bool isStopped => !isPlaying && !isPaused;
        public bool isEmitting => isPlaying && !isPaused && m_Emission.enabled
            && time >= m_Main.startDelay.Evaluate(0)
            && (m_Main.loop || time < m_Main.startDelay.Evaluate(0) + m_Main.duration);
        public float time { get; set; }
        public int particleCount { get; internal set; }

        public MainModule main => new(this);
        public EmissionModule emission => new(this);

        void Changed() => version++;

        public void Play() => Play(true);

        public void Play(bool withChildren)
        {
            if (isStopped) { time=0; playbackRevision++; }
            isPlaying = true;
            isPaused = false;
            stopNotificationArmed = true;
            stopNotificationPending = false;
            Changed();
            if (withChildren) foreach (var child in GetComponentsInChildren<ParticleSystem>()) if (child != this) child.Play(false);
        }

        public void Stop() => Stop(true);
        public void Stop(bool withChildren) => Stop(withChildren, ParticleSystemStopBehavior.StopEmitting);

        public void Stop(bool withChildren, ParticleSystemStopBehavior stopBehavior)
        {
            isPlaying = false;
            isPaused = false;
            if (stopBehavior == ParticleSystemStopBehavior.StopEmittingAndClear) { particleCount = 0; pendingEmission=0; }
            Changed();
            if (withChildren) foreach (var child in GetComponentsInChildren<ParticleSystem>()) if (child != this) child.Stop(false, stopBehavior);
        }

        public void Pause() => Pause(true);

        public void Pause(bool withChildren)
        {
            isPlaying = false;
            isPaused = true;
            Changed();
            if (withChildren) foreach (var child in GetComponentsInChildren<ParticleSystem>()) if (child != this) child.Pause(false);
        }

        public void Clear() => Clear(true);

        public void Clear(bool withChildren)
        {
            particleCount = 0;
            pendingEmission=0;
            Changed();
            if (withChildren) foreach (var child in GetComponentsInChildren<ParticleSystem>()) if (child != this) child.Clear(false);
        }

        public void Emit(int count)
        {
            if(emitCallback!=null) emitCallback(Math.Max(0,count));
            else pendingEmission += Math.Max(0,count);
            Changed();
        }

        public void Simulate(float t) => Simulate(t, true, true);
        public void Simulate(float t, bool withChildren) => Simulate(t, withChildren, true);

        public void Simulate(float t, bool withChildren, bool restart)
        {
            time = restart ? t : time + t;
            Changed();
        }

        public bool IsAlive() => IsAlive(true);
        public bool IsAlive(bool withChildren)
        {
            if (particleCount > 0 || pendingEmission > 0 || ((isPlaying || isPaused)
                && (m_Main.loop || time < m_Main.startDelay.Evaluate(0) + m_Main.duration))) return true;
            if (withChildren)
                foreach (var child in GetComponentsInChildren<ParticleSystem>())
                    if (child != this && child.IsAlive(false)) return true;
            return false;
        }

        internal void CheckCompletion()
        {
            if (isPaused || particleCount != 0 || pendingEmission != 0 || !stopNotificationArmed) return;
            if (isPlaying && (m_Main.loop || time < m_Main.startDelay.Evaluate(0) + m_Main.duration)) return;
            isPlaying = false;
            stopNotificationArmed = false;
            stopNotificationPending = true;
        }

        internal void DispatchCompletion()
        {
            if (destroyed || !stopNotificationPending) return;
            stopNotificationPending = false;
            switch (m_Main.stopAction)
            {
                case ParticleSystemStopAction.Destroy: Object.Destroy(gameObject); break;
                case ParticleSystemStopAction.Disable: gameObject.SetActive(false); break;
                case ParticleSystemStopAction.Callback:
                    foreach (var receiver in GetComponents<MonoBehaviour>())
                        if (receiver && receiver.isActiveAndEnabled)
                            Lifecycle.Safe(MessageCache.For(receiver.GetType()).OnParticleSystemStopped, receiver);
                    break;
            }
        }

        internal override void HostEnable()
        {
            if (m_Main.playOnAwake) Play(false);
            RenderHost.Current?.ComponentEnabled(this);
        }

        // Switching the object off ends its effects at once, and whether they start again
        // with it is up to playOnAwake (measured in Unity 2018.1.9f2). No stop action follows.
        internal override void HostDisable()
        {
            isPlaying = isPaused = false;
            particleCount = pendingEmission = 0;
            stopNotificationArmed = stopNotificationPending = false;
            Changed();
            RenderHost.Current?.ComponentDisabled(this);
        }
        internal override void HostDestroy() => RenderHost.Current?.ComponentDestroyed(this);

        public struct MainModule
        {
            readonly ParticleSystem system;
            internal MainModule(ParticleSystem system) { this.system = system; }
            MainState s => system.m_Main;

            public float duration { get => s.duration; set { s.duration = value; system.Changed(); } }
            public bool loop { get => s.loop; set { s.loop = value; system.Changed(); } }
            public bool playOnAwake { get => s.playOnAwake; set => s.playOnAwake = value; }
            public bool prewarm { get => s.prewarm; set => s.prewarm = value; }
            public float simulationSpeed { get => s.simulationSpeed; set { s.simulationSpeed = value; system.Changed(); } }
            public MinMaxCurve startLifetime { get => s.startLifetime; set { s.startLifetime = value; system.Changed(); } }
            public MinMaxCurve startSpeed { get => s.startSpeed; set { s.startSpeed = value; system.Changed(); } }
            public MinMaxCurve startSize { get => s.startSize; set { s.startSize = value; system.Changed(); } }
            public MinMaxCurve startRotation { get => s.startRotation; set { s.startRotation = value; system.Changed(); } }
            public MinMaxCurve startDelay { get => s.startDelay; set { s.startDelay = value; system.Changed(); } }
            public MinMaxCurve gravityModifier { get => s.gravityModifier; set { s.gravityModifier = value; system.Changed(); } }
            // Unity stores a constant and a curve multiplier in the same serialized scalar,
            // so the multiplier reads and replaces it (Player sets the swirl's to 0.2 x size).
            public float gravityModifierMultiplier
            {
                get => s.gravityModifier.mode is ParticleSystemCurveMode.Constant or ParticleSystemCurveMode.TwoConstants ? s.gravityModifier.constantMax : s.gravityModifier.curveMultiplier;
                set
                {
                    var curve = s.gravityModifier;
                    if (curve.mode == ParticleSystemCurveMode.Constant) curve.constantMin = curve.constantMax = value;
                    else if (curve.mode == ParticleSystemCurveMode.TwoConstants) curve.constantMax = value;
                    else curve.curveMultiplier = value;
                    s.gravityModifier = curve; s.gravityModifierValue = value; system.Changed();
                }
            }
            public MinMaxGradient startColor { get => s.startColor; set { s.startColor = value; system.Changed(); } }
            public int maxParticles { get => s.maxParticles; set { s.maxParticles = value; system.Changed(); } }
            public ParticleSystemSimulationSpace simulationSpace { get => s.simulationSpace; set { s.simulationSpace = value; system.Changed(); } }
            public Transform customSimulationSpace { get => system.m_CustomSimulationSpace; set { system.m_CustomSimulationSpace = value; system.Changed(); } }
            public ParticleSystemScalingMode scalingMode { get => s.scalingMode; set { s.scalingMode = value; system.Changed(); } }
            public bool useUnscaledTime { get => s.useUnscaledTime; set => s.useUnscaledTime = value; }
            public ParticleSystemStopAction stopAction { get => s.stopAction; set => s.stopAction = value; }
            public float startSizeMultiplier { get => s.startSize.constantMax; set { s.startSize = value; system.Changed(); } }
            public float startLifetimeMultiplier { get => s.startLifetime.constantMax; set { s.startLifetime = value; system.Changed(); } }
            public float startSpeedMultiplier { get => s.startSpeed.constantMax; set { s.startSpeed = value; system.Changed(); } }
        }

        public struct EmissionModule
        {
            readonly ParticleSystem system;
            internal EmissionModule(ParticleSystem system) { this.system = system; }
            EmissionState s => system.m_Emission;

            public bool enabled { get => s.enabled; set { s.enabled = value; system.Changed(); } }
            public MinMaxCurve rateOverTime { get => s.rateOverTime; set { s.rateOverTime = value; system.Changed(); } }
            public float rateOverTimeMultiplier { get => s.rateOverTime.constantMax; set { s.rateOverTime = value; system.Changed(); } }
            public MinMaxCurve rateOverDistance { get => s.rateOverDistance; set { s.rateOverDistance = value; system.Changed(); } }
            public int burstCount => 0;
            public void SetBursts(Burst[] bursts) { }
        }

        public struct Burst
        {
            public float time { get; set; }
            public short minCount { get; set; }
            public short maxCount { get; set; }
            public Burst(float time, short count) { this.time = time; minCount = maxCount = count; }
        }
    }

    public sealed class ParticleSystemRenderer : Renderer
    {
        /// Serialized renderer settings, kept for the host's particle renderer.
        [SerializeField] RenderSourceData m_RenderSource;
        public object source { get => m_RenderSource?.Value; set => m_RenderSource = value == null ? null : new RenderSourceData(value); }
        public Mesh mesh;
        public float maxParticleSize = 0.5f;
        public float minParticleSize;
        public float sortingFudge;
    }
}

namespace UnityEngine
{
    public sealed partial class ParticleSystem
    {
        public struct Particle
        {
            public Vector3 position { get; set; }
            public Vector3 velocity { get; set; }
            public float remainingLifetime { get; set; }
            public float startLifetime { get; set; }
            Vector3 size_,rotation_;
            public float startSize { get => size_.x; set => size_=Vector3.one*value; }
            public Vector3 startSize3D { get => size_; set => size_=value; }
            public float rotation { get => rotation_.z; set => rotation_=new Vector3(0,0,value); }
            public Vector3 rotation3D { get => rotation_; set => rotation_=value; }
            public Color32 startColor { get; set; }
            public Color32 color { get => startColor; set => startColor = value; }
            public uint randomSeed { get; set; }
            /// Seconds lived, counted up: a long life's remainder is too coarse to subtract from.
            internal float elapsed;
        }

        /// Live particle state, mirrored by the host renderer each frame.
        [NonSerialized] internal Particle[] particles = Array.Empty<Particle>();

        public int GetParticles(Particle[] destination)
        {
            var count = Math.Min(destination.Length, Math.Min(particleCount, particles.Length));
            Array.Copy(particles, destination, count);
            return count;
        }

        public void SetParticles(Particle[] source, int size)
        {
            if (particles.Length < size) particles = new Particle[size];
            Array.Copy(source, particles, size);
            particleCount = size;
            Changed();
        }
    }
}
