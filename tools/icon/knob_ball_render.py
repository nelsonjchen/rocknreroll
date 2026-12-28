# /// script
# requires-python = ">=3.11"
# dependencies = ["numpy", "pillow"]
# ///
"""Rock and Reroll app icon: a knobbed ball rendered from a signed-distance
shape, so the knobs grow out of the ball instead of sitting on it.

The shape is a sphere and 12 rounded stub cylinders (on icosahedron
vertices), merged with a smooth minimum. It is ray-marched with an
orthographic camera and cel-shaded in flat tones from the setup palette;
knob faces carry rings in the six stripe colours, and one navy outline goes
around the whole silhouette.

  uv run tools/icon/knob_ball_render.py --out csgame/Art/Icon

icon-1024.png and icon-small-64.png are the full-bleed tile (the project and
window icon); AppIcon.icns puts it on Apple's macOS grid (macos_icon).
"""
import argparse
import io
import math
import os
import struct

import numpy as np
from PIL import Image

NAVY = (13, 18, 48)
INK = (238, 240, 255)
PINK = (255, 95, 162)
SHADOW = (92, 84, 190)  # cool violet that shadows mix toward
STRIPE = [(46, 124, 246), (255, 212, 0), (239, 58, 58), (255, 157, 28), (36, 178, 75), (138, 63, 209)]


def icosahedron():
    t = (1 + math.sqrt(5)) / 2
    raw = np.array([(-1, t, 0), (1, t, 0), (-1, -t, 0), (1, -t, 0), (0, -1, t), (0, 1, t),
                    (0, -1, -t), (0, 1, -t), (t, 0, -1), (t, 0, 1), (-t, 0, -1), (-t, 0, 1)], float)
    return raw / np.linalg.norm(raw, axis=1, keepdims=True)


def rotation(ax, ay):
    cx, sx, cy, sy = math.cos(ax), math.sin(ax), math.cos(ay), math.sin(ay)
    rx = np.array([[1, 0, 0], [0, cx, -sx], [0, sx, cx]])
    ry = np.array([[cy, 0, sy], [0, 1, 0], [-sy, 0, cy]])
    return ry @ rx


def smin(a, b, k):
    h = np.clip(0.5 + 0.5 * (b - a) / k, 0, 1)
    return b * (1 - h) + a * h - k * h * (1 - h)


class Shape:
    """Ball of radius 1 with dome knobs: spheres of radius `dome` sunk into the
    ball so their tops stand `height` above it, blended in by `blend`."""
    def __init__(self, axes, height=0.2, dome=0.34, blend=0.2):
        self.axes, self.height, self.dome, self.blend = axes, height, dome, blend
        self.top = 1 + height

    def knob(self, p, a):
        centre = (self.top - self.dome) * a
        return np.linalg.norm(p - centre, axis=1) - self.dome

    def distance(self, p):
        d = np.linalg.norm(p, axis=1) - 1.0
        for a in self.axes:
            d = smin(d, self.knob(p, a), self.blend)
        return d

    def normal(self, p):
        e = 1e-3
        n = np.stack([self.distance(p + o) - self.distance(p - o) for o in np.eye(3) * e], axis=1)
        return n / np.linalg.norm(n, axis=1, keepdims=True)


def render(size, body=PINK, tilt=(0.35, -0.4), rings=True, scale=1.4, height=0.2, dome=0.34, blend=0.2, ring_cover=0.95):
    shape = Shape(icosahedron() @ rotation(*tilt).T, height, dome, blend)
    # Orthographic rays looking down -z.
    xs = (np.arange(size) + 0.5) / size * 2 - 1
    gx, gy = np.meshgrid(xs * scale, -xs * scale)
    origin = np.stack([gx.ravel(), gy.ravel(), np.full(size * size, 3.0)], axis=1)
    t = np.zeros(size * size)
    hit = np.zeros(size * size, bool)
    live = np.ones(size * size, bool)
    nearest = np.full(size * size, np.inf)
    for _ in range(90):
        idx = np.nonzero(live)[0]
        if idx.size == 0:
            break
        p = origin[idx] - np.array([0, 0, 1.0]) * t[idx, None]
        d = shape.distance(p)
        nearest[idx] = np.minimum(nearest[idx], d)
        done = d < 1e-3
        hit[idx[done]] = True
        t[idx] += d
        live[idx[done | (t[idx] > 6)]] = False

    image = np.zeros((size * size, 3))
    alpha = np.zeros(size * size)
    # Outline: rays that came close to the surface without hitting it.
    outline_width = 0.035 * scale
    edge = (~hit) & (nearest < outline_width)
    image[edge] = NAVY
    alpha[edge] = 1

    idx = np.nonzero(hit)[0]
    p = origin[idx] - np.array([0, 0, 1.0]) * t[idx, None]
    n = shape.normal(p)
    light = np.array([-0.5, 0.65, 0.6]); light /= np.linalg.norm(light)
    lambert = np.clip(n @ light, 0, 1)
    level = np.where(lambert > 0.55, 0, np.where(lambert > 0.2, 1, 2))
    # Body shadows are cool tints of the body, not grey; rings stay saturated.
    shadow = np.array(SHADOW, float)
    body_tones = np.array([body, np.array(body) * 0.7 + shadow * 0.3, np.array(body) * 0.45 + shadow * 0.55], float)
    ring_tones = np.array([1.0, 0.93, 0.84])
    colour = body_tones[level]
    is_ring = np.zeros(idx.size, bool)
    if rings:
        # Knob faces: points far out along a knob axis.
        # Rings around each dome's top, by angle from its axis.
        unit = p / np.linalg.norm(p, axis=1, keepdims=True)
        cosines = unit @ shape.axes.T
        k = np.argmax(cosines, axis=1)
        angle = np.arccos(np.clip(cosines[np.arange(idx.size), k], -1, 1))
        on_face = np.ones(idx.size, bool)
        radial = angle
        ring_r = shape.dome * ring_cover  # radians covered by the rings
        for j, (lo, hi) in enumerate([(0.62, 1.0), (0.3, 0.62), (0.0, 0.3)]):
            sel = on_face & (radial >= lo * ring_r) & (radial < hi * ring_r)
            if j < 2:
                c = np.array([STRIPE[(kk + j) % 6] for kk in k[sel]], float) if sel.any() else None
            else:
                c = np.array(INK, float)
            if sel.any():
                colour[sel] = c * ring_tones[level[sel], None]
                is_ring |= sel
    image[idx] = colour
    alpha[idx] = 1
    return image.reshape(size, size, 3), alpha.reshape(size, size)


BALL = dict(body=INK, height=0.2, dome=0.34, blend=0.2)
RECORD = (30, 30, 44)
GROOVE = (104, 110, 168)  # lavender grooves, visible against the black
RIM = (150, 156, 230)
SHINE = (190, 196, 255)


def ball_image(size):
    """The knob ball alone, supersampled, as an RGBA image `size` wide."""
    rgb, a = render(size * 2, **BALL)
    ball = Image.fromarray(np.dstack([rgb, a * 255]).clip(0, 255).astype(np.uint8), "RGBA")
    return ball.resize((size, size), Image.LANCZOS)


def icon(size, small=False):
    """The app icon: the knob ball on a black record with a tonearm, on the
    setup's pink rounded square. `small` is the 16/32 pt art: the ball nearly fills the
    disc, which shows as a ring, and there are no grooves, shine or arm."""
    from PIL import ImageDraw
    work = size * 4  # draw large, then reduce, for clean edges
    tile = Image.new("RGBA", (work, work), (0, 0, 0, 0))
    mask = Image.new("L", (work, work), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, work - 1, work - 1], radius=int(work * 0.22), fill=255)
    canvas = Image.new("RGBA", (work, work), PINK + (255,))
    draw = ImageDraw.Draw(canvas)
    c = work // 2
    record = int(work * (0.46 if small else 0.45))
    draw.ellipse([c - record, c - record, c + record, c + record], fill=RECORD + (255,))
    if not small:
        # Fewer, thicker grooves than a real record, so they survive at 128 px.
        for r in range(record - work // 30, int(record * 0.52), -work // 30):
            draw.ellipse([c - r, c - r, c + r, c + r], outline=GROOVE + (255,), width=max(1, work // 80))
        for a0, a1, inset in [(200, 245, work // 21), (20, 65, work // 13)]:
            draw.arc([c - record + inset, c - record + inset, c + record - inset, c + record - inset],
                     a0, a1, fill=SHINE + (255,), width=max(2, work // 57))
    # The rim, at every size: it keeps the disc's edge clear against the pink.
    draw.ellipse([c - record, c - record, c + record, c + record], outline=RIM + (255,), width=max(2, work // 70))
    ball_size = int(work * (0.74 if small else 0.52))
    canvas.alpha_composite(ball_image(ball_size), ((work - ball_size) // 2, (work - ball_size) // 2))
    if not small:
        canvas.alpha_composite(tonearm(work))
    tile.paste(canvas, (0, 0), mask)
    return tile.resize((size, size), Image.LANCZOS)


def tonearm(work):
    """A turntable tonearm on a `work`-wide transparent layer: the pivot base
    in the pink corner (top right, clear of the record and the tile's rounded
    edge), the arm down the right side, the headshell on the outer grooves,
    clear of the ball. Positions are in 1024ths of the tile."""
    from PIL import ImageDraw
    k = work / 1024
    layer = Image.new("RGBA", (work, work), (0, 0, 0, 0))
    draw = ImageDraw.Draw(layer)
    def at(x, y): return (x * k, y * k)
    pivot, elbow, needle = (896, 128), (900, 470), (842, 640)
    for colour, width, off in [((0, 0, 0, 70), 46, 10), (NAVY + (255,), 46, 0), (INK + (255,), 26, 0)]:
        draw.line([at(x + off, y + off) for x, y in (pivot, elbow, needle)], fill=colour, width=round(width * k), joint="curve")
    turn = math.atan2(needle[1] - elbow[1], needle[0] - elbow[0])
    def shell(x0, y0, x1, y1):
        return [at(needle[0] + x * math.cos(turn) - y * math.sin(turn), needle[1] + x * math.sin(turn) + y * math.cos(turn))
                for x, y in ((x0, y0), (x1, y0), (x1, y1), (x0, y1))]
    draw.polygon(shell(-30, -30, 40, 30), fill=NAVY + (255,))
    draw.polygon(shell(-20, -18, 30, 18), fill=PINK + (255,))
    # The base: centre 543 from the tile's centre, so radius 60 clears the
    # record (461) and the rounded corner (631 along the diagonal).
    for r, colour in [(60, NAVY), (50, RIM), (26, NAVY), (18, INK)]:
        draw.ellipse([*at(pivot[0] - r, pivot[1] - r), *at(pivot[0] + r, pivot[1] + r)], fill=colour + (255,))
    return layer


def macos_icon(tile):
    """`tile` (a full-bleed icon) on Apple's macOS grid, on a canvas of the
    same size: the tile is 824/1024 of the canvas, centred, over the
    template's drop shadow (black at 30%, 10/1024 blur, 12/1024 down), so it
    matches other apps in the Dock and Finder. Scale the result for each size."""
    from PIL import ImageFilter
    size = tile.width
    inner = round(size * 824 / 1024)
    at = (size - inner) // 2
    small = tile.resize((inner, inner), Image.LANCZOS)
    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    canvas.paste(Image.new("RGBA", (inner, inner), (0, 0, 0, 77)), (at, at + round(size * 12 / 1024)), small.getchannel("A"))
    canvas = canvas.filter(ImageFilter.GaussianBlur(size * 10 / 1024))
    canvas.alpha_composite(small, (at, at))
    return canvas


# macOS .iconset entries: (file name, pixels, small art). The 16 and 32 pt
# entries use the small art at 1x; 32 pt at 2x (64 px) holds the full art.
ICONSET = [("icon_16x16.png", 16, True), ("icon_16x16@2x.png", 32, True),
           ("icon_32x32.png", 32, True), ("icon_32x32@2x.png", 64, False),
           ("icon_128x128.png", 128, False), ("icon_128x128@2x.png", 256, False),
           ("icon_256x256.png", 256, False), ("icon_256x256@2x.png", 512, False),
           ("icon_512x512.png", 512, False), ("icon_512x512@2x.png", 1024, False)]


def windows_ico(path):
    """Write the Windows shell icon from the same art as AppIcon.icns.

    PNG payloads in an ICO are supported by the Windows versions Godot exports
    for.  Constructing the small container ourselves keeps this reproducible:
    Pillow's ICO writer resizes one input image, but the 16, 24 and 32 px
    variants deliberately use the simplified small artwork.
    """
    entries = []
    for pixels in (16, 24, 32, 48, 64, 128, 256):
        image = icon(pixels, small=pixels <= 32)
        encoded = io.BytesIO()
        image.save(encoded, format="PNG")
        entries.append((pixels, encoded.getvalue()))
    header_size = 6 + len(entries) * 16
    offset = header_size
    directory = []
    payload = []
    for pixels, image in entries:
        # ICO stores 256 as zero. planes/bit count are advisory for PNG entries.
        side = 0 if pixels == 256 else pixels
        directory.append(struct.pack("<BBBBHHII", side, side, 0, 0, 1, 32, len(image), offset))
        payload.append(image)
        offset += len(image)
    with open(path, "wb") as f:
        f.write(struct.pack("<HHH", 0, 1, len(entries)))
        f.writelines(directory)
        f.writelines(payload)


if __name__ == "__main__":
    import subprocess
    import tempfile
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--out", required=True, help="folder for icon-1024.png, icon-small-64.png, AppIcon.icns and RockAndReroll.ico")
    parser.add_argument("--windows-only", action="store_true", help="write only RockAndReroll.ico (does not require macOS iconutil)")
    args = parser.parse_args()
    os.makedirs(args.out, exist_ok=True)
    # Each art is rendered once and scaled down for every icon size.
    windows_ico(os.path.join(args.out, "RockAndReroll.ico"))
    if args.windows_only:
        print("wrote", args.out)
        raise SystemExit(0)
    full, small_art = icon(1024), icon(64, small=True)
    full.save(os.path.join(args.out, "icon-1024.png"))
    small_art.save(os.path.join(args.out, "icon-small-64.png"))
    grid = {False: macos_icon(full), True: macos_icon(small_art.resize((256, 256), Image.LANCZOS))}
    with tempfile.TemporaryDirectory() as scratch:
        iconset = os.path.join(scratch, "AppIcon.iconset")
        os.makedirs(iconset)
        for name, pixels, small in ICONSET:
            grid[small].resize((pixels, pixels), Image.LANCZOS).save(os.path.join(iconset, name))
        subprocess.run(["iconutil", "-c", "icns", iconset, "-o", os.path.join(args.out, "AppIcon.icns")], check=True)
    print("wrote", args.out)
