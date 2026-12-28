// SPDX-License-Identifier: MIT
using System;

namespace UnityEngine
{
    [Serializable]
    public struct Color : IEquatable<Color>
    {
        public float r, g, b, a;

        public Color(float r, float g, float b, float a) { this.r = r; this.g = g; this.b = b; this.a = a; }
        public Color(float r, float g, float b) { this.r = r; this.g = g; this.b = b; a = 1f; }

        public static Color red => new Color(1f, 0f, 0f, 1f);
        public static Color green => new Color(0f, 1f, 0f, 1f);
        public static Color blue => new Color(0f, 0f, 1f, 1f);
        public static Color white => new Color(1f, 1f, 1f, 1f);
        public static Color black => new Color(0f, 0f, 0f, 1f);
        public static Color yellow => new Color(1f, 0.92156863f, 0.015686275f, 1f);
        public static Color cyan => new Color(0f, 1f, 1f, 1f);
        public static Color magenta => new Color(1f, 0f, 1f, 1f);
        public static Color gray => new Color(0.5f, 0.5f, 0.5f, 1f);
        public static Color grey => new Color(0.5f, 0.5f, 0.5f, 1f);
        public static Color clear => new Color(0f, 0f, 0f, 0f);

        public float this[int index]
        {
            get => index switch { 0 => r, 1 => g, 2 => b, 3 => a, _ => throw new IndexOutOfRangeException("Invalid Color index!") };
            set
            {
                switch (index)
                {
                    case 0: r = value; break;
                    case 1: g = value; break;
                    case 2: b = value; break;
                    case 3: a = value; break;
                    default: throw new IndexOutOfRangeException("Invalid Color index!");
                }
            }
        }

        public float grayscale => 0.299f * r + 0.587f * g + 0.114f * b;
        public float maxColorComponent => Math.Max(Math.Max(r, g), b);
        public Color linear => new Color(Mathf.GammaToLinearSpace(r), Mathf.GammaToLinearSpace(g), Mathf.GammaToLinearSpace(b), a);
        public Color gamma => new Color(Mathf.LinearToGammaSpace(r), Mathf.LinearToGammaSpace(g), Mathf.LinearToGammaSpace(b), a);

        public static Color Lerp(Color a, Color b, float t) => LerpUnclamped(a, b, Mathf.Clamp01(t));

        public static Color LerpUnclamped(Color a, Color b, float t) =>
            new Color(a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t, a.a + (b.a - a.a) * t);

        public static void RGBToHSV(Color rgbColor, out float H, out float S, out float V)
        {
            var max = rgbColor.maxColorComponent;
            var min = Math.Min(Math.Min(rgbColor.r, rgbColor.g), rgbColor.b);
            var delta = max - min;
            V = max;
            S = max > 0f ? delta / max : 0f;
            if (delta <= 0f) { H = 0f; return; }
            float hue;
            if (max == rgbColor.r) hue = (rgbColor.g - rgbColor.b) / delta;
            else if (max == rgbColor.g) hue = 2f + (rgbColor.b - rgbColor.r) / delta;
            else hue = 4f + (rgbColor.r - rgbColor.g) / delta;
            hue /= 6f;
            H = hue < 0f ? hue + 1f : hue;
        }

        public static Color HSVToRGB(float H, float S, float V)
        {
            if (S <= 0f) return new Color(V, V, V, 1f);
            var h = (H - (float)Math.Floor(H)) * 6f;
            var sector = (int)Math.Floor(h);
            var f = h - sector;
            float p = V * (1f - S), q = V * (1f - S * f), t = V * (1f - S * (1f - f));
            return sector switch
            {
                0 => new Color(V, t, p),
                1 => new Color(q, V, p),
                2 => new Color(p, V, t),
                3 => new Color(p, q, V),
                4 => new Color(t, p, V),
                _ => new Color(V, p, q),
            };
        }

        public static Color operator +(Color a, Color b) => new Color(a.r + b.r, a.g + b.g, a.b + b.b, a.a + b.a);
        public static Color operator -(Color a, Color b) => new Color(a.r - b.r, a.g - b.g, a.b - b.b, a.a - b.a);
        public static Color operator *(Color a, Color b) => new Color(a.r * b.r, a.g * b.g, a.b * b.b, a.a * b.a);
        public static Color operator *(Color a, float b) => new Color(a.r * b, a.g * b, a.b * b, a.a * b);
        public static Color operator *(float b, Color a) => new Color(a.r * b, a.g * b, a.b * b, a.a * b);
        public static Color operator /(Color a, float b) => new Color(a.r / b, a.g / b, a.b / b, a.a / b);
        public static bool operator ==(Color lhs, Color rhs) => (Vector4)lhs == (Vector4)rhs;
        public static bool operator !=(Color lhs, Color rhs) => !(lhs == rhs);

        public static implicit operator Vector4(Color c) => new Vector4(c.r, c.g, c.b, c.a);
        public static implicit operator Color(Vector4 v) => new Color(v.x, v.y, v.z, v.w);

        public bool Equals(Color other) => r.Equals(other.r) && g.Equals(other.g) && b.Equals(other.b) && a.Equals(other.a);
        public override bool Equals(object other) => other is Color c && Equals(c);
        public override int GetHashCode() => ((Vector4)this).GetHashCode();
        public override string ToString() => $"RGBA({r:F3}, {g:F3}, {b:F3}, {a:F3})";
    }

    [Serializable]
    public struct Color32
    {
        public byte r, g, b, a;

        public Color32(byte r, byte g, byte b, byte a) { this.r = r; this.g = g; this.b = b; this.a = a; }

        public static implicit operator Color32(Color c) => new Color32(
            (byte)Math.Round(Mathf.Clamp01(c.r) * 255f), (byte)Math.Round(Mathf.Clamp01(c.g) * 255f),
            (byte)Math.Round(Mathf.Clamp01(c.b) * 255f), (byte)Math.Round(Mathf.Clamp01(c.a) * 255f));

        public static implicit operator Color(Color32 c) => new Color(c.r / 255f, c.g / 255f, c.b / 255f, c.a / 255f);

        public static Color32 Lerp(Color32 a, Color32 b, float t)
        {
            t = Mathf.Clamp01(t);
            return new Color32((byte)(a.r + (b.r - a.r) * t), (byte)(a.g + (b.g - a.g) * t), (byte)(a.b + (b.b - a.b) * t), (byte)(a.a + (b.a - a.a) * t));
        }

        public override string ToString() => $"RGBA({r}, {g}, {b}, {a})";
    }

    [Serializable]
    public struct Rect : IEquatable<Rect>
    {
        float m_XMin, m_YMin, m_Width, m_Height;

        public Rect(float x, float y, float width, float height) { m_XMin = x; m_YMin = y; m_Width = width; m_Height = height; }
        public Rect(Vector2 position, Vector2 size) { m_XMin = position.x; m_YMin = position.y; m_Width = size.x; m_Height = size.y; }

        public static Rect zero => new Rect(0f, 0f, 0f, 0f);

        public static Rect MinMaxRect(float xmin, float ymin, float xmax, float ymax) => new Rect(xmin, ymin, xmax - xmin, ymax - ymin);

        public float x { get => m_XMin; set => m_XMin = value; }
        public float y { get => m_YMin; set => m_YMin = value; }
        public float width { get => m_Width; set => m_Width = value; }
        public float height { get => m_Height; set => m_Height = value; }
        public Vector2 position { get => new Vector2(m_XMin, m_YMin); set { m_XMin = value.x; m_YMin = value.y; } }
        public Vector2 size { get => new Vector2(m_Width, m_Height); set { m_Width = value.x; m_Height = value.y; } }
        public Vector2 center
        {
            get => new Vector2(m_XMin + m_Width / 2f, m_YMin + m_Height / 2f);
            set { m_XMin = value.x - m_Width / 2f; m_YMin = value.y - m_Height / 2f; }
        }
        public Vector2 min { get => new Vector2(xMin, yMin); set { xMin = value.x; yMin = value.y; } }
        public Vector2 max { get => new Vector2(xMax, yMax); set { xMax = value.x; yMax = value.y; } }

        public float xMin
        {
            get => m_XMin;
            set
            {
                m_Width += m_XMin - value;
                m_XMin = value;
            }
        }

        public float yMin
        {
            get => m_YMin;
            set
            {
                m_Height += m_YMin - value;
                m_YMin = value;
            }
        }

        public float xMax { get => m_Width + m_XMin; set => m_Width = value - m_XMin; }
        public float yMax { get => m_Height + m_YMin; set => m_Height = value - m_YMin; }

        public void Set(float x, float y, float width, float height) { m_XMin = x; m_YMin = y; m_Width = width; m_Height = height; }

        public bool Contains(Vector2 point) => point.x >= xMin && point.x < xMax && point.y >= yMin && point.y < yMax;
        public bool Contains(Vector3 point) => Contains((Vector2)point);

        public bool Overlaps(Rect other) => other.xMax > xMin && other.xMin < xMax && other.yMax > yMin && other.yMin < yMax;

        public static bool operator ==(Rect lhs, Rect rhs) => lhs.x == rhs.x && lhs.y == rhs.y && lhs.width == rhs.width && lhs.height == rhs.height;
        public static bool operator !=(Rect lhs, Rect rhs) => !(lhs == rhs);

        public bool Equals(Rect other) => this == other;
        public override bool Equals(object other) => other is Rect r && Equals(r);
        public override int GetHashCode() => StableHash.Of(m_XMin, m_YMin, m_Width, m_Height);
        public override string ToString() => $"(x:{x:F2}, y:{y:F2}, width:{width:F2}, height:{height:F2})";
    }

    [Serializable]
    public struct Bounds : IEquatable<Bounds>
    {
        Vector3 m_Center, m_Extents;

        public Bounds(Vector3 center, Vector3 size) { m_Center = center; m_Extents = size * 0.5f; }

        public Vector3 center { get => m_Center; set => m_Center = value; }
        public Vector3 size { get => m_Extents * 2f; set => m_Extents = value * 0.5f; }
        public Vector3 extents { get => m_Extents; set => m_Extents = value; }
        public Vector3 min { get => m_Center - m_Extents; set => SetMinMax(value, max); }
        public Vector3 max { get => m_Center + m_Extents; set => SetMinMax(min, value); }

        public void SetMinMax(Vector3 min, Vector3 max)
        {
            m_Extents = (max - min) * 0.5f;
            m_Center = min + m_Extents;
        }

        public void Encapsulate(Vector3 point) => SetMinMax(Vector3.Min(min, point), Vector3.Max(max, point));

        public void Encapsulate(Bounds bounds) => SetMinMax(Vector3.Min(min, bounds.min), Vector3.Max(max, bounds.max));

        public void Expand(float amount) => m_Extents += new Vector3(amount, amount, amount) * 0.5f;

        public bool Contains(Vector3 point)
        {
            Vector3 lo = min, hi = max;
            return point.x >= lo.x && point.x <= hi.x && point.y >= lo.y && point.y <= hi.y && point.z >= lo.z && point.z <= hi.z;
        }

        public bool Intersects(Bounds bounds)
        {
            Vector3 lo = min, hi = max, otherLo = bounds.min, otherHi = bounds.max;
            return lo.x <= otherHi.x && hi.x >= otherLo.x && lo.y <= otherHi.y && hi.y >= otherLo.y && lo.z <= otherHi.z && hi.z >= otherLo.z;
        }

        public static bool operator ==(Bounds lhs, Bounds rhs) => lhs.center == rhs.center && lhs.extents == rhs.extents;
        public static bool operator !=(Bounds lhs, Bounds rhs) => !(lhs == rhs);

        public bool Equals(Bounds other) => m_Center.Equals(other.m_Center) && m_Extents.Equals(other.m_Extents);
        public override bool Equals(object other) => other is Bounds b && Equals(b);
        public override int GetHashCode() => StableHash.Add(m_Center.GetHashCode(), m_Extents.GetHashCode());
    }

    public struct Ray
    {
        Vector3 m_Origin, m_Direction;

        public Ray(Vector3 origin, Vector3 direction) { m_Origin = origin; m_Direction = direction.normalized; }

        public Vector3 origin { get => m_Origin; set => m_Origin = value; }
        public Vector3 direction { get => m_Direction; set => m_Direction = value.normalized; }
        public Vector3 GetPoint(float distance) => m_Origin + m_Direction * distance;
    }

    public struct Plane
    {
        Vector3 m_Normal;
        float m_Distance;

        public Plane(Vector3 inNormal, Vector3 inPoint)
        {
            m_Normal = inNormal.normalized;
            m_Distance = -Vector3.Dot(m_Normal, inPoint);
        }

        public Plane(Vector3 inNormal, float d) { m_Normal = inNormal.normalized; m_Distance = d; }

        public Vector3 normal { get => m_Normal; set => m_Normal = value; }
        public float distance { get => m_Distance; set => m_Distance = value; }

        public float GetDistanceToPoint(Vector3 point) => Vector3.Dot(m_Normal, point) + m_Distance;
        public bool GetSide(Vector3 point) => GetDistanceToPoint(point) > 0f;

        public bool Raycast(Ray ray, out float enter)
        {
            // How fast the ray leaves the plane on the normal's side, per unit travelled.
            var climb = Vector3.Dot(m_Normal, ray.direction);
            enter = Mathf.Approximately(climb, 0f) ? 0f : -GetDistanceToPoint(ray.origin) / climb;
            return enter > 0f;
        }
    }

    // Xorshift128, seeded as Unity does. Unity seeds from time at startup, so
    // exact sequences never mattered to players; only the distribution does.
    public static class Random
    {
        public struct State
        {
            internal uint s0, s1, s2, s3;
        }

        static State current = Seeded((int)DateTime.Now.Ticks);

        static State Seeded(int seed)
        {
            State s;
            s.s0 = (uint)seed;
            s.s1 = s.s0 * 1812433253u + 1u;
            s.s2 = s.s1 * 1812433253u + 1u;
            s.s3 = s.s2 * 1812433253u + 1u;
            return s;
        }

        public static State state { get => current; set => current = value; }

        public static void InitState(int seed) => current = Seeded(seed);

        [Obsolete("Use InitState")]
        public static int seed
        {
            get => (int)current.s0;
            set => InitState(value);
        }

        static uint Next()
        {
            var t = current.s0 ^ (current.s0 << 11);
            current.s0 = current.s1;
            current.s1 = current.s2;
            current.s2 = current.s3;
            current.s3 = current.s3 ^ (current.s3 >> 19) ^ t ^ (t >> 8);
            return current.s3;
        }

        public static float value => (Next() & 0x7FFFFF) / 8388607f;

        public static float Range(float min, float max) => min + (max - min) * value;

        public static int Range(int min, int max)
        {
            if (min == max) return min;
            if (max < min) return max + (int)(Next() % (uint)(min - max));
            return min + (int)(Next() % (uint)(max - min));
        }

        public static Vector3 insideUnitSphere
        {
            get
            {
                Vector3 v;
                do v = new Vector3(Range(-1f, 1f), Range(-1f, 1f), Range(-1f, 1f));
                while (v.sqrMagnitude > 1f);
                return v;
            }
        }

        public static Vector2 insideUnitCircle
        {
            get
            {
                Vector2 v;
                do v = new Vector2(Range(-1f, 1f), Range(-1f, 1f));
                while (v.sqrMagnitude > 1f);
                return v;
            }
        }

        public static Vector3 onUnitSphere
        {
            get
            {
                Vector3 v;
                do v = insideUnitSphere;
                while (v.sqrMagnitude < 1E-06f);
                return v.normalized;
            }
        }

        public static Quaternion rotation => Quaternion.Normalize(new Quaternion(Range(-1f, 1f), Range(-1f, 1f), Range(-1f, 1f), Range(-1f, 1f)));

        public static Color ColorHSV() => Color.HSVToRGB(value, value, value);
    }
}
