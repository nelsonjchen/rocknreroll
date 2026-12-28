using System;
using System.Reflection;
using Godot;
using U = UnityEngine;
using KatamariReroll.HostPhysics;

namespace KatamariReroll.Host.Physics;

/// Opt-in Dummy-renderer check against the former indexed box slab loop.
public partial class BoxSlabContract : Node
{
    delegate bool Slab(float origin, float direction, float half, int index,
        ref float near, ref float far, ref int axis, ref float sign);

    static bool Reference(U.Vector3 origin, U.Vector3 direction, U.Vector3 half,
        ref float near, ref float far, ref int axis, ref float sign)
    {
        for (int i = 0; i < 3; i++)
        {
            if (Math.Abs(direction[i]) < 1E-12f)
            {
                if (Math.Abs(origin[i]) > half[i]) return false;
                continue;
            }
            float inverse = 1f / direction[i];
            float entry = (-half[i] - origin[i]) * inverse;
            float exit = (half[i] - origin[i]) * inverse;
            float entrySign = -1f;
            if (entry > exit) { (entry, exit) = (exit, entry); entrySign = 1f; }
            if (entry > near) { near = entry; axis = i; sign = entrySign; }
            far = Math.Min(far, exit);
            if (near > far) return false;
        }
        return true;
    }

    public override void _Ready()
    {
        try
        {
            int checks = 0;
            var slab = typeof(QueryWorld).GetMethod("BoxSlabAxis", BindingFlags.Static | BindingFlags.NonPublic)
                .CreateDelegate<Slab>();
            static bool Same(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
            void Compare(U.Vector3 origin, U.Vector3 direction, U.Vector3 half, float limit)
            {
                float expectedNear = 0, actualNear = 0, expectedFar = limit, actualFar = limit;
                float expectedSign = 0, actualSign = 0;
                int expectedAxis = -1, actualAxis = -1;
                bool expected = Reference(origin, direction, half, ref expectedNear, ref expectedFar, ref expectedAxis, ref expectedSign);
                bool actual = slab(origin.x, direction.x, half.x, 0, ref actualNear, ref actualFar, ref actualAxis, ref actualSign)
                    && slab(origin.y, direction.y, half.y, 1, ref actualNear, ref actualFar, ref actualAxis, ref actualSign)
                    && slab(origin.z, direction.z, half.z, 2, ref actualNear, ref actualFar, ref actualAxis, ref actualSign);
                checks++;
                if (actual != expected || actualAxis != expectedAxis || !Same(actualNear, expectedNear)
                    || !Same(actualFar, expectedFar) || !Same(actualSign, expectedSign))
                    throw new Exception($"Box slab mismatch {checks}: origin={origin}, direction={direction}, half={half}, limit={limit}");
            }
            float[] values = { 0, BitConverter.Int32BitsToSingle(int.MinValue), 1, -1, 2, -2,
                float.Epsilon, -float.Epsilon, float.MaxValue, -float.MaxValue,
                float.PositiveInfinity, float.NegativeInfinity, float.NaN,
                MathF.BitDecrement(1E-12f), 1E-12f, MathF.BitIncrement(1E-12f),
                -MathF.BitDecrement(1E-12f), -1E-12f, -MathF.BitIncrement(1E-12f) };
            foreach (float origin in values)
            foreach (float direction in values)
            foreach (float half in values)
            foreach (float limit in new[] { 0f, 1f, -1f, float.PositiveInfinity, float.NaN })
            for (int axis = 0; axis < 3; axis++)
            {
                var o = new U.Vector3(-2, -2, -2); var d = new U.Vector3(4, 4, 4); var h = U.Vector3.one;
                o[axis] = origin; d[axis] = direction; h[axis] = half;
                Compare(o, d, h, limit);
            }
            // Equal entries must retain the first face, including x/y/z corner ties.
            foreach (float x in new[] { -2f, 0f, 2f })
            foreach (float y in new[] { -2f, 0f, 2f })
            foreach (float z in new[] { -2f, 0f, 2f })
            {
                var o = new U.Vector3(x, y, z);
                Compare(o, -o, U.Vector3.one, 1);
            }
            var random = new System.Random(98127);
            float Bits() => BitConverter.Int32BitsToSingle((int)random.NextInt64(int.MinValue, (long)int.MaxValue + 1));
            U.Vector3 Any() => new(Bits(), Bits(), Bits());
            for (int i = 0; i < 50000; i++) Compare(Any(), Any(), Any(), Bits());
            GD.Print($"BoxSlabContract PASS {checks}"); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
