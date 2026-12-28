#!/usr/bin/env -S uv run --script
# /// script
# dependencies = ["Pillow"]
# ///
"""Draw the Meta Quest 2 Touch controller pair for the tutorial's controller page.

The port shows these in REROLL's Joy-Con pair slot ("Switch") when the Touch
controllers are the pad in use. Each image uses that slot's 512x512 Joy-Con
sprite grid, so REROLL's own antenna (cut from its Joy-Con picture at runtime)
stands on the ring and its lights stay on the antenna balls.

Everything here is drawn from simple shapes: ellipses, rounded handles and
circles, in the flat style of REROLL's controller pictures. Proportions were
estimated by eye from a photograph of the controllers (Wikimedia Commons,
"Budget Oculus Touch Controller Picture.jpg"); nothing is traced, and no logo
is drawn. The left controller is drawn and the right one mirrors it about the
two antennas' midpoint, with its own buttons.

Writes: touch_left.png, touch_right.png (bodies), grip_l.png, grip_l_on.png,
grip_r.png, grip_r_on.png (grip overlays), stick.png (thumbstick cap), and
layout.json (stick centres in sprite pixels, for the runtime).

Speculative variants for other controllers share that geometry (stick centres,
grips, face-button places), so the runtime only swaps sprites: touchplus_*
(Quest 3/3S Touch Plus, also used for Touch Pro: no ring), index_* (Valve
Index: dark, narrow, a strap, a trackpad, unlabelled buttons) and frame_*
(Steam Frame: dark, a D-pad on the left, ABXY on the right). These are drawn
from published button layouts (Meta's, Valve's and Steamworks' controller
pages), not from photographs. Without a ring the antenna would stand in the
air, so the runtime lowers it onto the head (ANTENNA_DROP, in layout.json).
"""
import argparse
import json
import math
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

SIZE = 512
SS = 4  # supersampling
# Antenna centres in REROLL's Joy-Con sprites (left, right); the right
# controller mirrors the left one about their midpoint.
ANTENNA_X = (246, 280)
MIRROR = sum(ANTENNA_X) / 2

BODY = (236, 236, 233, 255)
BODY_SHADE = (205, 205, 202, 255)
RING_WALL = (186, 186, 184, 255)
PLATE = (34, 34, 37, 255)
BUTTON = (62, 62, 66, 255)
BUTTON_RIM = (92, 92, 97, 255)
LABEL = (214, 214, 214, 255)
GRIP_ON = (170, 170, 168, 255)

# Left controller, sprite pixels (y down).
RING = (244, 200, 123, 71)  # centre x, y, radius x, y
WALL = (244, 195, 103, 33)  # visible inner wall of the ring's top
HOLE = (244, 206, 100, 27)  # see-through middle of the ring
STICK = (212, 240, 21)
FACE_BUTTONS = [(262, 250, "Y"), (243, 274, "X")]
SMALL_BUTTON = (199, 279, 6)  # Menu on the left, Meta on the right
# Housing round the face plate, then the handle, as outline points.
HOUSING = [(150, 222), (172, 207), (244, 212), (318, 207), (340, 222), (336, 262),
           (328, 300), (300, 318), (262, 330), (256, 360), (252, 420), (246, 476),
           (232, 492), (206, 494), (188, 484), (178, 440), (168, 380), (160, 330),
           (154, 296), (148, 262)]
PLATE_OUTLINE = [(166, 228), (190, 220), (244, 224), (300, 220), (326, 228), (324, 262),
                 (314, 288), (290, 300), (240, 305), (196, 300), (174, 288), (166, 262)]
# The handle's outer edge is in shade, as on REROLL's Joy-Cons.
SHADE = [(160, 330), (168, 380), (178, 440), (188, 484), (206, 494), (198, 470),
         (190, 430), (182, 380), (176, 330), (170, 300), (154, 296)]
GRIP = [(252, 336), (266, 334), (274, 346), (274, 376), (266, 388), (252, 384)]
GRIP_PRESS = -3  # pressed grips move into the handle


def smooth(points, steps=12):
    """Closed Catmull-Rom curve through the points."""
    out = []
    n = len(points)
    for i in range(n):
        p0, p1, p2, p3 = (points[(i + k - 1) % n] for k in range(4))
        for s in range(steps):
            t = s / steps
            t2, t3 = t * t, t * t * t
            out.append(tuple(0.5 * (2 * p1[d] + (-p0[d] + p2[d]) * t
                                    + (2 * p0[d] - 5 * p1[d] + 4 * p2[d] - p3[d]) * t2
                                    + (-p0[d] + 3 * p1[d] - 3 * p2[d] + p3[d]) * t3) for d in (0, 1)))
    return out


def scaled(points):
    return [(x * SS, y * SS) for x, y in points]


def ellipse(draw, spec, fill):
    cx, cy, rx, ry = spec
    draw.ellipse([(cx - rx) * SS, (cy - ry) * SS, (cx + rx) * SS, (cy + ry) * SS], fill=fill)


def circle(draw, cx, cy, r, fill):
    ellipse(draw, (cx, cy, r, r), fill)


def font(size):
    for name in ("/System/Library/Fonts/Supplemental/Arial Rounded Bold.ttf",
                 "/System/Library/Fonts/Supplemental/Arial Bold.ttf",
                 "/Library/Fonts/Arial Bold.ttf"):
        if Path(name).exists():
            return ImageFont.truetype(name, size)
    return ImageFont.load_default(size)


def finish(image):
    return image.resize((SIZE, SIZE), Image.Resampling.LANCZOS)


def body(labels, small_glyph):
    image = Image.new("RGBA", (SIZE * SS, SIZE * SS), (0, 0, 0, 0))
    draw = ImageDraw.Draw(image)
    ellipse(draw, RING, BODY)
    ellipse(draw, WALL, RING_WALL)
    # The see-through middle is cut out after the housing is drawn below it.
    hole = Image.new("L", image.size, 0)
    ellipse(ImageDraw.Draw(hole), HOLE, 255)
    draw.polygon(scaled(smooth(HOUSING)), fill=BODY)
    draw.polygon(scaled(smooth(SHADE, 8)), fill=BODY_SHADE)
    housing_mask = Image.new("L", image.size, 0)
    ImageDraw.Draw(housing_mask).polygon(scaled(smooth(HOUSING)), fill=255)
    cut = Image.composite(Image.new("L", image.size, 0), hole, housing_mask)
    alpha = image.getchannel("A")
    alpha.paste(0, mask=cut)
    image.putalpha(alpha)
    draw = ImageDraw.Draw(image)
    draw.polygon(scaled(smooth(PLATE_OUTLINE)), fill=PLATE)
    # Thumbstick well; the cap is a separate sprite that moves.
    circle(draw, STICK[0], STICK[1], STICK[2] + 5, (24, 24, 26, 255))
    letters = font(15 * SS)
    for x, y, letter in labels:
        circle(draw, x, y, 12.5, BUTTON_RIM)
        circle(draw, x, y, 11, BUTTON)
        draw.text((x * SS, y * SS + SS), letter, fill=LABEL, font=letters, anchor="mm")
    sx, sy, sr = SMALL_BUTTON
    circle(draw, sx, sy, sr + 1.5, BUTTON_RIM)
    circle(draw, sx, sy, sr, BUTTON)
    if small_glyph == "menu":
        for dy in (-2.2, 0, 2.2):
            draw.rounded_rectangle([(sx - 3) * SS, (sy + dy - 0.6) * SS, (sx + 3) * SS, (sy + dy + 0.6) * SS],
                                   radius=0.6 * SS, fill=LABEL)
    return finish(image)


def grip(pressed):
    image = Image.new("RGBA", (SIZE * SS, SIZE * SS), (0, 0, 0, 0))
    draw = ImageDraw.Draw(image)
    shift = GRIP_PRESS if pressed else 0
    draw.polygon(scaled(smooth([(x + shift, y) for x, y in GRIP], 8)), fill=GRIP_ON if pressed else BODY_SHADE)
    return finish(image)


def stick():
    side = 128
    image = Image.new("RGBA", (side * SS, side * SS), (0, 0, 0, 0))
    draw = ImageDraw.Draw(image)
    c = side / 2
    # A light rim keeps the dark cap readable on the black face plate.
    for r, colour in ((58, (118, 118, 124, 255)), (52, (44, 44, 48, 255)), (38, (58, 58, 63, 255))):
        draw.ellipse([(c - r) * SS, (c - r) * SS, (c + r) * SS, (c + r) * SS], fill=colour)
    return image.resize((side, side), Image.Resampling.LANCZOS)


def mirrored(image):
    """Mirror about MIRROR (the two antennas' midpoint) instead of the centre."""
    flipped = image.transpose(Image.Transpose.FLIP_LEFT_RIGHT)
    shift = round(2 * MIRROR - (SIZE - 1))
    out = Image.new("RGBA", image.size, (0, 0, 0, 0))
    out.alpha_composite(flipped, (shift, 0)) if shift >= 0 else out.alpha_composite(flipped.crop((-shift, 0, SIZE, SIZE)))
    return out


# ---- Ringless variants ----
# Head top meets the antenna feet after the runtime lowers them by ANTENNA_DROP.
ANTENNA_DROP = 52
STYLES = {
    "touchplus": dict(body=BODY, shade=BODY_SHADE, plate=PLATE, grip_on=GRIP_ON, button=BUTTON, rim=BUTTON_RIM,
                      housing=[(150, 226), (160, 196), (196, 180), (244, 176), (292, 180), (328, 196), (340, 226),
                               (336, 262), (328, 300), (300, 318), (262, 330), (256, 360), (252, 420), (246, 476),
                               (232, 492), (206, 494), (188, 484), (178, 440), (168, 380), (160, 330), (154, 296),
                               (148, 262)],
                      plate_outline=PLATE_OUTLINE),
    "index": dict(body=(104, 104, 110, 255), shade=(80, 80, 86, 255), plate=(48, 48, 52, 255), grip_on=(58, 58, 63, 255),
                  button=(124, 124, 132, 255), rim=(156, 156, 164, 255),
                  housing=[(176, 214), (190, 186), (226, 174), (262, 176), (292, 192), (300, 222), (296, 262),
                           (286, 300), (268, 326), (258, 360), (252, 420), (246, 476), (232, 492), (206, 494),
                           (188, 484), (178, 440), (170, 380), (166, 330), (168, 280), (172, 246)],
                  plate_outline=[(186, 214), (200, 196), (232, 188), (264, 192), (284, 208), (286, 240),
                                 (278, 280), (262, 312), (240, 336), (218, 340), (198, 326), (188, 290),
                                 (184, 250)]),
    "frame": dict(body=(96, 96, 102, 255), shade=(74, 74, 80, 255), plate=(44, 44, 48, 255), grip_on=(54, 54, 59, 255),
                  button=(120, 120, 128, 255), rim=(152, 152, 160, 255),
                  housing=[(156, 228), (168, 196), (204, 180), (244, 176), (290, 182), (324, 200), (334, 230),
                           (330, 266), (320, 300), (296, 318), (262, 330), (256, 360), (252, 420), (246, 476),
                           (232, 492), (206, 494), (188, 484), (178, 440), (168, 380), (162, 330), (158, 296),
                           (154, 262)],
                  plate_outline=[(170, 230), (186, 206), (244, 198), (300, 204), (318, 222), (318, 262),
                                 (308, 288), (286, 300), (240, 305), (196, 300), (176, 288), (170, 262)]),
}
# The game draws these dark greys darker than the PNG values (the white Touch
# reads true), so the dark controllers use lifted greys to stay readable.
# Index: the knuckle strap on the handle's outer side, and the trackpad under the stick.
STRAP = [(178, 214), (168, 250), (160, 320), (166, 400), (176, 462), (190, 488), (200, 486), (188, 440),
         (180, 380), (176, 320), (180, 250), (188, 220)]
TRACKPAD = (214, 292, 13, 24)
DPAD = (256, 270)  # Steam Frame left: D-pad centre
ABXY = (258, 266)  # Steam Frame right (before mirroring): diamond centre


def face_button(draw, x, y, r, style, letter=None, letters=None):
    circle(draw, x, y, r + 1.5, style["rim"])
    circle(draw, x, y, r, style["button"])
    if letter:
        draw.text((x * SS, y * SS + SS * .6), letter, fill=LABEL, font=letters, anchor="mm")


def ringless(name, side):
    """One ringless body; side is "left" or "right" (drawn as left, then mirrored)."""
    style = STYLES[name]
    image = Image.new("RGBA", (SIZE * SS, SIZE * SS), (0, 0, 0, 0))
    draw = ImageDraw.Draw(image)
    draw.polygon(scaled(smooth(style["housing"])), fill=style["body"])
    # Shade and strap stay inside the housing (the Index handle is narrower).
    detail = Image.new("RGBA", image.size, (0, 0, 0, 0))
    detail_draw = ImageDraw.Draw(detail)
    detail_draw.polygon(scaled(smooth(SHADE, 8)), fill=style["shade"])
    if name == "index":
        detail_draw.polygon(scaled(smooth(STRAP, 8)), fill=(146, 146, 154, 255))
    housing_mask = Image.new("L", image.size, 0)
    ImageDraw.Draw(housing_mask).polygon(scaled(smooth(style["housing"])), fill=255)
    image.paste(detail, mask=Image.composite(detail.getchannel("A"), housing_mask.point(lambda v: 0), housing_mask))
    draw = ImageDraw.Draw(image)
    draw.polygon(scaled(smooth(style["plate_outline"])), fill=style["plate"])
    circle(draw, STICK[0], STICK[1], STICK[2] + 5, (18, 18, 20, 255))
    sx, sy, sr = SMALL_BUTTON
    if name == "index":
        ellipse(draw, TRACKPAD, (72, 72, 78, 255))
        for x, y, _ in FACE_BUTTONS:
            face_button(draw, x, y, 8, style)
        face_button(draw, 214, 326, 4.5, style)  # system button
    elif name == "frame" and side == "left":
        cx, cy = DPAD
        for w, h in ((7, 19), (19, 7)):
            draw.rounded_rectangle([(cx - w) * SS, (cy - h) * SS, (cx + w) * SS, (cy + h) * SS],
                                   radius=3 * SS, fill=style["button"], outline=style["rim"], width=int(1.5 * SS))
        draw.rectangle([(cx - 5.5) * SS, (cy - 5.5) * SS, (cx + 5.5) * SS, (cy + 5.5) * SS], fill=style["button"])
        face_button(draw, sx, sy, 5, style)
    elif name == "frame":
        face_button(draw, sx, sy, 5, style)
    else:
        if side == "left":
            letters = font(15 * SS)
            for x, y, letter in FACE_BUTTONS:
                face_button(draw, x, y, 11, style, letter, letters)
        face_button(draw, sx, sy, 6, style)
        if side == "left":
            for dy in (-2.2, 0, 2.2):
                draw.rounded_rectangle([(sx - 3) * SS, (sy + dy - .6) * SS, (sx + 3) * SS, (sy + dy + .6) * SS],
                                       radius=.6 * SS, fill=LABEL)
    image = finish(image)
    if side == "left":
        return image
    image = mirrored(image)
    # Lettered buttons are drawn after mirroring so the letters read the right way.
    overlay = Image.new("RGBA", (SIZE * SS, SIZE * SS), (0, 0, 0, 0))
    draw = ImageDraw.Draw(overlay)
    if name == "touchplus":
        letters = font(15 * SS)
        for x, y, letter in FACE_BUTTONS:
            face_button(draw, 2 * MIRROR - x, y, 11, style, {"Y": "B", "X": "A"}[letter], letters)
    elif name == "frame":
        letters = font(11 * SS)
        cx, cy = 2 * MIRROR - ABXY[0], ABXY[1]
        for dx, dy, letter in ((0, -15, "Y"), (-15, 0, "X"), (15, 0, "B"), (0, 15, "A")):
            face_button(draw, cx + dx, cy + dy, 8, style, letter, letters)
    image.alpha_composite(finish(overlay))
    return image


def styled_grip(name, pressed):
    style = STYLES[name]
    image = Image.new("RGBA", (SIZE * SS, SIZE * SS), (0, 0, 0, 0))
    draw = ImageDraw.Draw(image)
    shift = GRIP_PRESS if pressed else 0
    draw.polygon(scaled(smooth([(x + shift, y) for x, y in GRIP], 8)),
                 fill=style["grip_on"] if pressed else style["shade"])
    return finish(image)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    body(FACE_BUTTONS, "menu").save(args.output / "touch_left.png")
    # The right controller: mirrored shapes, its own buttons drawn unmirrored.
    right_buttons = [(2 * MIRROR - x, y, {"Y": "B", "X": "A"}[letter]) for x, y, letter in FACE_BUTTONS]
    right = mirrored(body([], "meta"))
    overlay = Image.new("RGBA", (SIZE * SS, SIZE * SS), (0, 0, 0, 0))
    draw = ImageDraw.Draw(overlay)
    letters = font(15 * SS)
    for x, y, letter in right_buttons:
        circle(draw, x, y, 12.5, BUTTON_RIM)
        circle(draw, x, y, 11, BUTTON)
        draw.text((x * SS, y * SS + SS), letter, fill=LABEL, font=letters, anchor="mm")
    right.alpha_composite(finish(overlay))
    right.save(args.output / "touch_right.png")
    grip(False).save(args.output / "grip_l.png")
    grip(True).save(args.output / "grip_l_on.png")
    mirrored(grip(False)).save(args.output / "grip_r.png")
    mirrored(grip(True)).save(args.output / "grip_r_on.png")
    stick().save(args.output / "stick.png")
    for name in STYLES:
        ringless(name, "left").save(args.output / f"{name}_left.png")
        ringless(name, "right").save(args.output / f"{name}_right.png")
        if name != "touchplus":  # Touch Plus grips match the Quest 2 ones
            styled_grip(name, False).save(args.output / f"{name}_grip_l.png")
            styled_grip(name, True).save(args.output / f"{name}_grip_l_on.png")
            mirrored(styled_grip(name, False)).save(args.output / f"{name}_grip_r.png")
            mirrored(styled_grip(name, True)).save(args.output / f"{name}_grip_r_on.png")
    layout = {"stick_left": [STICK[0], STICK[1]], "stick_right": [2 * MIRROR - STICK[0], STICK[1]],
              "sprite": SIZE, "antenna_x": ANTENNA_X, "ringless_antenna_drop": ANTENNA_DROP}
    (args.output / "layout.json").write_text(json.dumps(layout, indent=2) + "\n")


if __name__ == "__main__":
    main()
