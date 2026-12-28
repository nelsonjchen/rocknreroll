using System;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host;

/// Opt-in raw-bit transpose checks, including general projective matrices.
public partial class MatrixTransposeContract : Node
{
    public override void _Ready()
    {
        try
        {
            uint state = 0x76241aef;
            uint Bits() { state ^= state << 13; state ^= state >> 17; state ^= state << 5; return state; }
            uint[] special = { 0, 0x80000000, 1, 0x80000001, 0x007fffff, 0x00800000,
                0x7f7fffff, 0xff7fffff, 0x7f800000, 0xff800000, 0x7fc12345, 0xffc54321,
                0x7f800001, 0xff800001, 0x3f800000, 0xbf800000 };
            int checks = 0;
            for (int sample = 0; sample < 20000; sample++)
            {
                U.Matrix4x4 input = default;
                for (int i = 0; i < 16; i++) input[i] = BitConverter.Int32BitsToSingle(
                    unchecked((int)(sample < special.Length ? special[(sample + i) % special.Length] : Bits())));
                var original = input;
                var transposed = input.transpose;
                var twice = transposed.transpose;
                var method = U.Matrix4x4.Transpose(input);
                for (int row = 0; row < 4; row++)
                for (int column = 0; column < 4; column++)
                {
                    int expected = BitConverter.SingleToInt32Bits(original[column, row]);
                    if (BitConverter.SingleToInt32Bits(transposed[row, column]) != expected
                        || BitConverter.SingleToInt32Bits(method[row, column]) != expected
                        || BitConverter.SingleToInt32Bits(twice[row, column]) != BitConverter.SingleToInt32Bits(original[row, column])
                        || BitConverter.SingleToInt32Bits(input[row, column]) != BitConverter.SingleToInt32Bits(original[row, column]))
                        throw new Exception($"Transpose bits changed at matrix {sample}, [{row},{column}]");
                    checks += 4;
                }
            }
            GD.Print($"MatrixTransposeContract PASS {checks}");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
