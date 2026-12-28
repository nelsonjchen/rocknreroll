using System;
using System.Collections.Generic;
using MyGame.InputStatus;
using UnityEngine;

namespace KatamariReroll.Host;

/// Colored face buttons (Settings, Presentation; on in Chef's choice, off in Original REROLL).
///
/// REROLL's face buttons are white on a black cap for every pad, though its own tutorial pictures
/// of the pads have PlayStation's and Xbox's colors. With this on, Triangle, Circle, Cross and
/// Square are colored on every PlayStation pad, the DualSense too, and Y, B, A and X on every pad
/// that shows REROLL's Xbox icons except the ones whose own letters are not colored: Nintendo pads
/// (the port shows them Xbox icons, as PC REROLL does) and the Quest's Touch controllers.
/// Everything else (shoulders, sticks, D-pad, menu buttons, REROLL's own Switch icons, keys) stays white.
///
/// The picture is REROLL's own, read from the player's copy and repainted once, when first shown.
/// Only the symbol takes the color: the cap's rim is nearly as bright, but unlike the symbol it is
/// never opaque white. REROLL's caps are half transparent, and on a pale screen (the title's
/// "OK" and "Cancel") they turn grey, where white still reads and yellow or green does not. So the
/// cap under a colored symbol is more solid, so darker than the white icons beside it except on dark screens.
public static class PadColors
{
    static readonly Dictionary<Texture2D, Texture2D> cache = new();

    /// The symbol's color, or null for a button that has none.
    internal static Color32? Of(KeyMap key, bool playStation) => (key, playStation) switch
    {
        (KeyMap.Y, true) => new(72, 226, 165, 255),  // Triangle
        (KeyMap.B, true) => new(255, 98, 98, 255),   // Circle
        (KeyMap.A, true) => new(130, 184, 240, 255), // Cross
        (KeyMap.X, true) => new(255, 128, 214, 255), // Square
        (KeyMap.Y, false) => new(255, 206, 58, 255),
        (KeyMap.B, false) => new(255, 92, 82, 255),
        (KeyMap.A, false) => new(120, 214, 90, 255),
        (KeyMap.X, false) => new(80, 160, 255, 255),
        _ => null,
    };

    /// REROLL's icon, colored when the pad showing it has colored buttons. `key` is the button the
    /// picture shows, so its color follows the symbol whatever that button does.
    internal static Texture2D Apply(int padIndex, KeyMap key, IconType icons, Texture2D original)
    {
        if (icons is not (IconType.PS4 or IconType.PC) || Of(key, icons == IconType.PS4) is not { } color
            || !Platform.GameSettings.PadColors || icons == IconType.PC && WhiteLetters(padIndex)) return original;
        if (cache.TryGetValue(original, out var painted)) return painted;
        if (original.godotTexture == null) return original; // its file couldn't be read yet
        return cache[original] = Paint(original, color) ?? original;
    }

    /// Whether this pad's icons are colored now, for the prompts already on screen (PadPrompts.StateThisFrame).
    internal static bool Shown(int padIndex, bool playStation) =>
        Platform.GameSettings.PadColors && (playStation || !WhiteLetters(padIndex));

    // The pad in use, as for the tutorial picture: for Player 1 the last one used. Finding that
    // polls every pad, so only where a pad with white letters is connected.
    static bool WhiteLetters(int padIndex)
    {
        bool any = false;
        foreach (var joystick in Rewired.ReInput.ConnectedJoysticks) any |= IsWhite(joystick);
        if (!any) return false;
        if (padIndex == 0 && TutorialPads.Active() is { } active) return IsWhite(active);
        // Player 1 without a pad shows the icons of the pad left on the Mushroom (PadSharing.PadlessIcons).
        return IsWhite(First(padIndex) ?? First(1));
    }

    static bool IsWhite(Rewired.Joystick joystick) => joystick != null && (joystick.isNintendo || joystick.rawName == PadPrompts.QuestTouchName);

    static Rewired.Joystick First(int padIndex)
    {
        if (Rewired.ReInput.players.GetPlayer("Player" + padIndex) is { } player)
            foreach (var joystick in player.controllers.Joysticks) return joystick;
        return null;
    }

    static Texture2D Paint(Texture2D original, Color32 color)
    {
        // REROLL's pixels again from the player's files, or the texture where it has none (a replaced
        // picture). The smaller copies are made from them too, so no pixels are kept between uses.
        var read = original.Reduced;
        var texture = original.godotTexture;
        Godot.Image Pixels()
        {
            Godot.Image image = null;
            try { image = read?.Read(); }
            catch (Exception e) when (Data.UnreadFiles.Unreadable(e)) { } // REROLL's drive is away
            image ??= texture?.GetImage();
            if (image == null || image.IsEmpty()) return null;
            if (image.IsCompressed()) image.Decompress();
            image.ClearMipmaps();
            image.Convert(Godot.Image.Format.Rgba8);
            int width = image.GetWidth(), height = image.GetHeight();
            var pixels = image.GetData();
            Paint(pixels, width, height, color);
            image.SetData(width, height, false, Godot.Image.Format.Rgba8, pixels);
            return image;
        }
        using var painted = Pixels();
        if (painted == null) return null;
        var result = Texture2D.FromGodot(original.name + "_color", Godot.ImageTexture.CreateFromImage(painted)).WithSize(original.width, original.height);
        result.filterMode = original.filterMode;
        result.wrapMode = original.wrapMode;
        result.anisoLevel = original.anisoLevel;
        result.mipMapBias = original.mipMapBias;
        if (read != null) result.Reduced = new(Pixels);
        return result;
    }

    // The symbol: what is blended toward white within two pixels of its opaque white.
    const int Solid = 230, Cap = 40, Reach = 2;
    // Half-transparent black (117 to 135 of 255 in REROLL's caps) to nearly solid.
    const float CapOpacity = 1.8f;

    /// Paints an RGBA picture in place. Either row order.
    internal static void Paint(byte[] rgba, int width, int height, Color32 color)
    {
        var near = new bool[width * height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = (y * width + x) * 4;
            if (rgba[i + 3] < Solid || Math.Min(rgba[i], Math.Min(rgba[i + 1], rgba[i + 2])) < Solid) continue;
            for (int ny = Math.Max(0, y - Reach); ny <= Math.Min(height - 1, y + Reach); ny++)
                Array.Fill(near, true, ny * width + Math.Max(0, x - Reach), Math.Min(width - 1, x + Reach) - Math.Max(0, x - Reach) + 1);
        }
        for (int p = 0, i = 0; p < near.Length; p++, i += 4)
        {
            if (near[p])
            {
                // How much of the pixel is the white symbol; that share turns to the color.
                float ink = Mathf.Clamp01((Math.Min(rgba[i], Math.Min(rgba[i + 1], rgba[i + 2])) - Cap) / (float)(250 - Cap));
                rgba[i] = (byte)Math.Max(0, rgba[i] - ink * (255 - color.r) + .5f);
                rgba[i + 1] = (byte)Math.Max(0, rgba[i + 1] - ink * (255 - color.g) + .5f);
                rgba[i + 2] = (byte)Math.Max(0, rgba[i + 2] - ink * (255 - color.b) + .5f);
            }
            rgba[i + 3] = (byte)Math.Min(255, rgba[i + 3] * CapOpacity);
        }
    }
}
