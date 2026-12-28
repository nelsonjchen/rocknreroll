using Godot;

namespace KatamariReroll.Host;

/// The fade of the Quest's immersive shoulder-button views (Render.ImmersiveView):
/// a black shell just in front of the eyes, pinned to the head.
public partial class ViewFade : Node3D
{
    public const uint Layer = 1u << 19;
    const float Distance = .1f;
    static readonly Shader shader = new() { Code = """
shader_type spatial;
render_mode unshaded, depth_test_disabled, depth_draw_never, cull_disabled, blend_mix;
uniform float black = 0.0;
void fragment() {
    ALBEDO = vec3(0.0);
    ALPHA = black;
}
""" };

    readonly MeshInstance3D shell;
    readonly ShaderMaterial material = new() { Shader = shader, RenderPriority = 127 };

    public ViewFade(Node3D viewer)
    {
        shell = new MeshInstance3D { Layers = Layer, Visible = false, MaterialOverride = material,
            Position = new Vector3(0, 0, -Distance), Mesh = new QuadMesh { Size = new Vector2(1, 1) } };
        viewer.AddChild(shell);
    }

    static readonly StringName blackName = "black"; // set every frame

    /// `black`: 0 (clear) to 1 (black).
    public void Update(float black)
    {
        shell.Visible = black > 0;
        material.SetShaderParameter(blackName, black);
    }
}
