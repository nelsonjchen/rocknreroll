using System;
using Godot;

namespace Rewired;

internal static class GamepadStickCalibration
{
    internal const float DefaultDeadZone = 0.10f;
    // A worn PS3 stick comes to rest past the map's 0.15: 0.171 was measured. REROLL tests for
    // exactly zero in places (the VS cousin select ignores confirm otherwise), so a PS3 stick
    // reads zero up to here. Past it the 0.15 scale is unchanged, so half tilt still rolls.
    internal const float Ps3RestRadius = 0.18f;

    // REROLL's shipped maps pair the stick axes for Xbox 360, Xbox One and
    // DualShock 4, DualShock 3 and Switch Pro. The Unknown map has no paired axes. SDL maps
    // the physical axes to their logical sticks and normalizes them to [-1, 1].
    internal static float RadialDeadZone(string name, string guid)
    {
        // REROLL's DualShock 3 map (macOS, product 0x0268; Linux and Android too): paired axes, 0.15.
        if (Joystick.IsPs3(name, guid)) return 0.15f;
        if (guid.Length >= 20)
        {
            var vendor = guid.Substring(8, 4).ToLowerInvariant();
            var product = guid.Substring(16, 4).ToLowerInvariant();
            if (vendor == "5e04")
            {
                switch (product)
                {
                    case "0202": case "8502": case "8702": case "8802": case "8902": case "8e02":
                    case "8f02": case "9102": case "a002": case "a102": return 0.25f;
                    case "d102": case "dd02": case "e302": case "efde": case "e002":
                    case "ff02": case "ea02": case "fd02":
                    // Newer than REROLL's maps, read here like the Xbox One pads: Series X|S by cable and Bluetooth,
                    // Elite Series 2 (three ids), and an Xbox One pad with Bluetooth LE firmware.
                    case "120b": case "130b": case "000b": case "050b": case "220b": case "200b": return 0.20f;
                }
            }
            if (vendor == "4c05" && product is "c405" or "a00b" or "cc09" or "e60c" or "f20d")
                return 0.15f; // DualSense uses the DualShock 4 profile.
            if (vendor == "7e05" && product == "0920") return 0.15f;
        }
        if (name.Contains("Xbox 360", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Xbox360", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("XInput", StringComparison.OrdinalIgnoreCase)) return 0.25f;
        if (name.Contains("Xbox One", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Xbox Series", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Xbox Elite", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Xbox Wireless Controller", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Xbox Bluetooth Gamepad", StringComparison.OrdinalIgnoreCase)) return 0.20f;
        if (name.Contains("DualShock 4", StringComparison.OrdinalIgnoreCase)
            || name.Contains("DualSense", StringComparison.OrdinalIgnoreCase)
            || name.Contains("PS4", StringComparison.OrdinalIgnoreCase)
            || name.Contains("PS5", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Wireless Controller", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Switch Pro", StringComparison.OrdinalIgnoreCase)
            || (name.Contains("Nintendo", StringComparison.OrdinalIgnoreCase)
                && name.Contains("Pro Controller", StringComparison.OrdinalIgnoreCase))) return 0.15f;
        return 0f;
    }

    internal static Vector2 Apply(Vector2 stick, float radialDeadZone, float restRadius = 0f)
    {
        if (radialDeadZone == 0f)
            return new(ScaleAxis(stick.X), ScaleAxis(stick.Y));
        float length = stick.Length();
        if (length <= MathF.Max(radialDeadZone, restRadius)) return Vector2.Zero;
        // Rewired clamps the individual outputs, retaining full diagonals.
        float scale = (length - radialDeadZone) / ((1f - radialDeadZone) * length);
        return (stick * scale).Clamp(-Vector2.One, Vector2.One);
    }

    static float ScaleAxis(float value) =>
        MathF.CopySign(MathF.Max(0f, MathF.Abs(value) - DefaultDeadZone) / (1f - DefaultDeadZone), value);

    internal static float ApplyLegacyCutoff(float value) => MathF.Abs(value) < DefaultDeadZone ? 0f : value;
}
