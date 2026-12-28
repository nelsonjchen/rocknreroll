using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using KatamariReroll.Host.Render;

namespace KatamariReroll.Tests;

/// Glyphs on a small first page (Host/Render/GlyphPages.cs) are the ones that Godot puts on its own. Headless.
public partial class GlyphPagesContract : Node
{
    public override void _Ready()
    {
        int failures = 0;
        void Check(bool ok, string what) { if (!ok) { failures++; GD.PrintErr($"FAIL {what}"); } }
        var server = TextServerManager.GetPrimaryInterface();
        var data = ((FontFile)ThemeDB.FallbackFont).Data;
        const string little = "Roll!", much = "ABCDEFGHIJKLMNOPQRSTUVWXYZ abcdefghijklmnopqrstuvwxyz 0123456789 .,:;!?()";

        // Every glyph of a text: where it lies, and its pixels.
        (string[] Glyphs, List<Vector2I> Pages) Drawn(string text, int size, bool prepared)
        {
            using var font = new FontFile { Data = data };
            if (prepared) { GlyphPages.Prepare(font, size); GlyphPages.Prepare(font, size); }
            using var line = new TextParagraph(); line.AddString(text, font, size);
            var glyphs = new List<string>(); var pages = new List<Vector2I>(); var key = new Vector2I(size, 0);
            foreach (var glyph in server.ShapedTextGetGlyphs(line.GetLineRid(0)))
            {
                var on = (Rid)glyph["font_rid"]; long index = (long)glyph["index"];
                server.FontRenderGlyph(on, key, index);
                int page = (int)server.FontGetGlyphTextureIdx(on, key, index);
                string pixels = "";
                if (page >= 0)
                {
                    using var image = server.FontGetTextureImage(on, key, page);
                    using var part = image.GetRegion((Rect2I)server.FontGetGlyphUVRect(on, key, index));
                    pixels = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(part.GetData()));
                }
                glyphs.Add($"{index} {glyph["offset"]} {glyph["advance"]} {server.FontGetGlyphOffset(on, key, index)} {server.FontGetGlyphSize(on, key, index)} {pixels}");
            }
            var rid = font.GetRids()[0];
            for (int i = 0; i < server.FontGetTextureCount(rid, key); i++) { using var page = server.FontGetTextureImage(rid, key, i); pages.Add(page.GetSize()); }
            return (glyphs.ToArray(), pages);
        }

        foreach (int size in new[] { 9, 24, 48, 90, 200, 300 })
            foreach (var text in new[] { little, much })
            {
                var small = Drawn(text, size, true); var own = Drawn(text, size, false);
                Check(small.Glyphs.Length >= text.Length * 3 / 4 && small.Glyphs.SequenceEqual(own.Glyphs), $"size {size}: the glyphs of '{text}' are Godot's own");
                if (text == little && size <= 90) Check(small.Pages.Count == 1 && small.Pages[0].X == 512, $"size {size}: one small page holds a word, not {string.Join(' ', small.Pages)}");
                if (text == much && size == 200) Check(small.Pages.Count > 1, "more letters than a page holds get more pages");
            }
        GD.Print($"{(failures == 0 ? "PASS" : "FAIL")} glyph_pages");
        GetTree().Quit(failures == 0 ? 0 : 1);
    }
}
