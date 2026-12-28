"""Blender-side edits to the attributed CC BY controller model.

No reference images are loaded. The separate controls are fitted to measured
bounds; flat strip meshes close the old sockets. Added geometry supplies
readable rings, a solid PS button, speaker holes, light bar and mic port.
"""

import math
import os
import bpy
from mathutils import Vector
import dualsense_layout as layout

PIXELS_PER_UNIT = 1800 / 6.4
GRIP_BASELINE = {}
# Measured outer/aperture x at lower rows of Sony's 288px standard DualSense.
# The inward turn at the grip tip is much rounder than the source model.
GRIP_PROFILE = (
    (140, 1, 68),
    (150, 1, 64),
    (160, 3, 59),
    (170, 5, 55),
    (180, 11, 50),
    (185, 17, 48),
    (188, 28, 46),
    (189, 33, 45),
    (190, 38, 43),
    (191.5, 40, 41),
    (193, 40, 41),
)


def grip_point(x, y):
    row = 1 + (y - layout.TOP) / layout.BODY_WIDTH * 288
    if row < 145 or not GRIP_BASELINE:
        return x, y
    base = GRIP_BASELINE.get(round(y))
    if base is None:
        return x, y
    a, b = GRIP_PROFILE[-2:]
    for first, second in zip(GRIP_PROFILE, GRIP_PROFILE[1:]):
        if first[0] <= row <= second[0]:
            a, b = first, second
            break
    t = max(0, min(1, (row - a[0]) / (b[0] - a[0])))
    outer = (a[1] + (b[1] - a[1]) * t) / 288
    inner = (a[2] + (b[2] - a[2]) * t) / 288
    old_outer, old_inner = base
    px = x if x < 900 else 1800 - x
    mix = max(0, min(1, (px - old_outer) / max(1, old_inner - old_outer)))
    target = layout.LEFT + layout.BODY_WIDTH * (outer + (inner - outer) * mix)
    weight = min(1, (row - 145) / 15)
    px += (target - px) * weight
    return (px if x < 900 else 1800 - px), y


def pixel(v):
    return 900 + v.x * PIXELS_PER_UNIT, 550 - v.z * PIXELS_PER_UNIT


def world(x, y, depth=-1.15):
    return Vector(((x - 900) / PIXELS_PER_UNIT, depth, (550 - y) / PIXELS_PER_UNIT))


def bounds(objects):
    points = [pixel(o.matrix_world @ v.co) for o in objects for v in o.data.vertices]
    return (
        min(p[0] for p in points),
        min(p[1] for p in points),
        max(p[0] for p in points),
        max(p[1] for p in points),
    )


def fit(objects, target):
    x, y, w, h = target
    x0, y0, x1, y1 = bounds(objects)
    for o in objects:
        inv = o.matrix_world.inverted()
        for v in o.data.vertices:
            p = o.matrix_world @ v.co
            px, py = pixel(p)
            q = world(x + (px - x0) * w / (x1 - x0), y + (py - y0) * h / (y1 - y0), p.y)
            v.co = inv @ q
    return (x0, y0, x1 - x0, y1 - y0)


def mesh(name, points, depth=-1.15):
    data = bpy.data.meshes.new(name)
    data.from_pydata(
        [world(*layout.point(x, y), depth) for x, y in points],
        [],
        [list(range(len(points)))],
    )
    data.update()
    o = bpy.data.objects.new(name, data)
    bpy.context.collection.objects.link(o)
    return o


def ellipse(name, x, y, w, h, depth=-1.15):
    return mesh(
        name,
        [
            (
                x + w / 2 + w / 2 * math.cos(a * math.tau / 96),
                y + h / 2 + h / 2 * math.sin(a * math.tau / 96),
            )
            for a in range(96)
        ],
        depth,
    )


def rounded(name, x, y, w, h, r, depth=-1.15):
    pts = []
    for cx, cy, start in (
        (x + w - r, y + r, -90),
        (x + w - r, y + h - r, 0),
        (x + r, y + h - r, 90),
        (x + r, y + r, 180),
    ):
        pts.extend(
            (
                cx + r * math.cos(math.radians(start + i * 90 / 16)),
                cy + r * math.sin(math.radians(start + i * 90 / 16)),
            )
            for i in range(17)
        )
    return mesh(name, pts, depth)


def curve(name, points, width, depth=-1.15):
    data = bpy.data.curves.new(name, "CURVE")
    data.dimensions = "3D"
    data.bevel_depth = width * layout.SCALE / PIXELS_PER_UNIT / 2
    data.bevel_resolution = 3
    spline = data.splines.new("POLY")
    spline.points.add(len(points) - 1)
    for p, (x, y) in zip(spline.points, points):
        p.co = (*world(*layout.point(x, y), depth), 1)
    o = bpy.data.objects.new(name, data)
    bpy.context.collection.objects.link(o)
    bpy.context.view_layer.objects.active = o
    o.select_set(True)
    bpy.ops.object.convert(target="MESH")
    o.select_set(False)
    return o


def ps_paths():
    # Separate positive shapes preserve the P/S gaps at native tutorial size.
    return [
        [
            (32, 0),
            (32, 61),
            (46, 66),
            (46, 12),
            (49, 13),
            (53, 17),
            (55, 23),
            (55, 36),
            (60, 37),
            (65, 34),
            (68, 28),
            (67, 21),
            (64, 16),
            (59, 11),
            (50, 7),
        ],
        [
            (29, 38),
            (8, 46),
            (1, 50),
            (0, 53),
            (3, 56),
            (9, 58),
            (29, 60),
            (29, 53),
            (16, 53),
            (12, 52),
            (15, 50),
            (29, 45),
        ],
        [
            (49, 43),
            (61, 39),
            (71, 40),
            (80, 43),
            (84, 46),
            (85, 49),
            (81, 53),
            (71, 58),
            (49, 66),
            (49, 59),
            (72, 51),
            (76, 49),
            (73, 47),
            (69, 47),
            (49, 54),
        ],
    ]


# White/black boundary measured from the standard (288px-wide) controller,
# rather than the Edge's additional grip seam. The white face rounds into the
# outside contour near row 187; it does not terminate in a horizontal cut.
WHITE_SEAM = (
    (58, 95),
    (60, 94),
    (70, 86.5),
    (80, 78.5),
    (90, 71),
    (100, 65),
    (110, 60),
    (120, 55),
    (130, 50),
    (140, 46),
    (150, 42),
    (160, 38),
    (170, 35),
    (175, 33),
    (180, 31),
    (182, 29.5),
    (185, 28),
    (187, 27),
    (189, 26),
)


def profile_at(profile, value):
    for a, b in zip(profile, profile[1:]):
        if a[0] <= value <= b[0]:
            mix = (value - a[0]) / (b[0] - a[0])
            return a[1] + (b[1] - a[1]) * mix
    return profile[0][1] if value < profile[0][0] else profile[-1][1]


def projected_panel(obj, out, name, depth, baseline=False):
    """Build watertight strips from the model's own projected panel mask.

    Convex row strips fill old control sockets and avoid concave-ngon fans
    dropping triangles at the grip tips. All surfaces are actual Blender mesh
    geometry; no reference pixels or final-image patches are involved.
    """
    scene = bpy.context.scene
    objects = [o for o in bpy.data.objects if o.type == "MESH"]
    saved = [o.hide_render for o in objects]
    for o in objects:
        o.hide_render = o != obj
    scene.render.use_freestyle = False
    scene.svg_export.use_svg_export = False
    scene.render.filepath = os.path.abspath(os.path.join(out, name + "-projection.png"))
    bpy.ops.render.render(write_still=True)
    image = bpy.data.images.load(scene.render.filepath, check_existing=False)
    pixels = list(image.pixels)
    w, h = image.size
    spans = [{}, {}]
    for y in range(h):
        for x in range(w):
            if pixels[(y * w + x) * 4 + 3] <= 0.5:
                continue
            row = h - 1 - y
            half = int(x >= 900)
            lo, hi = spans[half].get(row, (x, x))
            spans[half][row] = min(lo, x), max(hi, x)
    if baseline:
        GRIP_BASELINE.update(spans[0])
    vertices = []
    faces = []
    white = name.startswith("tutorial-white-panel")
    for half, rows in enumerate(spans):
        previous = None
        left_edge = []
        right_edge = []
        for row, (lo, hi) in sorted(rows.items()):
            y = row + 0.5
            lo, _ = grip_point(lo, y)
            hi, _ = grip_point(hi + 1, y)
            standard_row = 1 + (y - layout.TOP) / layout.BODY_WIDTH * 288
            if white and standard_row >= 58:
                seam = (
                    layout.LEFT
                    + profile_at(WHITE_SEAM, standard_row) / 288 * layout.BODY_WIDTH
                )
                # Join smoothly to the unmodified model at the touchpad.
                mix = min(1, (standard_row - 58) / 7)
                if half:
                    lo += ((1800 - seam) - lo) * mix
                else:
                    hi += (seam - hi) * mix
            if hi - lo < 0.25:
                previous = None
                continue
            index = len(vertices)
            vertices.extend((world(lo, y, depth), world(hi, y, depth)))
            if previous is not None and row == previous[0] + 1:
                prev = previous[1]
                # Adjacent strips share vertices to keep the tip surfaces closed.
                faces.append((prev, prev + 1, index + 1, index))
            previous = (row, index)
            left_edge.append((lo, y))
            right_edge.append((hi, y))
        contour = left_edge + right_edge[::-1]
        chunks = [[]]
        for x, y in contour:
            if not white and abs(x - 900) < 3:
                if chunks[-1]:
                    chunks.append([])
            else:
                chunks[-1].append((x, y))
        for piece, chunk in enumerate(chunks):
            if len(chunk) < 2:
                continue
            points = [
                (
                    (x - layout.LEFT) / layout.SCALE + 45,
                    (y - layout.TOP) / layout.SCALE + 31,
                )
                for x, y in chunk
            ]
            if white:
                points.append(points[0])
            curve(
                "tutorial-panel-outline-" + name + "-" + str(half) + "-" + str(piece),
                points,
                3 / layout.SCALE,
                depth - 0.001,
            )
    data = bpy.data.meshes.new(name)
    data.from_pydata(vertices, [], faces)
    data.update()
    panel = bpy.data.objects.new(name, data)
    bpy.context.collection.objects.link(panel)
    for o, hidden in zip(objects, saved):
        o.hide_render = hidden
    bpy.data.images.remove(image)
    scene.render.use_freestyle = True
    scene.svg_export.use_svg_export = True
    return panel


def correct(out):
    original = [o for o in bpy.data.objects if o.type == "MESH"]
    select = lambda *prefixes: [o for o in original if o.name.startswith(prefixes)]
    # Mild aspect correction: retain the model's complete silhouette and grip
    # shape, fitting its 1486x968 projection to the physical 160x106 footprint.
    sx = layout.BODY_WIDTH / 1486
    sy = (578 * layout.SCALE) / (1034 - 66)
    for o in original:
        inv = o.matrix_world.inverted()
        for v in o.data.vertices:
            p = o.matrix_world @ v.co
            x, y = pixel(p)
            v.co = inv @ world(900 + (x - 900) * sx, layout.TOP + (y - 66) * sy, p.y)
    # Flatten the original panel contours as mesh surfaces. This removes old
    # sockets/engraving from the model, rather than painting over final PNGs.
    projected_panel(
        select("back-shell__")[0], out, "tutorial-back-band", -0.95, baseline=True
    )
    for prefix, name, depth in (
        ("white-shell-left__", "tutorial-white-panel-left", -1.08),
        ("white-shell-right__", "tutorial-white-panel-right", -1.08),
    ):
        projected_panel(select(prefix)[0], out, name, depth)
    for key, prefix in (
        ("triangle_cap", "triangle__cap__"),
        ("square_cap", "square__cap__"),
        ("circle_cap", "circle__cap__"),
        ("cross_cap", "cross__cap__"),
        ("dpad_up", "up__cap__"),
        ("dpad_down", "down__cap__"),
        ("dpad_left", "left__cap__"),
        ("dpad_right", "right__cap__"),
        ("create_pill", "create__button__"),
        ("options_pill", "options__button__"),
    ):
        objects = select(prefix)
        target = layout.box(key)
        # Reference bboxes include the outline. Reserve the 3-source-pixel
        # Freestyle stroke so small controls retain their measured diameter.
        x, y, w, h = target
        target = (x + 1.5, y + 1.5, w - 3, h - 3)
        fit(objects, target)
    fit(select("touchpad__surface__", "touchpad__inner__"), layout.box("touchpad"))
    for side in ("left", "right"):
        fit(select(side + "-stick__head"), layout.box(side + "_cap"))
    x, y, w, h = layout.box("mute_pill")
    fit(select("mute__button__"), (x + 1.5, y + 1.5, w - 3, h - 3))
    # Hide superseded engraved pieces and bases. Their replacement meshes have
    # no dependence on Sony's local raster images or on traced pixels.
    keep = (
        "touchpad__surface__",
        "touchpad__inner__",
        "left-stick__head",
        "right-stick__head",
        "mute__button__",
        "create__button__",
        "options__button__",
        "l1__bumper",
        "r1__bumper",
        "l2__trigger",
        "r2__trigger",
        "triangle__cap__",
        "square__cap__",
        "circle__cap__",
        "cross__cap__",
        "up__cap__",
        "down__cap__",
        "left__cap__",
        "right__cap__",
    )
    for o in original:
        o.hide_render = not o.name.startswith(keep)
        if o.hide_render:
            o["tutorial_omit"] = True
        elif not o.name.startswith(("back-shell__", "l1__", "r1__", "l2__", "r2__")):
            # Bring each control above the reconstructed front surface.
            inv = o.matrix_world.inverted()
            ys = [(o.matrix_world @ v.co).y for v in o.data.vertices]
            shift = -1.12 - max(ys)
            for v in o.data.vertices:
                p = o.matrix_world @ v.co
                p.y += shift
                v.co = inv @ p
    # Sony's top view exposes the rear curved cap above a slanted bumper band.
    # Rebuild those front surfaces as separate model meshes so all four pressed
    # states remain visible without offsetting PNG layers outside the footprint.
    for o in select("l1__bumper", "r1__bumper", "l2__trigger", "r2__trigger"):
        o["tutorial_omit"] = True
    rear = [
        (155, 57),
        (156, 49),
        (172, 39),
        (196, 32),
        (219, 31),
        (250, 32),
        (271, 35),
        (273, 53),
        (155, 75),
    ]
    front = [(155, 57), (273, 35), (273, 53), (155, 75)]
    for side, mirror in (("l", False), ("r", True)):
        for number, points in ((1, front), (2, rear)):
            # Reserve the full outline/antialias footprint, as for small caps.
            sx = (118 * layout.SCALE - 5) / (118 * layout.SCALE)
            sy = (44 * layout.SCALE - 5) / (44 * layout.SCALE)
            points = [(214 + (x - 214) * sx, 53 + (y - 53) * sy) for x, y in points]
            points = [(960 - x if mirror else x, y) for x, y in points]
            mesh(
                side
                + str(number)
                + ("__bumper" if number == 1 else "__trigger")
                + "__tutorial",
                points,
            )
    for side in ("left", "right"):
        x, y, w, h = layout.FEATURES[side + "_ring"]
        ellipse("tutorial-ring-outer-" + side, x, y, w, h, depth=-1.16)
        ellipse("tutorial-ring-middle-" + side, x + 3, y + 3, w - 6, h - 6, depth=-1.17)
        ellipse(
            "tutorial-ring-inner-" + side, x + 12, y + 12, w - 24, h - 24, depth=-1.18
        )
    # Thin rounded strip follows the lower touchpad edge.
    points = [
        (330, 201),
        (332, 213),
        (337, 223),
        (347, 231),
        (361, 236),
        (376, 237),
        (583, 237),
        (599, 236),
        (613, 231),
        (623, 223),
        (628, 213),
        (630, 201),
    ]
    curve("tutorial-light-bar", points, 3.5)
    for row, (y, xs) in enumerate(
        ((251.5, (450.5, 465.5, 480.5, 495.5, 510.5)), (264.5, (458, 473, 488, 503)))
    ):
        for col, x in enumerate(xs):
            ellipse(f"tutorial-grille-{row}-{col}", x - 5.5, y - 5.5, 11, 11)
    rounded("tutorial-mic-hole", 471, 395, 17, 5, 2.5)
    for i, points in enumerate(ps_paths()):
        # Keep the Sony icon's ~52:42 silhouette aspect while staying within
        # the larger top-view drawing's 55x42 measured button bounds. Reserve
        # the small raster fringe so its visible bounds remain within 3%.
        mesh(
            "tutorial-ps-" + str(i),
            [(452.15 + x * 54.7 / 85, 285.95 + y * 44.1 / 66) for x, y in points],
        )
    return original
