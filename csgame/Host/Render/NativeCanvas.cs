// SPDX-License-Identifier: MIT
using System;
using System.Linq;
using Godot;
using U = UnityEngine;
using UI = UnityEngine.UI;

namespace KatamariReroll.Host.Render;

/// uGUI overlay renderer. Geometry derives from the recovered RectTransforms.
public partial class NativeCanvas : Node2D
{
    // Opt-in profiler hook. Normal rendering performs no timing/allocation
    // sampling; the harness buffers measurements outside the player UI.
    public static Action<double, long> DebugDrawMeasurement;
    public readonly record struct DrawMeasurement(double WallMs,long AllocatedBytes,double CpuMs,bool HasThreadCpuTime)
    {
        public U.Camera Camera { get; init; }
    }
    public static Action<DrawMeasurement> DebugDrawDetails;
    public U.Camera RenderCamera { get; init; }
    internal U.Canvas RenderPass { get; init; }
    /// Stereo display twins draw the right eye's copy of a stereo render target.
    internal Func<Texture2D, Texture2D> TextureMap { get; init; }
    internal static U.Matrix4x4 RelativeMatrix(U.Transform transform,U.Transform canvas)
    {
        var result=U.Matrix4x4.identity;
        for(var current=transform;current!=null && current!=canvas;current=current.parent)
            result=U.Matrix4x4.TRS(current.localPosition,current.localRotation,current.localScale)*result;
        return result;
    }
    int width, height;
    float depthPerUnit;
    // Pixels per canvas unit when this canvas rasterizes a world-space pass (WorldCanvasPlane).
    internal float WorldScale;
    // The canvas-space area a world pass rasterizes: its content bounds (Unity does not clip world canvases to the root rect).
    internal U.Rect WorldRect;
    public void Refresh(int w, int h,bool rootsPrepared=false)
    {
        width=w;height=h;
        if(!rootsPrepared)
            foreach(var root in U.Object.FindObjectsOfType<U.Canvas>())
                if(root.isActiveAndEnabled && root.isRootCanvas && root.renderMode!=U.RenderMode.WorldSpace
                    && (root.renderMode==U.RenderMode.ScreenSpaceCamera?root.worldCamera:null)==RenderCamera) PrepareRoot(root,w,h);
        QueueRedraw();
    }
    // Screen-space roots are driven by the viewport, including their world
    // transform. Mesh children (the original HUD Prince) share this geometry.
    // Run before publishing meshes, not from the later canvas draw callback.
    internal static void PrepareRoots(int screenWidth,int screenHeight)
    {
        RenderFrameQueries.Canvases(rootCanvases);
        // Resizing can invoke original dimension callbacks. Keep this walk's
        // membership frozen even if a callback prepares another viewport.
        using var roots=new U.PooledSnapshot<U.Canvas>(rootCanvases);
        rootCanvases.Clear();
        foreach(var canvas in roots)
        {
            if(!canvas.isActiveAndEnabled || !canvas.isRootCanvas || canvas.renderMode==U.RenderMode.WorldSpace) continue;
            var camera=canvas.renderMode==U.RenderMode.ScreenSpaceCamera?canvas.worldCamera:null;
            PrepareRoot(canvas,camera?.pixelWidth??screenWidth,camera?.pixelHeight??screenHeight);
        }
    }
    static float RootScale(U.Canvas canvas,int width,int height)=>Math.Max(.0001f,canvas.GetComponent<UI.CanvasScaler>()?.ComputeScale(width,height)??canvas.scaleFactor);
    /// Pixels per canvas unit where this transform is drawn (Unity's Text.pixelsPerUnit); 1 outside a screen canvas.
    internal static float PixelsPerUnit(U.Transform transform)
    {
        U.Canvas root=null;
        for(var t=transform;t!=null;t=t.parent) if(t.GetComponent<U.Canvas>() is {} canvas) root=canvas;
        if(root==null || root.renderMode==U.RenderMode.WorldSpace) return 1;
        var camera=root.renderMode==U.RenderMode.ScreenSpaceCamera?root.worldCamera:null;
        return RootScale(root,camera?.pixelWidth??U.Screen.width,camera?.pixelHeight??U.Screen.height);
    }
    internal static void PrepareRoot(U.Canvas canvas,int width,int height)
    {
        if(canvas.transform is not U.RectTransform root || width<=0 || height<=0) return;
        float scale=RootScale(canvas,width,height);
        canvas.scaleFactor=scale;
        var size=new U.Vector2(width/scale,height/scale);
        if(root.rect.width!=size.x) root.SetSizeWithCurrentAnchors(U.RectTransform.Axis.Horizontal,size.x);
        if(root.rect.height!=size.y) root.SetSizeWithCurrentAnchors(U.RectTransform.Axis.Vertical,size.y);
        if(canvas.renderMode==U.RenderMode.ScreenSpaceCamera && canvas.worldCamera is { } camera)
        {
            float worldHeight=camera.orthographic?2*camera.orthographicSize:2*canvas.planeDistance*MathF.Tan(camera.fieldOfView*.5f*U.Mathf.Deg2Rad);
            float worldScale=worldHeight/size.y;
            var rotation=camera.transform.rotation;
            if(root.rotation!=rotation) root.rotation=rotation;
            // Compensate parent basis lengths after applying the desired
            // rotation; a scaled ancestor must not resize the camera plane.
            var parent=root.parent?.localToWorldMatrix??U.Matrix4x4.identity;
            var localRotation=root.localRotation;
            float Axis(U.Vector3 axis)=>parent.MultiplyVector(localRotation*axis).magnitude;
            var desired=new U.Vector3(worldScale/Math.Max(1e-8f,Axis(U.Vector3.right)),worldScale/Math.Max(1e-8f,Axis(U.Vector3.up)),worldScale/Math.Max(1e-8f,Axis(U.Vector3.forward)));
            if(root.localScale!=desired) root.localScale=desired;
            var pivotOffset=new U.Vector3((root.pivot.x-.5f)*size.x*worldScale,(root.pivot.y-.5f)*worldHeight,canvas.planeDistance);
            var position=camera.transform.position+rotation*pivotOffset;
            if(root.position!=position) root.position=position;
        }
        else if(canvas.renderMode==U.RenderMode.ScreenSpaceOverlay)
        {
            // Overlay world coordinates are screen pixels, with the origin at
            // bottom left. Original cursor scripts pass these positions into
            // Camera.ScreenPointToRay, so drawing alone must not hide a stale
            // serialized editor-size root transform.
            if(root.rotation!=U.Quaternion.identity) root.rotation=U.Quaternion.identity;
            var parent=root.parent?.localToWorldMatrix??U.Matrix4x4.identity;
            var localRotation=root.localRotation;
            float Axis(U.Vector3 axis)=>parent.MultiplyVector(localRotation*axis).magnitude;
            var desired=new U.Vector3(scale/Math.Max(1e-8f,Axis(U.Vector3.right)),scale/Math.Max(1e-8f,Axis(U.Vector3.up)),scale/Math.Max(1e-8f,Axis(U.Vector3.forward)));
            if(root.localScale!=desired) root.localScale=desired;
            var position=new U.Vector3(root.pivot.x*width,root.pivot.y*height,0);
            if(root.position!=position) root.position=position;
        }
        NativeLayout.Refresh(root);
    }
    internal static U.Canvas[] SortPasses(U.Canvas[] canvases) => canvases
        .Where(c => c.isActiveAndEnabled && (c.isRootCanvas || c.overrideSorting))
        .OrderBy(c => c.sortingOrder).ToArray();
    internal static float GroupAlpha(U.Transform transform)
    {
        float alpha = 1;
        for (var t = transform; t != null; t = t.parent)
            if (t.GetComponent<U.CanvasGroup>() is { enabled: true } group)
            { alpha *= group.alpha; if (group.ignoreParentGroups) break; }
        return alpha;
    }
    internal static float TextRasterScale(float canvasScale,float transformScale)
    {
        // Unity chooses the dynamic font size at the canvas scale before the
        // RectTransform. Near-unit transforms move glyphs by a fraction of a
        // pixel, so they should not push the font down an entire raster size.
        const float unitScaleTolerance=.0001f;
        return MathF.Abs(transformScale-1f)<unitScaleTolerance ? canvasScale : canvasScale*transformScale;
    }
    public override void _Draw()
    {
        var measure = DebugDrawMeasurement;
        var details = DebugDrawDetails;
        if (measure == null && details == null)
        {
            // Godot draws canvases after every node's process callback, outside the host's sections.
            long profileStart = U.FrameProfile.Enabled ? U.FrameProfile.Now : 0;
            DrawCanvas();
            if (profileStart != 0)
            {
                U.FrameProfile.Section("canvas.draw", profileStart);
                if (U.FrameProfile.Draws) U.FrameProfile.Section("canvas.draw." + (RenderCamera != null ? RenderCamera.name : WorldScale > 0 ? "world" : "overlay") + (TextureMap != null ? ".right" : ""), profileStart);
            }
            return;
        }
        long ticks = System.Diagnostics.Stopwatch.GetTimestamp();
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        ulong cpuBegin=details==null?0:ThreadCpuClock.Nanoseconds();
        DrawCanvas();
        ulong cpuEnd=details==null?0:ThreadCpuClock.Nanoseconds();
        double ms=(System.Diagnostics.Stopwatch.GetTimestamp()-ticks)*1000.0/System.Diagnostics.Stopwatch.Frequency;
        long allocated=GC.GetAllocatedBytesForCurrentThread()-bytes;
        measure?.Invoke(ms,allocated);
        details?.Invoke(new DrawMeasurement(ms,allocated,ThreadCpuClock.Milliseconds(cpuBegin,cpuEnd),ThreadCpuClock.Valid(cpuBegin,cpuEnd)) { Camera=RenderCamera });
    }
    // Kept Text glyph commands are redrawn when this canvas's size, the
    // window's size or its content scale changes (CanvasTextCommands).
    int TextEpoch;
    // Godot frees a font size's glyph pages with the last viewport of the oversampling they were first drawn at,
    // also when a viewport of another oversampling shows them: 45 drawn at 2 and 60 at 1.5 share the pages of 90.
    // A kept text would then be a white box, so whoever changes such a viewport has every text redrawn. (Closing one keeps the pages.)
    // The window's own oversampling is looked at in DrawCanvas: Full Screen changes it with every size as it was.
    static int glyphEpoch;
    internal static void RedrawTexts() => glyphEpoch++;
    /// The pixels a camera canvas plane rasterises this canvas at (its glyphs are
    /// oversampled to them); set by CameraCanvasPlane.
    internal Vector2I RasterPixels;
    (int, int, Vector2I, float, float, Vector2I, int) rasterState;
    /// The frame this canvas last drew in, and whether it held nothing then (CameraCanvasPlane.SkipEmpty).
    internal ulong DrawnFrame = ulong.MaxValue;
    internal bool DrewNothing;
    void DrawCanvas()
    {
        TargetSkip.CanvasesDrawn = Engine.GetProcessFrames();
        var root = GetTree().Root;
        var raster = (width, height, root.Size, root.ContentScaleFactor, root.GetOversampling(), RasterPixels, glyphEpoch);
        if (raster != rasterState) { rasterState = raster; TextEpoch++; MeasurePixels(); }
        BeginCanvasFrame();
        RenderFrameQueries.CanvasPasses(framePasses);
        foreach (var pass in framePasses)
        {
            if(RenderPass!=null && pass!=RenderPass) continue;
            maskStates.Clear();
            depthPerUnit = 0;
            var canvas = pass.rootCanvas;
            if (canvas.renderMode == U.RenderMode.WorldSpace)
            {
                // Only a WorldCanvasPlane's own canvas draws a world pass, at its raster density.
                if (WorldScale > 0) DrawTree(pass.transform, pass.transform, canvas, WorldScale);
                continue;
            }
            var camera = canvas.renderMode == U.RenderMode.ScreenSpaceCamera ? canvas.worldCamera : null;
            if (camera != RenderCamera) continue;
            // Unity culls a canvas batch by the canvas's own layer; the layers of
            // its child graphics do not matter (the pause menu's text is on layer
            // 15 inside a layer-5 canvas drawn by a layer-5-only camera).
            if (RenderCamera != null && ((uint)RenderCamera.cullingMask & (1u << pass.gameObject.layer)) == 0) continue;
            var scale = canvas.GetComponent<UI.CanvasScaler>()?.ComputeScale(width, height) ?? canvas.scaleFactor;
            if (camera is { orthographic: false } && height > 0)
                depthPerUnit = 2f * MathF.Tan(camera.fieldOfView * .5f * U.Mathf.Deg2Rad) * scale / height;
            DrawTree(pass.transform, pass.transform, canvas, scale);
        }
        EndCanvasFrame();
        DrawnFrame = Engine.GetProcessFrames(); DrewNothing = drawOrder == 0;
    }
    void DrawTree(U.Transform transform, U.Transform passRoot, U.Canvas canvas, float scale, bool parentActive = false)
    {
        var go = transform.gameObject;
        // A child of an active object is active in the hierarchy exactly when it is active itself.
        if (Cache && parentActive ? !go.activeSelf : !go.activeInHierarchy) return;
        if (Cache)
        {
            var node = CanvasNode.Of(go);
            if (transform != passRoot && node.Canvas is { } nestedCanvas && (!LiveOnActive(nestedCanvas) || nestedCanvas.overrideSorting)) return;
            float groupAlpha = 0; bool groupAlphaKnown = false;
            foreach (var graphic in node.Graphics)
                if (LiveOnActive(graphic) && graphic.rectTransform != null)
                {
                    if (!groupAlphaKnown) { groupAlpha = GroupAlphaCached(transform); groupAlphaKnown = true; }
                    DrawGraphicProfiled(graphic, canvas, scale, groupAlpha);
                }
        }
        else
        {
            var nested = transform.GetComponent<U.Canvas>();
            if (transform != passRoot && nested != null && (!nested.isActiveAndEnabled || nested.overrideSorting)) return;
            float alpha = GroupAlpha(transform);
            using(var graphics=transform.gameObject.SnapshotComponents<UI.Graphic>())
                foreach (var graphic in graphics)
                    if (graphic.isActiveAndEnabled && graphic.rectTransform != null) DrawGraphicProfiled(graphic, canvas, scale, alpha);
        }
        using var children=transform.SnapshotChildren();
        foreach (var child in children) DrawTree(child, passRoot, canvas, scale, true);
    }
    /// `--profile-draws` names each graphic that takes longer than this to draw.
    const double SlowDrawMs = 3;
    (long Total, long Prepare, long Layout) drawParts;
    void ReportSlowDraw(UI.Graphic graphic, double cpuMs, double reducedMs)
    {
        static string PathOf(U.Transform t) => t.parent == null ? t.name : PathOf(t.parent) + "/" + t.name;
        static double Ms(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        var picture = (graphic as UI.Image)?.overrideSprite?.texture ?? graphic.mainTexture;
        string what = graphic is UI.Text text ? $"'{text.text?.Replace('\n', ' ')}' font {text.font?.name} size {text.fontSize} laid out {(textLayouts.TryGetValue(text, out var layout) ? layout.FontSize : 0)}"
            : $"{picture?.name} {picture?.width}x{picture?.height} {picture?.GetType().Name}";
        GD.Print($"[draw] {Ms(drawParts.Total):0.0} ms (cpu {cpuMs:0.0}, prepare {Ms(drawParts.Prepare):0.0}, layout {Ms(drawParts.Layout):0.0}, reduced copy {reducedMs:0.0}) {graphic.GetType().Name} {PathOf(graphic.transform)} {what} frame {U.Time.frameCount}");
    }
    void DrawGraphicProfiled(UI.Graphic graphic, U.Canvas canvas, float scale, float alpha)
    {
        if (U.FrameProfile.Draws)
        {
            long graphicStart = U.FrameProfile.Now; ulong cpu = ThreadCpuClock.Nanoseconds();
            double reducedMs = ReducedArt.MadeMs;
            drawParts = default;
            DrawGraphic(graphic, canvas, scale, alpha);
            drawParts.Total = U.FrameProfile.Now - graphicStart;
            if (drawParts.Total > SlowDrawMs * System.Diagnostics.Stopwatch.Frequency / 1000)
                ReportSlowDraw(graphic, ThreadCpuClock.Milliseconds(cpu, ThreadCpuClock.Nanoseconds()), ReducedArt.MadeMs - reducedMs);
            U.FrameProfile.Section(graphic is UI.Text ? "canvas.g.text" : graphic is TMPro.TMP_Text ? "canvas.g.tmp" : "canvas.g.image", graphicStart);
        }
        else if (DebugGraphicDetails == null) DrawGraphic(graphic, canvas, scale, alpha);
        else DrawGraphicMeasured(graphic, canvas, scale, alpha);
    }
    void DrawGraphic(UI.Graphic graphic, U.Canvas canvas, float scale, float alpha)
    {
        if (Cache ? CanvasNode.Of(graphic.gameObject).Mask is { showMaskGraphic: false } ownMask && LiveOnActive(ownMask)
            : graphic.GetComponent<UI.Mask>() is { isActiveAndEnabled: true, showMaskGraphic: false }) return;
        var cr = graphic.canvasRenderer;
        if (cr.cull) return;
        var color = MeshBridge.Color(graphic.color) * MeshBridge.Color(cr.GetColor()); color.A *= Math.Clamp(cr.GetAlpha(), 0, 1) * alpha;
        // Legacy Particles/Additive, and REROLL's UI copy of it (the shooting star's glow), output 2 x vertex colour x _TintColor x texture
        // (SrcAlpha One). The King's Select swirl tints it to alpha .004: a faint shimmer.
        if (graphic.material is { shader.name: "Particles/Additive" or "UI/ParticlesAdditive" } particleMaterial && particleMaterial.HasProperty("_TintColor"))
        {
            var tint = MeshBridge.Color(particleMaterial.GetColor("_TintColor"));
            if (NativeRenderHost.LinearUi)
            {
                // REROLL is a linear project: vertex colour and _TintColor are each linearized before
                // the shader multiplies them. The HDR canvas linearizes the vertex colour we submit,
                // so submit the encoded product (the King's Select swirl was ~1.8x too bright).
                var lit = new Color(2 * color.SrgbToLinear().R * tint.SrgbToLinear().R, 2 * color.SrgbToLinear().G * tint.SrgbToLinear().G, 2 * color.SrgbToLinear().B * tint.SrgbToLinear().B).LinearToSrgb();
                color = new Color(lit.R, lit.G, lit.B, color.A * 2 * tint.A);
            }
            else color = new Color(color.R * 2 * tint.R, color.G * 2 * tint.G, color.B * 2 * tint.B, color.A * 2 * tint.A);
        }
        if (color.A <= 0 && !(graphic is UI.Text && alpha > 0 && VisibleShadow(graphic))) return;
        var rt = graphic.rectTransform;
        var local = RelativeMatrix(rt,canvas.transform);
        var root = WorldScale > 0 ? WorldRect : (canvas.transform as U.RectTransform)?.rect ?? new U.Rect(-width / scale / 2, -height / scale / 2, width / scale, height / scale);
        long prepareStart = U.FrameProfile.Draws ? U.FrameProfile.Now : 0;
        bool prepared = PrepareGraphic(graphic, canvas, scale, root);
        if (prepareStart != 0) { U.FrameProfile.Section("canvas.prepare", prepareStart); drawParts.Prepare = U.FrameProfile.Now - prepareStart; }
        if (!prepared) return;
        // Image paths below contain only polygons, and UI Text only shaped
        // layouts: both keep their native commands while unchanged. TextMesh
        // Pro text submits directly to the item.
        using var commands=currentItem.BeginCommands(graphic is UI.Text ? GraphicItem.Commands.Text : graphic is TMPro.TMP_Text ? GraphicItem.Commands.Immediate : GraphicItem.Commands.Polygons,TextEpoch);
        var space = new CanvasSpace(local,root,scale,depthPerUnit);
        var rect = rt.rect;
        var points = CanvasGeometryScratch.Quad(geometry.Points,space.Point(rect.xMin, rect.yMax), space.Point(rect.xMax, rect.yMax), space.Point(rect.xMax, rect.yMin), space.Point(rect.xMin, rect.yMin));
        var bounds = new Rect2(points[0], points[2] - points[0]);
        if (graphic is UI.Text text)
        {
            bounds.Size=space.Extent(rect.width,rect.height);
            var up=local.MultiplyVector(U.Vector3.up);
            float textScale=TextRasterScale(space.Scale,up.magnitude);
            if(textScale<=1e-6f) return;
            // A rotated or mirrored Text (the size meter's "10cm" follows its arc; the Earth's Eternal
            // tags turn 180 degrees about Y so their canvas reads from behind) lays out in its own
            // unrotated box and is placed with its on-screen axes, as Unity draws it.
            var right=local.MultiplyVector(U.Vector3.right);
            var axisX=new Vector2(right.x,-right.y);var axisY=new Vector2(-up.x,up.y);
            // One squeezed sideways (a constellation's caught count is .8 wide) keeps its box and draws narrower.
            float width=right.magnitude/up.magnitude;
            bool squeezed=Math.Abs(width-1)>1e-3f;
            if(!squeezed) width=1;
            if(squeezed && width<=1e-6f) return;
            if(squeezed || axisX.X<=0 || Math.Abs(axisX.Y)>1e-4f*axisX.Length())
            {
                var origin=space.Point(rect.xMin,rect.yMax);
                var box=new Rect2(Vector2.Zero,new Vector2(rect.width*(squeezed?up:right).magnitude*space.Scale,rect.height*up.magnitude*space.Scale));
                currentItem.SetTextTransform(new Transform2D(axisX.Normalized()*width,axisY.Normalized(),origin));
                DrawOriginalText(text, box, color, textScale, alpha);
                currentItem.SetTextTransform(Transform2D.Identity);
                return;
            }
            long textStart = U.FrameProfile.Draws ? U.FrameProfile.Now : 0;
            DrawOriginalText(text, bounds, color, textScale, alpha);
            if (textStart != 0) { U.FrameProfile.Section("canvas.textLayout", textStart); drawParts.Layout = U.FrameProfile.Now - textStart; }
            return;
        }
        if (graphic is TMPro.TMP_Text tmp)
        {
            if(tmp.font?.atlas?.godotTexture != null) DrawTmpAtlas(tmp, rect, space.Point, color);
            else DrawText(tmp.text, tmp.font?.sourceFontFile?.godotFont, (int)tmp.fontSize, TmpAlignment(tmp.alignment), bounds, color, space.Scale);
            return;
        }
        if (graphic is CountdownRing ring) { DrawRing(ring, rect, space, color); return; }
        TargetSkip.Shown(graphic.mainTexture,RenderCamera?.targetTexture);
        var texture = graphic.mainTexture?.godotTexture;
        // A render target that nothing was drawn into yet is empty, not white: the film's picture before its first frame.
        if (texture == null && graphic is UI.RawImage { texture: U.RenderTexture }) return;
        if (TextureMap != null && texture != null) texture = TextureMap(texture);
        var uv = new U.Rect(0, 0, 1, 1);
        if (graphic is UI.Image image && image.overrideSprite != null)
        {
            var sprite = image.overrideSprite; texture = sprite.texture?.godotTexture;
            if (texture != null) uv = new U.Rect(sprite.textureRect.x / texture.GetWidth(), sprite.textureRect.y / texture.GetHeight(), sprite.textureRect.width / texture.GetWidth(), sprite.textureRect.height / texture.GetHeight());
            var imageRect = SimpleImageRect(image, rect);
            if (imageRect != rect)
            {
                rect = imageRect;
                points = CanvasGeometryScratch.Quad(geometry.Points,space.Point(rect.xMin, rect.yMax), space.Point(rect.xMax, rect.yMax), space.Point(rect.xMax, rect.yMin), space.Point(rect.xMin, rect.yMin));
            }
        }
        if(graphic is UI.Image tiled && tiled.type==UI.Image.Type.Tiled && tiled.overrideSprite is {} tiledSprite && texture!=null)
        { DrawTiledImage(tiled,tiledSprite,canvas,rect,uv,texture,color,space.Point);return; }
        if (graphic is UI.Image sliced && sliced.type == UI.Image.Type.Sliced && sliced.overrideSprite is { } spriteBorder && texture != null && sliced.hasBorder)
        {
            var b = spriteBorder.border;
            var padding = SpritePadding(spriteBorder);
            float units = canvas.referencePixelsPerUnit / Math.Max(1, spriteBorder.pixelsPerUnit);
            float shrinkX = Math.Min(1, rect.width / Math.Max(0.001f, (b.x + b.z) * units));
            float shrinkY = Math.Min(1, rect.height / Math.Max(0.001f, (b.y + b.w) * units));
            Span<float> xs = stackalloc float[] { rect.xMin + padding.x * units, rect.xMin + b.x * units * shrinkX,
                rect.xMax - b.z * units * shrinkX, rect.xMax - padding.z * units };
            Span<float> ys = stackalloc float[] { rect.yMin + padding.y * units, rect.yMin + b.y * units * shrinkY,
                rect.yMax - b.w * units * shrinkY, rect.yMax - padding.w * units };
            // The inner UVs measure borders from the nominal sprite edges.
            // The packed UVs already exclude that sprite's transparent padding.
            float width = texture.GetWidth(), height = texture.GetHeight();
            Span<float> us = stackalloc float[] { uv.xMin, uv.xMin + (b.x - padding.x) / width,
                uv.xMax - (b.z - padding.z) / width, uv.xMax };
            Span<float> vs = stackalloc float[] { uv.yMin, uv.yMin + (b.y - padding.y) / height,
                uv.yMax - (b.w - padding.w) / height, uv.yMax };
            for (int y = 0; y < 3; y++) for (int x = 0; x < 3; x++)
            {
                if (x == 1 && y == 1 && !sliced.fillCenter) continue;
                DrawPolygon(CanvasGeometryScratch.Quad(geometry.Points,space.Point(xs[x], ys[y]), space.Point(xs[x+1], ys[y]), space.Point(xs[x+1], ys[y+1]), space.Point(xs[x], ys[y+1])),
                    geometry.Tint(color), CanvasGeometryScratch.Quad(geometry.Uvs,new Vector2(us[x], vs[y]), new Vector2(us[x+1], vs[y]), new Vector2(us[x+1], vs[y+1]), new Vector2(us[x], vs[y+1])), texture);
            }
            return;
        }
        if (graphic is UI.Image { overrideSprite: { } whole }) texture = ArtFor(whole.texture, texture, whole.rect, uv, points);
        else if (graphic is UI.RawImage { texture: U.Texture2D rawPicture } rawImage && rawImage.uvRect is { x: 0, y: 0, width: 1, height: 1 })
            texture = ArtFor(rawPicture, texture, new U.Rect(0, 0, rawPicture.width, rawPicture.height), uv, points);
        if (graphic is UI.Image filled && filled.type == UI.Image.Type.Filled)
        {
            float amount = Math.Clamp(filled.fillAmount, 0, 1);
            if (amount == 0) return;
            if (filled.fillMethod == UI.Image.FillMethod.Horizontal)
            {
                float start = filled.fillOrigin == 0 ? 0 : 1 - amount;
                rect = new U.Rect(rect.x + rect.width * start, rect.y, rect.width * amount, rect.height);
                uv = new U.Rect(uv.x + uv.width * start, uv.y, uv.width * amount, uv.height);
            }
            else if (filled.fillMethod == UI.Image.FillMethod.Vertical)
            {
                float start = filled.fillOrigin == 0 ? 0 : 1 - amount;
                rect = new U.Rect(rect.x, rect.y + rect.height * start, rect.width, rect.height * amount);
                uv = new U.Rect(uv.x, uv.y + uv.height * start, uv.width, uv.height * amount);
            }
            else
            {
                foreach (var triangle in ImageFill.Radial(filled.fillMethod, amount, filled.fillOrigin, filled.fillClockwise))
                {
                    for(int i=0;i<3;i++)
                    {
                        var p=triangle[i];
                        geometry.TrianglePoints[i]=space.Point(rect.x+p.X*rect.width,rect.y+p.Y*rect.height);
                        geometry.TriangleUvs[i]=new Vector2(uv.x+p.X*uv.width,uv.y+p.Y*uv.height);
                    }
                    DrawPolygon(geometry.TrianglePoints,geometry.Tint(color),geometry.TriangleUvs,texture);
                }
                return;
            }
            points = CanvasGeometryScratch.Quad(geometry.Points,space.Point(rect.xMin, rect.yMax), space.Point(rect.xMax, rect.yMax), space.Point(rect.xMax, rect.yMin), space.Point(rect.xMin, rect.yMin));
        }
        if (graphic is UI.RawImage raw) uv = raw.uvRect;
        // Raw imported textures are bottom-row-first. RenderTexture outputs already use Godot row order.
        bool renderTarget = graphic.mainTexture is U.RenderTexture;
        float uLeft = uv.xMin, uRight = uv.xMax;
        if (currentItem.MirrorQuadU) { uLeft = 1f - uLeft; uRight = 1f - uRight; }
        var uvs = CanvasGeometryScratch.Quad(geometry.Uvs, new Vector2(uLeft, renderTarget ? uv.yMin : uv.yMax), new Vector2(uRight, renderTarget ? uv.yMin : uv.yMax), new Vector2(uRight, renderTarget ? uv.yMax : uv.yMin), new Vector2(uLeft, renderTarget ? uv.yMax : uv.yMin));
        DrawPolygon(points, geometry.Tint(color), uvs, texture);
    }

    static U.Vector4 SpritePadding(U.Sprite sprite) => new(
        sprite.textureRectOffset.x, sprite.textureRectOffset.y,
        sprite.rect.width - sprite.textureRectOffset.x - sprite.textureRect.width,
        sprite.rect.height - sprite.textureRectOffset.y - sprite.textureRect.height);

    static U.Rect SimpleImageRect(UI.Image image, U.Rect rect)
    {
        var sprite = image.overrideSprite;
        if (sprite == null || sprite.rect.width <= 0 || sprite.rect.height <= 0 ||
            image.type == UI.Image.Type.Tiled || image.type == UI.Image.Type.Sliced && image.hasBorder) return rect;

        if (image.preserveAspect && image.type != UI.Image.Type.Sliced)
        {
            float aspect = sprite.rect.width / sprite.rect.height;
            var pivot = image.rectTransform.pivot;
            if (rect.width > rect.height * aspect)
            {
                float fitted = rect.height * aspect;
                rect.x += (rect.width - fitted) * pivot.x;
                rect.width = fitted;
            }
            else
            {
                float fitted = rect.width / aspect;
                rect.y += (rect.height - fitted) * pivot.y;
                rect.height = fitted;
            }
        }

        // Unity uses these same drawing dimensions for visible and stencil Images.
        var padding = SpritePadding(sprite);
        float scaleX = rect.width / sprite.rect.width, scaleY = rect.height / sprite.rect.height;
        return new U.Rect(rect.x + padding.x * scaleX, rect.y + padding.y * scaleY,
            rect.width - (padding.x + padding.z) * scaleX, rect.height - (padding.y + padding.w) * scaleY);
    }

    // A Text with no ink of its own still draws an opaque shadow or outline.
    static bool VisibleShadow(UI.Graphic graphic)
    {
        if (!Cache) return graphic.GetComponents<UI.Shadow>().Any(e => e.isActiveAndEnabled && !e.useGraphicAlpha && e.effectColor.a > 0);
        foreach (var effect in CanvasNode.Of(graphic.gameObject).Shadows)
            if (LiveOnActive(effect) && !effect.useGraphicAlpha && effect.effectColor.a > 0) return true;
        return false;
    }
    void DrawText(string text, Font font, int size, int alignment, Rect2 rect, Color color, float scale)
    {
        if (font == null || string.IsNullOrEmpty(text)) return;
        size = Math.Max(1, (int)(size * scale));
        var lines = UI.TextMetrics.Strip(text).Split('\n');
        float lineHeight = font.GetHeight(size), total = lineHeight * lines.Length;
        float y = rect.Position.Y + (alignment / 3 == 1 ? (rect.Size.Y - total) / 2 : alignment / 3 == 2 ? rect.Size.Y - total : 0) + font.GetAscent(size);
        foreach (var line in lines)
        {
            var align = alignment % 3 == 1 ? HorizontalAlignment.Center : alignment % 3 == 2 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            DrawFontString(font, new Vector2(rect.Position.X, y), line, align, rect.Size.X, size, color); y += lineHeight;
        }
    }
}
