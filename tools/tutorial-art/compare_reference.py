# /// script
# requires-python = ">=3.11"
# dependencies = ["Pillow"]
# ///
"""Compare native tutorial crops and model art with local reference drawings.

All references and generated comparisons must remain in ignored local storage.
Native crops are kept at 1:1 scale; full-source panels are explicitly labelled.
"""

from pathlib import Path
import argparse
from PIL import Image, ImageChops, ImageDraw, ImageOps
import dualsense_layout as layout

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("assets", type=Path)
parser.add_argument("sony", type=Path)
parser.add_argument("dualsense", type=Path)
parser.add_argument("ps4", type=Path)
parser.add_argument("output", type=Path)
parser.add_argument("--diagram", type=Path)
parser.add_argument(
    "--uncropped",
    type=Path,
    help="Diagnostic native capture with pad moved up 180 UI units",
)
args = parser.parse_args()
args.output.mkdir(parents=True, exist_ok=True)


def asset(name):
    return (
        Image.open(args.assets / (name + ".png"))
        .convert("RGBA")
        .transpose(Image.Transpose.FLIP_TOP_BOTTOM)
    )


def on_dark(im):
    bg = Image.new("RGBA", im.size, "#333333")
    bg.alpha_composite(im)
    return bg.convert("RGB")


# Full projected model, including separate stationary shoulders and movable caps.
art = Image.new("RGBA", layout.CANVAS)
for name in ("l2", "r2", "body", "l1", "r1"):
    art.alpha_composite(asset(name))
for side in ("left", "right"):
    x, y, w, h = layout.box(side + "_cap")
    cap = asset(side + "_stick")
    art.alpha_composite(cap, (round(x + w / 2 - 128), round(y + h / 2 - 128)))
reference = Image.open(args.sony / "pic_SS_controller.png").convert("RGBA")
# Reference on the source-art pixel grid, matching body width and top edge.
ref_grid = Image.new("RGBA", layout.CANVAS)
scaled = reference.resize(
    (round(reference.width * layout.SCALE), round(reference.height * layout.SCALE)),
    Image.Resampling.LANCZOS,
)
ref_grid.alpha_composite(
    scaled,
    (round(layout.LEFT - 45 * layout.SCALE), round(layout.TOP - 31 * layout.SCALE)),
)
source = Image.new("RGB", (3600, 1140), "#333333")
d = ImageDraw.Draw(source)
d.text(
    (12, 8),
    "Sony SS reference (Edge-only Fn controls excluded from port)",
    fill="white",
)
d.text((1812, 8), "Corrected model source art - not a native screenshot", fill="white")
source.paste(on_dark(ref_grid), (0, 40))
source.paste(on_dark(art), (1800, 40))
source.save(args.output / "source-vs-sony.png")
overlay = on_dark(art).convert("RGBA")
red = Image.new("RGBA", ref_grid.size, (255, 50, 70, 0))
red.putalpha(ref_grid.getchannel("A").point(lambda p: round(p * 0.65)))
overlay.alpha_composite(red)
overlay.save(args.output / "source-sony-overlay.png")
# Standard DualSense silhouette, rather than the Edge's grip seam and Fn controls.
standard = Image.open(args.sony / "pic_top_dualsense.png").convert("RGBA")
std_grid = Image.new("RGBA", layout.CANVAS)
std_scale = layout.BODY_WIDTH / standard.width
std_grid.alpha_composite(
    standard.resize(
        (round(standard.width * std_scale), round(standard.height * std_scale)),
        Image.Resampling.LANCZOS,
    ),
    (round(layout.LEFT), round(layout.TOP - std_scale)),
)
red = Image.new("RGBA", std_grid.size, (255, 50, 70, 0))
red.putalpha(std_grid.getchannel("A").point(lambda p: round(p * 0.65)))
outline_overlay = on_dark(art).convert("RGBA")
outline_overlay.alpha_composite(red)
outline_overlay.save(args.output / "source-standard-overlay.png")

pad = Image.open(args.dualsense).convert("RGB")
ps4 = Image.open(args.ps4).convert("RGB")
if pad.size != (1280, 720) or ps4.size != pad.size:
    raise ValueError("Expected actual 1280x720 native captures")
canvas = Image.new("RGB", (1320, 735), "#eeeeee")
draw = ImageDraw.Draw(canvas)
for x, label, im in (
    (10, "PS4 - native page", ps4),
    (670, "DualSense - native page, forced virtual pad", pad),
):
    draw.text((x, 5), label, fill="black")
    canvas.paste(im.resize((640, 360), Image.Resampling.LANCZOS), (x, 25))
for x, label, im in (
    (0, "PS4 - native pixels", ps4),
    (440, "DualSense - native pixels", pad),
):
    draw.text((x + 10, 395), label, fill="black")
    canvas.paste(im.crop((420, 420, 860, 720)), (x, 420))
draw.text((890, 395), "Sony reference - same controller scale", fill="black")
sony_native = Image.new("RGBA", (440, 300), "#333333")
scale = layout.BODY_WIDTH * (0.4 * 2 / 3) / 870
resized = reference.resize(
    (round(reference.width * scale), round(reference.height * scale)),
    Image.Resampling.LANCZOS,
)
sony_native.alpha_composite(
    resized,
    (
        round(640 - layout.BODY_WIDTH * (0.4 * 2 / 3) / 2 - 45 * scale - 420),
        round(468 - 31 * scale - 420),
    ),
)
canvas.paste(sony_native.convert("RGB"), (880, 420))
canvas.save(args.output / "native-sony-ss-ps4.png")
# The standard DualSense is authoritative for the silhouette and grip seam.
standard_scale = layout.BODY_WIDTH * (0.4 * 2 / 3) / standard.width
standard_native = standard.resize(
    (round(standard.width * standard_scale), round(standard.height * standard_scale)),
    Image.Resampling.LANCZOS,
)
standard_origin = (
    round(640 - layout.BODY_WIDTH * (0.4 * 2 / 3) / 2),
    round(468 - standard_scale),
)
standard_panel = Image.new("RGBA", (440, 300), "#333333")
standard_panel.alpha_composite(
    standard_native, (standard_origin[0] - 420, standard_origin[1] - 420)
)
canvas.paste(standard_panel.convert("RGB"), (880, 420))
draw.rectangle((880, 390, 1319, 419), fill="#eeeeee")
draw.text((890, 395), "Sony standard DualSense - same scale", fill="black")
canvas.save(args.output / "native-sony-ps4.png")
# Native overlay is a diagnostic comparison; preserve the unmodified capture too.
red = Image.new("RGBA", resized.size, (255, 50, 70, 0))
red.putalpha(resized.getchannel("A").point(lambda p: round(p * 0.6)))
native_overlay = pad.convert("RGBA")
native_overlay.alpha_composite(
    red,
    (
        round(640 - layout.BODY_WIDTH * (0.4 * 2 / 3) / 2 - 45 * scale),
        round(468 - 31 * scale),
    ),
)
native_overlay.save(args.output / "native-sony-overlay.png")
red = Image.new("RGBA", standard_native.size, (255, 50, 70, 0))
red.putalpha(standard_native.getchannel("A").point(lambda p: round(p * 0.6)))
standard_overlay = pad.convert("RGBA")
standard_overlay.alpha_composite(red, standard_origin)
standard_overlay.save(args.output / "native-standard-overlay.png")
if args.uncropped:
    debug = Image.open(args.uncropped).convert("RGB")
    result = Image.new("RGB", (880, 390), "#eeeeee")
    labels = ImageDraw.Draw(result)
    labels.text((10, 5), "Native diagnostic: pad moved up 180 UI units", fill="black")
    labels.text((450, 5), "Sony standard DualSense - same scale", fill="black")
    result.paste(debug.crop((420, 280, 860, 640)), (0, 30))
    ref = Image.new("RGBA", (440, 360), "#333333")
    ref.alpha_composite(
        standard_native, (standard_origin[0] - 420, standard_origin[1] - 120 - 280)
    )
    result.paste(ref.convert("RGB"), (440, 30))
    result.save(args.output / "native-uncropped-standard.png")
if args.diagram:
    diagram = Image.open(args.diagram).convert("RGBA").crop((113, 106, 1486, 1016))
    width = round(layout.BODY_WIDTH * 0.4 * 2 / 3)
    diagram = diagram.resize(
        (width, round(diagram.height * width / diagram.width)), Image.Resampling.LANCZOS
    )
    compare = Image.new("RGB", (1320, 330), "#eeeeee")
    dr = ImageDraw.Draw(compare)
    for x, label, im in ((0, "PS4 - native", ps4), (440, "DualSense - native", pad)):
        dr.text((x + 10, 5), label, fill="black")
        compare.paste(im.crop((420, 420, 860, 720)), (x, 30))
    dr.text((890, 5), "Earlier user diagram - same body width", fill="black")
    compare.paste(diagram.convert("RGB"), (905, 78))
    compare.save(args.output / "native-user-diagram.png")

# Compare only glyph contours at a common width. Badge backgrounds are not
# geometry references for the physical button and are excluded from this panel.
body = asset("body").convert("RGB")
glyph_canvas = Image.new("RGB", (7 * 280, 450), "#eeeeee")
glyph_draw = ImageDraw.Draw(glyph_canvas)
pairs = (
    ("triangle", "triangle_cap", "face_triangle"),
    ("square", "square_cap", "face_square"),
    ("circle", "circle_cap", "face_circle"),
    ("cross", "cross_cap", "face_cross"),
    ("Create", "create_mark", "create"),
    ("Options", "options_mark", "options"),
    ("PS", "ps_logo", "ps"),
)
for column, (label, feature, icon) in enumerate(pairs):
    sony_icon = Image.open(
        args.sony / ("iconid_controller_key_" + icon + ".png")
    ).convert("RGBA")
    sony_mask = ImageChops.multiply(
        sony_icon.convert("L").point(lambda p: 255 if p < 110 else 0),
        sony_icon.getchannel("A"),
    )
    sony_mask = sony_mask.crop(sony_mask.getbbox())
    x, y, w, h = layout.box(feature)
    if feature.endswith("_cap"):
        # A 70%-wide square grazes a circular cap's outline at its corners.
        # Stay inside that rim so the comparison contains only the glyph.
        x += w * 0.175
        y += h * 0.175
        w *= 0.65
        h *= 0.65
    else:
        x -= w * 0.1
        y -= h * 0.1
        w *= 1.2
        h *= 1.2
    region = body.crop((round(x), round(y), round(x + w), round(y + h)))
    if feature == "ps_logo":
        mask = region.convert("L").point(lambda p: 255 if p < 30 else 0)
    else:
        mask = region.convert("L").point(lambda p: 255 if 90 < p < 175 else 0)
    if mask.getbbox() is None:
        raise ValueError("Missing glyph " + label)
    mask = mask.crop(mask.getbbox())
    glyph_draw.text(
        (column * 280 + 10, 5), label + " - glyphs at equal width", fill="black"
    )
    for offset, title, contour in (
        (30, "Sony icon contour", sony_mask),
        (245, "Authored printed/mesh glyph", mask),
    ):
        glyph_draw.text((column * 280 + 10, offset), title, fill="black")
        width = 180
        height = round(contour.height * width / contour.width)
        shape = ImageOps.invert(
            contour.resize((width, height), Image.Resampling.LANCZOS)
        )
        glyph_canvas.paste(shape.convert("RGB"), (column * 280 + 50, offset + 25))
glyph_canvas.save(args.output / "glyph-contours.png")
