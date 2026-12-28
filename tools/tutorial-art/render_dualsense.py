"""Render the CC BY model into separate orthographic layers and Freestyle SVGs.

Run via Blender --background --factory-startup -P this_script -- MODEL ADDON OUTPUT.
The SVG exporter must be supplied separately (see README.md).
"""

import bpy, sys, os
from mathutils import Vector

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import correct_dualsense

args = sys.argv[sys.argv.index("--") + 1 :]
model, addon, out = args
os.makedirs(out, exist_ok=True)
sys.path.insert(0, os.path.dirname(addon))
import render_freestyle_svg

bpy.ops.wm.read_factory_settings(use_empty=True)
render_freestyle_svg.register()
bpy.ops.import_scene.gltf(filepath=model)
s = bpy.context.scene
s.render.engine = "CYCLES"
s.cycles.samples = 8
s.render.resolution_x = 1800
s.render.resolution_y = 1100
s.render.resolution_percentage = 100
s.render.film_transparent = True
s.world = bpy.data.worlds.new("World")
s.world.use_nodes = True
s.world.node_tree.nodes["Background"].inputs["Strength"].default_value = 0.8
bpy.ops.object.camera_add(location=(0, -12, 0))
cam = bpy.context.object
cam.rotation_euler = (
    (Vector((0, 0, 0)) - cam.location).to_track_quat("-Z", "Y").to_euler()
)
cam.data.type = "ORTHO"
cam.data.ortho_scale = 6.4
s.camera = cam
s.view_settings.view_transform = "Standard"
s.render.use_freestyle = True
s.svg_export.use_svg_export = True
style = bpy.data.linestyles.new("Tutorial")
style.color = (0.012, 0.012, 0.012)
style.thickness = 3
s.view_layers[0].freestyle_settings.linesets[0].linestyle = style
correct_dualsense.correct(out)
meshes = [o for o in bpy.data.objects if o.type == "MESH"]


def shade(o):
    n = o.name
    if n.startswith("tutorial-panel-outline"):
        return 0.012
    if (
        n.startswith("tutorial-ps")
        or n.startswith("tutorial-grille")
        or n.startswith("tutorial-mic")
    ):
        return 0.001
    if n.startswith(("tutorial-front-band", "tutorial-back-band")):
        return 0.065
    if n.startswith("tutorial-light"):
        return 0.60
    if n.startswith("tutorial-ring-middle"):
        return 0.16
    if n.startswith("tutorial-ring"):
        return 0.065
    # White DualSense shell and touchpad; the front band and undersides remain dark.
    if (
        "white-shell" in n
        or "tutorial-white-panel" in n
        or "touchpad__surface" in n
        or "touchpad__inner" in n
    ):
        return 0.72
    if "__cap__" in n or "create__button" in n or "options__button" in n:
        return 0.61
    if any(n.startswith(side + "__body") for side in ("up", "down", "left", "right")):
        return 0.55
    if "trigger" in n or "bumper" in n:
        return 0.34
    if "stick" in n:
        return 0.04
    return 0.035


for o in meshes:
    m = bpy.data.materials.new("flat_" + o.name)
    m.use_nodes = True
    tree = m.node_tree
    tree.nodes.clear()
    emission = tree.nodes.new("ShaderNodeEmission")
    emission.inputs["Color"].default_value = (shade(o),) * 3 + (1,)
    output = tree.nodes.new("ShaderNodeOutputMaterial")
    tree.links.new(emission.outputs[0], output.inputs["Surface"])
    o.data.materials.clear()
    o.data.materials.append(m)
    o.select_set(not bool(o.get("tutorial_omit")))
# Preserve the corrected model locally with its final flat materials.
bpy.ops.export_scene.gltf(
    filepath=os.path.join(out, "dualsense-corrected.glb"),
    export_format="GLB",
    use_selection=True,
)
# Do not outline the small filled marks; their negative gaps stay legible.
no_lines = bpy.data.collections.new("SolidControlMarks")
s.collection.children.link(no_lines)
for o in meshes:
    if o.name.startswith(
        (
            "tutorial-ps-",
            "tutorial-grille-",
            "tutorial-mic-",
            "tutorial-light-",
            "tutorial-panel-outline",
            "tutorial-white-panel",
            "tutorial-front-band",
            "tutorial-back-band",
        )
    ):
        no_lines.objects.link(o)
line_set = s.view_layers[0].freestyle_settings.linesets[0]
line_set.select_by_collection = True
line_set.collection = no_lines
line_set.collection_negation = "EXCLUSIVE"
parts = {
    "body": None,
    "left_stick": "left-stick__head",
    "right_stick": "right-stick__head",
    "l1": "l1__bumper",
    "r1": "r1__bumper",
    "l2": "l2__trigger",
    "r2": "r2__trigger",
}
for prefix in list(parts.values())[1:]:
    if not any(o.name.startswith(prefix) for o in meshes):
        raise RuntimeError("Model is missing part: " + prefix)
for name, prefix in parts.items():
    for o in meshes:
        separate = any(o.name.startswith(k) for k in list(parts.values())[1:])
        o.hide_render = bool(o.get("tutorial_omit")) or (
            (not o.name.startswith(prefix)) if prefix else separate
        )
    s.render.filepath = os.path.abspath(os.path.join(out, name))
    s.render.image_settings.file_format = "PNG"
    bpy.ops.render.render(write_still=True)
