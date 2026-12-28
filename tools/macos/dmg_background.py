# /// script
# requires-python = ">=3.11"
# dependencies = ["numpy", "pillow"]
# ///
"""Background for the macOS disk image's window: the app icon's pink, a
trail of growing dots that rolls from the app to the Applications folder,
and a few knob balls from the icon's own renderer (tools/icon).

  uv run tools/macos/dmg_background.py

Writes tools/macos/dmg-background.png (640x488: the 640x420 layout plus
pink for older Finders, see CANVAS) and
dmg-background@2x.png. The layout constants are shared with macos_export.py's
dmgbuild settings: the window size and the two icon centres.
"""
import math
from pathlib import Path
import sys

from PIL import Image, ImageDraw, ImageFont

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "icon"))
from knob_ball_render import NAVY, PINK, ball_image  # noqa: E402

WINDOW = (640, 420)  # the layout area: the content Finder shows on macOS 26+
CANVAS = (640, 488)  # the image: room for older Finders' shorter title bar (make_dmg.py)
APP_AT = (170, 205)
APPLICATIONS_AT = (470, 205)
PAD = (255, 132, 186)  # a lighter pink under each icon
MOTIF_SIZE = 30  # the repeated ball, points wide, in two pinks just off the background
MOTIF_LOW, MOTIF_HIGH = (240, 82, 150), (255, 116, 178)
CELL = 92  # pattern spacing in points; alternate rows shift half a cell
YELLOW = (255, 212, 0)  # the warning sign, from the icon's stripe colours
WHITE = (255, 255, 255, 255)  # text: white with a navy border
# Pads: a rounded tile behind each icon and its Finder label (points).
PAD_SIZE, PAD_RADIUS, PAD_DROP = (180, 196), 40, 18
# Fonts: (file, face index in a collection, variation name or None).
# Both are OFL fonts kept in fonts/ (see fonts/README.md).
TITLE_FONT = (str(HERE / "fonts/MochiyPopOne-Regular.ttf"), 0, None)
HINT_FONT = (str(HERE / "fonts/Nunito-wght.ttf"), 0, "Bold")


def font(spec, size):
    path, index, variation = spec
    face = ImageFont.truetype(path, size, index=index)
    if variation:
        try:
            face.set_variation_by_name(variation)
        except (OSError, ValueError):
            pass
    return face


def background(scale):
    w, h = CANVAS[0] * scale, CANVAS[1] * scale
    work = 2  # draw at twice the size, then reduce, for clean edges
    s = scale * work
    canvas = Image.new("RGBA", (w * work, h * work), PINK + (255,))
    draw = ImageDraw.Draw(canvas)

    # Step and repeat: the icon's knob ball in a single tone, its shading
    # mapped between two pinks just off the background, turned a little each
    # time so the knobs don't line up.
    ball = ball_image(int(MOTIF_SIZE * s))
    low, high = Image.new("RGBA", ball.size, MOTIF_LOW + (255,)), Image.new("RGBA", ball.size, MOTIF_HIGH + (255,))
    faded = Image.composite(high, low, ball.convert("L"))
    faded.putalpha(ball.getchannel("A"))
    for row in range(-1, CANVAS[1] // CELL + 2):
        for col in range(-1, CANVAS[0] // CELL + 2):
            turned = faded.rotate((row * 3 + col * 5) % 8 * 45, resample=Image.BICUBIC)
            x = (col * CELL + (CELL // 2 if row % 2 else 0)) * s - turned.width // 2
            y = (row * CELL + CELL // 2) * s - turned.height // 2
            canvas.alpha_composite(turned, (int(x), int(y)))

    # The pads hold the icon and its label, with room around both; the trail
    # fits in the gap between them.
    for cx, cy in (APP_AT, APPLICATIONS_AT):
        pw, ph = PAD_SIZE[0] / 2 * s, PAD_SIZE[1] / 2 * s
        py = (cy + PAD_DROP) * s
        draw.rounded_rectangle([cx * s - pw, py - ph, cx * s + pw, py + ph], radius=PAD_RADIUS * s, fill=PAD + (255,))

    # The trail: dots that grow as they roll toward Applications, then a chevron.
    x0, x1, y = (APP_AT[0] + 96) * s, (APPLICATIONS_AT[0] - 112) * s, APP_AT[1] * s
    dots = 6
    for i in range(dots):
        t = i / (dots - 1)
        r = (3 + 4 * t) * s
        x = x0 + (x1 - x0) * t
        draw.ellipse([x - r, y - r, x + r, y + r], fill=NAVY + (255,))
    tip, size = (APPLICATIONS_AT[0] - 96) * s, 12 * s
    draw.line([(tip - size, y - size), (tip, y), (tip - size, y + size)], fill=NAVY + (255,), width=int(5 * s), joint="curve")

    title = font(TITLE_FONT, int(25 * s))
    draw.text((w * work / 2, 46 * s), "Rock and Reroll for Katamari Damacy", font=title, fill=WHITE,
              stroke_width=int(3 * s), stroke_fill=NAVY + (255,), anchor="mm")
    hint = font(HINT_FONT, int(14 * s))
    draw.text((w * work / 2, 352 * s), "Drag Rock and Reroll onto Applications, then open it to finish setup.",
              font=hint, fill=WHITE, stroke_width=round(1.5 * s), stroke_fill=NAVY + (255,), anchor="mm")
    # What the player needs before installing: the app converts their own copy.
    # A warning sign drawn here (yellow triangle, navy "!"), not an emoji
    # font's artwork, so the image carries nothing we can't ship.
    need = font(HINT_FONT, int(12 * s))
    text = "Requires your own copy of Katamari Damacy REROLL from Steam."
    sign, gap = 15 * s, 6 * s
    text_w = draw.textlength(text, font=need)
    left = (w * work - (sign + gap + text_w)) / 2
    y = 377 * s
    top, bottom = y - sign * 0.5, y + sign * 0.42
    outline = round(1.5 * s)
    draw.polygon([(left + sign / 2, top), (left + sign, bottom), (left, bottom)], fill=YELLOW + (255,),
                 outline=NAVY + (255,), width=outline)
    bang = font(HINT_FONT, int(10 * s))
    draw.text((left + sign / 2, y + sign * 0.06), "!", font=bang, fill=NAVY + (255,), anchor="mm")
    draw.text((left + sign + gap, y), text, font=need, fill=WHITE, stroke_width=round(1.5 * s),
              stroke_fill=NAVY + (255,), anchor="lm")
    # Steam lists REROLL for Windows only, so say a Mac can buy and download it.
    note = font(HINT_FONT, int(11 * s))
    draw.text((w * work / 2, 398 * s), "Steam sells it for Windows, but you can still buy it on a Mac: setup shows you how to download it.",
              font=note, fill=WHITE, stroke_width=round(1.2 * s), stroke_fill=NAVY + (255,), anchor="mm")
    return canvas.resize((w, h), Image.LANCZOS).convert("RGB")


if __name__ == "__main__":
    background(1).save(HERE / "dmg-background.png")
    background(2).save(HERE / "dmg-background@2x.png")
    print("wrote", HERE / "dmg-background.png", "and @2x")
