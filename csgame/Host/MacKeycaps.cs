using System;
using System.Collections.Generic;
using Godot;
using KatamariReroll.Host.Render;
using KeyCode = UnityEngine.KeyCode;
using Picture = UnityEngine.Texture2D;

namespace KatamariReroll.Host;

/// REROLL's key pictures are a Windows keyboard's. On a Mac the keys Apple prints differently are drawn
/// when the game loads its key pictures: REROLL's own cap from the player's own texture, emptied, with
/// the word or symbol the player's keyboard has (MacKeyboard), from the Mac's own fonts. Nothing is
/// shipped. Anything missing or unexpected leaves REROLL's picture.
/// Keys REROLL has no picture of are drawn the same way, on every system (AddLetter).
///
/// Every place that draws a key takes it from KeyImage, so all of them follow. With another keyboard the
/// same pictures get new pixels, so prompts already on screen follow too.
public static class MacKeycaps
{
    /// What to print, with sizes on the 132-pixel cap. A word has its font size; a symbol its height and
    /// the width of its lines (REROLL's words are drawn with 9-pixel lines, its arrows with 11 to 15).
    /// Dot: the side REROLL's left/right dot is on. Wide: on Return's cap, where REROLL's is a square one.
    internal readonly record struct Mark(string Text, float Size, float Line = 0, int Dot = 0, bool Wide = false)
    {
        internal bool Word => Line == 0;
    }

    // As large as the caps allow, to be read in a prompt at 1280x720, where a cap is 22 pixels high.
    const float Longest = 52, Letters = 56, Short = 62;

    /// What Apple prints: on keyboards with words, and on those with symbols. None: REROLL's own picture
    /// already shows it (its arrows for return and shift, its crossed box for delete, Esc).
    ///
    /// Page up and down keep their symbol among the words: "page up" takes two lines, too small to read
    /// in a prompt at 1280x720. New keyboards print them as plain arrows, which in the game are the arrow
    /// keys, so both have the symbols macOS shows in its menus.
    /// The keypad's enter is a caret under a bar, not return's arrow.
    /// Forward delete is the symbol alone on every current keyboard. The words that need it are on Return's
    /// wide cap: a square one has no room for them.
    internal static readonly (KeyCode Key, Mark? Words, Mark? Symbols)[] Table =
    {
        (KeyCode.Tab, new("tab", Short), new("⇥", 60, 13)),
        (KeyCode.LeftShift, new("shift", Letters, Dot: -1), null),
        (KeyCode.RightShift, new("shift", Letters, Dot: 1), null),
        (KeyCode.LeftControl, new("control", Longest, Dot: -1), new("⌃", 44, 14, -1)),
        (KeyCode.RightControl, new("control", Longest, Dot: 1), new("⌃", 44, 14, 1)),
        (KeyCode.LeftAlt, new("option", Letters, Dot: -1), new("⌥", 64, 13, -1)),
        (KeyCode.RightAlt, new("option", Letters, Dot: 1), new("⌥", 64, 13, 1)),
        (KeyCode.Return, new("return", Letters), null),
        (KeyCode.Backspace, new("delete", Letters, Wide: true), null),
        (KeyCode.KeypadEnter, new("enter", Letters, Wide: true), new("⌅", 58, 13)),
        (KeyCode.Escape, new("esc", Short), null),
        (KeyCode.Home, new("home", Letters, Wide: true), new("⤒", 70, 12)),
        (KeyCode.End, new("end", Short), new("⤓", 70, 12)),
        (KeyCode.Delete, new("⌦", 74, 10), new("⌦", 74, 10)),
        (KeyCode.PageUp, new("⇞", 92, 12), new("⇞", 92, 12)),
        (KeyCode.PageDown, new("⇟", 92, 12), new("⇟", 92, 12)),
    };

    /// The word on a key of the player's keyboard, or null where it has a symbol.
    internal static string Word(KeyCode key, MacLegends legends)
    {
        if (legends == MacLegends.Words)
            foreach (var row in Table)
                if (row.Key == key) return row.Words is { Word: true } mark ? mark.Text : null;
        return null;
    }

    // The system font has control, option and forward delete; Lucida Grande, on every Mac, tab and page
    // up and down; Apple Symbols home and end if the system font hasn't.
    static readonly string[] Fonts = { ".AppleSystemUIFont", "Lucida Grande", "Menlo", "Apple Symbols" };

    static readonly HashSet<KeyCode> asked = new();

    // REROLL's own caps of the table's keys (and I's, for an empty square one), and the pictures shown.
    static readonly Dictionary<KeyCode, Cap> caps = new();
    static readonly Dictionary<KeyCode, Picture> shown = new();

    /// Swaps the pictures of a Mac's own keys. KeyImage.Setup calls it once.
    public static void Apply(Dictionary<KeyCode, Picture> pictures)
    {
        asked.Clear();
        accented.Clear();
        if (!OperatingSystem.IsMacOS()) return;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        int made = Redraw(pictures, MacKeyboard.Legends);
        GD.Print($"[mac-keys] {made} key pictures drawn ({MacKeyboard.Legends}) in {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:0} ms");
    }

    /// Another kind of keyboard: the pictures in use get its words or symbols, one each frame so that
    /// nothing hitches; without a node, all at once.
    internal static async void Refresh(Node host = null)
    {
        int turn = ++turns;
        double longest = 0;
        Refreshing = true;
        using var letters = new Lettering();
        foreach (var row in Table)
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            Draw(row, MacKeyboard.Legends, letters);
            longest = Math.Max(longest, System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            if (host == null) continue;
            await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame);
            if (turn != turns) return;
        }
        Drawn++;
        Refreshing = false;
        GD.Print($"[mac-keys] another keyboard ({MacKeyboard.Legends}): at most {longest:0.0} ms in a frame");
    }

    static int turns;

    /// The pictures are getting another keyboard's words or symbols.
    internal static bool Refreshing { get; private set; }

    /// Counts the times the pictures changed after the first, for whoever keeps a copy of one.
    internal static int Drawn { get; private set; }

    internal static int Redraw(Dictionary<KeyCode, Picture> pictures, MacLegends legends)
    {
        caps.Clear();
        shown.Clear();
        if (pictures.TryGetValue(KeyCode.I, out var letter) && Cap.Read(letter) is { } square) caps[KeyCode.I] = square;
        foreach (var row in Table)
            if (pictures.TryGetValue(row.Key, out var original) && Cap.Read(original) is { } cap)
            {
                caps[row.Key] = cap;
                shown[row.Key] = new Picture(2, 2) { name = original.name + "_mac", filterMode = original.filterMode, wrapMode = original.wrapMode };
            }
        turns++;
        Refreshing = false;
        int made = 0;
        using var letters = new Lettering();
        foreach (var row in Table) if (Draw(row, legends, letters)) made++;
        foreach (var (key, picture) in shown) pictures[key] = picture;
        return made;
    }

    /// One key's picture; false where it is REROLL's own.
    static bool Draw((KeyCode Key, Mark? Words, Mark? Symbols) row, MacLegends legends, Lettering letters)
    {
        if (!shown.TryGetValue(row.Key, out var picture)) return false;
        var cap = caps[row.Key];
        bool made = false;
        if ((legends == MacLegends.Words ? row.Words : row.Symbols) is { } mark && letters.Get(mark) is { } ink && Empty(cap, mark) is { } empty)
        {
            empty.Draw(ink, mark);
            cap = empty;
            made = true;
        }
        cap.Show(picture);
        return made;
    }

    static Cap Empty(Cap own, Mark mark)
    {
        var cap = own.Copy();
        if (!mark.Wide && cap.Clear(mark.Dot)) return cap;
        // "Delete" and "Home" fill their caps from edge to edge, so there is no clean column in them: I's cap.
        if (!caps.TryGetValue(mark.Wide ? KeyCode.Return : KeyCode.I, out var other) || !mark.Wide && !other.SameShape(own)) return null;
        cap = other.Copy();
        return cap.Clear(0) ? cap : null;
    }

    /// A key REROLL has no picture of (its assignment screen would show a white box): the one left of the bottom
    /// letters on a European keyboard, "#", "+" and others with keys of their own there, F13 to F15.
    /// KeyImage asks before each picture it hands out; each key is tried once.
    public static void AddLetter(KeyCode key, Dictionary<KeyCode, Picture> pictures, Dictionary<KeyCode, UnityEngine.Sprite> sprites)
    {
        Accent(key, pictures, sprites);
        if (pictures.ContainsKey(key) || Printed(key) == null || !asked.Add(key)) return;
        if (Letter(key, pictures) is not { } picture) return;
        pictures[key] = picture;
        sprites[key] = UnityEngine.Sprite.Create(picture, new UnityEngine.Rect(0, 0, picture.width, picture.height), UnityEngine.Vector2.zero);
    }

    // The keys that have an accented letter's picture now, with REROLL's own.
    static readonly Dictionary<KeyCode, (string Print, Picture Picture, UnityEngine.Sprite Sprite)> accented = new();

    /// Puts the letter of the player's keyboard on such a key, and REROLL's picture back when the layout has changed.
    static void Accent(KeyCode key, Dictionary<KeyCode, Picture> pictures, Dictionary<KeyCode, UnityEngine.Sprite> sprites)
    {
        var print = Accented(key);
        bool drawn = accented.TryGetValue(key, out var own);
        if (print == own.Print) return;
        if (drawn) (pictures[key], sprites[key]) = (own.Picture, own.Sprite);
        accented.Remove(key);
        if (print == null || !pictures.TryGetValue(key, out var picture) || !sprites.TryGetValue(key, out var sprite)) return;
        accented[key] = (print, picture, sprite);
        if (Letter(key, pictures) is not { } letter) return;
        pictures[key] = letter;
        sprites[key] = UnityEngine.Sprite.Create(letter, new UnityEngine.Rect(0, 0, letter.width, letter.height), UnityEngine.Vector2.zero);
    }

    static Dictionary<char, KeyLegend> legends;
    static bool inputMethod;
    static (string Layout, ulong Time) legendsFrom;

    /// What is on a Mac's key that counts as the US keyboard's sign in its place because it types no plain character
    /// (NativeInputBackend.MacCode): Ü, È or Å right of P. Null for any other key. The other signs with such places
    /// can't be assigned. With a Japanese input method every key counts by its US place, and a Japanese keyboard has
    /// "@" and "[" right of P. Main thread only; the layout is asked at most once a second.
    internal static string Accented(KeyCode key)
    {
        if (key is not (KeyCode.LeftBracket or KeyCode.RightBracket or KeyCode.Comma or KeyCode.Period or KeyCode.Slash) || KeyboardPicture.Here != KeyboardPicture.Maker.Mac) return null;
        ulong now = Time.GetTicksMsec();
        if (legends == null || legendsFrom.Layout != MacKeyLayout.Layout || now - legendsFrom.Time > 1000)
        {
            var shape = MacKeyboard.Type() ?? "ANSI";
            (legends, legendsFrom) = (MacKeyLayout.Read(shape), (MacKeyLayout.Layout, now));
            inputMethod = MacKeyLayout.Own(shape) == null;
        }
        if (inputMethod) return legends[(char)key].Main is [> ' ' and < (char)127 and var sign] && sign != (char)key ? sign.ToString() : null;
        if (legends[(char)key].Main is not [> (char)127] letter) return null;
        // Where another key types the sign itself, that one is meant.
        foreach (var other in legends.Values) if (other.Main == ((char)key).ToString()) return null;
        return letter.ToUpperInvariant(); // a Swiss one's ü, with è above it, is Ü here like the other letters
    }

    /// What such a key has on it; null for one the game can't be given. Main thread only.
    internal static string Printed(KeyCode key) => Accented(key) ?? key switch
    {
        // Windows has one name for the key left of the bottom letters, and for a Japanese keyboard's "\ _": this
        // one, whatever it types.
        KeyCode.Pipe when KeyboardPicture.Here == KeyboardPicture.Maker.Windows && PcKeyLayout.Source() is { } typed && PcKeyLayout.Extra(typed) is { } extra => extra,
        > KeyCode.Space and < KeyCode.Delete => char.ToUpperInvariant((char)key).ToString(),
        KeyCode.F13 or KeyCode.F14 or KeyCode.F15 => key.ToString(),
        KeyCode.Print => "PrtSc",
        KeyCode.Help => "Help",
        _ => null,
    };

    internal static Picture Letter(KeyCode key, Dictionary<KeyCode, Picture> pictures)
    {
        if (Printed(key) is not { } print) return null;
        bool mac = KeyboardPicture.Here == KeyboardPicture.Maker.Mac;
        // A word longer than "F13" is on Return's wide cap.
        if (!pictures.TryGetValue(print.Length > 3 ? KeyCode.Return : KeyCode.I, out var original) || Cap.Read(original) is not { } cap || !cap.Clear(0)) return null;
        // The system font at half its drawn size is as big as REROLL's letters, and as heavy. "_" is drawn as
        // words are, by their line: in the middle of its cap it would be a "-".
        if (mac && print.Length == 1 && print != "_" && Glyph(print[0]) is { } glyph)
        {
            cap.Draw(glyph, new Mark(print, Accented(key) == null ? glyph.Image.GetHeight() / 2 : Math.Min(100, glyph.Image.GetHeight() / 2), .01f)); // Å and Ü would reach the cap's edges
            glyph.Image.Dispose();
            return cap.Finish(original);
        }
        // Off a Mac the engine's own font, the same on every PC, as in the tutorial's keyboard.
        var font = mac ? Rounded() : ThemeDB.FallbackFont;
        try
        {
            if ((Text(print, font) ?? (key == KeyCode.Pipe ? Text("|", font) : null)) is not { } ink) return null;
            // As big as REROLL's letters, or as the cap allows. A sign or letter is in its middle.
            float size = Math.Min(Em, (print.Length > 3 ? 150f : 96f) * Em / ink.Image.GetWidth());
            cap.Draw(ink, print.Length > 1 || print == "_" ? new Mark(print, size) : new Mark(print, Math.Min(100, ink.Image.GetHeight() * size / Em), .01f));
            ink.Image.Dispose();
            return cap.Finish(original);
        }
        finally { if (mac) font.Dispose(); }
    }

    /// The words and symbols of one round of drawing (left and right keys share theirs), and their font.
    sealed class Lettering : IDisposable
    {
        readonly Dictionary<string, Ink> inks = new();
        Font font;

        internal Ink Get(Mark mark) => inks.TryGetValue(mark.Text, out var ink) ? ink
            : inks[mark.Text] = mark.Word ? Text(mark.Text, font ??= Rounded()) : Glyph(mark.Text[0]);

        public void Dispose()
        {
            foreach (var ink in inks.Values) ink?.Image.Dispose();
            font?.Dispose();
        }
    }

    /// White on nothing, cropped to its bounds. For a word, its top edge's height above the baseline.
    internal sealed record Ink(Image Image, float Rise = 0);

    /// A word, at Em pixels, in `font` (Rounded). Null without the font or one of the letters.
    internal static Ink Text(string word, Font font)
    {
        foreach (char letter in word) if (!font.HasChar(letter)) return null;
        var text = TextServerManager.GetPrimaryInterface();
        var shaped = text.CreateShapedText();
        var size = new Vector2I(Em, 0);
        var sheets = new Dictionary<(Rid, long), Image>();
        var canvas = Image.CreateEmpty(Em * (word.Length + 1), Em * 2, false, Image.Format.Rgba8);
        try
        {
            text.AddText(shaped, word, font, Em);
            float x = Em / 2f;
            foreach (var letter in text.Glyphs(shaped))
            {
                var face = letter[NativeTextLayout.FontRidKey].AsRid();
                long glyph = letter[NativeTextLayout.IndexKey].AsInt64();
                text.FontRenderGlyph(face, size, glyph);
                long page = text.FontGetGlyphTextureIdx(face, size, glyph);
                if (page < 0 && text.FontGetGlyphSize(face, size, glyph).X <= 0) { x += letter[NativeTextLayout.AdvanceKey].AsSingle(); continue; } // a space
                if (page < 0) { canvas.Dispose(); return null; }
                if (!sheets.TryGetValue((face, page), out var sheet))
                {
                    sheets[(face, page)] = sheet = text.FontGetTextureImage(face, size, page);
                    sheet.Convert(Image.Format.Rgba8);
                }
                var at = new Vector2(x, Em * 1.25f) + letter[NativeTextLayout.OffsetKey].AsVector2() + text.FontGetGlyphOffset(face, size, glyph);
                canvas.BlendRect(sheet, (Rect2I)text.FontGetGlyphUVRect(face, size, glyph), (Vector2I)at.Round());
                x += letter[NativeTextLayout.AdvanceKey].AsSingle() - Em * .03f; // set for small text; closer together at this size
            }
            var used = canvas.GetUsedRect();
            var ink = used.Size.X < 8 ? null : new Ink(canvas.GetRegion(used), Em * 1.25f - used.Position.Y);
            canvas.Dispose();
            return ink;
        }
        finally
        {
            text.FreeRid(shaped);
            foreach (var sheet in sheets.Values) sheet?.Dispose();
        }
    }

    const int Em = 128;

    /// The system's rounded font, as heavy as REROLL's words.
    internal static Font Rounded(int weight = 680)
    {
        var axes = new Godot.Collections.Dictionary { [TextServerManager.GetPrimaryInterface().NameToTag("weight")] = weight };
        using var own = axes.Own();
        return new FontVariation { BaseFont = RoundedFile(), VariationOpentype = axes };
    }

    static Font RoundedFile()
    {
        // macOS doesn't hand this font out by name.
        const string path = "/System/Library/Fonts/SFNSRounded.ttf";
        var file = new FontFile { SubpixelPositioning = TextServer.SubpixelPositioning.Disabled, Hinting = TextServer.Hinting.None, AllowSystemFallback = false };
        if (System.IO.File.Exists(path) && file.LoadDynamicFont(path) == Error.Ok) return file;
        file.Dispose();
        return new SystemFont { FontNames = new[] { ".AppleSystemUIFont" }, SubpixelPositioning = TextServer.SubpixelPositioning.Disabled, Hinting = TextServer.Hinting.None, AllowSystemFallback = false };
    }

    /// The symbol in white on nothing, cropped to its real bounds, from the first of the Mac's fonts
    /// that has it; null when none does.
    internal static Ink Glyph(char symbol)
    {
        const int Size = 256;
        foreach (var name in Fonts)
        {
            using var font = new SystemFont
            {
                FontNames = new[] { name }, FontWeight = 600, AllowSystemFallback = false, GenerateMipmaps = false,
                SubpixelPositioning = TextServer.SubpixelPositioning.Disabled, Hinting = TextServer.Hinting.None,
            };
            var text = TextServerManager.GetPrimaryInterface();
            var faces = font.GetRids();
            using var own = ((Godot.Collections.Array)faces).Own();
            foreach (var face in faces)
            {
                if (!text.FontHasChar(face, symbol)) continue;
                var size = new Vector2I(Size, 0);
                long glyph = text.FontGetGlyphIndex(face, Size, symbol, 0);
                text.FontRenderGlyph(face, size, glyph);
                long page = text.FontGetGlyphTextureIdx(face, size, glyph);
                if (glyph == 0 || page < 0) continue;
                using var sheet = text.FontGetTextureImage(face, size, page);
                if (sheet == null || sheet.IsEmpty()) continue;
                var drawn = sheet.GetRegion((Rect2I)text.FontGetGlyphUVRect(face, size, glyph));
                drawn.Convert(Image.Format.Rgba8);
                var used = drawn.GetUsedRect();
                if (used.Size.X < 8 || used.Size.Y < 8) { drawn.Dispose(); continue; }
                var cropped = drawn.GetRegion(used);
                drawn.Dispose();
                return new Ink(cropped);
            }
        }
        return null;
    }

    /// One of REROLL's caps, top row first.
    internal sealed class Cap
    {
        // Inside its rims a cap has one colour along each row, so a column beside the left rim is an
        // empty cap's. REROLL's dot sits in a lower corner, clear of the words.
        const int Rim = 11, DotFrom = 15, DotTo = 31, DotTop = 96, DotBottom = 118;

        int width, height, left, top, right, bottom;
        byte[] pixels;

        internal static Cap Read(Picture picture)
        {
            using var image = picture?.godotTexture?.GetImage();
            return Read(image);
        }

        internal static Cap Read(Image image)
        {
            if (image == null || image.IsEmpty()) return null;
            if (image.IsCompressed()) image.Decompress();
            image.ClearMipmaps();
            image.Convert(Image.Format.Rgba8);
            var cap = new Cap { width = image.GetWidth(), height = image.GetHeight(), pixels = image.GetData() };
            return cap.Measure() ? cap : null;
        }

        bool Measure()
        {
            left = width; top = height; right = bottom = 0;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    if (pixels[(y * width + x) * 4 + 3] > 8)
                    { left = Math.Min(left, x); right = Math.Max(right, x + 1); top = Math.Min(top, y); bottom = Math.Max(bottom, y + 1); }
            if (right - left < 64 || bottom - top < 64) return false;
            // Unity's textures are stored bottom row first. The lit edge is a cap's top.
            if (Light(left + Rim, top + 3) < Light(left + Rim, bottom - 4))
            {
                for (int y = 0; y < height / 2; y++)
                    for (int i = 0; i < width * 4; i++)
                        (pixels[y * width * 4 + i], pixels[(height - 1 - y) * width * 4 + i]) = (pixels[(height - 1 - y) * width * 4 + i], pixels[y * width * 4 + i]);
                (top, bottom) = (height - bottom, height - top);
            }
            return true;
        }

        int Light(int x, int y) => pixels[(y * width + x) * 4] * pixels[(y * width + x) * 4 + 3];

        internal bool SameShape(Cap other) => (width, height, left, top, right, bottom) == (other.width, other.height, other.left, other.top, other.right, other.bottom);
        internal Cap Copy() { var copy = (Cap)MemberwiseClone(); copy.pixels = (byte[])pixels.Clone(); return copy; }

        /// Empties the cap, except REROLL's dot (-1 left, 1 right). False, unchanged, when the columns
        /// beside the two rims differ or aren't dark all the way down: a word reaches them.
        internal bool Clear(int dot)
        {
            int from = left + Rim, to = right - 1 - Rim;
            for (int y = top + 14; y < bottom - 6; y++)
                if (pixels[(y * width + from) * 4] > 100 || pixels[(y * width + to) * 4] > 100) return false;
            for (int y = top; y < bottom; y++)
                for (int c = 0; c < 4; c++)
                    if (Math.Abs(pixels[(y * width + from) * 4 + c] - pixels[(y * width + to) * 4 + c]) > 16) return false;
            for (int y = top; y < bottom; y++)
                for (int x = from + 1; x < to; x++)
                {
                    int side = dot < 0 ? x - left : right - 1 - x;
                    if (dot != 0 && y - top is >= DotTop and <= DotBottom && side is >= DotFrom and <= DotTo) continue;
                    Array.Copy(pixels, (y * width + from) * 4, pixels, (y * width + x) * 4, 4);
                }
            return true;
        }

        internal void Draw(Ink ink, Mark mark)
        {
            // Everything is measured on a 132-pixel cap.
            float scale = (bottom - top) / 132f, centreX = (left + right) / 2f, centreY = (top + bottom) / 2f, size, grow = 0, from;
            using var small = (Image)ink.Image.Duplicate();
            if (mark.Word)
            {
                // All words stand on one line, set so that half their height is above the middle.
                size = small.GetHeight() * mark.Size / Em * scale;
                from = centreY + (.32f * mark.Size - ink.Rise * mark.Size / Em) * scale;
            }
            else
            {
                // The lines are widened evenly on all sides, so the symbol is drawn that much smaller first:
                // height = inner + 2 grow; line = thin * inner + 2 grow
                float thin = LineWidth(small) / (float)small.GetHeight();
                float inner = Math.Min(mark.Size, (mark.Size - mark.Line) / Math.Max(.01f, 1 - thin));
                grow = Math.Max(0, (mark.Size - inner) / 2) * scale;
                size = inner * scale;
                from = centreY - MathF.Round(size) / 2f;
            }
            int h = Math.Max(1, (int)MathF.Round(size)), w = Math.Max(1, (int)MathF.Round(size * small.GetWidth() / small.GetHeight()));
            small.Resize(w, h, Image.Interpolation.Lanczos);
            var covers = small.GetData();
            int reach = (int)MathF.Ceiling(grow) + 1;
            int originX = (int)MathF.Round(centreX - w / 2f), originY = (int)MathF.Round(from);
            for (int y = -reach; y < h + reach; y++)
                for (int x = -reach; x < w + reach; x++)
                {
                    float cover = 0;
                    for (int dy = -reach; dy <= reach && cover < 1; dy++)
                        for (int dx = -reach; dx <= reach; dx++)
                        {
                            int sx = x + dx, sy = y + dy;
                            if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                            float near = Math.Clamp(grow + 1 - MathF.Sqrt(dx * dx + dy * dy), 0, 1);
                            if (near > 0) cover = Math.Max(cover, near * covers[(sy * w + sx) * 4 + 3] / 255f);
                        }
                    if (cover > 0) Blend(originX + x, originY + y, cover);
                }
        }

        /// The symbol's line width in its own pixels: the most common run of ink, across and down.
        static int LineWidth(Image glyph)
        {
            int w = glyph.GetWidth(), h = glyph.GetHeight();
            var data = glyph.GetData();
            var runs = new int[Math.Max(w, h) + 1];
            void Scan(int lines, int length, Func<int, int, int> at)
            {
                for (int line = 0; line < lines; line++)
                    for (int i = 0, run = 0; i <= length; i++)
                        if (i < length && data[at(line, i) * 4 + 3] > 127) run++;
                        else { if (run > 3) runs[run]++; run = 0; }
            }
            Scan(h, w, (y, x) => y * w + x);
            Scan(w, h, (x, y) => y * w + x);
            int best = 4;
            for (int i = 4; i < runs.Length; i++) if (runs[i] > runs[best]) best = i;
            return best;
        }

        void Blend(int x, int y, float cover)
        {
            if (x < left || y < top || x >= right || y >= bottom) return;
            int i = (y * width + x) * 4;
            float under = pixels[i + 3] / 255f * (1 - cover), alpha = cover + under;
            for (int c = 0; c < 3; c++) pixels[i + c] = (byte)MathF.Round((255 * cover + pixels[i + c] * under) / alpha);
            pixels[i + 3] = (byte)MathF.Round(alpha * 255);
        }

        internal Picture Finish(Picture original)
        {
            var picture = new Picture(2, 2) { name = original.name + "_mac", filterMode = original.filterMode, wrapMode = original.wrapMode };
            Show(picture);
            return picture;
        }

        /// New pixels for a picture that may be on screen: the same textures, its smaller copies too.
        internal void Show(Picture picture)
        {
            var smaller = picture.Reduced;
            picture.LoadImage(Image.CreateFromData(width, height, false, Image.Format.Rgba8, pixels));
            picture.Reduced = smaller ?? new ReducedArt(picture.BottomRowFirst);
            smaller?.Refresh();
        }

        internal Color At(int x, int y) { int i = (y * width + x) * 4; return Color.Color8(pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]); }
    }
}
