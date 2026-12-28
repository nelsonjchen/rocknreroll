using System;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Tests;

/// Texture2D's whole-block pixel calls give exactly what its one-pixel calls give, without a call into
/// Godot for each pixel: pressing the Prince's camera reads and writes a 1024x576 photo in one frame.
public partial class TexturePixelsContract : Node
{
    int failures;
    void Check(bool ok, string what) { if (!ok) { failures++; GD.PrintErr($"FAIL {what}"); } }
    static bool Same(U.Color a, U.Color b) => a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;

    public override void _Ready()
    {
        var random = new Random(1);
        float Value() => random.Next(4) switch { 0 => random.Next(256) / 255f, 1 => (float)random.NextDouble() * 3 - 1, _ => (float)random.NextDouble() };
        U.Color Any() => new(Value(), Value(), Value(), Value());
        const int width = 37, height = 64;

        var one = new U.Texture2D(width, height); var all = new U.Texture2D(width, height);
        var colors = new U.Color[width * height];
        for (int i = 0; i < colors.Length; i++) colors[i] = i < 256 ? new U.Color(i / 255f, i / 255f, i / 255f, i / 255f) : Any();
        for (int i = 0; i < colors.Length; i++) one.SetPixel(i % width, i / width, colors[i]);
        all.SetPixels(colors);
        bool Equal(U.Texture2D a, U.Texture2D b)
        {
            for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) if (!Same(a.GetPixel(x, y), b.GetPixel(x, y))) return false;
            return true;
        }
        Check(Equal(one, all), "SetPixels writes what SetPixel writes");

        // Blocks, also over each edge: writes outside the picture are dropped, reads take the nearest pixel.
        foreach (var (x, y) in new[] { (5, 7), (-3, -2), (30, 60) })
        {
            var block = new U.Color[12 * 9];
            for (int i = 0; i < block.Length; i++) { block[i] = Any(); one.SetPixel(x + i % 12, y + i / 12, block[i]); }
            all.SetPixels(x, y, 12, 9, block);
            Check(Equal(one, all), $"a block at {x},{y} writes what SetPixel writes");
            var read = all.GetPixels(x, y, 12, 9); bool same = true;
            for (int i = 0; i < read.Length; i++) same &= Same(read[i], all.GetPixel(x + i % 12, y + i / 12));
            Check(same, $"a block at {x},{y} reads what GetPixel reads");
        }
        var whole = all.GetPixels(); bool exact = whole.Length == colors.Length;
        for (int i = 0; exact && i < whole.Length; i++) exact = Same(whole[i], all.GetPixel(i % width, i / width));
        Check(exact, "GetPixels reads what GetPixel reads");

        // Scene loads ask for picture sizes on the read-ahead worker and the game's thread at once.
        var formats = new[] { Image.Format.Rgba8, Image.Format.Dxt1, Image.Format.Dxt5, Image.Format.R8 };
        int wrong = 0; Exception thrown = null; using (var together = new System.Threading.Barrier(4))
        {
            var workers = new System.Threading.Thread[4];
            for (int w = 0; w < workers.Length; w++) (workers[w] = new(() =>
            {
                for (int round = 0; round < 500; round++)
                {
                    together.SignalAndWait();
                    try
                    {
                        var format = formats[round % 4]; int across = 4 * (1 + round), chain = Data.TextureLoader.DataSize(across, 4, format, false);
                        int texels = across * 4, expected = format switch { Image.Format.Rgba8 => texels * 4, Image.Format.Dxt1 => texels / 2, _ => texels };
                        if (chain != expected || Data.TextureLoader.DataSize(4, 4, Image.Format.Rgba8, false) != 64) System.Threading.Interlocked.Increment(ref wrong);
                    }
                    catch (Exception e) { thrown = e; }
                }
            })).Start();
            foreach (var worker in workers) worker.Join();
        }
        Check(wrong == 0 && thrown == null, $"four threads ask for picture sizes together: {wrong} wrong, {thrown?.GetType().Name ?? "none"} thrown");

        // Pictures alike in name, shape and bytes share a texture, until one of them is edited.
        string Side(string name, byte value)
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"shared-{System.Environment.ProcessId}-{name}");
            var bytes = new byte[8 * 8 * 4]; Array.Fill(bytes, value); System.IO.File.WriteAllBytes(path, bytes); return path;
        }
        string first = Side("a", 40), second = Side("b", 40), other = Side("c", 41); int made = 0;
        ImageTexture Shared(string path, string name = "face")
        {
            var bytes = Data.SideFiles.Read(path);
            return Data.SharedTextures.Get(new(name, 8, 8, 4, 1, bytes.Length), path, bytes, () =>
            {
                System.Threading.Interlocked.Increment(ref made);
                using var image = Image.CreateFromData(8, 8, false, Image.Format.Rgba8, bytes); return ImageTexture.CreateFromImage(image);
            });
        }
        ImageTexture a = Shared(first), b = Shared(second), c = Shared(other), d = Shared(first, "tear");
        Check(ReferenceEquals(a, b) && !ReferenceEquals(a, c) && !ReferenceEquals(a, d) && made == 3, $"equal pictures share a texture, others do not ({made} made)");
        U.Texture2D shown = U.Texture2D.FromGodot("face", a), edited = U.Texture2D.FromGodot("face", b);
        edited.SetPixel(0, 0, U.Color.white); edited.Apply();
        Check(ReferenceEquals(shown.godotTexture, a) && !ReferenceEquals(edited.godotTexture, a), "an edited picture leaves the shared texture alone");
        Check(ReferenceEquals(Shared(second), a), "the shared texture is still given out after that");
        Check(Data.SharedTextures.Claim(c), "a texture only one picture has may be freed"); c.Dispose();
        var again = Shared(other); Check(!ReferenceEquals(again, c) && GodotObject.IsInstanceValid(again), "a freed texture is not given out");
        var got = new ImageTexture[4]; made = 0;
        using (var together = new System.Threading.Barrier(4))
        {
            var workers = new System.Threading.Thread[4];
            for (int w = 0; w < 4; w++) { int n = w; (workers[w] = new(() => { together.SignalAndWait(); got[n] = Shared(n % 2 == 0 ? first : second, "together"); })).Start(); }
            foreach (var worker in workers) worker.Join();
        }
        Check(Array.TrueForAll(got, GodotObject.IsInstanceValid), "four threads load one picture together");
        foreach (var path in new[] { first, second, other }) System.IO.File.Delete(path);

        // A picture that waits to be shown is made once, when it is first asked for, unless it was given another.
        int later = 0;
        U.Texture2D Later() => new(8, 8) { godotTexture = null, makeLater = () => { later++; return a; } };
        var waiting = Later(); int width8 = waiting.width;
        Check(later == 0 && width8 == 8, "a waiting picture is not made for its size");
        Check(ReferenceEquals(waiting.godotTexture, a) && ReferenceEquals(waiting.godotTexture, a) && later == 1, "a waiting picture is made once");
        var given = Later(); given.godotTexture = b; Check(ReferenceEquals(given.godotTexture, b) && later == 1, "a waiting picture that was given another is not made");

        // The photo's own size, as OujiCameraController uses it.
        var photo = new U.Texture2D(1024, 576);
        photo.SetPixels(photo.GetPixels(0, 0, 1024, 576));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 5; i++) photo.SetPixels(photo.GetPixels(0, 0, 1024, 576));
        double ms = clock.Elapsed.TotalMilliseconds / 5;
        GD.Print($"{(failures == 0 ? "PASS" : "FAIL")} texture_pixels: a photo's pixels read and written in {ms:0.0} ms");
        GetTree().Quit(failures == 0 ? 0 : 1);
    }
}
