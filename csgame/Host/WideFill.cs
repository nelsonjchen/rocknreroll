using Godot;

namespace KatamariReroll.Host;

/// Wide screens (see WideScreen): REROLL lays out full-screen fills for a 1920x1080 box. Solid-colour
/// ones (fades, dims, letterbox and guide bars, black backdrops) exactly 1920 wide widen to cover any
/// screen; tiled backdrops gain two whole tiles each side, with the pivot moved so the original tiles
/// stay put. Textured full-width art is only logged: it needs art, not stretching. Each graphic is
/// handled once; scene loads include inactive objects, and a periodic pass catches runtime instances.
static class WideFill
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UnityEngine.UI.Graphic, object> seen = new();

    static readonly System.Collections.Generic.HashSet<string> logged = new();
    /// One log line a picture for the whole run: each mission brings its fades again, and each resize of the window
    /// fits the screen-shaped ones again.
    static void Log(string where, string picture, string what)
    {
        if (logged.Add(picture)) GD.Print($"[wide-fill] {where} {picture} {what}");
    }
    static readonly System.Collections.Generic.List<(UnityEngine.UI.Graphic owner, UnityEngine.UI.Image bar)> bars = new();
    static UnityEngine.UI.Graphic talkFade;
    static ulong nextTalkFadeSearch;
    /// Every frame: side bars copy their owner's alpha (black), so fades match.
    /// Films get plain black bars, as REROLL frames them (the blurred fill clashes with
    /// the game's flat look). `KATAMARI_WIDE_FILM=blur` keeps the blurred-copy experiment for comparison.
    static readonly bool FilmBlur = System.Environment.GetEnvironmentVariable("KATAMARI_WIDE_FILM") == "blur";
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UnityEngine.UI.Graphic, object> filmsPlayed = new();
    sealed class Blur
    {
        public UnityEngine.UI.RawImage Film, Fill;
        public SubViewport Viewport, Blurred; public TextureRect Source; public UnityEngine.Texture2D Texture;
    }
    static readonly System.Collections.Generic.List<Blur> blurs = new();
    // Two passes into small views that the canvas then magnifies (bilinear), so the fill is soft at any size:
    // a box shrink of the film to 480x270 (6x6 bilinear taps per texel: no aliasing of small bright points),
    // then a 13x13 Gaussian over that, about 4% of the width either side.
    static readonly Shader shrinkShader = new() { Code = @"shader_type canvas_item;
render_mode unshaded, blend_disabled;
void fragment() {
    vec3 sum = vec3(0.0);
    for (int y = 0; y < 6; y++) for (int x = 0; x < 6; x++)
        sum += texture(TEXTURE, UV + (vec2(float(x), float(y)) + 0.5 - 3.0) / 6.0 * SCREEN_PIXEL_SIZE).rgb;
    COLOR = vec4(sum / 36.0, 1.0);
}" };
    static readonly Shader blurShader = new() { Code = @"shader_type canvas_item;
render_mode unshaded, blend_disabled;
void fragment() {
    vec3 sum = vec3(0.0); float total = 0.0;
    for (int y = -6; y <= 6; y++) for (int x = -6; x <= 6; x++) {
        vec2 o = vec2(float(x), float(y));
        float w = exp(-dot(o, o) / 18.0);
        sum += texture(TEXTURE, clamp(UV + o * 1.6 * SCREEN_PIXEL_SIZE, 0.0, 1.0)).rgb * w; total += w;
    }
    COLOR = vec4(sum / total, 1.0);
}" };
    static (SubViewport view, TextureRect rect) Pass(Shader shader)
    {
        var view = new SubViewport { Size = new Vector2I(480, 270), Disable3D = true, TransparentBg = false, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        var rect = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, Size = new Vector2(480, 270), Material = new ShaderMaterial { Shader = shader } };
        view.AddChild(rect);
        return (view, rect);
    }
    static void UpdateBlur(Blur b)
    {
        var frame = b.Film.texture;
        bool playing = NativeMovieBackend.Current?.IsPlayingInto(b.Film) == true && frame?.godotTexture != null;
        if (playing && b.Viewport == null)
        {
            (b.Viewport, b.Source) = Pass(shrinkShader);
            var (blurView, blurRect) = Pass(blurShader);
            blurRect.Texture = b.Viewport.GetTexture();
            b.Viewport.AddChild(blurView);
            ((SceneTree)Engine.GetMainLoop()).Root.CallDeferred(Node.MethodName.AddChild, b.Viewport);
            b.Blurred = blurView;
            b.Texture = UnityEngine.Texture2D.FromGodot("WideFilmBlur", blurView.GetTexture());
            b.Texture.width = 480; b.Texture.height = 270;
            b.Fill.texture = b.Texture;
        }
        if (b.Viewport != null)
        {
            if (playing) b.Source.Texture = frame.godotTexture;
            var mode = playing ? SubViewport.UpdateMode.Always : SubViewport.UpdateMode.Disabled;
            b.Viewport.RenderTargetUpdateMode = mode; b.Blurred.RenderTargetUpdateMode = mode;
        }
        // The views' rows are top-first, like the decoder's frames: sample it the way the film is sampled.
        b.Fill.uvRect = b.Film.uvRect;
        // Before the first frame the film shows its own flat colour (usually black): the fill copies it. After the
        // film stops, its last frame often stays up and fades out (the tutorial's title card): the fill keeps the
        // last blurred frame and follows that fade.
        if (b.Viewport == null) { b.Fill.texture = b.Film.texture; b.Fill.color = b.Film.color; }
        else b.Fill.color = new UnityEngine.Color(.55f, .55f, .55f, b.Film.color.a);
        if (!b.Film.isActiveAndEnabled) { var c = b.Fill.color; b.Fill.color = new UnityEngine.Color(c.r, c.g, c.b, 0); }
    }

    /// The Home Planet's starry backdrop is a sprite (`back`) sized for 16:9 and placed a little low: on taller shapes
    /// (Vert+) its top edge shows. Mirrored copies all round continue it seamlessly, as for the Moon backdrop.
    public static void MirrorSprites(System.Collections.Generic.IEnumerable<UnityEngine.SpriteRenderer> renderers, string name, string where)
    {
        foreach (var r in renderers)
        {
            if (r.gameObject.name != name || r.sprite == null || seenSprites.TryGetValue(r, out _)) continue;
            seenSprites.Add(r, null);
            var size = new UnityEngine.Vector3(r.sprite.rect.width, r.sprite.rect.height, 0) / r.sprite.pixelsPerUnit;
            for (int row = -1; row <= 1; row++)
                for (int side = -1; side <= 1; side++)
                {
                    if (row == 0 && side == 0) continue;
                    var copy = new UnityEngine.GameObject("WideMirror");
                    copy.transform.SetParent(r.transform, false);
                    copy.transform.localPosition = new UnityEngine.Vector3(side * size.x, row * size.y, 0);
                    var cr = copy.AddComponent<UnityEngine.SpriteRenderer>();
                    cr.sprite = r.sprite; cr.sharedMaterial = r.sharedMaterial; cr.color = r.color;
                    cr.flipX = r.flipX ^ side != 0; cr.flipY = r.flipY ^ row != 0;
                    cr.sortingLayerID = r.sortingLayerID; cr.sortingOrder = r.sortingOrder;
                    copy.layer = r.gameObject.layer;
                }
            Log(where, name, $"sprite mirrored all round (size {size}, pivot {r.sprite.pivot})");
        }
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UnityEngine.SpriteRenderer, object> seenSprites = new();
    /// Starry backdrop planes (textured `back`, e.g. the ending credits' sky behind the Earth) are sized for a 16:9
    /// view at their distance: wider (Hor+) or taller (Vert+) views see their edges. Mirrored copies all round.
    public static void MirrorBackPlanes(System.Collections.Generic.IEnumerable<UnityEngine.MeshRenderer> renderers, string where)
    {
        foreach (var r in renderers)
        {
            if (r.gameObject.name == "WideMirror" || r.sharedMaterial?.mainTexture?.name != "back" || seenMeshes.TryGetValue(r, out _)) continue;
            var filter = r.GetComponent<UnityEngine.MeshFilter>();
            if (filter?.sharedMesh == null) continue;
            seenMeshes.Add(r, null);
            var b = filter.sharedMesh.bounds.size;
            // Unity's Plane is 10 x 10 in XZ; a quad is 1 x 1 in XY.
            bool xz = b.y <= b.z;
            float w = b.x > 0 ? b.x : 10, h = (xz ? b.z : b.y) > 0 ? (xz ? b.z : b.y) : 10;
            for (int row = -1; row <= 1; row++)
                for (int side = -1; side <= 1; side++)
                {
                    if (row == 0 && side == 0) continue;
                    var copy = new UnityEngine.GameObject("WideMirror");
                    copy.layer = r.gameObject.layer;
                    copy.transform.SetParent(r.transform, false);
                    copy.transform.localPosition = xz ? new UnityEngine.Vector3(side * w, 0, row * h) : new UnityEngine.Vector3(side * w, row * h, 0);
                    copy.transform.localScale = xz ? new UnityEngine.Vector3(side == 0 ? 1 : -1, 1, row == 0 ? 1 : -1) : new UnityEngine.Vector3(side == 0 ? 1 : -1, row == 0 ? 1 : -1, 1);
                    copy.AddComponent<UnityEngine.MeshFilter>().sharedMesh = filter.sharedMesh;
                    copy.AddComponent<UnityEngine.MeshRenderer>().sharedMaterial = r.sharedMaterial;
                }
            Log(where, $"{r.transform.parent?.name}/{r.gameObject.name}", $"backdrop plane mirrored all round (mesh {b}, layer {r.gameObject.layer})");
        }
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UnityEngine.MeshRenderer, object> seenMeshes = new();

    static (int width, int height) vsMaskScreen;
    static UnityEngine.Vector2 vsMaskSize, vsBaseSize, vsMaskAnchored; static UnityEngine.Vector3 vsBasePosition;
    /// After GameManager.Update: the VS result's dim over the losing player's pane (`objVSMask`) is laid out in
    /// 1920 units (GameManager: `1920f * width`), but the panes are fractions of the real screen and the HUD canvas
    /// spans it. Scale the game's size and position to the canvas width so the dim covers the loser's pane.
    public static void FixVsMask()
    {
        var hud = GlobalWork.Instance?.manHUD; var mask = hud?.objVSMask;
        if (mask == null || !mask.activeInHierarchy) return;
        var t = (UnityEngine.RectTransform)mask.transform;
        if (t.parent is not UnityEngine.RectTransform canvas) return;
        // REROLL writes the mask each frame until the split settles, then leaves it; scale from what it last
        // wrote, so a window that changes shape afterwards gets the right size (not ours scaled again). A resize
        // moves localPosition (the mask is anchored to an edge) but not anchoredPosition, so that tells a game
        // write from a resize.
        if (t.sizeDelta != vsMaskSize || t.anchoredPosition != vsMaskAnchored)
        {
            if (t.sizeDelta.x >= 1900) return;  // the full-screen fade, not a half
            vsBaseSize = t.sizeDelta; vsBasePosition = t.localPosition;
        }
        // The canvas takes a changed window's shape when the frame renders, after this: without laying it out now
        // the dim keeps the old shape for a frame, and flickers over both panes all through a window drag. Only after
        // REROLL's position is read above: laying out moves it, and after the split's last frame REROLL never writes
        // it again. (Not in WideScreen.Relayout: REROLL's SetCanvasScaler picks width or height matching in its
        // Update, after that.)
        var screen = (UnityEngine.Screen.width, UnityEngine.Screen.height);
        if (screen != vsMaskScreen) { vsMaskScreen = screen; Render.NativeCanvas.PrepareRoots(screen.width, screen.height); }
        float k = System.Math.Max(1f, canvas.rect.width / 1920f);
        var size = new UnityEngine.Vector2(vsBaseSize.x * k, vsBaseSize.y);
        var position = new UnityEngine.Vector3(vsBasePosition.x * k, vsBasePosition.y, vsBasePosition.z);
        if (t.sizeDelta != size) t.sizeDelta = size;
        if (t.localPosition != position) t.localPosition = position;
        vsMaskSize = t.sizeDelta; vsMaskAnchored = t.anchoredPosition;
    }

    // The pause screen's size badge ("Your katamari is as big as N of these"): REROLL draws its circle running
    // off the screen's top-left corner at 16:9, with the object centred across the part of the circle on screen.
    // Wider screens show more of the circle, so the object (ImageProp) is centred across whatever part of the
    // circle is on screen, and its name with it: REROLL's exact place at 16:9, the circle's centre once the whole width shows.
    // Taller screens keep the badge (SizeImage) and object at the screen's top, cut off as in REROLL.
    static readonly System.Collections.Generic.List<(UnityEngine.RectTransform t, UnityEngine.Vector2 applied, UnityEngine.Vector2 expected)> cornerPins = new();
    public static void FindCornerPins(UnityEngine.SceneManagement.Scene scene)
    {
        foreach (var root in scene.GetRootGameObjects())
            foreach (var t in root.GetComponentsInChildren<UnityEngine.RectTransform>(true))
                if ((t.name == "SizeImage" && t.Find("Image_back") != null) || (t.name == "ImageProp" && t.Find("CollectProp_2D") != null)
                    || (t.name == "CollectedPropName" && t.parent?.Find("Image_back") != null))
                    cornerPins.Add((t, UnityEngine.Vector2.zero, t.anchoredPosition));
    }
    public static void PinCorners()
    {
        for (int i = cornerPins.Count - 1; i >= 0; i--)
        {
            var (t, applied, expected) = cornerPins[i];
            if (t == null) { cornerPins.RemoveAt(i); continue; }
            if (!t.gameObject.activeInHierarchy) continue;
            var canvas = t.GetComponentInParent<UnityEngine.Canvas>()?.rootCanvas;
            if (canvas == null || canvas.transform is not UnityEngine.RectTransform c) continue;
            // The name sits inside the badge, which already carries the vertical offset.
            var offset = new UnityEngine.Vector2(0, t.name == "CollectedPropName" ? 0 : System.Math.Max(0, c.rect.height - 1080) / 2);
            if ((t.name == "ImageProp" ? t.parent?.Find("SizeImage/Image_back") : t.name == "CollectedPropName" ? t.parent?.Find("Image_back") : null) is UnityEngine.RectTransform back)
            {
                float cx = c.InverseTransformPoint(back.position).x, r = back.rect.width * .5f, half = c.rect.width * .5f;
                float shown = (System.Math.Max(cx - r, -half) + System.Math.Min(cx + r, half)) * .5f;
                float at169 = (System.Math.Max(cx - r, -960) + System.Math.Min(cx + r, 960)) * .5f;
                offset.x = shown - at169;
            }
            // If the game moved it (an animation), its new position is the unshifted one.
            if (t.anchoredPosition != expected) applied = UnityEngine.Vector2.zero;
            if (offset == applied) continue;
            t.anchoredPosition += offset - applied;
            cornerPins[i] = (t, offset, t.anchoredPosition);
            GD.Print($"[wide-pin] {t.gameObject.scene.name} {t.parent?.name}/{t.name} badge offset {offset}");
        }
    }
    public static void Update()
    {
        for (int i = blurs.Count - 1; i >= 0; i--)
        {
            var b = blurs[i];
            if (b.Film == null || b.Fill == null) { b.Viewport?.QueueFree(); blurs.RemoveAt(i); continue; }
            UpdateBlur(b);
        }
        for (int i = bars.Count - 1; i >= 0; i--)
        {
            var (owner, bar) = bars[i];
            if (owner == null || bar == null) { bars.RemoveAt(i); continue; }
            // The King's talk texture is opaque even when empty: its bars follow the talk's own black backdrop
            // (the message system's `fade`, drawn inside the texture). Film bars follow the film image.
            // Film bars show while the film plays and afterwards while its last frame stays up and fades out.
            float alpha = owner.color.a;
            if (owner is UnityEngine.UI.RawImage film && film.texture?.name != "RenderUI")
            {
                if (NativeMovieBackend.Current?.IsPlayingInto(film) == true) filmsPlayed.AddOrUpdate(film, null);
                if (!film.isActiveAndEnabled || !filmsPlayed.TryGetValue(film, out _)) alpha = 0;
            }
            if (owner is UnityEngine.UI.RawImage { texture.name: "RenderUI" })
            {
                // The message canvas is inactive between messages, so the fade may not be findable yet: look at
                // most every 15 frames, not once per bar every frame.
                if (talkFade == null && Godot.Engine.GetProcessFrames() >= nextTalkFadeSearch)
                {
                    nextTalkFadeSearch = Godot.Engine.GetProcessFrames() + 15;
                    foreach (var f in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Image>())
                        if (f.gameObject.name == "fade" && f.transform.parent?.name == "Canvas") { talkFade = f; break; }
                }
                alpha = talkFade != null && talkFade.isActiveAndEnabled ? talkFade.color.a : 0;
            }
            bar.color = new UnityEngine.Color(0, 0, 0, alpha);
        }
    }

    /// A child is placed from a point of this rect that moves when it grows about its pivot (its left edge, when the
    /// pivot is the centre), not stretched across it. Height counts only for full-height rects, which grow taller.
    static bool LaysOutEdgeChildren(UnityEngine.RectTransform t)
    {
        static bool Moves(float min, float max, float pivot) => !(min == 0 && max == 1) && (min != pivot || max != pivot);
        for (int i = 0; i < t.childCount; i++)
            if (t.GetChild(i) is UnityEngine.RectTransform c && (Moves(c.anchorMin.x, c.anchorMax.x, t.pivot.x)
                || t.sizeDelta.y >= 1000 && Moves(c.anchorMin.y, c.anchorMax.y, t.pivot.y)))
                return true;
        return false;
    }

    /// Screen-shaped render-texture views (Game Over's rain, the Collection item viewer, the King's talk), with their 16:9 rect size.
    static readonly System.Collections.Generic.List<(UnityEngine.UI.Graphic g, UnityEngine.Vector2 size)> screenShaped = new();
    /// Each screen-shaped target's own 16:9 size, recorded before its first change. WorkTexture, MainScreen and RenderUI are
    /// session-long assets that outlive the views showing them, so every shape is computed from this, never from the
    /// texture's current size (a wide visit then a tall one would otherwise compound), and 16:9 puts it back.
    static readonly System.Collections.Generic.Dictionary<UnityEngine.RenderTexture, (int width, int height)> targetSizes = new();
    /// The screen size changed: screen-shaped views take the new shape (back to 16:9 first, then as on load).
    public static void Relayout()
    {
        for (int i = screenShaped.Count - 1; i >= 0; i--)
        {
            var (g, size) = screenShaped[i];
            if (g == null) { screenShaped.RemoveAt(i); continue; }
            g.rectTransform.sizeDelta = size;
            if (g is UnityEngine.UI.RawImage { texture: UnityEngine.RenderTexture { name: "RenderUI" } talk }) { FitTalk(g, talk, "resize"); continue; }
            seen.Remove(g);
            ApplyOne(g, "resize");
        }
    }

    static (int width, int height) OriginalSize(UnityEngine.RenderTexture target)
    {
        if (!targetSizes.TryGetValue(target, out var original)) targetSizes[target] = original = (target.width, target.height);
        return original;
    }

    /// Taller than 16:9: the texture keeps its width and grows taller (Vert+), and its picture with it, so what is
    /// drawn inside it (the Collection item viewer and its guide bar) gets the same height as the screen.
    static void GrowTall(UnityEngine.UI.Graphic g, UnityEngine.RenderTexture target, string where)
    {
        var t = g.rectTransform;
        var original = OriginalSize(target);
        float tall = (float)UnityEngine.Screen.height / UnityEngine.Screen.width;
        ResizeTarget(target, original.width, UnityEngine.Mathf.RoundToInt(original.width * tall));
        FitFlatViews(target);
        t.sizeDelta = new UnityEngine.Vector2(t.sizeDelta.x, t.sizeDelta.x * tall);
        Log(where, $"{g.transform.parent?.name}/{g.gameObject.name}", $"render texture {target.name} now {target.width}x{target.height}");
    }

    /// The King's talk: on a screen taller than 16:9 the 16:9 texture cut the Royal Rainbow off above the lower edge and
    /// the flower behind him below the upper one. The canvas drawn into it is laid out from its middle, so everything
    /// keeps its place and size. At 16:9 and wider it is REROLL's own.
    static void FitTalk(UnityEngine.UI.Graphic g, UnityEngine.RenderTexture target, string where)
    {
        if (!screenShaped.Exists(e => e.g == g)) screenShaped.Add((g, g.rectTransform.sizeDelta));
        var original = OriginalSize(target);
        if (UnityEngine.Screen.width * 9 < UnityEngine.Screen.height * 16) GrowTall(g, target, where);
        else ResizeTarget(target, original.width, original.height);
    }

    /// The sparks of a burning photo (the Photo Album) are drawn by a camera of their own, a flat view that shows as much
    /// of the world in height on any shape: in a taller texture it shows more, so that a spark keeps its size and place
    /// on the page. A view that carries a canvas scales it with the texture already.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UnityEngine.Camera, object> flatViews = new();
    static void FitFlatViews(UnityEngine.RenderTexture target)
    {
        if (target.name != "WorkTexture") return;
        float taller = System.Math.Max(1f, (float)target.height * OriginalSize(target).width / (OriginalSize(target).height * (float)target.width));
        foreach (var camera in UnityEngine.Object.FindObjectsOfType<UnityEngine.Camera>())
        {
            if (!camera.orthographic || !ReferenceEquals(camera.targetTexture, target)) continue;
            if (!flatViews.TryGetValue(camera, out var size))
            {
                if (taller == 1) continue;
                bool carries = false;
                foreach (var canvas in UnityEngine.Object.FindObjectsOfType<UnityEngine.Canvas>()) carries |= canvas.renderMode == UnityEngine.RenderMode.ScreenSpaceCamera && canvas.worldCamera == camera;
                if (carries) continue;
                flatViews.Add(camera, size = camera.orthographicSize);
            }
            camera.orthographicSize = (float)size * taller;
            Log("flat view", camera.gameObject.scene.name + "/" + camera.name, $"shows {camera.orthographicSize}, of {size}");
        }
    }

    static void ResizeTarget(UnityEngine.RenderTexture target, int width, int height)
    {
        if (target.width == width && target.height == height) return;
        target.Release(); target.width = width; target.height = height; target.Create();
    }

    public static void Apply(System.Collections.Generic.IEnumerable<UnityEngine.UI.Graphic> graphics, string where)
    {
        foreach (var g in graphics)
        {
            try { ApplyOne(g, where); }
            catch (System.Exception error) { seen.AddOrUpdate(g, null); GD.PushError($"[wide-fill] {where} {g?.gameObject.name}: {error.Message}"); }
        }
    }

    static void ApplyOne(UnityEngine.UI.Graphic g, string where)
    {
        {
            if (g == null || seen.TryGetValue(g, out _)) return;
            var t = g.rectTransform;
            if (t.anchorMin.x == 0 && t.anchorMax.x == 1) return;
            // A RawImage with no texture yet may be a film or camera surface filled in later: only dark or
            // tinted ones (masks, dims) count as solid, never one named for a movie.
            bool solid = g is UnityEngine.UI.Image { sprite: null }
                || g is UnityEngine.UI.RawImage { texture: null } && !g.gameObject.name.Contains("movie", System.StringComparison.OrdinalIgnoreCase) && !(g.color.r > .99f && g.color.g > .99f && g.color.b > .99f);
            bool tiled = g is UnityEngine.UI.Image { type: UnityEngine.UI.Image.Type.Tiled };
            bool fullWidth = t.sizeDelta.x is >= 1900 and <= 1920 && t.localScale.x is > .99f and < 1.01f;
            // Built only when logged: the runtime pass revisits unmatched graphics twice a second.
            string Name() => $"{g.transform.parent?.name}/{g.gameObject.name}";
            // The tutorial's title card (`Tutorial/Title/RawImage`) is a flat white veil with no texture.
            bool titleVeil = g is UnityEngine.UI.RawImage { texture: null } && g.transform.parent?.name == "Title";
            // REROLL's black masks around a 16:9 box (a DontDestroyOnLoad canvas's, shown over the King's judgement and
            // the Home Planet): untextured black RawImages just outside the box, 540x1080 at the sides and 1920x500
            // above and below. Wider and taller screens show what is behind.
            bool sideMask = t.sizeDelta.x is >= 500 and <= 560 && t.sizeDelta.y >= 1000 && System.Math.Abs(t.anchoredPosition.x) >= 900;
            bool capMask = t.sizeDelta.x is >= 1900 and <= 1920 && t.sizeDelta.y is >= 480 and <= 520 && System.Math.Abs(t.anchoredPosition.y) >= 1000;
            if (g is UnityEngine.UI.RawImage { texture: null } && g.color == UnityEngine.Color.black && g.transform.parent?.name == "Canvas"
                && g.gameObject.name.StartsWith("RawImage") && (sideMask || capMask))
            {
                g.enabled = false; seen.AddOrUpdate(g, null);
                Log(where, Name(), "pillarbox mask hidden");
                return;
            }
            if (fullWidth && (solid || titleVeil || g.gameObject.name is "Fade2D" or "FadePanel" or "Image_fade2D" or "Bg_white" or "HUDFade" or "Mask"))
            {
                // A layout box, not a fill: REROLL's footer rows (Home Planet options, Controls check, VS menus) are
                // untextured, disabled 1920-wide RawImages holding prompts anchored to their left edge. Widening one
                // would move its prompts off the screen, so it keeps REROLL's size.
                if (LaysOutEdgeChildren(t))
                {
                    seen.AddOrUpdate(g, null);
                    Log(where, Name(), "kept (children anchored to its edges)");
                    return;
                }
                // Full-height dims and fades also grow taller, for shapes taller than 16:9 (Vert+).
                t.sizeDelta = new UnityEngine.Vector2(6000, t.sizeDelta.y >= 1000 ? 6000 : t.sizeDelta.y); seen.AddOrUpdate(g, null);
                Log(where, Name(), $"widened ({t.sizeDelta.y:0} tall, colour {g.color})");
            }
            else if (tiled && g is UnityEngine.UI.Image { sprite: { } sprite } && t.sizeDelta.x * t.localScale.x >= 1900)
            {
                float w = t.sizeDelta.x, side = 4 * sprite.rect.width;
                t.pivot = new UnityEngine.Vector2((t.pivot.x * w + side) / (w + 2 * side), t.pivot.y);
                // And two tiles above and below, for shapes taller than 16:9 (the Ending credits starfield).
                float h = t.sizeDelta.y, up = 2 * sprite.rect.height;
                t.pivot = new UnityEngine.Vector2(t.pivot.x, (t.pivot.y * h + up) / (h + 2 * up));
                t.sizeDelta += new UnityEngine.Vector2(2 * side, 2 * up); seen.AddOrUpdate(g, null);
                Log(where, Name(), $"tiled now {t.sizeDelta} (tile {sprite.rect.width})");
            }
            else if (FilmBlur && t.sizeDelta.x is >= 1900 and <= 1920 && t.sizeDelta.y >= 1000 && g is UnityEngine.UI.RawImage film && g.gameObject.name.Contains("movie", System.StringComparison.OrdinalIgnoreCase))
            {
                // Films: like TV news showing a clip of another shape, the film itself enlarged to cover the screen,
                // blurred and dimmed, behind the film (a sibling just before it, so it draws first).
                var fill = new UnityEngine.GameObject("WideFilmBlur", true); fill.AddComponent<UnityEngine.CanvasRenderer>(); var raw = fill.AddComponent<UnityEngine.UI.RawImage>();
                var ft = (UnityEngine.RectTransform)fill.transform;
                ft.SetParent(t.parent, false); ft.SetSiblingIndex(t.GetSiblingIndex());
                ft.anchorMin = t.anchorMin; ft.anchorMax = t.anchorMax; ft.pivot = t.pivot; ft.localScale = t.localScale;
                ft.anchoredPosition = t.anchoredPosition; ft.sizeDelta = t.sizeDelta * 1.45f;
                raw.color = new UnityEngine.Color(.55f, .55f, .55f, 0); raw.raycastTarget = false;
                blurs.Add(new Blur { Film = film, Fill = raw });
                seen.AddOrUpdate(g, null);
                Log(where, Name(), "blurred film fill added");
            }
            else if (t.sizeDelta.x is >= 1900 and <= 1920 && t.sizeDelta.y >= 1000 && g is UnityEngine.UI.RawImage && (g is UnityEngine.UI.RawImage { texture: { name: "RenderUI" } } || g.gameObject.name.Contains("movie", System.StringComparison.OrdinalIgnoreCase)))
            {
                if (g is UnityEngine.UI.RawImage { texture: UnityEngine.RenderTexture { name: "RenderUI" } talk }) FitTalk(g, talk, where);
                // The King's talk drawn into a 16:9 render texture, opaque black around him: at 16:9 the screen
                // is black, so black bars follow it (and its fade) out to the screen edges: at the sides, and above and
                // below for shapes taller than 16:9. Films get the same, with tall side bars for the corners.
                bool isFilm = g.gameObject.name.Contains("movie", System.StringComparison.OrdinalIgnoreCase);
                foreach (var (sx, sy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
                {
                    var bar = new UnityEngine.GameObject("WideSideBar", true); bar.AddComponent<UnityEngine.CanvasRenderer>();
                    bar.AddComponent<UnityEngine.UI.Image>().color = UnityEngine.Color.clear; // Update colours it; never a white frame first
                    var bt = (UnityEngine.RectTransform)bar.transform;
                    bt.SetParent(t, false);
                    bt.anchorMin = bt.anchorMax = new UnityEngine.Vector2(sx < 0 ? 0 : sx > 0 ? 1 : .5f, sy < 0 ? 0 : sy > 0 ? 1 : .5f);
                    bt.pivot = new UnityEngine.Vector2(sx < 0 ? 1 : sx > 0 ? 0 : .5f, sy < 0 ? 1 : sy > 0 ? 0 : .5f);
                    bt.sizeDelta = sx != 0 ? new UnityEngine.Vector2(3000, isFilm ? 6000 : t.sizeDelta.y) : new UnityEngine.Vector2(t.sizeDelta.x, 3000);
                    bt.anchoredPosition = UnityEngine.Vector2.zero;
                    bars.Add((g, bar.GetComponent<UnityEngine.UI.Image>()));
                }
                seen.AddOrUpdate(g, null);
                Log(where, Name(), $"black bars added (scale {t.localScale})");
            }
            else if (fullWidth && t.sizeDelta.y >= 1000 && g is UnityEngine.UI.RawImage { texture: UnityEngine.RenderTexture { name: "WorkTexture" or "MainScreen" } target })
            {
                if (!screenShaped.Exists(e => e.g == g)) screenShaped.Add((g, t.sizeDelta));
                var original = OriginalSize(target);
                seen.AddOrUpdate(g, null);
                int sw = UnityEngine.Screen.width, sh = UnityEngine.Screen.height;
                if (sw * 9 == sh * 16)
                {
                    // 16:9: REROLL's own size, restored if an earlier view at another shape changed it.
                    if (target.width != original.width || target.height != original.height)
                    {
                        ResizeTarget(target, original.width, original.height);
                        Log(where, Name(), $"render texture {target.name} back to {target.width}x{target.height}");
                    }
                    FitFlatViews(target);
                    return;
                }
                if (sw * 9 < sh * 16)
                {
                    GrowTall(g, target, where);
                    return;
                }
                // A full-screen view rendered into a 16:9 texture (Game Over's rain scene, the Collection item
                // viewer): the texture takes the screen's shape and the image widens to match, so the camera
                // behind it gains width the way gameplay does (Hor+).
                float aspect = (float)sw / sh;
                ResizeTarget(target, UnityEngine.Mathf.RoundToInt(original.height * aspect), original.height);
                FitFlatViews(target);
                t.sizeDelta = new UnityEngine.Vector2(t.sizeDelta.y * aspect, t.sizeDelta.y);
                Log(where, Name(), $"render texture {target.name} now {target.width}x{target.height}");
            }
            else if (fullWidth && (g is UnityEngine.UI.Image { sprite.name: "colle_bar" or "horizon" } || g is UnityEngine.UI.RawImage { texture.name: "colle_bar" or "horizon" }))
            {
                // Bars that are flat horizontally (Collection guide bars, constellation horizon): stretch.
                // Full-height dims and fades also grow taller, for shapes taller than 16:9 (Vert+).
                t.sizeDelta = new UnityEngine.Vector2(6000, t.sizeDelta.y >= 1000 ? 6000 : t.sizeDelta.y); seen.AddOrUpdate(g, null);
                Log(where, Name(), "stretched flat bar");
            }
            else if (fullWidth && g is UnityEngine.UI.Image { sprite: { name: "back_st1" or "back_st2" } stripe } stripes)
            {
                // The mission-clear and area-change tally's striped backdrop (GameMain BG/BG_Striped*): horizontal
                // bands, so they stretch sideways; mirrored copies above and below continue them for taller shapes.
                // They only fade in (the BG CanvasGroup), so the copies follow with them.
                t.sizeDelta = new UnityEngine.Vector2(6000, t.sizeDelta.y);
                foreach (int row in new[] { -1, 1 })
                {
                    var copy = new UnityEngine.GameObject("WideMirror", true); copy.AddComponent<UnityEngine.CanvasRenderer>(); copy.AddComponent<UnityEngine.UI.Image>();
                    var ct = (UnityEngine.RectTransform)copy.transform;
                    ct.SetParent(t, false);
                    ct.SetAsFirstSibling(); // under this stripe's own children (the second stripe layer)
                    ct.anchorMin = ct.anchorMax = ct.pivot = new UnityEngine.Vector2(.5f, .5f);
                    ct.sizeDelta = t.sizeDelta;
                    ct.anchoredPosition = new UnityEngine.Vector2(0, row * t.sizeDelta.y);
                    ct.localScale = new UnityEngine.Vector3(1, -1, 1);
                    var ci = copy.GetComponent<UnityEngine.UI.Image>();
                    ci.sprite = stripe; ci.color = stripes.color; ci.raycastTarget = false;
                    seen.AddOrUpdate(ci, null);
                }
                seen.AddOrUpdate(g, null);
                Log(where, Name(), $"stripes widened ({stripe.name})");
            }
            else if (fullWidth && g is UnityEngine.UI.Image { sprite: { name: "back_result" or "staff_back" } star } image)
            {
                // Starry backdrops on a Simple image: mirrored copies all round (sides, above and below, corners)
                // continue them seamlessly for wider and taller shapes.
                for (int row = -1; row <= 1; row++)
                foreach (int side in new[] { -1, 0, 1 })
                {
                    if (row == 0 && side == 0) continue;
                    var copy = new UnityEngine.GameObject("WideMirror", true); copy.AddComponent<UnityEngine.CanvasRenderer>(); copy.AddComponent<UnityEngine.UI.Image>();
                    var ct = (UnityEngine.RectTransform)copy.transform;
                    ct.SetParent(t, false);
                    ct.anchorMin = ct.anchorMax = ct.pivot = new UnityEngine.Vector2(.5f, .5f);
                    ct.sizeDelta = t.sizeDelta;
                    ct.anchoredPosition = new UnityEngine.Vector2(side * t.rect.width, row * t.rect.height);
                    ct.localScale = new UnityEngine.Vector3(side == 0 ? 1 : -1, row == 0 ? 1 : -1, 1);
                    var ci = copy.GetComponent<UnityEngine.UI.Image>();
                    ci.sprite = star; ci.color = image.color; ci.raycastTarget = false;
                    seen.AddOrUpdate(ci, null);
                }
                seen.AddOrUpdate(g, null);
                Log(where, Name(), $"mirrored backdrop {star.name}");
            }
            else if (fullWidth && g is not UnityEngine.UI.Text && !logged.Contains(Name())) // seen twice a second: built once
                Log(where, Name(), $"textured full-width {t.sizeDelta} tex {(g is UnityEngine.UI.RawImage ri ? ri.texture?.name : (g as UnityEngine.UI.Image)?.sprite?.name)} colour {g.color}");
        }
    }
}
