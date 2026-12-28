// SPDX-License-Identifier: MIT
using System;

namespace UnityEngine
{
    public static class Mathf
    {
        public const float PI = (float)Math.PI;
        public const float Infinity = float.PositiveInfinity;
        public const float NegativeInfinity = float.NegativeInfinity;
        public const float Deg2Rad = PI * 2f / 360f;
        public const float Rad2Deg = 1f / Deg2Rad;
        // Desktop players don't flush denormals, so Epsilon is the smallest denormal.
        public static readonly float Epsilon = float.Epsilon;

        public static float Sin(float f) => (float)Math.Sin(f);
        public static float Cos(float f) => (float)Math.Cos(f);
        public static float Tan(float f) => (float)Math.Tan(f);
        public static float Asin(float f) => (float)Math.Asin(f);
        public static float Acos(float f) => (float)Math.Acos(f);
        public static float Atan(float f) => (float)Math.Atan(f);
        public static float Atan2(float y, float x) => (float)Math.Atan2(y, x);
        public static float Sqrt(float f) => (float)Math.Sqrt(f);
        public static float Abs(float f) => Math.Abs(f);
        public static int Abs(int value) => Math.Abs(value);
        public static float Pow(float f, float p) => (float)Math.Pow(f, p);
        public static float Exp(float power) => (float)Math.Exp(power);
        public static float Log(float f, float p) => (float)Math.Log(f, p);
        public static float Log(float f) => (float)Math.Log(f);
        public static float Log10(float f) => (float)Math.Log10(f);
        public static float Ceil(float f) => (float)Math.Ceiling(f);
        public static float Floor(float f) => (float)Math.Floor(f);
        public static float Round(float f) => (float)Math.Round(f);
        public static int CeilToInt(float f) => (int)Math.Ceiling(f);
        public static int FloorToInt(float f) => (int)Math.Floor(f);
        public static int RoundToInt(float f) => (int)Math.Round(f);
        public static float Sign(float f) => f >= 0f ? 1f : -1f;

        public static float Min(float a, float b) => a < b ? a : b;
        public static int Min(int a, int b) => a < b ? a : b;
        public static float Max(float a, float b) => a > b ? a : b;
        public static int Max(int a, int b) => a > b ? a : b;

        public static float Min(params float[] values)
        {
            if (values.Length == 0) return 0f;
            var m = values[0];
            for (var i = 1; i < values.Length; i++) if (values[i] < m) m = values[i];
            return m;
        }

        public static int Min(params int[] values)
        {
            if (values.Length == 0) return 0;
            var m = values[0];
            for (var i = 1; i < values.Length; i++) if (values[i] < m) m = values[i];
            return m;
        }

        public static float Max(params float[] values)
        {
            if (values.Length == 0) return 0f;
            var m = values[0];
            for (var i = 1; i < values.Length; i++) if (values[i] > m) m = values[i];
            return m;
        }

        public static int Max(params int[] values)
        {
            if (values.Length == 0) return 0;
            var m = values[0];
            for (var i = 1; i < values.Length; i++) if (values[i] > m) m = values[i];
            return m;
        }

        public static float Clamp(float value, float min, float max) => value < min ? min : value > max ? max : value;
        public static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;
        public static float Clamp01(float value) => value < 0f ? 0f : value > 1f ? 1f : value;

        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
        public static float LerpUnclamped(float a, float b, float t) => a + (b - a) * t;

        public static float LerpAngle(float a, float b, float t) => a + DeltaAngle(a, b) * Clamp01(t);

        public static float MoveTowards(float current, float target, float maxDelta)
        {
            var gap = target - current;
            if (Math.Abs(gap) <= maxDelta) return target;
            return gap < 0f ? current - maxDelta : current + maxDelta;
        }

        public static float MoveTowardsAngle(float current, float target, float maxDelta)
        {
            var turn = DeltaAngle(current, target);
            if (Math.Abs(turn) < maxDelta) return target;
            return turn < 0f ? current - maxDelta : current + maxDelta;
        }

        public static float SmoothStep(float from, float to, float t)
        {
            t = Clamp01(t);
            return from + (to - from) * (t * t * (3f - 2f * t));
        }

        public static bool Approximately(float a, float b)
        {
            var apart = Math.Abs(a - b);
            return apart < 1E-06f * Math.Max(Math.Abs(a), Math.Abs(b)) || apart < 8f * float.Epsilon;
        }

        public static float Repeat(float t, float length)
        {
            var rest = t % length;
            return rest < 0f ? rest + length : rest;
        }

        public static float PingPong(float t, float length)
        {
            // A tent: the top is in the middle of a stretch of twice the length.
            return length - Math.Abs(Repeat(t, 2f * length) - length);
        }

        public static float InverseLerp(float a, float b, float value) =>
            a != b ? Clamp01((value - a) / (b - a)) : 0f;

        public static float DeltaAngle(float current, float target)
        {
            var turn = Repeat(target - current, 360f);
            return turn > 180f ? turn - 360f : turn;
        }

        public static bool IsPowerOfTwo(int value) => value > 0 && (value & (value - 1)) == 0;

        public static int NextPowerOfTwo(int value)
        {
            value--;
            value |= value >> 1;
            value |= value >> 2;
            value |= value >> 4;
            value |= value >> 8;
            value |= value >> 16;
            return value + 1;
        }

        public static int ClosestPowerOfTwo(int value)
        {
            var next = NextPowerOfTwo(value);
            var previous = next >> 1;
            return value - previous < next - value ? previous : next;
        }

        public static float GammaToLinearSpace(float value) =>
            value <= 0.04045f ? value / 12.92f : Pow((value + 0.055f) / 1.055f, 2.4f);

        public static float LinearToGammaSpace(float value) =>
            value <= 0.0031308f ? value * 12.92f : 1.055f * Pow(value, 1f / 2.4f) - 0.055f;

        public static float PerlinNoise(float x, float y) => Perlin.Noise(x, y);
    }

    // Improved Perlin noise remapped to roughly [0, 1], as Unity's PerlinNoise is.
    static class Perlin
    {
        static readonly int[] permutation = Build();

        static int[] Build()
        {
            var basis = new int[256];
            var random = new System.Random(0);
            for (var i = 0; i < 256; i++) basis[i] = i;
            for (var i = 255; i > 0; i--)
            {
                var j = random.Next(i + 1);
                (basis[i], basis[j]) = (basis[j], basis[i]);
            }
            var table = new int[512];
            for (var i = 0; i < 512; i++) table[i] = basis[i & 255];
            return table;
        }

        static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);

        static float Grad(int hash, float x, float y) =>
            ((hash & 1) == 0 ? x : -x) + ((hash & 2) == 0 ? y : -y);

        public static float Noise(float x, float y)
        {
            var xi = (int)Math.Floor(x) & 255;
            var yi = (int)Math.Floor(y) & 255;
            x -= (float)Math.Floor(x);
            y -= (float)Math.Floor(y);
            var u = Fade(x);
            var v = Fade(y);
            var p = permutation;
            int a = p[xi] + yi, b = p[xi + 1] + yi;
            var value = Mathf.LerpUnclamped(
                Mathf.LerpUnclamped(Grad(p[a], x, y), Grad(p[b], x - 1f, y), u),
                Mathf.LerpUnclamped(Grad(p[a + 1], x, y - 1f), Grad(p[b + 1], x - 1f, y - 1f), u),
                v);
            return Mathf.Clamp01((value + 1f) * 0.5f);
        }
    }
}
