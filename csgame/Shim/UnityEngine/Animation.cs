// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;

namespace UnityEngine
{
    public enum AnimatorCullingMode { AlwaysAnimate, CullUpdateTransforms, CullCompletely }
    public enum AnimatorUpdateMode { Normal, AnimatePhysics, UnscaledTime }
    public enum AnimatorControllerParameterType { Float = 1, Int = 3, Bool = 4, Trigger = 9 }

    public sealed class AnimationEvent
    {
        public float time { get; set; }
        public string functionName { get; set; } = "";
        public string stringParameter { get; set; } = "";
        public float floatParameter { get; set; }
        public int intParameter { get; set; }
        public Object objectReferenceParameter { get; set; }
        public SendMessageOptions messageOptions { get; set; }
        public bool isFiredByAnimator { get; internal set; }
        public bool isFiredByLegacy => false;
        public AnimatorStateInfo animatorStateInfo { get; internal set; }
        internal AnimationEvent Copy() => (AnimationEvent)MemberwiseClone();
    }

    public struct AnimatorStateInfo
    {
        internal int m_FullPath, m_Name, m_Path;
        internal float m_NormalizedTime, m_Length, m_Speed, m_SpeedMultiplier;
        internal bool m_Loop;
        internal int m_Tag;

        public bool IsName(string name)
        {
            var hash = Animator.StringToHash(name);
            return hash == m_FullPath || hash == m_Name || hash == m_Path;
        }

        public int fullPathHash => m_FullPath;
        public int shortNameHash => m_Name;
        [Obsolete] public int nameHash => m_Path;
        public float normalizedTime => m_NormalizedTime;
        public float length => m_Length;
        public float speed => m_Speed;
        public float speedMultiplier => m_SpeedMultiplier;
        public int tagHash => m_Tag;
        public bool loop => m_Loop;
        public bool IsTag(string tag) => Animator.StringToHash(tag) == m_Tag;
    }

    public struct AnimatorTransitionInfo
    {
        internal int m_FullPath, m_Name;
        internal float m_NormalizedTime;
        public int fullPathHash => m_FullPath;
        public int nameHash => m_Name;
        public float normalizedTime => m_NormalizedTime;
        public bool IsName(string name) => Animator.StringToHash(name) == m_Name;
    }

    public class AnimatorControllerParameter
    {
        public string name { get; set; }
        public AnimatorControllerParameterType type { get; set; }
        public float defaultFloat { get; set; }
        public int defaultInt { get; set; }
        public bool defaultBool { get; set; }
        public int nameHash => Animator.StringToHash(name);
    }

    /// State-machine evaluation lives behind this interface, implemented by
    /// the host from the retail AnimatorController data.
    public interface IAnimatorBackend
    {
        void Play(Animator animator, int stateHash, int layer, float normalizedTime);
        void CrossFade(Animator animator, int stateHash, float duration, int layer, float normalizedTime, bool fixedTime);
        AnimatorStateInfo GetState(Animator animator, int layer, bool next);
        bool IsInTransition(Animator animator, int layer);
        bool HasState(Animator animator, int layer, int stateHash);
        void Update(Animator animator, float deltaTime);
        void Rebind(Animator animator);
        void Disabled(Animator animator);
        StateMachineBehaviour[] GetBehaviours(Animator animator);
    }

    public sealed class Animator : HostedBehaviour
    {
        public static IAnimatorBackend backend;

        [SerializeField] RuntimeAnimatorController m_Controller;
        [NonSerialized] public object hostData;
        [NonSerialized] internal readonly Dictionary<int, float> floats = new();
        [NonSerialized] internal readonly Dictionary<int, int> ints = new();
        [NonSerialized] internal readonly Dictionary<int, bool> bools = new();
        [NonSerialized] internal readonly HashSet<int> triggers = new();
        [NonSerialized] readonly Dictionary<int, float> layerWeights = new();

        public RuntimeAnimatorController runtimeAnimatorController
        {
            get => m_Controller;
            set { m_Controller = value; backend?.Rebind(this); }
        }

        public float speed { get; set; } = 1f;
        public bool applyRootMotion { get; set; }
        public AnimatorCullingMode cullingMode { get; set; }
        // A serialized field, as in Unity: Instantiate copies it (the 2-player pause's idling characters).
        [SerializeField] AnimatorUpdateMode m_UpdateMode;
        public AnimatorUpdateMode updateMode { get => m_UpdateMode; set => m_UpdateMode = value; }
        public bool isInitialized => m_Controller != null;
        public bool hasBoundPlayables => m_Controller != null;
        public int layerCount => 1;
        public Avatar avatar { get; set; }
        public bool keepAnimatorControllerStateOnDisable { get; set; }
        public bool logWarnings { get; set; } = true;
        public bool fireEvents { get; set; } = true;
        public AnimatorControllerParameter[] parameters { get; internal set; } = Array.Empty<AnimatorControllerParameter>();
        public int parameterCount => parameters.Length;

        // Unity's StringToHash is CRC32 of the UTF-8 string.
        public static int StringToHash(string name) => AppendHash(0, name);

        static readonly uint[] crcTable = BuildCrcTable();
        static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < table.Length; i++)
            {
                uint crc = i;
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
                table[i] = crc;
            }
            return table;
        }

        // Continue the CRC of a hierarchy path without rebuilding each prefix.
        internal static int AppendHash(int prefix, string suffix)
        {
            uint crc = ~(uint)prefix;
            if (suffix != null)
                for (int i = 0; i < suffix.Length; i++)
                {
                    char c = suffix[i];
                    if (c <= 0x7f)
                    {
                        crc = (crc >> 8) ^ crcTable[(byte)(crc ^ c)];
                        continue;
                    }
                    foreach (byte b in System.Text.Encoding.UTF8.GetBytes(suffix.Substring(i)))
                        crc = (crc >> 8) ^ crcTable[(byte)(crc ^ b)];
                    break;
                }
            return (int)~crc;
        }

        public void Play(string stateName) => Play(StringToHash(stateName), -1, float.NegativeInfinity);
        public void Play(string stateName, int layer) => Play(StringToHash(stateName), layer, float.NegativeInfinity);
        public void Play(string stateName, int layer, float normalizedTime) => Play(StringToHash(stateName), layer, normalizedTime);
        public void Play(int stateNameHash) => Play(stateNameHash, -1, float.NegativeInfinity);
        public void Play(int stateNameHash, int layer) => Play(stateNameHash, layer, float.NegativeInfinity);
        public void Play(int stateNameHash, int layer, float normalizedTime) => backend?.Play(this, stateNameHash, layer, normalizedTime);

        public void PlayInFixedTime(string stateName, int layer = -1, float fixedTime = float.NegativeInfinity) =>
            backend?.CrossFade(this, StringToHash(stateName), 0f, layer, fixedTime, true);

        public void CrossFade(string stateName, float normalizedTransitionDuration) => CrossFade(StringToHash(stateName), normalizedTransitionDuration, -1, float.NegativeInfinity);
        public void CrossFade(string stateName, float normalizedTransitionDuration, int layer) => CrossFade(StringToHash(stateName), normalizedTransitionDuration, layer, float.NegativeInfinity);
        public void CrossFade(string stateName, float normalizedTransitionDuration, int layer, float normalizedTimeOffset) => CrossFade(StringToHash(stateName), normalizedTransitionDuration, layer, normalizedTimeOffset);
        public void CrossFade(int stateHashName, float normalizedTransitionDuration, int layer = -1, float normalizedTimeOffset = float.NegativeInfinity) =>
            backend?.CrossFade(this, stateHashName, normalizedTransitionDuration, layer, normalizedTimeOffset, false);
        public void CrossFadeInFixedTime(string stateName, float fixedTransitionDuration, int layer = -1, float fixedTimeOffset = 0f) =>
            backend?.CrossFade(this, StringToHash(stateName), fixedTransitionDuration, layer, fixedTimeOffset, true);

        public AnimatorStateInfo GetCurrentAnimatorStateInfo(int layerIndex) => backend?.GetState(this, layerIndex, false) ?? default;
        public AnimatorStateInfo GetNextAnimatorStateInfo(int layerIndex) => backend?.GetState(this, layerIndex, true) ?? default;
        public AnimatorTransitionInfo GetAnimatorTransitionInfo(int layerIndex) => default;
        public bool IsInTransition(int layerIndex) => backend?.IsInTransition(this, layerIndex) ?? false;
        public bool HasState(int layerIndex, int stateID) => backend?.HasState(this, layerIndex, stateID) ?? false;
        public void Update(float deltaTime) => backend?.Update(this, deltaTime);
        public void Rebind() => backend?.Rebind(this);
        // As in Unity: switching the component off only pauses it, so it goes on
        // where it was (REROLL does that to every prop out of view). Deactivating
        // its GameObject, or a parent, drops the state: it comes back in its default
        // state at time zero with default parameters.
        internal override void HostDisable()
        {
            if (!keepAnimatorControllerStateOnDisable && !gameObject.activeInHierarchy) backend?.Disabled(this);
        }
        public T[] GetBehaviours<T>() where T : StateMachineBehaviour
        {
            var result = new List<T>();
            foreach (var behaviour in backend?.GetBehaviours(this) ?? Array.Empty<StateMachineBehaviour>()) if (behaviour is T value) result.Add(value);
            return result.ToArray();
        }
        public T GetBehaviour<T>() where T : StateMachineBehaviour
        {
            foreach (var behaviour in GetBehaviours<T>()) return behaviour;
            return null;
        }

        public float GetLayerWeight(int layerIndex) => layerWeights.TryGetValue(layerIndex, out var w) ? w : layerIndex == 0 ? 1f : 0f;
        public void SetLayerWeight(int layerIndex, float weight) => layerWeights[layerIndex] = weight;
        public int GetLayerIndex(string layerName) => 0;
        public string GetLayerName(int layerIndex) => "Base Layer";

        public float GetFloat(string name) => GetFloat(StringToHash(name));
        public float GetFloat(int id) => floats.TryGetValue(id, out var v) ? v : 0f;
        public void SetFloat(string name, float value) => floats[StringToHash(name)] = value;
        public void SetFloat(int id, float value) => floats[id] = value;
        public void SetFloat(string name, float value, float dampTime, float deltaTime) => SetFloat(name, value);
        public int GetInteger(string name) => GetInteger(StringToHash(name));
        public int GetInteger(int id) => ints.TryGetValue(id, out var v) ? v : 0;
        public void SetInteger(string name, int value) => ints[StringToHash(name)] = value;
        public void SetInteger(int id, int value) => ints[id] = value;
        public bool GetBool(string name) => GetBool(StringToHash(name));
        public bool GetBool(int id) => bools.TryGetValue(id, out var v) && v;
        public void SetBool(string name, bool value) => bools[StringToHash(name)] = value;
        public void SetBool(int id, bool value) => bools[id] = value;
        public void SetTrigger(string name) => triggers.Add(StringToHash(name));
        public void SetTrigger(int id) => triggers.Add(id);
        public void ResetTrigger(string name) => triggers.Remove(StringToHash(name));
        public void ResetTrigger(int id) => triggers.Remove(id);

        public Transform GetBoneTransform(HumanBodyBones humanBoneId) => null;
        public void StopPlayback() { }
        public void StartPlayback() { }
    }

    public enum HumanBodyBones { Hips, LeftUpperLeg, RightUpperLeg, LeftLowerLeg, RightLowerLeg, LeftFoot, RightFoot, Spine, Chest, Neck, Head }

    public sealed class Avatar : Object
    {
        public bool isValid => true;
        public bool isHuman => false;
    }

    public abstract class StateMachineBehaviour : ScriptableObject
    {
        public virtual void OnStateEnter(Animator animator, AnimatorStateInfo stateInfo, int layerIndex) { }
        public virtual void OnStateUpdate(Animator animator, AnimatorStateInfo stateInfo, int layerIndex) { }
        public virtual void OnStateExit(Animator animator, AnimatorStateInfo stateInfo, int layerIndex) { }
        public virtual void OnStateMove(Animator animator, AnimatorStateInfo stateInfo, int layerIndex) { }
        public virtual void OnStateIK(Animator animator, AnimatorStateInfo stateInfo, int layerIndex) { }
        public virtual void OnStateMachineEnter(Animator animator, int stateMachinePathHash) { }
        public virtual void OnStateMachineExit(Animator animator, int stateMachinePathHash) { }
    }

    /// Legacy Animation component.
    public sealed class Animation : HostedBehaviour
    {
        public AnimationClip clip { get; set; }
        public bool playAutomatically { get; set; } = true;
        public WrapMode wrapMode { get; set; }
        public bool isPlaying { get; internal set; }
        public bool Play() { isPlaying = clip != null; return isPlaying; }
        public bool Play(string animation) { isPlaying = true; return true; }
        public void Stop() => isPlaying = false;
        public void Stop(string name) => isPlaying = false;
        public bool IsPlaying(string name) => isPlaying;
        public void CrossFade(string animation) => Play(animation);
        public void CrossFade(string animation, float fadeLength) => Play(animation);
    }

    [Serializable]
    public struct Keyframe
    {
        float m_Time, m_Value, m_InTangent, m_OutTangent;

        public Keyframe(float time, float value) { m_Time = time; m_Value = value; m_InTangent = 0f; m_OutTangent = 0f; }

        public Keyframe(float time, float value, float inTangent, float outTangent)
        {
            m_Time = time; m_Value = value; m_InTangent = inTangent; m_OutTangent = outTangent;
        }

        public float time { get => m_Time; set => m_Time = value; }
        public float value { get => m_Value; set => m_Value = value; }
        public float inTangent { get => m_InTangent; set => m_InTangent = value; }
        public float outTangent { get => m_OutTangent; set => m_OutTangent = value; }
    }

    /// Hermite curve evaluation matching Unity's non-weighted keys.
    [Serializable]
    public sealed class AnimationCurve
    {
        [SerializeField] Keyframe[] m_Curve = Array.Empty<Keyframe>();
        public WrapMode preWrapMode { get; set; } = WrapMode.ClampForever;
        public WrapMode postWrapMode { get; set; } = WrapMode.ClampForever;

        public AnimationCurve() { }
        public AnimationCurve(params Keyframe[] keys) { m_Curve = keys ?? Array.Empty<Keyframe>(); }

        public Keyframe[] keys { get => (Keyframe[])m_Curve.Clone(); set => m_Curve = (Keyframe[])value.Clone(); }
        public int length => m_Curve.Length;
        public Keyframe this[int index] => m_Curve[index];

        public int AddKey(float time, float value) => AddKey(new Keyframe(time, value));

        public int AddKey(Keyframe key)
        {
            var list = new List<Keyframe>(m_Curve);
            var index = list.FindIndex(k => k.time > key.time);
            if (index < 0) index = list.Count;
            list.Insert(index, key);
            m_Curve = list.ToArray();
            return index;
        }

        public float Evaluate(float time)
        {
            var keysArray = m_Curve;
            if (keysArray.Length == 0) return 0f;
            if (keysArray.Length == 1) return keysArray[0].value;
            var first = keysArray[0];
            var last = keysArray[keysArray.Length - 1];
            var span = last.time - first.time;
            if (time < first.time)
            {
                if (preWrapMode == WrapMode.Loop && span > 0f) time = last.time - Mathf.Repeat(first.time - time, span);
                else if (preWrapMode == WrapMode.PingPong && span > 0f) time = first.time + Mathf.PingPong(first.time - time, span);
                else return first.value;
            }
            else if (time > last.time)
            {
                if (postWrapMode == WrapMode.Loop && span > 0f) time = first.time + Mathf.Repeat(time - first.time, span);
                else if (postWrapMode == WrapMode.PingPong && span > 0f) time = first.time + Mathf.PingPong(time - first.time, span);
                else return last.value;
            }
            for (var i = 0; i < keysArray.Length - 1; i++)
            {
                var a = keysArray[i];
                var b = keysArray[i + 1];
                if (time > b.time) continue;
                var dt = b.time - a.time;
                if (dt <= 0f) return b.value;
                if (float.IsInfinity(a.outTangent) || float.IsInfinity(b.inTangent)) return a.value;
                var t = (time - a.time) / dt;
                float t2 = t * t, t3 = t2 * t;
                var h00 = 2f * t3 - 3f * t2 + 1f;
                var h10 = t3 - 2f * t2 + t;
                var h01 = -2f * t3 + 3f * t2;
                var h11 = t3 - t2;
                return h00 * a.value + h10 * dt * a.outTangent + h01 * b.value + h11 * dt * b.inTangent;
            }
            return last.value;
        }

        public static AnimationCurve Linear(float timeStart, float valueStart, float timeEnd, float valueEnd)
        {
            var slope = (valueEnd - valueStart) / (timeEnd - timeStart);
            return new AnimationCurve(new Keyframe(timeStart, valueStart, 0f, slope), new Keyframe(timeEnd, valueEnd, slope, 0f));
        }

        public static AnimationCurve EaseInOut(float timeStart, float valueStart, float timeEnd, float valueEnd) =>
            new(new Keyframe(timeStart, valueStart, 0f, 0f), new Keyframe(timeEnd, valueEnd, 0f, 0f));

        public static AnimationCurve Constant(float timeStart, float timeEnd, float value) =>
            new(new Keyframe(timeStart, value, 0f, 0f), new Keyframe(timeEnd, value, 0f, 0f));
    }

    [Serializable]
    public struct GradientColorKey
    {
        public Color color;
        public float time;
        public GradientColorKey(Color col, float time) { color = col; this.time = time; }
    }

    [Serializable]
    public struct GradientAlphaKey
    {
        public float alpha;
        public float time;
        public GradientAlphaKey(float alpha, float time) { this.alpha = alpha; this.time = time; }
    }

    public enum GradientMode { Blend, Fixed }

    [Serializable]
    public sealed class Gradient
    {
        [SerializeField] GradientColorKey[] m_ColorKeys = { new(Color.white, 0f), new(Color.white, 1f) };
        [SerializeField] GradientAlphaKey[] m_AlphaKeys = { new(1f, 0f), new(1f, 1f) };

        public GradientColorKey[] colorKeys { get => m_ColorKeys; set => m_ColorKeys = value; }
        public GradientAlphaKey[] alphaKeys { get => m_AlphaKeys; set => m_AlphaKeys = value; }
        public GradientMode mode { get; set; }

        public void SetKeys(GradientColorKey[] colorKeys, GradientAlphaKey[] alphaKeys)
        {
            m_ColorKeys = colorKeys;
            m_AlphaKeys = alphaKeys;
        }

        public Color Evaluate(float time)
        {
            var c = EvaluateColor(time);
            c.a = EvaluateAlpha(time);
            return c;
        }

        Color EvaluateColor(float time)
        {
            if (m_ColorKeys.Length == 0) return Color.white;
            if (time <= m_ColorKeys[0].time) return m_ColorKeys[0].color;
            for (var i = 0; i < m_ColorKeys.Length - 1; i++)
            {
                var a = m_ColorKeys[i];
                var b = m_ColorKeys[i + 1];
                if (time > b.time) continue;
                if (mode == GradientMode.Fixed) return b.color;
                return Color.Lerp(a.color, b.color, (time - a.time) / Math.Max(1E-06f, b.time - a.time));
            }
            return m_ColorKeys[m_ColorKeys.Length - 1].color;
        }

        float EvaluateAlpha(float time)
        {
            if (m_AlphaKeys.Length == 0) return 1f;
            if (time <= m_AlphaKeys[0].time) return m_AlphaKeys[0].alpha;
            for (var i = 0; i < m_AlphaKeys.Length - 1; i++)
            {
                var a = m_AlphaKeys[i];
                var b = m_AlphaKeys[i + 1];
                if (time > b.time) continue;
                if (mode == GradientMode.Fixed) return b.alpha;
                return Mathf.Lerp(a.alpha, b.alpha, (time - a.time) / Math.Max(1E-06f, b.time - a.time));
            }
            return m_AlphaKeys[m_AlphaKeys.Length - 1].alpha;
        }
    }
}
