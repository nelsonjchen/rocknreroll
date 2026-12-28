// SPDX-License-Identifier: MIT
using System;

namespace UnityEngine
{
    [Serializable]
    public struct Quaternion : IEquatable<Quaternion>
    {
        public const float kEpsilon = 1E-06f;

        public float x, y, z, w;

        public Quaternion(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }

        public float this[int index]
        {
            get => index switch { 0 => x, 1 => y, 2 => z, 3 => w, _ => throw new IndexOutOfRangeException("Invalid Quaternion index!") };
            set
            {
                switch (index)
                {
                    case 0: x = value; break;
                    case 1: y = value; break;
                    case 2: z = value; break;
                    case 3: w = value; break;
                    default: throw new IndexOutOfRangeException("Invalid Quaternion index!");
                }
            }
        }

        public static Quaternion identity => new Quaternion(0f, 0f, 0f, 1f);

        public void Set(float newX, float newY, float newZ, float newW) { x = newX; y = newY; z = newZ; w = newW; }

        public static Quaternion operator *(Quaternion lhs, Quaternion rhs) => new Quaternion(
            lhs.w * rhs.x + lhs.x * rhs.w + lhs.y * rhs.z - lhs.z * rhs.y,
            lhs.w * rhs.y + lhs.y * rhs.w + lhs.z * rhs.x - lhs.x * rhs.z,
            lhs.w * rhs.z + lhs.z * rhs.w + lhs.x * rhs.y - lhs.y * rhs.x,
            lhs.w * rhs.w - lhs.x * rhs.x - lhs.y * rhs.y - lhs.z * rhs.z);

        public static Vector3 operator *(Quaternion rotation, Vector3 point)
        {
            float x2 = rotation.x * 2f, y2 = rotation.y * 2f, z2 = rotation.z * 2f;
            float xx = rotation.x * x2, yy = rotation.y * y2, zz = rotation.z * z2;
            float xy = rotation.x * y2, xz = rotation.x * z2, yz = rotation.y * z2;
            float wx = rotation.w * x2, wy = rotation.w * y2, wz = rotation.w * z2;
            return new Vector3(
                (1f - (yy + zz)) * point.x + (xy - wz) * point.y + (xz + wy) * point.z,
                (xy + wz) * point.x + (1f - (xx + zz)) * point.y + (yz - wx) * point.z,
                (xz - wy) * point.x + (yz + wx) * point.y + (1f - (xx + yy)) * point.z);
        }

        public static bool operator ==(Quaternion lhs, Quaternion rhs) => Dot(lhs, rhs) > 1f - kEpsilon;
        public static bool operator !=(Quaternion lhs, Quaternion rhs) => !(lhs == rhs);

        public static float Dot(Quaternion a, Quaternion b) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;

        public static float Angle(Quaternion a, Quaternion b)
        {
            var dot = Dot(a, b);
            return dot > 1f - kEpsilon ? 0f : (float)Math.Acos(Math.Min(Math.Abs(dot), 1f)) * 2f * Mathf.Rad2Deg;
        }

        public static Quaternion Inverse(Quaternion rotation) => new Quaternion(-rotation.x, -rotation.y, -rotation.z, rotation.w);

        public static Quaternion Normalize(Quaternion q)
        {
            var mag = (float)Math.Sqrt(Dot(q, q));
            return mag < Mathf.Epsilon ? identity : new Quaternion(q.x / mag, q.y / mag, q.z / mag, q.w / mag);
        }

        public void Normalize() => this = Normalize(this);
        public Quaternion normalized => Normalize(this);

        public static Quaternion AngleAxis(float angle, Vector3 axis)
        {
            var mag = axis.magnitude;
            if (mag < Mathf.Epsilon) return identity;
            var half = angle * Mathf.Deg2Rad * 0.5f;
            var s = (float)Math.Sin(half) / mag;
            return new Quaternion(axis.x * s, axis.y * s, axis.z * s, (float)Math.Cos(half));
        }

        public void ToAngleAxis(out float angle, out Vector3 axis)
        {
            var q = Math.Abs(w) > 1f ? Normalize(this) : this;
            angle = 2f * (float)Math.Acos(Mathf.Clamp(q.w, -1f, 1f)) * Mathf.Rad2Deg;
            var s = (float)Math.Sqrt(1f - q.w * q.w);
            axis = s > 0.0001f ? new Vector3(q.x / s, q.y / s, q.z / s) : new Vector3(1f, 0f, 0f);
        }

        // Unity applies Z, then X, then Y: Euler(x, y, z) = Ry * Rx * Rz.
        public static Quaternion Euler(float x, float y, float z)
        {
            float hx = x * Mathf.Deg2Rad * 0.5f, hy = y * Mathf.Deg2Rad * 0.5f, hz = z * Mathf.Deg2Rad * 0.5f;
            float sx = (float)Math.Sin(hx), cx = (float)Math.Cos(hx);
            float sy = (float)Math.Sin(hy), cy = (float)Math.Cos(hy);
            float sz = (float)Math.Sin(hz), cz = (float)Math.Cos(hz);
            return new Quaternion(
                cy * sx * cz + sy * cx * sz,
                sy * cx * cz - cy * sx * sz,
                cy * cx * sz - sy * sx * cz,
                cy * cx * cz + sy * sx * sz);
        }

        public static Quaternion Euler(Vector3 euler) => Euler(euler.x, euler.y, euler.z);

        public Vector3 eulerAngles
        {
            get
            {
                var q = this;
                var m12 = 2f * (q.y * q.z - q.w * q.x);
                float ex, ey, ez;
                if (Math.Abs(m12) < 0.999999f)
                {
                    ex = (float)Math.Asin(-m12);
                    ey = (float)Math.Atan2(2f * (q.x * q.z + q.w * q.y), 1f - 2f * (q.x * q.x + q.y * q.y));
                    ez = (float)Math.Atan2(2f * (q.x * q.y + q.w * q.z), 1f - 2f * (q.x * q.x + q.z * q.z));
                }
                else
                {
                    ex = m12 < 0f ? Mathf.PI * 0.5f : -Mathf.PI * 0.5f;
                    ey = (float)Math.Atan2(-2f * (q.x * q.z - q.w * q.y), 1f - 2f * (q.y * q.y + q.z * q.z));
                    ez = 0f;
                }
                return new Vector3(WrapDegrees(ex * Mathf.Rad2Deg), WrapDegrees(ey * Mathf.Rad2Deg), WrapDegrees(ez * Mathf.Rad2Deg));
            }
            set => this = Euler(value);
        }

        static float WrapDegrees(float degrees)
        {
            degrees %= 360f;
            if (degrees < 0f) degrees += 360f;
            return degrees >= 360f ? 0f : degrees;
        }

        public static Quaternion LookRotation(Vector3 forward) => LookRotation(forward, Vector3.up);

        public static Quaternion LookRotation(Vector3 forward, Vector3 upwards)
        {
            var z = forward.normalized;
            if (z.sqrMagnitude < Mathf.Epsilon) return identity;
            var x = Vector3.Cross(upwards, z);
            if (x.sqrMagnitude < 1E-12f) return FromToRotation(Vector3.forward, z);
            x = x.normalized;
            var y = Vector3.Cross(z, x);
            return FromBasis(x, y, z);
        }

        public void SetLookRotation(Vector3 view) => this = LookRotation(view);
        public void SetLookRotation(Vector3 view, Vector3 up) => this = LookRotation(view, up);

        // Rotation whose matrix has columns x, y, z (orthonormal).
        internal static Quaternion FromBasis(Vector3 x, Vector3 y, Vector3 z)
        {
            float m00 = x.x, m10 = x.y, m20 = x.z;
            float m01 = y.x, m11 = y.y, m21 = y.z;
            float m02 = z.x, m12 = z.y, m22 = z.z;
            var trace = m00 + m11 + m22;
            Quaternion q;
            if (trace > 0f)
            {
                var s = (float)Math.Sqrt(trace + 1f) * 2f;
                q = new Quaternion((m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s, 0.25f * s);
            }
            else if (m00 > m11 && m00 > m22)
            {
                var s = (float)Math.Sqrt(1f + m00 - m11 - m22) * 2f;
                q = new Quaternion(0.25f * s, (m01 + m10) / s, (m02 + m20) / s, (m21 - m12) / s);
            }
            else if (m11 > m22)
            {
                var s = (float)Math.Sqrt(1f + m11 - m00 - m22) * 2f;
                q = new Quaternion((m01 + m10) / s, 0.25f * s, (m12 + m21) / s, (m02 - m20) / s);
            }
            else
            {
                var s = (float)Math.Sqrt(1f + m22 - m00 - m11) * 2f;
                q = new Quaternion((m02 + m20) / s, (m12 + m21) / s, 0.25f * s, (m10 - m01) / s);
            }
            return Normalize(q);
        }

        public static Quaternion FromToRotation(Vector3 fromDirection, Vector3 toDirection)
        {
            var from = fromDirection.normalized;
            var to = toDirection.normalized;
            var dot = Vector3.Dot(from, to);
            if (dot >= 1f - kEpsilon) return identity;
            if (dot <= -1f + kEpsilon)
            {
                var axis = Vector3.Cross(Vector3.right, from);
                if (axis.sqrMagnitude < 1E-12f) axis = Vector3.Cross(Vector3.up, from);
                return AngleAxis(180f, axis.normalized);
            }
            var cross = Vector3.Cross(from, to);
            return Normalize(new Quaternion(cross.x, cross.y, cross.z, 1f + dot));
        }

        public void SetFromToRotation(Vector3 fromDirection, Vector3 toDirection) => this = FromToRotation(fromDirection, toDirection);

        public static Quaternion Lerp(Quaternion a, Quaternion b, float t) => LerpUnclamped(a, b, Mathf.Clamp01(t));

        public static Quaternion LerpUnclamped(Quaternion a, Quaternion b, float t)
        {
            if (Dot(a, b) < 0f) b = new Quaternion(-b.x, -b.y, -b.z, -b.w);
            return Normalize(new Quaternion(
                a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t));
        }

        public static Quaternion Slerp(Quaternion a, Quaternion b, float t) => SlerpUnclamped(a, b, Mathf.Clamp01(t));

        public static Quaternion SlerpUnclamped(Quaternion a, Quaternion b, float t)
        {
            var dot = Dot(a, b);
            if (dot < 0f)
            {
                dot = -dot;
                b = new Quaternion(-b.x, -b.y, -b.z, -b.w);
            }
            if (dot > 0.9995f) return LerpUnclamped(a, b, t);
            var theta = (float)Math.Acos(Math.Min(dot, 1f));
            var sinTheta = (float)Math.Sin(theta);
            var wa = (float)Math.Sin((1f - t) * theta) / sinTheta;
            var wb = (float)Math.Sin(t * theta) / sinTheta;
            return Normalize(new Quaternion(a.x * wa + b.x * wb, a.y * wa + b.y * wb, a.z * wa + b.z * wb, a.w * wa + b.w * wb));
        }

        public static Quaternion RotateTowards(Quaternion from, Quaternion to, float maxDegreesDelta)
        {
            var angle = Angle(from, to);
            if (angle == 0f) return to;
            return SlerpUnclamped(from, to, Math.Min(1f, maxDegreesDelta / angle));
        }

        public bool Equals(Quaternion other) => x.Equals(other.x) && y.Equals(other.y) && z.Equals(other.z) && w.Equals(other.w);
        public override bool Equals(object other) => other is Quaternion q && Equals(q);
        public override int GetHashCode() => StableHash.Of(x, y, z, w);
        public override string ToString() => $"({x:F1}, {y:F1}, {z:F1}, {w:F1})";
    }
}
