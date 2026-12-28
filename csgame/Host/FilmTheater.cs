using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using KatamariReroll.Host.Render;

namespace KatamariReroll.Host;

/// Debug only: every REROLL film by number, played through FilmPlayer with the
/// same US dub selection as the game (MovieSelection.SelectFilm). The Moon's
/// Memorial lists only some films; the rest play inside the story.
///
///   KATAMARI_DATA=<REROLL>/katamari_Data KATAMARI_IMPORT=<game-data>/cs \
///   Godot --path csgame res://Host/film_theater.tscn -- --enable-audio
///
/// Silent without --enable-audio, like every run from the checkout (AudioOutput).
/// Up/Down pick, Enter plays, D toggles the US dub, S toggles subtitles,
/// Space pauses, Esc stops. Subtitles are REROLL's (moviesubtitle timings and
/// king_text English, as UIMoviePlayer shows them), read from the converted
/// resources.assets.
public partial class FilmTheater : Control
{
    string usmRoot, movieRoot;
    string[] stems;
    ItemList list;
    Label status;
    TextureRect screen;
    FilmPlayer film;
    bool dub = true, subs = true;
    Label subtitle;
    readonly Dictionary<string, List<(float Start, float End, string Text)>> subtitles = new();
    List<(float Start, float End, string Text)> playing;
    // Tests: `-- --play STEM [--screenshot SECONDS PATH]` plays one film, saves
    // the window at that film time and quits.
    double shotAt = -1;
    string shotPath;

    public override void _Ready()
    {
        AudioOutput.Configure(LaunchArgs.Get());
        var data = System.Environment.GetEnvironmentVariable("KATAMARI_DATA") ?? "";
        var import = System.Environment.GetEnvironmentVariable("KATAMARI_IMPORT") ?? "";
        usmRoot = Path.Combine(data, "StreamingAssets", "Movies");
        movieRoot = Path.GetFullPath(Path.Combine(import, "../reroll/movies"));
        stems = Directory.Exists(usmRoot)
            ? Directory.GetFiles(usmRoot, "*.usm").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal).ToArray()
            : Array.Empty<string>();
        LoadSubtitles(Path.Combine(import, "resources.assets", "resources.assets.json.zst"));
        SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(new ColorRect { Color = Colors.Black, AnchorRight = 1, AnchorBottom = 1 });
        screen = new TextureRect { AnchorRight = 1, AnchorBottom = 1, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, Visible = false };
        AddChild(screen);
        list = new ItemList { Position = new Vector2(24, 56), Size = new Vector2(420, 640) };
        foreach (var stem in stems) list.AddItem(Describe(stem));
        list.ItemActivated += index => Play(stems[index]);
        AddChild(list);
        status = new Label { Position = new Vector2(24, 16) };
        AddChild(status);
        subtitle = new Label
        {
            AnchorLeft = 0, AnchorRight = 1, AnchorTop = 1, AnchorBottom = 1,
            OffsetTop = -110, OffsetBottom = -30,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        subtitle.AddThemeFontSizeOverride(EngineValues.Keep("font_size"), 30);
        subtitle.AddThemeConstantOverride(EngineValues.Keep("outline_size"), 8);
        subtitle.AddThemeColorOverride(EngineValues.Keep("font_outline_color"), Colors.Black);
        AddChild(subtitle);
        if (stems.Length > 0) { list.Select(0); list.GrabFocus(); }
        Show($"{stems.Length} films, {subtitles.Count} with subtitles");
        var args = OS.GetCmdlineUserArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--screenshot" && i + 2 < args.Length) { shotAt = double.Parse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture); shotPath = args[i + 2]; }
        }
        int play = Array.IndexOf(args, "--play");
        if (play >= 0 && play + 1 < args.Length) Play(args[play + 1]);
        // 1280x720 points, not pixels: Godot sizes windows in physical pixels,
        // so a Retina screen showed the theater at half size. Screenshot runs
        // keep the exact 1280x720 viewport.
        if (shotPath == null && DisplayServer.GetName() != "headless")
        {
            var window = GetWindow();
            void Fit()
            {
                float scale = Platform.DisplayDensity.PixelsPerPoint(window.CurrentScreen);
                var usable = DisplayServer.ScreenGetUsableRect(window.CurrentScreen);
                var size = new Vector2(1280, 720) * scale;
                size *= Mathf.Min(1f, Mathf.Min(usable.Size.X / size.X, usable.Size.Y / size.Y));
                var pixels = new Vector2I(Mathf.RoundToInt(size.X), Mathf.RoundToInt(size.Y));
                if (window.Size == pixels) return;
                window.Size = pixels;
                window.Position = usable.Position + (usable.Size - pixels) / 2;
                GD.Print($"[film theater] window {pixels.X}x{pixels.Y} px at screen scale {scale}");
            }
            Fit();
            window.DpiChanged += Fit;
            TreeExiting += () => window.DpiChanged -= Fit;
        }
    }

    /// UISubtitle: the time of the caption under the film before the last level. By the film while it plays, or loads: the
    /// game's own time falls behind it whenever a frame takes long, and the caption stayed on the picture.
    public static float CaptionTime(string caption, float own)
    {
        if (caption != "109" || CriMana.Player.Latest is not { } film || film.file?.EndsWith("/09.usm", StringComparison.Ordinal) != true) return own;
        if (film.status is CriMana.Player.Status.Stop or CriMana.Player.Status.StopProcessing or CriMana.Player.Status.Error) return own;
        return Math.Max(0, film.GetTime()) / 1_000_000f;
    }

    void LoadSubtitles(string dump)
    {
        try
        {
            using var file = File.OpenRead(dump);
            using var stream = new ZstdSharp.DecompressionStream(file);
            using var json = JsonDocument.Parse(stream);
            var text = new Dictionary<string, string>();
            JsonElement timings = default;
            foreach (var obj in json.RootElement.GetProperty("objects").EnumerateArray())
            {
                if (!obj.TryGetProperty("d", out var d) || d.ValueKind != JsonValueKind.Object || !d.TryGetProperty("m_Name", out var name)) continue;
                if (name.GetString() == "king_text")
                    foreach (var p in d.GetProperty("list").EnumerateArray())
                    {
                        var id = p.GetProperty("TEXT_ID").GetString();
                        text[id] = p.GetProperty("TEXT_DATA")[1].GetString(); // LANGUAGE.ENGLISH
                    }
                else if (name.GetString() == "moviesubtitle") timings = d.GetProperty("list").Clone();
            }
            if (timings.ValueKind != JsonValueKind.Array) return;
            foreach (var p in timings.EnumerateArray())
            {
                var stem = p.GetProperty("MOVIE_ID").GetString();
                if (!text.TryGetValue(p.GetProperty("TEXT_ID").GetString(), out var line)) continue;
                if (!subtitles.TryGetValue(stem, out var lines)) subtitles[stem] = lines = new();
                lines.Add((p.GetProperty("timeStart").GetSingle(), p.GetProperty("timeEnd").GetSingle(), line));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            GD.PushWarning($"[film theater] no subtitles: {e.Message}");
        }
    }

    string Describe(string stem)
    {
        var usm = Path.Combine(usmRoot, stem + ".usm");
        var film = UsMode.MovieSelection.SelectFilm(movieRoot, usm, stem, true, out _);
        var tags = film == null ? "" : film.Frames != null ? "   US dub, retimed" : "   US dub";
        return stem + tags + (subtitles.ContainsKey(stem) ? "   subs" : "");
    }

    void Show(string text) => status.Text = $"Film theater (debug)   US dub {(dub ? "on" : "off")} [D]   subtitles {(subs ? "on" : "off")} [S]   {text}";

    void Play(string stem)
    {
        Stop();
        var usm = Path.Combine(usmRoot, stem + ".usm");
        var chosen = UsMode.MovieSelection.SelectFilm(movieRoot, usm, stem, dub, out var sshd);
        film = FilmPlayer.Open(usm, false, 1f, chosen != null ? Task.Run(() => FilmPlayer.ReadDubAudio(sshd, chosen)) : null, chosen?.Frames);
        if (film == null) { Show($"{stem}: could not open"); return; }
        AddChild(film);
        film.Play();
        playing = subtitles.GetValueOrDefault(stem);
        screen.Visible = true;
        list.Visible = false;
        Show($"{stem}: {(chosen != null ? "US dub" + (chosen.Frames != null ? ", retimed" : "") : "REROLL audio")}   Space pause, Esc stop");
    }

    async void SaveAndQuit(string path)
    {
        GD.Print($"[film theater] {film?.Position:F2}s subtitle: \"{subtitle.Text}\"");
        if (DisplayServer.GetName() == "headless") { Stop(); GetTree().Quit(); return; }
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        var image = GetViewport().GetTexture().GetImage();
        var error = image?.SavePng(path) ?? Error.Failed;
        GD.Print($"[film theater] screenshot {path}: {error}");
        Stop();
        GetTree().Quit(error == Error.Ok ? 0 : 1);
    }

    void Stop()
    {
        if (film == null) return;
        film.Close();
        film.QueueFree();
        film = null;
        screen.Texture = null;
        subtitle.Text = "";
        playing = null;
        screen.Visible = false;
        list.Visible = true;
        list.GrabFocus();
        Show("");
    }

    public override void _Process(double delta)
    {
        if (film == null) return;
        screen.Texture = film.Texture;
        string line = "";
        if (subs && playing != null)
            foreach (var (start, end, text) in playing)
                if (film.Position >= start && film.Position < end) { line = text; break; }
        subtitle.Text = line;
        if (shotPath != null && film.Position >= shotAt)
        {
            var path = shotPath;
            shotPath = null;
            SaveAndQuit(path);
            if (film == null) return;
        }
        if (film.Ended) Stop();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (key.Keycode == Key.Escape) Stop();
        else if (key.Keycode == Key.Space && film != null) film.Paused = !film.Paused;
        else if (key.Keycode == Key.D && film == null) { dub = !dub; Show(""); }
        else if (key.Keycode == Key.S) { subs = !subs; Show(""); }
        else return;
        GetViewport().SetInputAsHandled();
    }
}
