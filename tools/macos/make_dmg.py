# /// script
# requires-python = ">=3.11"
# dependencies = ["dmgbuild==2.0.0"]
# ///
"""Make the release disk image: the app beside an Applications link, on
tools/macos/dmg-background.png (its @2x twin is picked up for Retina), with
the app icon as the volume icon. dmgbuild writes the Finder layout straight
into the image's .DS_Store, so no Finder window opens while it runs.

  uv run tools/macos/make_dmg.py APP OUT.dmg

macos_export.py --notarize calls this, then signs, notarizes and staples the
image. The window size and icon centres match tools/macos/dmg_background.py.
"""
import sys
from pathlib import Path

import dmgbuild

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
# The art is laid out in 640x420 points of content. WindowBounds is the whole
# window, title bar included, and macOS 26+ Finder draws a tall title bar
# with a path field even with the toolbar off (68 pt, against about 28 pt
# before), so the window is 68 pt taller than the art's layout. The
# background art is drawn 488 pt tall, so older Finders show pink, not
# white, under the layout.
WINDOW = (640, 420 + 68)
APP_AT = (170, 205)
APPLICATIONS_AT = (470, 205)


def main():
    app, out = Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve()
    if out.exists():
        out.unlink()
    settings = {
        "files": [str(app)],
        "symlinks": {"Applications": "/Applications"},
        "icon": str(ROOT / "csgame/Art/Icon/AppIcon.icns"),
        "background": str(HERE / "dmg-background.png"),
        "icon_locations": {app.name: APP_AT, "Applications": APPLICATIONS_AT},
        "window_rect": ((200, 160), WINDOW),
        "default_view": "icon-view",
        "show_status_bar": False,
        "show_tab_view": False,
        "show_toolbar": False,
        "show_pathbar": False,
        "show_sidebar": False,
        "show_icon_preview": False,
        "icon_size": 128,
        "text_size": 13,
        "arrange_by": None,
        "format": "ULFO",
    }
    dmgbuild.build_dmg(str(out), "Rock and Reroll", settings=settings)
    print(f"wrote {out}")


if __name__ == "__main__":
    main()
