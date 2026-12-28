using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Opt-in arithmetic regression and bounded microbenchmark; never installed by boot.
public partial class MatrixMultiplyContract : Node
{
    // The previous implementation is the rounding/order reference, including
    // general projective matrices rather than only affine transforms.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static U.Matrix4x4 Indexed(U.Matrix4x4 a, U.Matrix4x4 b)
    {
        U.Matrix4x4 r = default;
        for (int row = 0; row < 4; row++)
        for (int column = 0; column < 4; column++)
            r[row, column] = a[row, 0] * b[0, column] + a[row, 1] * b[1, column] + a[row, 2] * b[2, column] + a[row, 3] * b[3, column];
        return r;
    }

    static double Bench(U.Matrix4x4[] inputs, bool candidate, out double checksum)
    {
        checksum = 0;
        ulong cpu = ThreadCpuClock.Nanoseconds();
        long wall = Stopwatch.GetTimestamp();
        for (int i = 0; i < 200000; i++)
        {
            var a = inputs[i & 1023];
            var b = inputs[(i + 1) & 1023];
            var result = candidate ? a * b : Indexed(a, b);
            checksum += result.m00 + result.m33;
        }
        ulong end = ThreadCpuClock.Nanoseconds();
        return ThreadCpuClock.Valid(cpu, end) ? ThreadCpuClock.Milliseconds(cpu, end)
            : (Stopwatch.GetTimestamp() - wall) * 1000.0 / Stopwatch.Frequency;
    }

    public override void _Ready()
    {
        try
        {
            uint state = 0x639ab572;
            uint Bits() { state ^= state << 13; state ^= state >> 17; state ^= state << 5; return state; }
            var inputs = new U.Matrix4x4[1024];
            for (int i = 0; i < inputs.Length; i++)
                for (int j = 0; j < 16; j++) inputs[i][j] = ((int)(Bits() % 200001) - 100000) / 317f;
            int checks = 0, nanPayloadDifferences = 0;
            void Check(U.Matrix4x4 a, U.Matrix4x4 b)
            {
                var expected = Indexed(a, b);
                var actual = a * b;
                for (int j = 0; j < 16; j++)
                {
                    if (BitConverter.SingleToInt32Bits(expected[j]) != BitConverter.SingleToInt32Bits(actual[j]))
                    {
                        // The JIT may commute registers and choose another NaN
                        // payload. Finite results, infinities and signed zeros
                        // must match exactly; NaNs must remain NaNs.
                        if (float.IsNaN(expected[j]) && float.IsNaN(actual[j])) nanPayloadDifferences++;
                        else throw new InvalidOperationException($"matrix result bits differ at case {checks / 16}, element {j}");
                    }
                    checks++;
                }
            }
            for (int i = 0; i < 4096; i++) Check(inputs[i & 1023], inputs[(i * 13 + 7) & 1023]);
            Check(U.Matrix4x4.identity, U.Matrix4x4.zero);
            Check(U.Matrix4x4.Perspective(61, 16f / 9, .01f, 10000), U.Matrix4x4.Translate(new(2, -3, 7)));
            // Arbitrary IEEE-754 inputs include subnormals, overflow, signed
            // zeros and NaN payloads. Require exact non-NaN results and the same NaN class.
            uint[] special = { 0, 0x80000000, 1, 0x80000001, 0x007fffff, 0x00800000,
                0x7f7fffff, 0xff7fffff, 0x7f800000, 0xff800000, 0x7fc12345, 0xffc54321 };
            for (int i = 0; i < 2048; i++)
            {
                U.Matrix4x4 a = default, b = default;
                for (int j = 0; j < 16; j++)
                {
                    a[j] = BitConverter.Int32BitsToSingle((int)(i < 1024 ? special[Bits() % special.Length] : Bits()));
                    b[j] = BitConverter.Int32BitsToSingle((int)(i < 1024 ? special[Bits() % special.Length] : Bits()));
                }
                Check(a, b);
            }
            Bench(inputs, false, out _); Bench(inputs, true, out _);
            var timings = new List<object>();
            for (int pair = 0; pair < 6; pair++)
            {
                double baseline, candidate, sumBaseline, sumCandidate;
                if ((pair & 1) == 0) { baseline = Bench(inputs, false, out sumBaseline); candidate = Bench(inputs, true, out sumCandidate); }
                else { candidate = Bench(inputs, true, out sumCandidate); baseline = Bench(inputs, false, out sumBaseline); }
                if (sumBaseline != sumCandidate) throw new InvalidOperationException("benchmark checksum differs");
                timings.Add(new { pair, baselineMs = baseline, candidateMs = candidate, multiplications = 200000, sumBaseline });
            }
            GD.Print("MATRIX_MULTIPLY_CONTRACT_PASS " + JsonSerializer.Serialize(new { checks, nanPayloadDifferences, timings }));
            GetTree().Quit();
        }
        catch (Exception e) { GD.PrintErr(e); GetTree().Quit(1); }
    }
}
