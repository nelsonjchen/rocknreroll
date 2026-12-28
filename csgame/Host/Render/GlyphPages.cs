// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;

namespace KatamariReroll.Host.Render;

/// Godot keeps each font's glyphs in 1024x1024 pages, 2 MB in memory and 2 MB on the GPU, with at least one page
/// for every size. Text that is fitted to its box is tried at many sizes, most of them for a few letters: 46 pages
/// in a mission. A size's first page is made here, as small as a few lines of text need; Godot adds its own
/// when that one is full.
static class GlyphPages
{
    static readonly ConditionalWeakTable<Font, HashSet<int>> made = new();

    /// Before text of this font and size is shaped. The main thread's.
    internal static void Prepare(Font font, int size)
    {
        if (font is not FontFile || !made.GetOrCreateValue(font).Add(size)) return;
        var rid = font.GetRids()[0];
        var server = TextServerManager.GetPrimaryInterface();
        var key = new Vector2I(size, 0);
        if (server.FontGetTextureCount(rid, key) > 0) return;
        using var page = Image.CreateEmpty(512, Math.Clamp((int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)size * 4), 64, 512), false, Image.Format.La8);
        page.Fill(new Color(1, 1, 1, 0)); // as Godot's own: a letter's soft edge takes in the texels beside it
        server.FontSetTextureImage(rid, key, 0, page);
    }
}
