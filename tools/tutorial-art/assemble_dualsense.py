# /// script
# requires-python = ">=3.11"
# dependencies = ["Pillow", "CairoSVG", "UnityPy==1.25.4"]
# ///
"""Rasterize the corrected model SVGs; add only printed control marks."""

from pathlib import Path
import argparse
import io
import json
import math
from PIL import Image, ImageEnhance
import cairosvg
import UnityPy
import dualsense_layout as layout

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("render_dir", type=Path)
parser.add_argument("output_dir", type=Path)
parser.add_argument(
    "--retail-data", type=Path, default=Path("local/reroll/katamari_Data")
)
args = parser.parse_args()
base, out = args.render_dir, args.output_dir
out.mkdir(parents=True, exist_ok=True)
# The original retail antenna is extracted only into ignored local storage.
env = UnityPy.load(str(args.retail_data / "sharedassets5.assets"))
reader = next(
    (o for o in env.objects if o.path_id == 132 and o.type.name == "Texture2D"), None
)
if reader is None:
    raise RuntimeError("REROLL PS4 tutorial texture 132 is missing")
source = reader.read()
if source.m_Name != "ps4" or (source.m_Width, source.m_Height) != (1024, 626):
    raise RuntimeError("REROLL PS4 tutorial texture identity changed")
source.image.convert("RGBA").crop((490, 0, 528, 125)).transpose(
    Image.Transpose.FLIP_TOP_BOTTOM
).save(out / "antenna.png")


def projected(name):
    im = Image.open(base / (name + ".png")).convert("RGBA")
    svg = (
        (base / (name + "0001.svg"))
        .read_text()
        .replace('stroke="rgb(3, 3, 3)"', 'stroke="rgb(25, 25, 25)"')
    )
    lines = Image.open(io.BytesIO(cairosvg.svg2png(bytestring=svg.encode()))).convert(
        "RGBA"
    )
    return Image.alpha_composite(im, lines)


def save(name, im):
    # Unity sprite UVs use the opposite vertical origin from loaded PNGs.
    im.transpose(Image.Transpose.FLIP_TOP_BOTTOM).save(out / (name + ".png"))


svg = []


def path(d, fill="none", stroke="#7b858b", sw=2.8):
    svg.append(
        f'<path d="{d}" fill="{fill}" stroke="{stroke}" stroke-width="{sw}" stroke-linejoin="miter" stroke-linecap="butt" fill-rule="evenodd"/>'
    )


# Physical glyph width stays at 55% of the cap. Sony's badge glyphs supply
# shape/stroke ratios, not badge-relative printed size: their occupancies differ.
# These analytic paths are authored geometry, never copies of the local icons.
for name in ("triangle_cap", "square_cap", "circle_cap", "cross_cap"):
    x, y, w, h = layout.FEATURES[name]
    cx, cy = x + w / 2, y + h / 2
    extent = w * 0.55
    if name.startswith("triangle"):
        height = extent * 41 / 50
        left, top = cx - extent / 2, cy - height / 2
        inner_width = extent * 28 / 50
        inner_height = height * 23 / 41
        inner_bottom = top + height * (1 - 6 / 41)
        path(
            f"M{left} {top + height} L{cx} {top} L{left + extent} {top + height} Z "
            f"M{cx - inner_width / 2} {inner_bottom} L{cx} {inner_bottom - inner_height} L{cx + inner_width / 2} {inner_bottom} Z",
            fill="#7b858b",
            stroke="none",
            sw=0,
        )
    elif name.startswith("square"):
        outer = extent / 2
        inner = extent * (28 / 38) / 2
        path(
            f"M{cx - outer} {cy - outer} H{cx + outer} V{cy + outer} H{cx - outer} Z "
            f"M{cx - inner} {cy - inner} H{cx + inner} V{cy + inner} H{cx - inner} Z",
            fill="#7b858b",
            stroke="none",
            sw=0,
        )
    elif name.startswith("circle"):
        stroke = extent * 6 / 46
        svg.append(
            f'<circle cx="{cx}" cy="{cy}" r="{(extent - stroke) / 2}" fill="none" stroke="#7b858b" stroke-width="{stroke}"/>'
        )
    else:
        stroke = extent * (10 / 42) / (2**0.5)
        radius = (extent - stroke / (2**0.5)) / 2
        path(
            f"M{cx - radius} {cy - radius} L{cx + radius} {cy + radius} M{cx + radius} {cy - radius} L{cx - radius} {cy + radius}",
            sw=stroke,
        )

# Small solid arrowheads printed on the four separate petal meshes.
for name, rotation in (
    ("dpad_up", 0),
    ("dpad_right", 90),
    ("dpad_down", 180),
    ("dpad_left", 270),
):
    x, y, w, h = layout.FEATURES[name]
    cx, cy = x + w / 2, y + h * 0.33 if rotation == 0 else y + h / 2
    if rotation == 180:
        cy = y + h * 0.67
    if rotation == 90:
        cx = x + w * 0.67
    if rotation == 270:
        cx = x + w * 0.33
    svg.append(f'<g transform="translate({cx} {cy}) rotate({rotation})">')
    path("M-6 3 L0 -3 L6 3 Z", fill="#7b858b", stroke="none", sw=0)
    svg.append("</g>")

# Three Create rays and three Options bars retain Sony's aspect, angle and
# thickness ratios. Their local installer badge backgrounds are not reproduced.
x, y, w, h = layout.FEATURES["create_mark"]
for center_x, center_y, ray_w, ray_h, angle in (
    (48, 46.5, 6, 29, 0),
    (30, 54, 5.5, 22, -30),
    (66, 54, 5.5, 22, 30),
):
    points = []
    for dx, dy in (
        (-ray_w / 2, -ray_h / 2),
        (ray_w / 2, -ray_h / 2),
        (ray_w / 2, ray_h / 2),
        (-ray_w / 2, ray_h / 2),
    ):
        a = math.radians(angle)
        px = center_x + dx * math.cos(a) - dy * math.sin(a)
        py = center_y + dx * math.sin(a) + dy * math.cos(a)
        points.append((x + (px - 22) * w / 52, y + (py - 32) * h / 33))
    path(
        "M" + " L".join(f"{px} {py}" for px, py in points) + " Z",
        fill="#7b858b",
        stroke="none",
        sw=0,
    )
x, y, w, h = layout.FEATURES["options_mark"]
for top in (0, 14, 28):
    a = y + top * h / 34
    b = y + (top + 6) * h / 34
    path(f"M{x} {a} H{x + w} V{b} H{x} Z", fill="#7b858b", stroke="none", sw=0)
# Mic-off is the printed crossed microphone between mute and the mic port.
# Drawn ~1.3x the measured mark with ~2-unit strokes so it stays a crossed mic,
# not a smudge, at tutorial scale (like the enlarged face-button glyphs).
path(
    "M476.5 376 Q476.5 373.5 479 373.5 Q481.5 373.5 481.5 376 V380 Q481.5 382.5 479 382.5 Q476.5 382.5 476.5 380 Z",
    fill="#a6a6a6",
    stroke="none",
    sw=0,
)
path(
    "M474 379 V380.5 Q474 385.5 479 385.5 Q484 385.5 484 380.5 V379 M479 385.5 V388 M476 388 H482",
    stroke="#a6a6a6",
    sw=1.8,
)
path("M473 373.5 L485 387.5", stroke="#484848", sw=4)
path("M473 373.5 L485 387.5", stroke="#a6a6a6", sw=1.8)

transform = f"translate({layout.LEFT - layout.REFERENCE_BODY[0] * layout.SCALE} {layout.TOP - layout.REFERENCE_BODY[1] * layout.SCALE}) scale({layout.SCALE})"
vector = (
    '<svg xmlns="http://www.w3.org/2000/svg" width="1800" height="1100"><g transform="'
    + transform
    + '">'
    + "".join(svg)
    + "</g></svg>"
)
(out / "printed-marks.svg").write_text(vector)
marks = Image.open(io.BytesIO(cairosvg.svg2png(bytestring=vector.encode()))).convert(
    "RGBA"
)
for name in ("body", "left_stick", "right_stick", "l1", "r1", "l2", "r2"):
    im = projected(name)
    if name == "body":
        im = Image.alpha_composite(im, marks)
    if "stick" in name:
        bounds = im.getchannel("A").getbbox()
        cx = (bounds[0] + bounds[2]) // 2
        cy = (bounds[1] + bounds[3]) // 2
        im = im.crop((cx - 128, cy - 128, cx + 128, cy + 128))
        rgb = ImageEnhance.Brightness(im.convert("RGB")).enhance(1.45)
        rgb.putalpha(im.getchannel("A"))
        im = rgb
    save(name, im)
    if name in ("l1", "r1", "l2", "r2"):
        rgb = ImageEnhance.Brightness(im.convert("RGB")).enhance(1.7)
        rgb.putalpha(im.getchannel("A"))
        save(name + "_on", rgb)
report = {
    "body_width": layout.BODY_WIDTH,
    "features": {n: layout.box(n) for n in layout.FEATURES},
}
(out / "measurements.json").write_text(json.dumps(report, indent=2) + "\n")
print(
    json.dumps(
        {
            "body_width": layout.BODY_WIDTH,
            "left_cap": layout.box("left_cap"),
            "right_cap": layout.box("right_cap"),
        }
    )
)
