#!/usr/bin/env python3
# /// script
# dependencies = ["pillow"]
# ///
"""Draw the installer's two pictures from the app icon: uv run tools/windows/wizard_pictures.py"""
from pathlib import Path

from PIL import Image, ImageDraw

HERE = Path(__file__).resolve().parent
icon = Image.open(HERE.parents[1] / "csgame/Art/Icon/icon-1024.png").convert("RGBA")
pink = icon.getpixel((512, 30))
# Inno Setup's sizes on a 250% screen: 534 x 1022 for the tall picture, 159 square for the small one.
tall = Image.new("RGBA", (534, 1022), pink)
# The tall picture is pink all over: leave out the edge of the icon's own pink tile.
inside = Image.new("L", icon.size, 0)
ImageDraw.Draw(inside).ellipse((-90, -90, 1114, 1114), fill=255)
inside.paste(0, (0, 0, 1024, 8)); inside.paste(0, (0, 1016, 1024, 1024))
inside.paste(0, (0, 0, 8, 1024)); inside.paste(0, (1016, 0, 1024, 1024))
record = Image.composite(icon, Image.new("RGBA", icon.size, pink), inside)
tall.alpha_composite(record.resize((500, 500), Image.LANCZOS), (17, 261))
tall.convert("RGB").save(HERE / "wizard.png", optimize=True)
icon.resize((159, 159), Image.LANCZOS).save(HERE / "wizard-small.png", optimize=True)
