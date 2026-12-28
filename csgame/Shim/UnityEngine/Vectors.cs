// SPDX-License-Identifier: MIT
using System;

namespace UnityEngine
{
    [Serializable]
    public struct Vector3 : IEquatable<Vector3>
    {
        public const float kEpsilon = 1E-05f;

        public float x, y, z;

        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public Vector3(float x, float y) { this.x = x; this.y = y; z = 0f; }

        public float this[int index]
        {
            get => index switch { 0 => x, 1 => y, 2 => z, _ => throw new IndexOutOfRangeException("Invalid Vector3 index!") };
            set
            {
                switch (index)
                {
                    case 0: x = value; break;
                    case 1: y = value; break;
                    case 2: z = value; break;
                    default: throw new IndexOutOfRangeException("Invalid Vector3 index!");
                }
            }
        }

        public static Vector3 zero => new Vector3(0f, 0f, 0f);
        public static Vector3 one => new Vector3(1f, 1f, 1f);
        public static Vector3 up => new Vector3(0f, 1f, 0f);
        public static Vector3 down => new Vector3(0f, -1f, 0f);
        public static Vector3 left => new Vector3(-1f, 0f, 0f);
        public static Vector3 right => new Vector3(1f, 0f, 0f);
        public static Vector3 forward => new Vector3(0f, 0f, 1f);
        public static Vector3 back => new Vector3(0f, 0f, -1f);
        public static Vector3 positiveInfinity => new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        public static Vector3 negativeInfinity => new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

        public float sqrMagnitude => x * x + y * y + z * z;
        public float magnitude => (float)Math.Sqrt(x * x + y * y + z * z);
        public Vector3 normalized => Normalize(this);

        public void Set(float newX, float newY, float newZ) { x = newX; y = newY; z = newZ; }
        public void Scale(Vector3 scale) { x *= scale.x; y *= scale.y; z *= scale.z; }
        public void Normalize() => this = Normalize(this);

        public static Vector3 Normalize(Vector3 value)
        {
            var mag = Magnitude(value);
            return mag > kEpsilon ? value / mag : zero;
        }

        public static float Magnitude(Vector3 v) => (float)Math.Sqrt(v.x * v.x + v.y * v.y + v.z * v.z);
        public static float SqrMagnitude(Vector3 v) => v.x * v.x + v.y * v.y + v.z * v.z;
        public static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;

        public static Vector3 Cross(Vector3 a, Vector3 b) =>
            new Vector3(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);

        public static Vector3 Scale(Vector3 a, Vector3 b) => new Vector3(a.x * b.x, a.y * b.y, a.z * b.z);

        public static float Distance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dy = a.y - b.y, dz = a.z - b.z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        public static Vector3 Lerp(Vector3 a, Vector3 b, float t) => LerpUnclamped(a, b, Mathf.Clamp01(t));

        public static Vector3 LerpUnclamped(Vector3 a, Vector3 b, float t) =>
            new Vector3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);

        public static Vector3 Slerp(Vector3 a, Vector3 b, float t) => SlerpUnclamped(a, b, Mathf.Clamp01(t));

        // Interpolates direction spherically and length linearly.
        public static Vector3 SlerpUnclamped(Vector3 a, Vector3 b, float t)
        {
            var magA = a.magnitude;
            var magB = b.magnitude;
            if (magA < kEpsilon || magB < kEpsilon) return LerpUnclamped(a, b, t);
            var dirA = a / magA;
            var dirB = b / magB;
            var dot = Mathf.Clamp(Dot(dirA, dirB), -1f, 1f);
            var theta = (float)Math.Acos(dot) * t;
            Vector3 relative;
            if (dot < -1f + kEpsilon)
            {
                var axis = Cross(dirA, Math.Abs(dirA.x) < 0.9f ? right : up).normalized;
                relative = Quaternion.AngleAxis(theta * Mathf.Rad2Deg, axis) * dirA;
            }
            else
            {
                var ortho = (dirB - dirA * dot).normalized;
                relative = dirA * (float)Math.Cos(theta) + ortho * (float)Math.Sin(theta);
            }
            return relative * Mathf.LerpUnclamped(magA, magB, t);
        }

        public static Vector3 MoveTowards(Vector3 current, Vector3 target, float maxDistanceDelta)
        {
            var gap = target - current;
            var distance = gap.magnitude;
            if (distance == 0f || maxDistanceDelta >= 0f && distance <= maxDistanceDelta) return target;
            return current + gap / distance * maxDistanceDelta;
        }

        public static Vector3 RotateTowards(Vector3 current, Vector3 target, float maxRadiansDelta, float maxMagnitudeDelta)
        {
            var magCurrent = current.magnitude;
            var magTarget = target.magnitude;
            if (magCurrent < kEpsilon || magTarget < kEpsilon) return MoveTowards(current, target, maxMagnitudeDelta);
            var angle = (float)Math.Acos(Mathf.Clamp(Dot(current / magCurrent, target / magTarget), -1f, 1f));
            var t = angle > 0f ? Math.Min(1f, maxRadiansDelta / angle) : 1f;
            var direction = SlerpUnclamped(current / magCurrent, target / magTarget, t).normalized;
            return direction * Mathf.MoveTowards(magCurrent, magTarget, maxMagnitudeDelta);
        }

        public static Vector3 ClampMagnitude(Vector3 vector, float maxLength)
        {
            var squared = vector.sqrMagnitude;
            return squared > maxLength * maxLength ? vector * (maxLength / (float)Math.Sqrt(squared)) : vector;
        }

        public static Vector3 Project(Vector3 vector, Vector3 onNormal)
        {
            var squared = onNormal.sqrMagnitude;
            return squared == 0f ? zero : onNormal * (Dot(vector, onNormal) / squared);
        }

        public static Vector3 ProjectOnPlane(Vector3 vector, Vector3 planeNormal) => vector - Project(vector, planeNormal);

        public static Vector3 Reflect(Vector3 inDirection, Vector3 inNormal) => inDirection - inNormal * (2f * Dot(inDirection, inNormal));

        public static float Angle(Vector3 from, Vector3 to)
        {
            var lengths = (float)Math.Sqrt(from.sqrMagnitude * to.sqrMagnitude);
            if (lengths < 1E-15f) return 0f;
            // Rounding can carry the cosine just past 1, where the arc cosine is not a number.
            return Mathf.Acos(Mathf.Clamp(Dot(from, to) / lengths, -1f, 1f)) * Mathf.Rad2Deg;
        }

        public static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis)
        {
            var angle = Angle(from, to);
            return Dot(Cross(from, to), axis) < 0f ? -angle : angle;
        }

        public static Vector3 Min(Vector3 a, Vector3 b) => new Vector3(Math.Min(a.x, b.x), Math.Min(a.y, b.y), Math.Min(a.z, b.z));
        public static Vector3 Max(Vector3 a, Vector3 b) => new Vector3(Math.Max(a.x, b.x), Math.Max(a.y, b.y), Math.Max(a.z, b.z));

        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        public static Vector3 operator -(Vector3 a) => new Vector3(-a.x, -a.y, -a.z);
        public static Vector3 operator *(Vector3 a, float d) => new Vector3(a.x * d, a.y * d, a.z * d);
        public static Vector3 operator *(float d, Vector3 a) => new Vector3(a.x * d, a.y * d, a.z * d);
        public static Vector3 operator /(Vector3 a, float d) => new Vector3(a.x / d, a.y / d, a.z / d);
        public static bool operator ==(Vector3 lhs, Vector3 rhs) => SqrMagnitude(lhs - rhs) < kEpsilon * kEpsilon;
        public static bool operator !=(Vector3 lhs, Vector3 rhs) => !(lhs == rhs);

        public static implicit operator Vector2(Vector3 v) => new Vector2(v.x, v.y);
        public static implicit operator Vector3(Vector2 v) => new Vector3(v.x, v.y, 0f);

        public bool Equals(Vector3 other) => x.Equals(other.x) && y.Equals(other.y) && z.Equals(other.z);
        public override bool Equals(object other) => other is Vector3 v && Equals(v);
        public override int GetHashCode() => StableHash.Of(x, y, z);
        public override string ToString() => $"({x:F1}, {y:F1}, {z:F1})";
        public string ToString(string format) => $"({x.ToString(format)}, {y.ToString(format)}, {z.ToString(format)})";
    }

    [Serializable]
    public struct Vector2 : IEquatable<Vector2>
    {
        public const float kEpsilon = 1E-05f;

        public float x, y;

        public Vector2(float x, float y) { this.x = x; this.y = y; }

        public float this[int index]
        {
            get => index switch { 0 => x, 1 => y, _ => throw new IndexOutOfRangeException("Invalid Vector2 index!") };
            set
            {
                switch (index)
                {
                    case 0: x = value; break;
                    case 1: y = value; break;
                    default: throw new IndexOutOfRangeException("Invalid Vector2 index!");
                }
            }
        }

        public static Vector2 zero => new Vector2(0f, 0f);
        public static Vector2 one => new Vector2(1f, 1f);
        public static Vector2 up => new Vector2(0f, 1f);
        public static Vector2 down => new Vector2(0f, -1f);
        public static Vector2 left => new Vector2(-1f, 0f);
        public static Vector2 right => new Vector2(1f, 0f);

        public float sqrMagnitude => x * x + y * y;
        public float magnitude => (float)Math.Sqrt(x * x + y * y);

        public Vector2 normalized
        {
            get
            {
                var v = this;
                v.Normalize();
                return v;
            }
        }

        public void Set(float newX, float newY) { x = newX; y = newY; }
        public void Scale(Vector2 scale) { x *= scale.x; y *= scale.y; }

        public void Normalize()
        {
            var mag = magnitude;
            this = mag > kEpsilon ? this / mag : zero;
        }

        public static float Dot(Vector2 a, Vector2 b) => a.x * b.x + a.y * b.y;
        public static Vector2 Scale(Vector2 a, Vector2 b) => new Vector2(a.x * b.x, a.y * b.y);
        public static float Distance(Vector2 a, Vector2 b) => (a - b).magnitude;
        public static Vector2 Lerp(Vector2 a, Vector2 b, float t) => LerpUnclamped(a, b, Mathf.Clamp01(t));
        public static Vector2 LerpUnclamped(Vector2 a, Vector2 b, float t) => new Vector2(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t);
        public static Vector2 Min(Vector2 a, Vector2 b) => new Vector2(Math.Min(a.x, b.x), Math.Min(a.y, b.y));
        public static Vector2 Max(Vector2 a, Vector2 b) => new Vector2(Math.Max(a.x, b.x), Math.Max(a.y, b.y));

        public static Vector2 MoveTowards(Vector2 current, Vector2 target, float maxDistanceDelta)
        {
            var gap = target - current;
            var distance = gap.magnitude;
            if (distance == 0f || maxDistanceDelta >= 0f && distance <= maxDistanceDelta) return target;
            return current + gap / distance * maxDistanceDelta;
        }

        public static Vector2 ClampMagnitude(Vector2 vector, float maxLength)
        {
            var squared = vector.sqrMagnitude;
            return squared > maxLength * maxLength ? vector * (maxLength / (float)Math.Sqrt(squared)) : vector;
        }

        public static float Angle(Vector2 from, Vector2 to)
        {
            var lengths = (float)Math.Sqrt(from.sqrMagnitude * to.sqrMagnitude);
            if (lengths < 1E-15f) return 0f;
            // Rounding can carry the cosine just past 1, where the arc cosine is not a number.
            return Mathf.Acos(Mathf.Clamp(Dot(from, to) / lengths, -1f, 1f)) * Mathf.Rad2Deg;
        }

        public static float SignedAngle(Vector2 from, Vector2 to)
        {
            // Positive when `to` lies on the left of `from`.
            var side = from.x * to.y - from.y * to.x;
            if (side == 0f) return 0f;
            return side > 0f ? Angle(from, to) : -Angle(from, to);
        }

        public static Vector2 operator +(Vector2 a, Vector2 b) => new Vector2(a.x + b.x, a.y + b.y);
        public static Vector2 operator -(Vector2 a, Vector2 b) => new Vector2(a.x - b.x, a.y - b.y);
        public static Vector2 operator -(Vector2 a) => new Vector2(-a.x, -a.y);
        public static Vector2 operator *(Vector2 a, Vector2 b) => new Vector2(a.x * b.x, a.y * b.y);
        public static Vector2 operator /(Vector2 a, Vector2 b) => new Vector2(a.x / b.x, a.y / b.y);
        public static Vector2 operator *(Vector2 a, float d) => new Vector2(a.x * d, a.y * d);
        public static Vector2 operator *(float d, Vector2 a) => new Vector2(a.x * d, a.y * d);
        public static Vector2 operator /(Vector2 a, float d) => new Vector2(a.x / d, a.y / d);
        public static bool operator ==(Vector2 lhs, Vector2 rhs) => (lhs - rhs).sqrMagnitude < kEpsilon * kEpsilon;
        public static bool operator !=(Vector2 lhs, Vector2 rhs) => !(lhs == rhs);

        public bool Equals(Vector2 other) => x.Equals(other.x) && y.Equals(other.y);
        public override bool Equals(object other) => other is Vector2 v && Equals(v);
        public override int GetHashCode() => StableHash.Of(x, y);
        public override string ToString() => $"({x:F1}, {y:F1})";
        public string ToString(string format) => $"({x.ToString(format)}, {y.ToString(format)})";
    }

    [Serializable]
    public struct Vector4 : IEquatable<Vector4>
    {
        public const float kEpsilon = 1E-05f;

        public float x, y, z, w;

        public Vector4(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
        public Vector4(float x, float y, float z) { this.x = x; this.y = y; this.z = z; w = 0f; }
        public Vector4(float x, float y) { this.x = x; this.y = y; z = 0f; w = 0f; }

        public float this[int index]
        {
            get => index switch { 0 => x, 1 => y, 2 => z, 3 => w, _ => throw new IndexOutOfRangeException("Invalid Vector4 index!") };
            set
            {
                switch (index)
                {
                    case 0: x = value; break;
                    case 1: y = value; break;
                    case 2: z = value; break;
                    case 3: w = value; break;
                    default: throw new IndexOutOfRangeException("Invalid Vector4 index!");
                }
            }
        }

        public static Vector4 zero => new Vector4(0f, 0f, 0f, 0f);
        public static Vector4 one => new Vector4(1f, 1f, 1f, 1f);

        public float sqrMagnitude => x * x + y * y + z * z + w * w;
        public float magnitude => (float)Math.Sqrt(sqrMagnitude);

        public void Set(float newX, float newY, float newZ, float newW) { x = newX; y = newY; z = newZ; w = newW; }

        public static float Dot(Vector4 a, Vector4 b) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;

        public static Vector4 Lerp(Vector4 a, Vector4 b, float t)
        {
            t = Mathf.Clamp01(t);
            return new Vector4(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t);
        }

        public static Vector4 operator +(Vector4 a, Vector4 b) => new Vector4(a.x + b.x, a.y + b.y, a.z + b.z, a.w + b.w);
        public static Vector4 operator -(Vector4 a, Vector4 b) => new Vector4(a.x - b.x, a.y - b.y, a.z - b.z, a.w - b.w);
        public static Vector4 operator -(Vector4 a) => new Vector4(-a.x, -a.y, -a.z, -a.w);
        public static Vector4 operator *(Vector4 a, float d) => new Vector4(a.x * d, a.y * d, a.z * d, a.w * d);
        public static Vector4 operator *(float d, Vector4 a) => new Vector4(a.x * d, a.y * d, a.z * d, a.w * d);
        public static Vector4 operator /(Vector4 a, float d) => new Vector4(a.x / d, a.y / d, a.z / d, a.w / d);
        public static bool operator ==(Vector4 lhs, Vector4 rhs) => (lhs - rhs).sqrMagnitude < kEpsilon * kEpsilon;
        public static bool operator !=(Vector4 lhs, Vector4 rhs) => !(lhs == rhs);

        public static implicit operator Vector4(Vector3 v) => new Vector4(v.x, v.y, v.z, 0f);
        public static implicit operator Vector3(Vector4 v) => new Vector3(v.x, v.y, v.z);
        public static implicit operator Vector4(Vector2 v) => new Vector4(v.x, v.y, 0f, 0f);
        public static implicit operator Vector2(Vector4 v) => new Vector2(v.x, v.y);

        public bool Equals(Vector4 other) => x.Equals(other.x) && y.Equals(other.y) && z.Equals(other.z) && w.Equals(other.w);
        public override bool Equals(object other) => other is Vector4 v && Equals(v);
        public override int GetHashCode() => StableHash.Of(x, y, z, w);
        public override string ToString() => $"({x:F1}, {y:F1}, {z:F1}, {w:F1})";
    }

    [Serializable]
    public struct Vector2Int : IEquatable<Vector2Int>
    {
        public int x, y;

        public Vector2Int(int x, int y) { this.x = x; this.y = y; }

        public static Vector2Int zero => new Vector2Int(0, 0);
        public static Vector2Int one => new Vector2Int(1, 1);

        public static Vector2Int operator +(Vector2Int a, Vector2Int b) => new Vector2Int(a.x + b.x, a.y + b.y);
        public static Vector2Int operator -(Vector2Int a, Vector2Int b) => new Vector2Int(a.x - b.x, a.y - b.y);
        public static bool operator ==(Vector2Int a, Vector2Int b) => a.x == b.x && a.y == b.y;
        public static bool operator !=(Vector2Int a, Vector2Int b) => !(a == b);
        public static implicit operator Vector2(Vector2Int v) => new Vector2(v.x, v.y);

        public bool Equals(Vector2Int other) => this == other;
        public override bool Equals(object other) => other is Vector2Int v && Equals(v);
        public override int GetHashCode() => StableHash.Add(StableHash.Add(0, x), y);
        public override string ToString() => $"({x}, {y})";
    }

    [Serializable]
    public struct Vector3Int : IEquatable<Vector3Int>
    {
        public int x, y, z;

        public Vector3Int(int x, int y, int z) { this.x = x; this.y = y; this.z = z; }

        public static Vector3Int zero => new Vector3Int(0, 0, 0);
        public static Vector3Int one => new Vector3Int(1, 1, 1);

        public static Vector3Int operator +(Vector3Int a, Vector3Int b) => new Vector3Int(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3Int operator -(Vector3Int a, Vector3Int b) => new Vector3Int(a.x - b.x, a.y - b.y, a.z - b.z);
        public static bool operator ==(Vector3Int a, Vector3Int b) => a.x == b.x && a.y == b.y && a.z == b.z;
        public static bool operator !=(Vector3Int a, Vector3Int b) => !(a == b);
        public static implicit operator Vector3(Vector3Int v) => new Vector3(v.x, v.y, v.z);

        public bool Equals(Vector3Int other) => this == other;
        public override bool Equals(object other) => other is Vector3Int v && Equals(v);
        public override int GetHashCode() => StableHash.Add(StableHash.Add(StableHash.Add(0, x), y), z);
        public override string ToString() => $"({x}, {y}, {z})";
    }

    /// Hashes for the small value types: the same number in every run of the game, and no allocation.
    static class StableHash
    {
        public static int Add(int hash, int value)
        {
            // The bits of small whole floats differ only at the top; the shift brings them down to where tables look.
            var mixed = ((uint)hash ^ (uint)value) * 0x9E3779B1u;
            return (int)(mixed ^ mixed >> 15);
        }

        // A float's own hash is the same for 0 and -0, which count as equal.
        public static int Of(float a, float b) => Add(Add(0, a.GetHashCode()), b.GetHashCode());
        public static int Of(float a, float b, float c) => Add(Of(a, b), c.GetHashCode());
        public static int Of(float a, float b, float c, float d) => Add(Of(a, b, c), d.GetHashCode());
    }
}
