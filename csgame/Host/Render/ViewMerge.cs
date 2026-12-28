// SPDX-License-Identifier: MIT
using System;
using Godot;
using U = UnityEngine;

namespace KatamariReroll.Host.Render;

/// Small viewport merge (default on; `--no-view-merge`, debug/test, turns it
/// off, and so does `--no-render-trim`). A screen-space-camera canvas is drawn
/// into its own 2D viewport, and its camera then renders that image as a plane
/// in a 3D viewport of its own (CameraCanvasPlane), so UI sorts with any 3D the
/// same camera draws. When the camera draws nothing else (no renderer, sprite,
/// line, trail, particle system or world canvas on its layers, one canvas pass,
/// no ambient occlusion, depth of field, multisampling or feedback effect, and a
/// transparent or black clear), its 3D viewport only redraws the canvas image.
/// Such a camera's output shows the canvas image directly, through a lookup
/// that reproduces the 3D pass's rounding (below), and its 3D viewport is not
/// rendered. A camera whose vignette or grading applies keeps its 3D pass.
/// In MAS1 that is the camera that shows the game image (both eyes),
/// the HUD camera and the King's message camera. `--verify-view-merge`
/// (debug/test) keeps rendering their 3D pass and compares it with the shown
/// image every 120 frames.
/// Viewport order (default on; `--no-viewport-order`, debug/test, restores the
/// old nesting): canvas planes are children of their camera's viewport and
/// render textures sit two never-drawn viewports below the render root, so each
/// is drawn before what shows it (NativeRenderHost.TargetRoot).
static class ViewportOrder
{
    public static readonly bool Enabled = Array.IndexOf(LaunchArgs.Get(), "--no-viewport-order") < 0;
}

static class ViewMerge
{
    static readonly bool compatibility = RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility";
    /// Forward+ passes a canvas image through its 3D pass unchanged when the camera's image is
    /// half-float, as on-screen cameras' are: every half-float value came back as it was, and
    /// `--verify-view-merge` found no pixel that differed. No lookup is needed there. The King's
    /// 1920x1080 message camera draws into an 8-bit texture and does not match, so it keeps its 3D pass.
    /// In a 5120x2880 window each merged camera also saves its 3D pass's screen buffers, 150 MB.
    public static readonly bool Exact = Wanted && RenderingServer.GetCurrentRenderingMethod() == "forward_plus";
    static bool Wanted => Array.IndexOf(LaunchArgs.Get(), "--no-view-merge") < 0;
    public static readonly bool Enabled = Wanted && (compatibility || Exact);
    public static readonly bool Verify = Array.IndexOf(LaunchArgs.Get(), "--verify-view-merge") >= 0;
    /// Test (`--view-merge-toggle N`): merging pauses every other N frames, so
    /// captures cover views switching between the merged and the 3D path (and frame
    /// times what giving the 3D viewports their buffers back costs).
    static readonly int toggle = ToggleFrames();
    static int ToggleFrames()
    {
        var args = LaunchArgs.Get(); int i = Array.IndexOf(args, "--view-merge-toggle");
        return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var n) && n > 0 ? n : 0;
    }
    public static bool Toggles => toggle > 0;
    public static bool Paused => toggle > 0 && (Engine.GetProcessFrames() / (ulong)toggle) % 2 == 1;
    /// Cameras shown directly since the last profile report (frames x cameras).
    public static int Merged;

    /// Visible mesh draws per Unity layer (RendererBridge keeps these current).
    static readonly int[] drawCounts = new int[32];
    /// Unity layers holding other renderers this frame (lines, trails, sprites,
    /// particles, world canvases), gathered while the host flushes them.
    static uint frameLayers;
    public static void BeginFrame() => frameLayers = 0;
    public static void Occupy(U.GameObject go) { if (go && go.activeInHierarchy) frameLayers |= 1u << (go.layer & 31); }
    internal static void MoveDraw(int from, int to)
    {
        if (from >= 0) drawCounts[from]--;
        if (to >= 0) drawCounts[to]++;
    }
    /// Unity layers that hold anything a camera would draw besides its canvas planes.
    public static uint OccupiedLayers()
    {
        uint mask = frameLayers;
        for (int i = 0; i < 32; i++) if (drawCounts[i] > 0) mask |= 1u << i;
        return mask;
    }

    // On Compatibility the 3D pass does not copy the canvas image exactly: Compatibility's scene
    // shader writes linear_to_srgb of the colour into the camera's half-float
    // target, and what is read back differs from the canvas value by up to
    // about 0.0075 in the darks (2-7 levels on screen). That rounding depends
    // only on the value, so it is measured once: every half-float value goes
    // through the same canvas-plane pass (a 256x256 image, one value a texel),
    // and the shown image looks each channel up by its half-float bits.
    // Over a transparent or black clear the camera image is then that lookup of
    // the canvas image; other backgrounds keep the 3D pass.
    internal static readonly Shader Shader = new() { Code = """
shader_type canvas_item;
render_mode unshaded, blend_premul_alpha;
uniform sampler2D lut : filter_nearest, repeat_disable;
uniform bool opaque;
float through(float v) {
    uint bits = packHalf2x16(vec2(v, 0.0)) & 65535u;
    return texture(lut, (vec2(float(bits & 255u), float(bits >> 8u)) + 0.5) / 256.0).r;
}
void fragment() {
    vec4 color = texture(TEXTURE, UV);
    vec3 rgb = vec3(through(color.r), through(color.g), through(color.b));
    COLOR = opaque ? vec4(rgb, 1.0) : vec4(rgb, color.a);
}
""" };
    static readonly Shader exactShader = new() { Code = """
shader_type canvas_item;
render_mode unshaded, blend_premul_alpha;
uniform bool opaque;
void fragment() {
    vec4 color = texture(TEXTURE, UV);
    COLOR = opaque ? vec4(color.rgb, 1.0) : color;
}
""" };
    static readonly StringName lutName = new("lut"), opaqueName = new("opaque");
    static SubViewport lutCamera;
    static bool lutDrawn;
    /// The lookup has been rendered (once, at the first draw after it is made).
    public static bool Ready => Exact || lutDrawn && lutCamera != null && GodotObject.IsInstanceValid(lutCamera);
    static void LutDrawn()
    {
        lutDrawn = true; RenderingServer.FramePostDraw -= LutDrawn;
        // Drawn once; say so on the nodes too (the profile lists viewports not disabled).
        if (lutCamera != null && GodotObject.IsInstanceValid(lutCamera))
            foreach (var viewport in new[] { lutCamera, lutCamera.GetNodeOrNull<SubViewport>("ViewMerge Values") })
                if (viewport != null) viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
    }

    /// Make the lookup: an image of every half-float value, drawn by a canvas
    /// viewport and shown by a camera through CameraCanvasPlane's shader.
    public static void Prepare(Node owner)
    {
        if (!Enabled || Exact || lutCamera != null && GodotObject.IsInstanceValid(lutCamera)) return;
        var data = new byte[256 * 256 * 8];
        for (int i = 0; i < 65536; i++)
        {
            // Infinities and NaNs never reach the lookup through a sampled colour.
            ushort bits = (ushort)((i & 0x7C00) == 0x7C00 ? 0 : i);
            for (int c = 0; c < 3; c++) { data[i * 8 + c * 2] = (byte)bits; data[i * 8 + c * 2 + 1] = (byte)(bits >> 8); }
            data[i * 8 + 6] = 0x00; data[i * 8 + 7] = 0x3C; // alpha 1.0
        }
        var values = ImageTexture.CreateFromImage(Image.CreateFromData(256, 256, false, Image.Format.Rgbah, data));
        var size = new Vector2I(256, 256);
        lutCamera = new SubViewport { Name = "ViewMerge Lut", Size = size, TransparentBg = true, UseHdr2D = true, OwnWorld3D = true,
            Msaa3D = Viewport.Msaa.Disabled, RenderTargetUpdateMode = SubViewport.UpdateMode.Once };
        // Children render first: the canvas is drawn before the camera samples it.
        var canvas = new SubViewport { Name = "ViewMerge Values", Size = size, TransparentBg = true, Disable3D = true, UseHdr2D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Once };
        canvas.AddChild(new TextureRect { Texture = values, Size = size, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, TextureFilter = CanvasItem.TextureFilterEnum.Nearest });
        lutCamera.AddChild(canvas);
        var material = new ShaderMaterial { Shader = CameraCanvasPlane.Shader };
        material.SetTexture(ShaderUniforms.CanvasTexture, canvas.GetTexture());
        lutCamera.AddChild(new MeshInstance3D { Mesh = new QuadMesh { Size = new Vector2(256, 256) }, MaterialOverride = material, Position = new Vector3(0, 0, -1) });
        lutCamera.AddChild(new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Size = 256, Near = .5f, Far = 2, Current = true,
            Environment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(0, 0, 0, 0), TonemapMode = Godot.Environment.ToneMapper.Linear } });
        owner.AddChild(lutCamera);
        lutDrawn = false;
        RenderingServer.FramePostDraw -= LutDrawn; RenderingServer.FramePostDraw += LutDrawn;
    }
    /// Draw the lookup again (the app resumed: its render targets may have been
    /// remade). Views use the 3D pass until it is drawn.
    public static void Redraw()
    {
        if (lutCamera == null || !GodotObject.IsInstanceValid(lutCamera)) return;
        lutDrawn = false;
        foreach (var viewport in new[] { lutCamera.GetNodeOrNull<SubViewport>("ViewMerge Values"), lutCamera })
            if (viewport != null) viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        RenderingServer.FramePostDraw -= LutDrawn; RenderingServer.FramePostDraw += LutDrawn;
    }
    internal static ShaderMaterial NewMaterial()
    {
        if (Exact) return new ShaderMaterial { Shader = exactShader };
        var material = new ShaderMaterial { Shader = Shader };
        material.SetTexture(lutName, lutCamera.GetTexture());
        return material;
    }
    internal static void SetOpaque(ShaderMaterial material, bool opaque) => material.SetShaderParameter(opaqueName, opaque);
    /// Debug: the lookup's values (`--verify-view-merge`).
    internal static Image LutImage() => lutCamera?.GetTexture()?.GetImage();
}
