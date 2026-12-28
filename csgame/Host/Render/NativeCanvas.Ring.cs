// SPDX-License-Identifier: MIT
using System;
using Godot;
using TMPro;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Host.Render;

/// A ring drawn as shapes, not a picture: smooth at any size and pixel density. Its outside
/// touches the rect; the part shown starts at the top and runs clockwise.
public sealed class CountdownRing : UI.MaskableGraphic
{
    float amount = 1f;
    /// The line's width in canvas units.
    public float Width = 1f;
    public float Amount { get => amount; set { amount = U.Mathf.Clamp01(value); SetVerticesDirty(); } }
}

public partial class NativeCanvas
{
    const int RingSegments = 96;
    readonly Vector2[] ringPoints = new Vector2[4];
    readonly Color[] ringColors = new Color[4];
    // Its four circles from outside in, each edge fading over one pixel.
    static readonly float[] ringEdge = { 0f, 1f, 1f, 0f };

    /// Quads the canvas keeps while they stay the same: nothing here is allocated or uploaded as a mesh.
    void DrawRing(CountdownRing ring, U.Rect rect, in CanvasSpace space, Color color)
    {
        var center = space.Point(rect.center.x, rect.center.y);
        float outer = (space.Point(rect.xMax, rect.center.y) - center).Length();
        float inner = outer * (1f - 2f * ring.Width / rect.width);
        float half = .5f / (pixelScale > 0 ? pixelScale : 1f);
        float turn = ring.Amount * Mathf.Tau, fade = 2f * half / (outer + inner);
        if (turn <= 2f * fade) return; // under a pixel left
        Span<float> radii = stackalloc float[] { outer + half, outer - half, inner + half, inner - half };
        bool whole = ring.Amount >= 1f;
        int steps = Math.Max(1, (int)MathF.Ceiling(ring.Amount * RingSegments));
        float from = whole ? 0f : fade, length = whole ? turn : turn - 2f * fade;
        // The two ends fade over a pixel as well.
        if (!whole) Slice(-fade, fade, 0f, 1f, radii);
        for (int i = 0; i < steps; i++) Slice(from + length * i / steps, from + length * (i + 1) / steps, 1f, 1f, radii);
        if (!whole) Slice(turn - fade, turn + fade, 1f, 0f, radii);

        void Slice(float a, float b, float alphaA, float alphaB, ReadOnlySpan<float> radii)
        {
            Vector2 directionA = new(MathF.Sin(a), -MathF.Cos(a)), directionB = new(MathF.Sin(b), -MathF.Cos(b));
            for (int edge = 0; edge < 3; edge++)
            {
                CanvasGeometryScratch.Quad(ringPoints, center + directionA * radii[edge], center + directionB * radii[edge], center + directionB * radii[edge + 1], center + directionA * radii[edge + 1]);
                ringColors[0] = new Color(color, color.A * alphaA * ringEdge[edge]);
                ringColors[1] = new Color(color, color.A * alphaB * ringEdge[edge]);
                ringColors[2] = new Color(color, color.A * alphaB * ringEdge[edge + 1]);
                ringColors[3] = new Color(color, color.A * alphaA * ringEdge[edge + 1]);
                DrawPolygon(ringPoints, ringColors);
            }
        }
    }

    /// How wide this one line is drawn.
    public static float LineWidth(TMP_Text text) => LayoutTmp(text, text.rectTransform.rect.width).Widths[0];

    /// The middle of a centered single character's ink, from the middle of its text box.
    internal static U.Vector2 InkCenter(TMP_Text text)
    {
        var layout = LayoutTmp(text, text.rectTransform.rect.width);
        if (layout.Glyphs.Count == 0) return U.Vector2.zero;
        var (font, glyph, x, _) = layout.Glyphs[0];
        var face = text.font.m_fontInfo;
        float size = text.fontSize / Math.Max(1, font.m_fontInfo.PointSize) * (font.m_fontInfo.Scale == 0 ? 1 : font.m_fontInfo.Scale) * (glyph.scale == 0 ? 1 : glyph.scale);
        return new(x + (glyph.xOffset + glyph.width / 2f) * size - layout.Widths[0] / 2f,
            (glyph.yOffset - glyph.height / 2f) * size - (face.Ascender + face.Descender) / 2f * layout.Scale);
    }
}
