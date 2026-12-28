"""Draws csgame/Art/Splash/splash.png, the picture while the engine starts: our icon, and Godot's own logo under it, on black.

uv run --with pillow python tools/splash/make_splash.py

godot-logo.svg is logo_large_color_dark.svg from https://godotengine.org/press, unchanged; godot-logo.png is the same at 1200 pixels.
Credit and terms: csgame/Art/Splash/ATTRIBUTION.md.
"""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

here = Path(__file__).resolve().parent
root = here.parent.parent
icon = Image.open(root / 'csgame/Art/Icon/icon-1024.png').convert('RGBA').resize((240, 240), Image.LANCZOS)
logo = Image.open(here / 'godot-logo.png')
logo = logo.crop(logo.getbbox())
logo = logo.resize((600, round(logo.height * 600 / logo.width)), Image.LANCZOS)
font = ImageFont.truetype(str(root / 'tools/macos/fonts/Nunito-wght.ttf'), 46)
font.set_variation_by_axes([600])
splash = Image.new('RGB', (1920, 1080))
splash.paste(icon, (840, 230), icon)
ImageDraw.Draw(splash).text((960, 585), 'Powered by', font=font, fill=(160, 160, 170), anchor='mm')
splash.paste(logo, (660, 645), logo)
splash.save(root / 'csgame/Art/Splash/splash.png', optimize=True)
