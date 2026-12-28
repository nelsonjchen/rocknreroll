// SPDX-License-Identifier: MIT
using System;

namespace UnityEngine
{
    // Column-major storage, mRC naming, column-vector convention (M * v).
    [Serializable]
    public struct Matrix4x4 : IEquatable<Matrix4x4>
    {
        public float m00, m10, m20, m30;
        public float m01, m11, m21, m31;
        public float m02, m12, m22, m32;
        public float m03, m13, m23, m33;

        public Matrix4x4(Vector4 column0, Vector4 column1, Vector4 column2, Vector4 column3)
        {
            m00 = column0.x; m10 = column0.y; m20 = column0.z; m30 = column0.w;
            m01 = column1.x; m11 = column1.y; m21 = column1.z; m31 = column1.w;
            m02 = column2.x; m12 = column2.y; m22 = column2.z; m32 = column2.w;
            m03 = column3.x; m13 = column3.y; m23 = column3.z; m33 = column3.w;
        }

        public float this[int row, int column]
        {
            get => this[row + column * 4];
            set => this[row + column * 4] = value;
        }

        public float this[int index]
        {
            get => index switch
            {
                0 => m00, 1 => m10, 2 => m20, 3 => m30,
                4 => m01, 5 => m11, 6 => m21, 7 => m31,
                8 => m02, 9 => m12, 10 => m22, 11 => m32,
                12 => m03, 13 => m13, 14 => m23, 15 => m33,
                _ => throw new IndexOutOfRangeException("Invalid matrix index!"),
            };
            set
            {
                switch (index)
                {
                    case 0: m00 = value; break; case 1: m10 = value; break; case 2: m20 = value; break; case 3: m30 = value; break;
                    case 4: m01 = value; break; case 5: m11 = value; break; case 6: m21 = value; break; case 7: m31 = value; break;
                    case 8: m02 = value; break; case 9: m12 = value; break; case 10: m22 = value; break; case 11: m32 = value; break;
                    case 12: m03 = value; break; case 13: m13 = value; break; case 14: m23 = value; break; case 15: m33 = value; break;
                    default: throw new IndexOutOfRangeException("Invalid matrix index!");
                }
            }
        }

        public static Matrix4x4 zero => default;

        public static Matrix4x4 identity => new Matrix4x4 { m00 = 1f, m11 = 1f, m22 = 1f, m33 = 1f };

        public Vector4 GetColumn(int index) => new Vector4(this[0, index], this[1, index], this[2, index], this[3, index]);
        public Vector4 GetRow(int index) => new Vector4(this[index, 0], this[index, 1], this[index, 2], this[index, 3]);

        public void SetColumn(int index, Vector4 column)
        {
            this[0, index] = column.x; this[1, index] = column.y; this[2, index] = column.z; this[3, index] = column.w;
        }

        public void SetRow(int index, Vector4 row)
        {
            this[index, 0] = row.x; this[index, 1] = row.y; this[index, 2] = row.z; this[index, 3] = row.w;
        }

        public static Matrix4x4 operator *(Matrix4x4 a, Matrix4x4 b)
        {
            // Keep the scalar expression order, including the fourth row for
            // projection matrices. Named fields avoid sixteen indexed dot products
            // (each indexer dispatches through a switch) on transform/skinning paths.
            return new Matrix4x4
            {
                m00 = a.m00 * b.m00 + a.m01 * b.m10 + a.m02 * b.m20 + a.m03 * b.m30,
                m10 = a.m10 * b.m00 + a.m11 * b.m10 + a.m12 * b.m20 + a.m13 * b.m30,
                m20 = a.m20 * b.m00 + a.m21 * b.m10 + a.m22 * b.m20 + a.m23 * b.m30,
                m30 = a.m30 * b.m00 + a.m31 * b.m10 + a.m32 * b.m20 + a.m33 * b.m30,
                m01 = a.m00 * b.m01 + a.m01 * b.m11 + a.m02 * b.m21 + a.m03 * b.m31,
                m11 = a.m10 * b.m01 + a.m11 * b.m11 + a.m12 * b.m21 + a.m13 * b.m31,
                m21 = a.m20 * b.m01 + a.m21 * b.m11 + a.m22 * b.m21 + a.m23 * b.m31,
                m31 = a.m30 * b.m01 + a.m31 * b.m11 + a.m32 * b.m21 + a.m33 * b.m31,
                m02 = a.m00 * b.m02 + a.m01 * b.m12 + a.m02 * b.m22 + a.m03 * b.m32,
                m12 = a.m10 * b.m02 + a.m11 * b.m12 + a.m12 * b.m22 + a.m13 * b.m32,
                m22 = a.m20 * b.m02 + a.m21 * b.m12 + a.m22 * b.m22 + a.m23 * b.m32,
                m32 = a.m30 * b.m02 + a.m31 * b.m12 + a.m32 * b.m22 + a.m33 * b.m32,
                m03 = a.m00 * b.m03 + a.m01 * b.m13 + a.m02 * b.m23 + a.m03 * b.m33,
                m13 = a.m10 * b.m03 + a.m11 * b.m13 + a.m12 * b.m23 + a.m13 * b.m33,
                m23 = a.m20 * b.m03 + a.m21 * b.m13 + a.m22 * b.m23 + a.m23 * b.m33,
                m33 = a.m30 * b.m03 + a.m31 * b.m13 + a.m32 * b.m23 + a.m33 * b.m33,
            };
        }

        public static Vector4 operator *(Matrix4x4 m, Vector4 v) => new Vector4(
            m.m00 * v.x + m.m01 * v.y + m.m02 * v.z + m.m03 * v.w,
            m.m10 * v.x + m.m11 * v.y + m.m12 * v.z + m.m13 * v.w,
            m.m20 * v.x + m.m21 * v.y + m.m22 * v.z + m.m23 * v.w,
            m.m30 * v.x + m.m31 * v.y + m.m32 * v.z + m.m33 * v.w);

        public Vector3 MultiplyPoint(Vector3 p)
        {
            var x = m00 * p.x + m01 * p.y + m02 * p.z + m03;
            var y = m10 * p.x + m11 * p.y + m12 * p.z + m13;
            var z = m20 * p.x + m21 * p.y + m22 * p.z + m23;
            var w = 1f / (m30 * p.x + m31 * p.y + m32 * p.z + m33);
            return new Vector3(x * w, y * w, z * w);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public Vector3 MultiplyPoint3x4(Vector3 p) => new Vector3(
            m00 * p.x + m01 * p.y + m02 * p.z + m03,
            m10 * p.x + m11 * p.y + m12 * p.z + m13,
            m20 * p.x + m21 * p.y + m22 * p.z + m23);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public Vector3 MultiplyVector(Vector3 v) => new Vector3(
            m00 * v.x + m01 * v.y + m02 * v.z,
            m10 * v.x + m11 * v.y + m12 * v.z,
            m20 * v.x + m21 * v.y + m22 * v.z);

        public static Matrix4x4 Translate(Vector3 v)
        {
            var m = identity;
            m.m03 = v.x; m.m13 = v.y; m.m23 = v.z;
            return m;
        }

        public static Matrix4x4 Scale(Vector3 v) => new Matrix4x4 { m00 = v.x, m11 = v.y, m22 = v.z, m33 = 1f };

        public static Matrix4x4 Rotate(Quaternion q) => TRS(Vector3.zero, q, Vector3.one);

        public static Matrix4x4 TRS(Vector3 pos, Quaternion q, Vector3 s)
        {
            float x2 = q.x * 2f, y2 = q.y * 2f, z2 = q.z * 2f;
            float xx = q.x * x2, yy = q.y * y2, zz = q.z * z2;
            float xy = q.x * y2, xz = q.x * z2, yz = q.y * z2;
            float wx = q.w * x2, wy = q.w * y2, wz = q.w * z2;
            return new Matrix4x4
            {
                m00 = (1f - (yy + zz)) * s.x, m10 = (xy + wz) * s.x, m20 = (xz - wy) * s.x,
                m01 = (xy - wz) * s.y, m11 = (1f - (xx + zz)) * s.y, m21 = (yz + wx) * s.y,
                m02 = (xz + wy) * s.z, m12 = (yz - wx) * s.z, m22 = (1f - (xx + yy)) * s.z,
                m03 = pos.x, m13 = pos.y, m23 = pos.z, m33 = 1f,
            };
        }

        public void SetTRS(Vector3 pos, Quaternion q, Vector3 s) => this = TRS(pos, q, s);

        public static Matrix4x4 Ortho(float left, float right, float bottom, float top, float zNear, float zFar) => new Matrix4x4
        {
            m00 = 2f / (right - left), m11 = 2f / (top - bottom), m22 = -2f / (zFar - zNear),
            m03 = -(right + left) / (right - left), m13 = -(top + bottom) / (top - bottom),
            m23 = -(zFar + zNear) / (zFar - zNear), m33 = 1f,
        };

        public static Matrix4x4 Perspective(float fov, float aspect, float zNear, float zFar)
        {
            var f = 1f / (float)Math.Tan(fov * Mathf.Deg2Rad * 0.5f);
            return new Matrix4x4
            {
                m00 = f / aspect, m11 = f, m22 = (zFar + zNear) / (zNear - zFar),
                m23 = 2f * zFar * zNear / (zNear - zFar), m32 = -1f,
            };
        }

        // Collision normals use the inverse transpose after a mesh/box hit.
        // This is a field permutation, including the projective row: avoid
        // sixteen pairs of indexed get/set switches without float arithmetic.
        public Matrix4x4 transpose => new Matrix4x4
        {
            m00 = m00, m10 = m01, m20 = m02, m30 = m03,
            m01 = m10, m11 = m11, m21 = m12, m31 = m13,
            m02 = m20, m12 = m21, m22 = m22, m32 = m23,
            m03 = m30, m13 = m31, m23 = m32, m33 = m33,
        };

        public static Matrix4x4 Transpose(Matrix4x4 m) => m.transpose;
        public static Matrix4x4 Inverse(Matrix4x4 m) => m.inverse;

        public Matrix4x4 inverse
        {
            get
            {
                // 2x2 determinants, named by their two columns: `up` of rows 0 and 1, `low` of rows 2 and 3.
                float up01 = m00 * m11 - m01 * m10, up02 = m00 * m12 - m02 * m10, up03 = m00 * m13 - m03 * m10;
                float up12 = m01 * m12 - m02 * m11, up13 = m01 * m13 - m03 * m11, up23 = m02 * m13 - m03 * m12;
                float low01 = m20 * m31 - m21 * m30, low02 = m20 * m32 - m22 * m30, low03 = m20 * m33 - m23 * m30;
                float low12 = m21 * m32 - m22 * m31, low13 = m21 * m33 - m23 * m31, low23 = m22 * m33 - m23 * m32;

                var determinant = up01 * low23 - up02 * low13 + up03 * low12 + up12 * low03 - up13 * low02 + up23 * low01;
                if (determinant == 0f) return zero;
                var d = 1f / determinant;

                // Each cell is the cofactor of its mirror cell, over the determinant.
                return new Matrix4x4
                {
                    m00 = (m11 * low23 - m12 * low13 + m13 * low12) * d,
                    m01 = (m02 * low13 - m01 * low23 - m03 * low12) * d,
                    m02 = (m31 * up23 - m32 * up13 + m33 * up12) * d,
                    m03 = (m22 * up13 - m21 * up23 - m23 * up12) * d,
                    m10 = (m12 * low03 - m10 * low23 - m13 * low02) * d,
                    m11 = (m00 * low23 - m02 * low03 + m03 * low02) * d,
                    m12 = (m32 * up03 - m30 * up23 - m33 * up02) * d,
                    m13 = (m20 * up23 - m22 * up03 + m23 * up02) * d,
                    m20 = (m10 * low13 - m11 * low03 + m13 * low01) * d,
                    m21 = (m01 * low03 - m00 * low13 - m03 * low01) * d,
                    m22 = (m30 * up13 - m31 * up03 + m33 * up01) * d,
                    m23 = (m21 * up03 - m20 * up13 - m23 * up01) * d,
                    m30 = (m11 * low02 - m10 * low12 - m12 * low01) * d,
                    m31 = (m00 * low12 - m01 * low02 + m02 * low01) * d,
                    m32 = (m31 * up02 - m30 * up12 - m32 * up01) * d,
                    m33 = (m20 * up12 - m21 * up02 + m22 * up01) * d,
                };
            }
        }

        public Quaternion rotation
        {
            get
            {
                var x = new Vector3(m00, m10, m20).normalized;
                var y = new Vector3(m01, m11, m21).normalized;
                var z = new Vector3(m02, m12, m22).normalized;
                return Quaternion.FromBasis(x, y, z);
            }
        }

        public Vector3 lossyScale => new Vector3(
            new Vector3(m00, m10, m20).magnitude, new Vector3(m01, m11, m21).magnitude, new Vector3(m02, m12, m22).magnitude);

        public bool isIdentity => this == identity;

        public static bool operator ==(Matrix4x4 lhs, Matrix4x4 rhs)
        {
            // Palette binding checks compare whole matrices every frame. Keep
            // column order and IEEE equality while avoiding indexed switches.
            return lhs.m00 == rhs.m00 && lhs.m10 == rhs.m10 && lhs.m20 == rhs.m20 && lhs.m30 == rhs.m30
                && lhs.m01 == rhs.m01 && lhs.m11 == rhs.m11 && lhs.m21 == rhs.m21 && lhs.m31 == rhs.m31
                && lhs.m02 == rhs.m02 && lhs.m12 == rhs.m12 && lhs.m22 == rhs.m22 && lhs.m32 == rhs.m32
                && lhs.m03 == rhs.m03 && lhs.m13 == rhs.m13 && lhs.m23 == rhs.m23 && lhs.m33 == rhs.m33;
        }

        public static bool operator !=(Matrix4x4 lhs, Matrix4x4 rhs) => !(lhs == rhs);

        public bool Equals(Matrix4x4 other) => this == other;
        public override bool Equals(object other) => other is Matrix4x4 m && Equals(m);

        public override int GetHashCode()
        {
            var hash = 0;
            hash = hash * 31 + m00.GetHashCode();
            hash = hash * 31 + m10.GetHashCode();
            hash = hash * 31 + m20.GetHashCode();
            hash = hash * 31 + m30.GetHashCode();
            hash = hash * 31 + m01.GetHashCode();
            hash = hash * 31 + m11.GetHashCode();
            hash = hash * 31 + m21.GetHashCode();
            hash = hash * 31 + m31.GetHashCode();
            hash = hash * 31 + m02.GetHashCode();
            hash = hash * 31 + m12.GetHashCode();
            hash = hash * 31 + m22.GetHashCode();
            hash = hash * 31 + m32.GetHashCode();
            hash = hash * 31 + m03.GetHashCode();
            hash = hash * 31 + m13.GetHashCode();
            hash = hash * 31 + m23.GetHashCode();
            hash = hash * 31 + m33.GetHashCode();
            return hash;
        }
    }
}
