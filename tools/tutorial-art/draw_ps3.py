#!/usr/bin/env -S uv run --script
# /// script
# dependencies = ["Pillow"]
# ///
"""Draw the PS3 controller (Sixaxis / DualShock 3) for the tutorial's controller page.

REROLL ships a DualShock 4 picture but none for the PS3 pads. This draws one
from plain shapes (circles, rounded boxes, one curve per grip) in the flat
style of REROLL's controller pictures. Nothing is traced, and no product name is
drawn: the picture serves both PS3 pads, which look the same to the game. The PS
button is left plain; the game adds the logo from the player's own REROLL
picture. The four player lights are off. Proportions were estimated by eye from
photographs (see README.md).

The parts match the DualSense set (TutorialDualSenseArt): the same names, the
same 1800x1100 canvas and 256x256 stick caps, stick centres and antenna foot,
and the same bottom-row-first storage. Loading this folder instead of
csgame/Art/TutorialDualSense/ is enough to show it.

Writes body, l1, l1_on, r1, r1_on, l2, l2_on, r2, r2_on, left_stick and
right_stick (.png), upright copies with --upright.
"""
import argparse
import math
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw, ImageFont

WIDTH, HEIGHT, CAP = 1800, 1100, 256
SS = 3  # supersampling
CENTRE = 900
# Fixed by the runtime: stick cap centres, and the antenna foot, which the
# top edge of the bridge must cover (TutorialDualSenseArt's positions).
STICK_LEFT, STICK_RIGHT = (672.7, 540.6), (1127.6, 540.6)
ANTENNA_FOOT_Y = 116
# Where the runtime puts the logo's middle (TutorialDualSenseArt.PsButtonUp).
PS_BUTTON = (CENTRE, 412)

# About 9.1 canvas pixels per millimetre, as in the DualSense picture.
POD = (450, 317, 238)  # left button pod: centre x, y, radius
BRIDGE_TOP, BRIDGE_BOTTOM = 106, 584
COLLAR, WELL, STICK_CAP = 150, 114, 106
# Left grip, anticlockwise from its outer shoulder. It leaves the pod near
# its widest point at a tangent, so the outline has no notch or bump.
GRIP = [(262, 236), (227, 268), (213, 302), (207, 380), (201, 460), (189, 620), (174, 765), (186, 850), (236, 899), (302, 910),
        (376, 891), (436, 836), (528, 684), (620, 530), (520, 330), (380, 220)]

SHELL = (54, 56, 56, 255)
SHADE = (44, 46, 46, 255)
POD_FILL = (68, 68, 68, 255)
RECESS = (57, 58, 58, 255)
EDGE = (38, 39, 39, 255)
KEY = (78, 78, 78, 255)  # D-pad, SELECT and START
FACE = (99, 99, 99, 255)  # triangle, circle, cross and square
WELL_FILL = (38, 39, 39, 255)
MARK = (104, 104, 104, 255)
LABEL = (122, 122, 122, 255)
LIGHT = (72, 74, 74, 255)  # the player lights, all off
TRIANGLE, CIRCLE = (38, 176, 160, 255), (226, 58, 92, 255)
CROSS, SQUARE = (92, 136, 214, 255), (226, 134, 178, 255)
# Shoulder buttons: front face and the lighter top edge, at rest and pressed.
BUMPER, BUMPER_ON = ((46, 46, 46, 255), (74, 74, 74, 255)), ((112, 112, 112, 255), (140, 140, 140, 255))
TRIGGER, TRIGGER_ON = ((60, 60, 60, 255), (84, 84, 84, 255)), ((120, 120, 120, 255), (148, 148, 148, 255))
PRESS = 7  # pressed shoulder buttons sink towards the shell


def smooth(points, steps=16):
    """Closed Catmull-Rom curve through the points."""
    out = []
    for i in range(len(points)):
        p0, p1, p2, p3 = (points[(i + k - 1) % len(points)] for k in range(4))
        for s in range(steps):
            t = s / steps
            out.append(tuple(0.5 * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t * t
                                    + (3 * b - a - 3 * c + d) * t ** 3) for a, b, c, d in zip(p0, p1, p2, p3)))
    return out


class Canvas:
    """A supersampled image addressed in canvas pixels, y down."""

    def __init__(self, width=WIDTH, height=HEIGHT, mode="RGBA"):
        self.size = (width, height)
        self.image = Image.new(mode, (width * SS, height * SS), 0)
        self.draw = ImageDraw.Draw(self.image)

    def circle(self, x, y, r, fill):
        self.draw.ellipse([(x - r) * SS, (y - r) * SS, (x + r) * SS, (y + r) * SS], fill=fill)

    def ring(self, x, y, r, width, fill):
        self.draw.ellipse([(x - r) * SS, (y - r) * SS, (x + r) * SS, (y + r) * SS], outline=fill, width=round(width * SS))

    def box(self, x, y, w, h, r, fill):
        """Rounded box centred on x, y."""
        self.draw.rounded_rectangle([(x - w / 2) * SS, (y - h / 2) * SS, (x + w / 2) * SS, (y + h / 2) * SS],
                                    radius=r * SS, fill=fill)

    def polygon(self, points, fill):
        self.draw.polygon([(x * SS, y * SS) for x, y in points], fill=fill)

    def soft_polygon(self, points, r, fill):
        """Convex polygon with corners rounded to radius r (points are the corner centres)."""
        edges = list(zip(points, points[1:] + points[:1]))
        turn = math.copysign(1, sum(a[0] * b[1] - b[0] * a[1] for a, b in edges))
        normals = [math.atan2(-turn * (b[0] - a[0]), turn * (b[1] - a[1])) for a, b in edges]
        path = []
        for (x, y), before, after in zip(points, normals[-1:] + normals, normals):
            sweep = turn * ((turn * (after - before)) % math.tau)
            path += [(x + r * math.cos(before + sweep * i / 12), y + r * math.sin(before + sweep * i / 12))
                     for i in range(13)]
        self.polygon(path, fill)

    def line(self, a, b, width, fill):
        self.draw.line([a[0] * SS, a[1] * SS, b[0] * SS, b[1] * SS], fill=fill, width=round(width * SS))
        for x, y in (a, b):
            self.circle(x, y, width / 2, fill)

    def text(self, x, y, text, size, fill):
        self.draw.text((x * SS, y * SS), text, fill=fill, font=font(size * SS), anchor="mm")

    def finish(self):
        image = self.image.resize(self.size, Image.Resampling.LANCZOS)
        # Clear pixels keep the shell colour, so filtering leaves no fringe.
        base = Image.new("RGBA", self.size, SHELL[:3] + (0,))
        base.paste(image, mask=image.getchannel("A").point(lambda a: 255 if a else 0))
        return base


def font(size):
    for name in ("/System/Library/Fonts/Supplemental/Arial Rounded Bold.ttf",
                 "/System/Library/Fonts/Supplemental/Arial Bold.ttf"):
        if Path(name).exists():
            return ImageFont.truetype(name, size)
    return ImageFont.load_default(size)


def flipped(points):
    return [(2 * CENTRE - x, y) for x, y in points]


def grip(canvas, right):
    outline = smooth(GRIP)
    if right:
        outline = flipped(outline)
    canvas.polygon(outline, SHELL)
    # The inner side turns away from the light, as on REROLL's DualShock 4.
    whole, lit = Canvas(mode="L"), Canvas(mode="L")
    whole.polygon(outline, 255)
    shift = 46 if right else -46
    lit.polygon([(x + shift, y - 14) for x, y in outline], 255)
    canvas.image.paste(SHADE, mask=ImageChops.subtract(whole.image, lit.image))


def directions(x, y, near):
    """The four compass directions as functions placing a point (across, outwards)."""
    for dx, dy in ((0, -1), (1, 0), (0, 1), (-1, 0)):
        yield lambda across, out, dx=dx, dy=dy: (x + dx * (near + out) - dy * across, y + dy * (near + out) + dx * across)


def recess(canvas, x, y):
    for grow, fill in ((4, EDGE), (0, RECESS)):
        canvas.box(x, y, 136 + 2 * grow, 392 + 2 * grow, 16 + grow, fill)
        canvas.box(x, y, 392 + 2 * grow, 136 + 2 * grow, 16 + grow, fill)


def dpad(canvas, x, y):
    recess(canvas, x, y)
    for at in directions(x, y, 0):
        # Four separate petals, pointed towards the middle.
        petal = [at(*p) for p in ((0, 40), (34, 68), (34, 113), (-34, 113), (-34, 68))]
        canvas.soft_polygon(petal, 16, EDGE)
        canvas.soft_polygon(petal, 11, KEY)
        canvas.polygon([at(-15, 158), at(15, 158), at(0, 176)], MARK)


def face_buttons(canvas, x, y):
    recess(canvas, x, y)
    top, right, bottom, left = ((x, y - 126), (x + 126, y), (x, y + 126), (x - 126, y))
    for bx, by in (top, right, bottom, left):
        canvas.circle(bx, by, 59, EDGE)
        canvas.circle(bx, by, 54, FACE)
    weight = 7
    # Triangle and square have sharp corners: a filled shape with a smaller one cut out.
    for radius, fill in ((34 + weight, TRIANGLE), (34 - weight, FACE)):
        canvas.polygon([(top[0] + radius * math.sin(a), top[1] + 5 - radius * math.cos(a))
                        for a in (0, math.tau / 3, 2 * math.tau / 3)], fill)
    canvas.ring(*right, 36, weight, CIRCLE)
    for sign in (-1, 1):
        canvas.line((bottom[0] - 25, bottom[1] - 25 * sign), (bottom[0] + 25, bottom[1] + 25 * sign), weight, CROSS)
    for size, fill in ((56 + weight, SQUARE), (56 - weight, FACE)):
        canvas.box(*left, size, size, 0, fill)


def body():
    canvas = Canvas()
    # Bridge between the pods: shaded back edge (USB port, player lights) and underside.
    middle = (BRIDGE_TOP + BRIDGE_BOTTOM) / 2
    canvas.box(CENTRE, middle, 800, BRIDGE_BOTTOM - BRIDGE_TOP, 20, SHADE)
    canvas.box(CENTRE, (BRIDGE_TOP + 34 + BRIDGE_BOTTOM - 26) / 2, 800, BRIDGE_BOTTOM - BRIDGE_TOP - 60, 10, SHELL)
    canvas.box(CENTRE, BRIDGE_TOP + 17, 78, 18, 5, (22, 22, 22, 255))
    for i in range(4):
        canvas.box(660 + 40 * i, BRIDGE_TOP + 17, 22, 12, 4, LIGHT)
    for right in (False, True):
        grip(canvas, right)
        x = 2 * CENTRE - POD[0] if right else POD[0]
        canvas.circle(x, POD[1] + 7, POD[2], EDGE)
        canvas.circle(x, POD[1], POD[2], POD_FILL)
        (face_buttons if right else dpad)(canvas, x, POD[1])
    for x, y in (STICK_LEFT, STICK_RIGHT):
        canvas.circle(x, y + 5, COLLAR + 5, EDGE)  # meets the collar at the top, a crescent below
        canvas.circle(x, y, COLLAR, POD_FILL)
        canvas.circle(x, y, WELL, WELL_FILL)
    # SELECT is a small box, START a small triangle pointing right.
    canvas.box(764, 318, 82, 50, 10, EDGE)
    canvas.box(764, 318, 72, 40, 6, KEY)
    start = [(1004, 300), (1004, 336), (1074, 318)]
    canvas.soft_polygon(start, 11, EDGE)
    canvas.soft_polygon(start, 6, KEY)
    canvas.text(764, 262, "SELECT", 30, LABEL)
    canvas.text(1036, 262, "START", 30, LABEL)
    canvas.circle(*PS_BUTTON, 52, EDGE)
    canvas.circle(*PS_BUTTON, 46, (30, 30, 30, 255))
    return canvas.finish()


def shoulder(outline, tones, pressed, right):
    """A shoulder button: lighter top edge over the front face, ending at the pod."""
    canvas = Canvas()
    points = smooth(outline)
    if right:
        points = flipped(points)
    drop = PRESS if pressed else 0
    canvas.polygon([(x, y + drop) for x, y in points], tones[1])
    face = Canvas(mode="L")
    face.polygon([(x, y + drop + 11) for x, y in points], 255)
    whole = Canvas(mode="L")
    whole.polygon([(x, y + drop) for x, y in points], 255)
    canvas.image.paste(tones[0], mask=ImageChops.multiply(face.image, whole.image))
    # Cut along the pod, so L1/R1 look right in front of the body or behind it.
    pod = Canvas(mode="L")
    pod.circle(2 * CENTRE - POD[0] if right else POD[0], POD[1], POD[2] - 1, 255)
    canvas.image.paste((0, 0, 0, 0), mask=pod.image)
    return canvas.finish()


# Straight sides down into the pod.
L1 = [(330, 200), (330, 140), (332, 84), (346, 50), (384, 35), (450, 31),
      (516, 35), (554, 50), (568, 84), (570, 140), (570, 200)]
L2 = [(362, 120), (362, 70), (364, 34), (380, 12), (412, 6), (450, 4),
      (488, 6), (520, 12), (536, 34), (538, 70), (538, 120)]


def stick():
    """Convex cap: a wide lit dome over a dark skirt, brightest above the middle."""
    canvas = Canvas(CAP, CAP)
    c = CAP / 2
    canvas.circle(c, c, STICK_CAP, (62, 62, 62, 255))
    canvas.circle(c, c - 3, STICK_CAP - 14, (78, 78, 78, 255))
    canvas.circle(c, c - 14, STICK_CAP - 44, (88, 88, 88, 255))
    return canvas.finish()


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("output", type=Path)
    parser.add_argument("--upright", type=Path, help="also write the parts the right way up here, for viewing")
    args = parser.parse_args()
    parts = {"body": body(), "left_stick": stick(), "right_stick": stick()}
    for side, right in (("l", False), ("r", True)):
        for suffix, pressed in (("", False), ("_on", True)):
            parts[f"{side}1{suffix}"] = shoulder(L1, BUMPER_ON if pressed else BUMPER, pressed, right)
            parts[f"{side}2{suffix}"] = shoulder(L2, TRIGGER_ON if pressed else TRIGGER, pressed, right)
    assert BRIDGE_TOP < ANTENNA_FOOT_Y
    for folder, flip in ((args.output, True), (args.upright, False)):
        if folder is None:
            continue
        folder.mkdir(parents=True, exist_ok=True)
        for name, image in parts.items():
            image = image.transpose(Image.Transpose.FLIP_TOP_BOTTOM) if flip else image
            image.save(folder / f"{name}.png", optimize=True)


if __name__ == "__main__":
    main()
