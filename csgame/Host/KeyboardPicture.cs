using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace KatamariReroll.Host;

/// Draws a keyboard in the flat style of REROLL's keyboard picture, whose colours it has: a compact Mac one, or
/// a PC one without a number pad. A Mac's letters come from its own fonts, a PC's from the engine's.
/// No pixels of REROLL's, Apple's or Microsoft's are shipped or copied.
internal static class KeyboardPicture
{
    internal enum Maker { Mac, Windows, Linux }

    /// Whose keyboard the player has; null for REROLL's picture (Android, Quest). Contracts and the harness set it.
    internal static Maker? Here = OperatingSystem.IsMacOS() ? Maker.Mac : OperatingSystem.IsWindows() ? Maker.Windows : OperatingSystem.IsLinux() ? Maker.Linux : null;

    /// What the picture shows: the keyboard's shape ("ANSI", "ISO ", "JIS ", on a PC also "ABNT"), a Mac's words
    /// or symbols, and the player's layout.
    internal sealed record Look(string Shape, MacLegends Legends, Dictionary<char, KeyLegend> Keys, Maker By = Maker.Mac)
    {
        /// Main thread only. Null when the player's layout isn't known.
        internal static Look Current()
        {
            if (Here is not { } by) return null;
            if (by == Maker.Mac)
            {
                string shape = MacKeyboard.Type() ?? "ANSI";
                return new(shape, MacKeyboard.Legends, MacKeyLayout.Read(shape));
            }
            if (PcKeyLayout.Source() is not { } typed) return null;
            var pc = PcKeyLayout.Read(typed);
            return new(pc.Shape, default, pc.Keys, by);
        }

        internal bool Same(Look other) => other != null && Shape == other.Shape && Legends == other.Legends && By == other.By
            && Keys.Count == other.Keys.Count && Keys.All(key => other.Keys.TryGetValue(key.Key, out var legend) && legend == key.Value);

        internal List<Cap> Caps() => By == Maker.Mac ? KeyboardShapes.Mac(Shape, Legends) : KeyboardShapes.Pc(Shape, By == Maker.Windows ? "Win" : "Super");
    }

    // Everything below is in units of a 60th of a key.
    const float Unit = 60, Border = 14, Lip = 10;
    /// Clear pixels around the keyboard, so that its edges are smooth.
    internal const int Margin = 4;

    /// How large a keyboard is. Shown: its width in REROLL's 2000 pixels wide picture, as much as fits its height.
    internal readonly record struct Plan(float Width, float Height, float Shown)
    {
        internal static Plan Of(List<Cap> caps, Maker by) => new(
            caps.Max(cap => cap.Box.X + cap.Box.W) * Unit + 2 * Border, caps.Max(cap => cap.Box.Y + cap.Box.H + cap.Box.Foot) * Unit + 2 * Border + Lip,
            by == Maker.Mac ? 1650 : 1880);

        /// The picture's pixels in a unit: a little more than on a 5K screen.
        internal float Density => 2200 / Width;
        internal Vector2I Size => new((int)MathF.Ceiling(Width * Density) + 2 * Margin, (int)MathF.Ceiling(Height * Density) + 2 * Margin);

        /// A key's part of the picture, from the top left.
        internal Rect2I Pixels(Box box)
        {
            int left = Margin + (int)MathF.Floor((Border + box.X * Unit) * Density), top = Margin + (int)MathF.Floor((Border + box.Y * Unit) * Density);
            return new(left, top, Margin + (int)MathF.Ceiling((Border + (box.X + box.W) * Unit) * Density) - left,
                Margin + (int)MathF.Ceiling((Border + (box.Y + box.H + box.Foot) * Unit) * Density) - top);
        }
    }

    // REROLL's colours: the case, its light and dark edges, and a key's socket.
    static readonly Color Case = Color.Color8(82, 197, 219), Edge = Color.Color8(82, 139, 183), Under = Color.Color8(49, 109, 153), Socket = Color.Color8(0, 58, 99);

    /// A key's colours, and how far it is down.
    readonly record struct Paint(Color Side, Color Front, Color Face, Color Print, float Sunk = 0);

    // REROLL's, but the legends a little darker, to be read at 1280x720.
    static readonly Paint Up = new(Color.Color8(115, 174, 206), Color.Color8(82, 148, 178), Color.Color8(222, 241, 252), Color.Color8(60, 134, 186));
    // A key that is held goes down, as REROLL's L1 and R1 do (3 of the pad picture's 1024 pixels; they keep their
    // colour). A cap that is seen from above hardly shows that, so it also has the yellow of the antenna.
    static readonly Paint Held = new(Color.Color8(244, 195, 18), Color.Color8(214, 150, 10), Color.Color8(249, 229, 54), Socket, 3.5f);

    internal enum Place { Middle, Left, Right }

    /// A key's place in key widths. Foot: how much lower its narrower lower part ends (the tall return), and where that begins.
    internal readonly record struct Box(float X, float Y, float W, float H, float Foot = 0, float FootX = 0);

    /// One key: a character's place (Char), a word or symbol (Text), or a picture ("lock", "up"...). Key and Side:
    /// what Godot calls the key in this place; Key.None for one that no system reports.
    internal readonly record struct Cap(Box Box, char Char = '\0', string Text = null, Place At = Place.Middle, Key Key = Key.None, KeyLocation Side = KeyLocation.Unspecified)
    {
        /// The rectangles the key is made of: two for a tall return, since a key beside its foot is in the same one.
        internal IEnumerable<Box> Parts()
        {
            yield return Box with { Foot = 0, FootX = 0 };
            if (Box.Foot > 0) yield return new(Box.X + Box.FootX, Box.Y + Box.H, Box.W - Box.FootX, Box.Foot);
        }
    }

    /// The keyboard, and the same with nothing but its keys, all held; top row first. Any thread. Throws without a font.
    internal static Image[] Draw(Look look)
    {
        var caps = look.Caps();
        var plan = Plan.Of(caps, look.By);
        float width = plan.Width, height = plan.Height;
        var canvas = new Canvas(plan, Edge);
        canvas.Fill(Rounded(0, 0, width, height, 16), Under);
        canvas.Fill(Rounded(0, 0, width, height - Lip, 16), Edge);
        canvas.Fill(Rounded(2, 1.5f, width - 2, height - Lip, 14.5f), Case);
        // Only the caps, so that nothing of a key shows at the edge of its neighbour's part.
        var held = new Canvas(plan, Held.Side);
        using var pen = new Pen(look.By);
        foreach (var cap in caps)
        {
            Print(canvas, Up);
            Print(held, Held);

            void Print(Canvas on, Paint paint)
            {
                var face = DrawKey(on, cap.Box, paint);
                if (cap.Char != 0) { if (look.Keys.TryGetValue(cap.Char, out var legend)) pen.Letter(on, paint.Print, face, legend); }
                else if (cap.Text != null) pen.Label(on, paint.Print, face, cap.Text, cap.At);
            }
        }
        return new[] { canvas.Finish(), held.Finish() };
    }

    /// A cap like REROLL's: a dark socket, sides and a darker front that meet at the corners, and a light face. Gives the face's place.
    static Rect2 DrawKey(Canvas canvas, Box box, Paint paint)
    {
        float left = Border + box.X * Unit, top = Border + box.Y * Unit, right = left + box.W * Unit, bottom = top + box.H * Unit;
        const float gap = 2.5f, rim = 1.8f, side = 3.5f;
        float head = 1 + paint.Sunk, front = 6.5f - paint.Sunk;
        var upper = (left, top, right, bottom);
        var lower = (left: left + box.FootX * Unit, top, right, bottom: bottom + box.Foot * Unit);
        Shape Part(float l, float t, float r, float b, float round)
        {
            var one = Rounded(upper.left + l, upper.top + t, upper.right - r, upper.bottom - b, round);
            if (box.Foot == 0) return one;
            var other = Rounded(lower.left + l, lower.top + t, lower.right - r, lower.bottom - b, round);
            return new(one.Bounds.Expand(other.Bounds.End), (x, y) => MathF.Min(one.Away(x, y), other.Away(x, y)));
        }
        float edge = gap - rim;
        if (paint.Sunk == 0) canvas.Fill(Part(edge, edge, edge, edge, 8), Socket);
        var cap = Part(gap, gap, gap, gap, 6.5f);
        canvas.Fill(cap, paint.Side);
        // The front: nearer the face's lower edge than its sides, by the slant of the corners.
        float Slant((float left, float top, float right, float bottom) part, float x, float y)
        {
            float across = MathF.Max(part.left + gap + side - x, x - (part.right - gap - side)) / side, down = (y - (part.bottom - gap - front)) / front;
            return (MathF.Max(across, 0) - down) * side;
        }
        canvas.Fill(cap with { Away = (x, y) => MathF.Max(cap.Away(x, y), box.Foot > 0 && x > lower.left + gap ? Slant(lower, x, y) : Slant(upper, x, y)) }, paint.Front);
        canvas.Fill(Part(gap + side, gap + head, gap + side, gap + front, 5.5f), paint.Face);
        // A tall key's label is on its lower part.
        if (box.Foot > 0) (left, top, bottom) = (lower.left, bottom, lower.bottom);
        return new(left + gap + side, top + gap + head, right - left - 2 * (gap + side), bottom - top - 2 * gap - head - front);
    }

    /// Bounds, and how far a point is outside the shape (inside: less than 0), in units.
    readonly record struct Shape(Rect2 Bounds, Func<float, float, float> Away);

    static Shape Rounded(float left, float top, float right, float bottom, float round)
    {
        float middleX = (left + right) / 2, middleY = (top + bottom) / 2, halfX = (right - left) / 2 - round, halfY = (bottom - top) / 2 - round;
        return new(new(left, top, right - left, bottom - top), (x, y) =>
        {
            float dx = MathF.Abs(x - middleX) - halfX, dy = MathF.Abs(y - middleY) - halfY;
            return dx > 0 && dy > 0 ? MathF.Sqrt(dx * dx + dy * dy) - round : MathF.Max(dx, dy) - round;
        });
    }

    sealed class Canvas
    {
        readonly Vector2I Size;
        readonly float Density;
        readonly byte[] pixels;

        /// Clear, in the edge's colour, so that no dark line shows around it.
        internal Canvas(Plan plan, Color edge)
        {
            (Size, Density) = (plan.Size, plan.Density);
            pixels = new byte[Size.X * Size.Y * 4];
            for (int i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2]) = ((byte)edge.R8, (byte)edge.G8, (byte)edge.B8);
        }

        internal void Fill(Shape shape, Color color)
        {
            var bounds = shape.Bounds;
            int left = Math.Max(0, (int)(bounds.Position.X * Density) + Margin - 1), right = Math.Min(Size.X, (int)(bounds.End.X * Density) + Margin + 2);
            int top = Math.Max(0, (int)(bounds.Position.Y * Density) + Margin - 1), bottom = Math.Min(Size.Y, (int)(bounds.End.Y * Density) + Margin + 2);
            for (int y = top; y < bottom; y++)
                for (int x = left; x < right; x++)
                    Blend(x, y, .5f - shape.Away((x + .5f - Margin) / Density, (y + .5f - Margin) / Density) * Density, color);
        }

        /// White ink, its left and top edges in units, `size` of its pixels in a unit.
        internal void Stamp(Image ink, float left, float top, float size, Color color)
        {
            int width = Math.Max(1, (int)MathF.Round(ink.GetWidth() / size * Density)), height = Math.Max(1, (int)MathF.Round(ink.GetHeight() / size * Density));
            using var small = (Image)ink.Duplicate();
            small.Resize(width, height, Image.Interpolation.Lanczos);
            var covers = small.GetData();
            int fromX = (int)MathF.Round(left * Density) + Margin, fromY = (int)MathF.Round(top * Density) + Margin;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    if (fromX + x >= 0 && fromX + x < Size.X && fromY + y >= 0 && fromY + y < Size.Y)
                        Blend(fromX + x, fromY + y, covers[(y * width + x) * 4 + 3] / 255f, color);
        }

        void Blend(int x, int y, float cover, Color color)
        {
            if (cover <= 0) return;
            cover = MathF.Min(cover, 1);
            int i = (y * Size.X + x) * 4;
            float under = pixels[i + 3] / 255f * (1 - cover), alpha = cover + under;
            pixels[i] = (byte)MathF.Round((color.R8 * cover + pixels[i] * under) / alpha);
            pixels[i + 1] = (byte)MathF.Round((color.G8 * cover + pixels[i + 1] * under) / alpha);
            pixels[i + 2] = (byte)MathF.Round((color.B8 * cover + pixels[i + 2] * under) / alpha);
            pixels[i + 3] = (byte)MathF.Round(alpha * 255);
        }

        internal Image Finish() => Image.CreateFromData(Size.X, Size.Y, false, Image.Format.Rgba8, pixels);
    }

    /// Prints the legends. A character the font hasn't is left out.
    sealed class Pen : IDisposable
    {
        const int Em = 128; // of MacKeycaps.Text
        readonly Font font;
        readonly bool own;
        // A PC keyboard has more keys in the same place, so its legends are larger on them.
        readonly float large;
        Font japanese;
        readonly Dictionary<string, MacKeycaps.Ink> inks = new();

        internal Pen(Maker by)
        {
            // The engine's font is the same on every PC.
            own = by == Maker.Mac;
            large = own ? 1 : 1.16f;
            font = own ? MacKeycaps.Rounded(560) : ThemeDB.FallbackFont;
            if (!font.HasChar('Q')) throw new InvalidOperationException("no font for the keys");
        }

        internal void Letter(Canvas canvas, Color ink, Rect2 face, KeyLegend legend)
        {
            float middle = face.GetCenter().Y;
            if (legend.Top == "" && !char.IsAsciiDigit(legend.Main[0]))
            {
                Word(canvas, ink, face, legend.Main, char.IsLetter(legend.Main, 0) ? 24 : 20, middle, Place.Middle);
                return;
            }
            // A Japanese keyboard's 0 has nothing above it.
            if (legend.Top != "") Word(canvas, ink, face, legend.Top, 17, middle - 11, Place.Middle);
            Word(canvas, ink, face, legend.Main, 17, middle + 11, Place.Middle);
        }

        internal void Label(Canvas canvas, Color ink, Rect2 face, string text, Place at)
        {
            var middle = face.GetCenter();
            switch (text)
            {
                case "lock": Lock(canvas, ink, middle); return;
                case "up": Arrow(canvas, ink, middle, 0, -1); return;
                case "down": Arrow(canvas, ink, middle, 0, 1); return;
                case "left": Arrow(canvas, ink, middle, -1, 0); return;
                case "right": Arrow(canvas, ink, middle, 1, 0); return;
            }
            float low = at == Place.Middle ? middle.Y : face.End.Y - 12 * large;
            if (face.Size.Y < 40) low = middle.Y; // the function row
            if (text.Length == 1) Symbol(canvas, ink, face, text[0], low, at);
            else Word(canvas, ink, face, text, text[0] == 'F' ? 14 : at == Place.Middle && text.Length > 2 ? 13 : 15, low, at);
        }

        /// Around `middle` by the height of its capitals, like all words of its row.
        void Word(Canvas canvas, Color color, Rect2 face, string text, float size, float middle, Place at)
        {
            if (!inks.TryGetValue(text, out var ink)) inks[text] = ink = MacKeycaps.Text(text, text[0] >= 0x3000 ? japanese ??= Japanese() : font);
            if (ink == null) return;
            size *= large;
            float scale = Em / size, width = ink.Image.GetWidth() / scale, room = face.Size.X - (own ? 6 : 4);
            if (width > room) { scale *= width / room; size = Em / scale; width = room; }
            canvas.Stamp(ink.Image, Left(face, width, at), middle + .35f * size - ink.Rise / scale, scale, color);
        }

        void Symbol(Canvas canvas, Color color, Rect2 face, char symbol, float middle, Place at)
        {
            string key = "symbol " + symbol;
            if (!inks.TryGetValue(key, out var ink)) inks[key] = ink = MacKeycaps.Glyph(symbol);
            if (ink == null) return;
            float height = symbol switch { '⌃' => 8, '⇥' => 12, '⌥' or '↩' or '⌫' => 14, '⌘' => 17, _ => 18 }, scale = ink.Image.GetHeight() / height;
            canvas.Stamp(ink.Image, Left(face, ink.Image.GetWidth() / scale, at), middle - height / 2, scale, color);
        }

        static float Left(Rect2 face, float width, Place at) => at switch
        {
            Place.Left => face.Position.X + 6,
            Place.Right => face.End.X - 6 - width,
            _ => face.GetCenter().X - width / 2,
        };

        void Arrow(Canvas canvas, Color color, Vector2 middle, int across, int down)
        {
            const float tip = 5.5f, half = 5.5f;
            canvas.Fill(new(new(middle.X - 8, middle.Y - 8, 16, 16), (x, y) =>
            {
                float along = (x - middle.X) * across + (y - middle.Y) * down, beside = MathF.Abs((x - middle.X) * down + (y - middle.Y) * across);
                float slope = half / (2 * tip), length = MathF.Sqrt(1 + slope * slope);
                return MathF.Max(-along - tip, (beside - (tip - along) * slope) / length);
            }), color);
        }

        /// The lock on the key that is in this corner.
        void Lock(Canvas canvas, Color color, Vector2 middle)
        {
            canvas.Fill(Rounded(middle.X - 6, middle.Y - 1, middle.X + 6, middle.Y + 8, 1.8f), color);
            var bow = Rounded(middle.X - 3.6f, middle.Y - 7, middle.X + 3.6f, middle.Y + 6, 3.6f);
            canvas.Fill(bow with { Bounds = new(middle.X - 6, middle.Y - 9, 12, 8.5f), Away = (x, y) => MathF.Max(MathF.Abs(bow.Away(x, y)) - 1, y - middle.Y) }, color);
        }

        static Font Japanese() => new SystemFont { FontNames = new[] { "Hiragino Sans", "Hiragino Kaku Gothic ProN", "Yu Gothic UI", "Yu Gothic", "Meiryo", "MS Gothic", "Noto Sans CJK JP" }, FontWeight = 600, AllowSystemFallback = false };

        public void Dispose()
        {
            foreach (var ink in inks.Values) ink?.Image.Dispose();
            if (own) font.Dispose();
            japanese?.Dispose();
        }
    }
}
