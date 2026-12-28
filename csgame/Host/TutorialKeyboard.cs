using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using KatamariReroll.Host.Render;
using UnityEngine;
using UnityEngine.UI;

namespace KatamariReroll.Host;

/// The tutorial's keyboard picture. REROLL's (keyboard_jpn, the same in every language) is a full-size Japanese
/// Windows keyboard; the player gets one with the shape and the key layout of their own: a compact Mac one with
/// the words or symbols of the key pictures beside it (MacKeycaps), or a PC one without a number pad.
/// KeyboardPicture draws it on another thread while the tutorial opens. The antenna is REROLL's own, shown from
/// the player's picture in its place, so its light stays right. Until the picture is there, or if anything is
/// missing or not known, REROLL's is shown.
///
/// The keys that are held (HeldKeys) light up. REROLL's keyboard has no such parts; its pads have L1 and R1 going
/// down. All keys are drawn held in a second picture, and a key's part of that is laid over it while it is down.
public sealed class TutorialKeyboard
{
    /// REROLL's picture, and the part of it that shows above the keyboard, from its top left. The
    /// antenna's foot goes on behind the case.
    internal const int Width = 2000, Height = 960, Top = 259;
    const int AntennaLeft = 940, AntennaTop = 30, AntennaRight = 1050, AntennaFoot = Top + 12;

    /// A picture that was drawn: the keyboard, its keys held (one frame later), and where they are.
    sealed class Drawn
    {
        internal KeyboardPicture.Look Look;
        internal List<KeyboardPicture.Cap> Caps;
        internal KeyboardPicture.Plan Plan;
        internal Sprite Keys;
        internal Texture2D Held;
        internal Godot.Image[] HeldCopies;
    }

    /// The last one, for the next tutorial (Restart, or another visit) while it is still in memory.
    static readonly WeakReference<Drawn> last = new(null);

    static readonly WeakReference<TutorialKeyboard> current = new(null);

    readonly Sprite original;
    Image picture;
    Image keyboard;
    Drawn shown;
    GameObject[] lights;
    int heldChanges;
    KeyboardPicture.Look asked, drawing;
    Task<Drawing> work;
    bool shownBefore, settled;
    long next;
    double askedMs, drawnMs;

    /// `slot` finds the keyboard picture's place. Does nothing where no keyboard is drawn, or without REROLL's expected picture.
    public TutorialKeyboard(Func<TutorialJoypad.Status> slot)
    {
        if (KeyboardPicture.Here == null) return;
        Image image = null;
        try { image = slot()?.imgController1; }
        catch (Exception e) { Godot.GD.PushWarning("[keyboard] no tutorial keyboard: " + e.Message); }
        if (image == null || image.sprite is not { texture: { width: Width, height: Height }, rect: { width: Width, height: Height } } sprite) return;
        (picture, original) = (image, sprite);
        current.SetTarget(this);
    }

    /// Every frame. `shown`: the player uses the keyboard. The first picture is made either way, so that
    /// it is there when they put a controller down.
    public void Update(bool shown)
    {
        if (picture == null) return;
        try { Follow(shown); Light(); }
        catch (Exception e)
        {
            // REROLL's picture again, for good.
            Godot.GD.PushWarning("[keyboard] tutorial keyboard not shown: " + e.Message);
            if (keyboard != null) UnityEngine.Object.Destroy(keyboard.gameObject);
            picture.sprite = original;
            picture = null;
        }
    }

    void Follow(bool shown)
    {
        if (this.shown is { HeldCopies: { } copies } fresh)
        {
            fresh.HeldCopies = null;
            fresh.Held = Texture("keyboard_held", copies);
        }
        if (work is { IsCompleted: true }) Finish();
        bool appears = shown && !shownBefore;
        shownBefore = shown;
        long now = Environment.TickCount64;
        // Another keyboard or layout: as often as MacKeyboard looks, also while a controller is used, so that
        // the picture is right when the keyboard comes back. 0.1 ms.
        if (appears || now >= next)
        {
            next = now + 500;
            long start = Stopwatch.GetTimestamp();
            var look = KeyboardPicture.Look.Current();
            askedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            settled = look == null ? asked == null : look.Same(asked);
            if (!settled) asked = look;
        }
        if (work != null || asked == drawing) return;
        // A change is drawn when the next look agrees: by then the key pictures have changed too, and the two
        // don't wait for each other's fonts.
        if (drawing != null && (!settled || MacKeycaps.Refreshing)) return;
        drawing = asked;
        if (drawing == null) { Restore(); return; }
        if (last.TryGetTarget(out var made) && asked.Same(made.Look)) { Show(made); return; }
        Begin(drawing);
    }

    // Apart from Follow, which would else make this lambda's closure every frame.
    void Begin(KeyboardPicture.Look wanted)
    {
        work = Task.Run(() => Draw(wanted));
        lock (drawings) drawings.Add(work);
        // Not kept when done: a picture is 15 MB and more, and the tutorial may be over before it is shown.
        work.ContinueWith(static done => { lock (drawings) drawings.Remove(done); }, TaskContinuationOptions.ExecuteSynchronously);
        if (waits || Godot.Engine.GetMainLoop() is not Godot.SceneTree tree) return;
        waits = true;
        tree.Root.TreeExiting += FinishDrawings;
    }

    /// The ones still running, also of a tutorial that is over (Restart).
    static readonly List<Task> drawings = new();
    static bool waits;

    /// The game is closing: the drawing uses the engine's fonts and images, which must not go before it ends.
    static void FinishDrawings()
    {
        Task[] running;
        lock (drawings) running = drawings.ToArray();
        foreach (var drawing in running) ((IAsyncResult)drawing).AsyncWaitHandle.WaitOne();
    }

    /// For contracts, which also stand in for the drawing.
    internal bool Busy => work != null;
    internal void Wait() { try { work?.Wait(); } catch (AggregateException) { } }
    internal static Func<KeyboardPicture.Look, Godot.Image[]> Drawer = KeyboardPicture.Draw;

    /// Both pictures, with their smaller copies for smaller windows, all as textures are stored (bottom row first).
    sealed record Drawing(Godot.Image[] Keys, Godot.Image[] Held);

    Drawing Draw(KeyboardPicture.Look look)
    {
        long start = Stopwatch.GetTimestamp();
        var pictures = Drawer(look);
        var drawing = new Drawing(Copies(pictures[0]), Copies(pictures[1]));
        drawnMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return drawing;

        static Godot.Image[] Copies(Godot.Image image)
        {
            image.FlipY();
            var copies = ReducedArt.Copies(image);
            copies[0] = image;
            return copies;
        }
    }

    void Finish()
    {
        var done = work;
        work = null;
        if (!done.IsCompletedSuccessfully)
        {
            Godot.GD.PushWarning("[keyboard] tutorial keyboard not drawn: " + done.Exception?.InnerException?.Message);
            return;
        }
        long start = Stopwatch.GetTimestamp();
        var texture = Texture("keyboard_player", done.Result.Keys);
        var caps = drawing.Caps();
        var drawn = new Drawn
        {
            Look = drawing, Caps = caps, Plan = KeyboardPicture.Plan.Of(caps, drawing.By), HeldCopies = done.Result.Held,
            Keys = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(.5f, .5f)),
        };
        last.SetTarget(drawn);
        Show(drawn);
        Godot.GD.Print($"[keyboard] tutorial keyboard: {drawing.By} {drawing.Shape.Trim()}{(drawing.By == KeyboardPicture.Maker.Mac ? " " + drawing.Legends : "")}, drawn in {drawnMs:0} ms on another thread; {askedMs:0.0} ms to ask, {Stopwatch.GetElapsedTime(start).TotalMilliseconds:0.0} ms to show");
    }

    static Texture2D Texture(string name, Godot.Image[] copies)
    {
        using var image = copies[0];
        copies[0] = null;
        var texture = Texture2D.FromGodot(name, Godot.ImageTexture.CreateFromImage(image));
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.Reduced = new ReducedArt(texture.godotTexture.GetImage, copies);
        return texture;
    }

    void Show(Drawn drawn)
    {
        if (picture == null) return; // the tutorial is over
        PutOut();
        shown = drawn;
        lights = new GameObject[drawn.Caps.Count];
        heldChanges = -1;
        if (keyboard == null)
        {
            // In front of REROLL's picture, which keeps its place and shows only the antenna.
            var layer = UnityEngine.Object.Instantiate(picture.gameObject, picture.transform, false);
            layer.name = "PlayerKeyboard";
            keyboard = layer.GetComponent<Image>();
        }
        // The case's place, not the picture's: that is rounded up to whole pixels.
        var plan = drawn.Plan;
        var texture = drawn.Keys.texture;
        float pixel = Pixel(plan);
        var rect = (RectTransform)keyboard.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
        rect.localScale = Vector3.one;
        rect.sizeDelta = new Vector2(texture.width, texture.height) * pixel;
        rect.anchoredPosition = new Vector2(texture.width * pixel / 2 - KeyboardPicture.Margin * pixel - plan.Shown / 2,
            Height / 2f - Top + KeyboardPicture.Margin * pixel - texture.height * pixel / 2);
        keyboard.sprite = drawn.Keys;
        keyboard.gameObject.SetActive(true);
        // Last, so that REROLL's keyboard goes only when the other is there.
        if (ReferenceEquals(picture.sprite, original)) picture.sprite = Antenna(original.texture);
    }

    /// REROLL's own picture: the player's layout is no longer known.
    void Restore()
    {
        PutOut();
        shown = null;
        if (keyboard != null) keyboard.gameObject.SetActive(false);
        picture.sprite = original;
    }

    /// The size of the drawn picture's pixels in REROLL's.
    static float Pixel(KeyboardPicture.Plan plan) => plan.Shown / plan.Width / plan.Density;

    /// The game stops for the Settings panel, over its last frame, with no keys held any more (HeldKeys):
    /// whether a key went dark, so that the frame is drawn again.
    internal static bool Paused() => current.TryGetTarget(out var art) && art.picture != null && art.Light();

    /// Whether a light changed.
    bool Light()
    {
        if (shown?.Held == null || heldChanges == HeldKeys.Changes) return false;
        heldChanges = HeldKeys.Changes;
        bool changed = false;
        for (int i = 0; i < lights.Length; i++)
        {
            var cap = shown.Caps[i];
            bool held = cap.Key != Godot.Key.None && HeldKeys.Has(cap.Key, cap.Side);
            if (held && lights[i] == null) lights[i] = Lit(cap);
            if (lights[i] == null || lights[i].activeSelf == held) continue;
            lights[i].SetActive(held);
            changed = true;
        }
        return changed;
    }

    /// The key's part of the picture with all keys held, over the key. Made the first time it is pressed.
    GameObject Lit(KeyboardPicture.Cap cap)
    {
        GameObject first = null;
        foreach (var part in cap.Parts())
        {
            var place = shown.Plan.Pixels(part);
            var layer = new GameObject("Held", true) { layer = keyboard.gameObject.layer };
            var rect = (RectTransform)layer.transform;
            rect.SetParent(first == null ? keyboard.transform : first.transform, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
            rect.sizeDelta = ((RectTransform)keyboard.transform).sizeDelta;
            layer.AddComponent<Image>().sprite = Part(shown.Held, new Rect(place.Position.X, shown.Held.height - place.End.Y, place.Size.X, place.Size.Y));
            first ??= layer;
        }
        return first;
    }

    /// The whole picture with only this part of it drawn, in its place. So its smaller copies serve the part too.
    static Sprite Part(Texture2D picture, Rect part)
    {
        var sprite = Sprite.Create(picture, new Rect(0, 0, picture.width, picture.height), new Vector2(.5f, .5f));
        sprite.textureRect = part;
        sprite.textureRectOffset = new Vector2(part.x, part.y);
        return sprite;
    }

    void PutOut()
    {
        if (lights == null) return;
        foreach (var light in lights) if (light != null) UnityEngine.Object.Destroy(light);
        lights = null;
    }

    static Sprite Antenna(Texture2D original) => Part(original, new Rect(AntennaLeft, Height - AntennaFoot, AntennaRight - AntennaLeft, AntennaFoot - AntennaTop));
}
