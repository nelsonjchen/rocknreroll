#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.11"
# dependencies = ["Pillow"]
# ///
"""Compare two actual 1280x720 tutorial captures and the supplied photo.

The captures remain at identical scale. The lower row retains their native
pixel scale and normalizes the reference photograph to the same controller
width, so perspective differences in the photograph remain visible.
"""

import argparse
from pathlib import Path
from PIL import Image, ImageChops, ImageDraw

parser = argparse.ArgumentParser()
parser.add_argument("ds4", type=Path)
parser.add_argument("dualsense", type=Path)
parser.add_argument("photo", type=Path)
parser.add_argument("output", type=Path)
args = parser.parse_args()
ds4 = Image.open(args.ds4).convert("RGB")
ds5 = Image.open(args.dualsense).convert("RGB")
if ds4.size != (1280, 720) or ds5.size != ds4.size:
    raise ValueError("Expected matching native 1280x720 captures")
photo = Image.open(args.photo).convert("RGB")
difference = ImageChops.difference(photo, Image.new("RGB", photo.size, "white"))
mask = difference.convert("L").point(lambda value: 255 if value > 35 else 0)
bounds = mask.getbbox()
if bounds is None:
    raise ValueError("Photo has no visible controller")
photo = photo.crop(bounds)
photo = photo.resize(
    (394, round(photo.height * 394 / photo.width)), Image.Resampling.LANCZOS
)
canvas = Image.new("RGB", (1320, 750), (245, 245, 245))
draw = ImageDraw.Draw(canvas)
draw.text((12, 5), "DS4 - native tutorial page", fill="black")
draw.text(
    (668, 5), "DualSense - native tutorial page, forced virtual pad", fill="black"
)
canvas.paste(ds4.resize((640, 360), Image.Resampling.LANCZOS), (10, 25))
canvas.paste(ds5.resize((640, 360), Image.Resampling.LANCZOS), (670, 25))
draw.text((12, 390), "DS4 - native pixels", fill="black")
draw.text((452, 390), "DualSense - native pixels", fill="black")
draw.text((892, 390), "Reference photo - normalized controller width", fill="black")
canvas.paste(ds4.crop((420, 385, 860, 720)), (0, 410))
canvas.paste(ds5.crop((420, 385, 860, 720)), (440, 410))
canvas.paste(photo, (903, 410))
args.output.parent.mkdir(parents=True, exist_ok=True)
canvas.save(args.output)
