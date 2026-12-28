"""Measured top-view control dimensions; reference images stay local.

Coordinates use Sony's 960x640 DualSense Edge drawing (shell width 870).
Edge-only Fn controls are excluded. The microphone marks absent from that
image use a standard DualSense diagram, normalized to this width.
"""

CANVAS = (1800, 1100)
REFERENCE_BODY = (45, 31, 915, 609)
# Same millimetres per pixel as the native DS4: 394 px / 162 mm.
BODY_WIDTH = 394 * 160 / 162 / (0.4 * 2 / 3)
SCALE = BODY_WIDTH / 870
LEFT = (CANVAS[0] - BODY_WIDTH) / 2
TOP = 66.0
FEATURES = {
    "touchpad": (308, 46, 343, 184),
    "light_bar": (329, 200, 302, 39),
    "dpad": (145, 126, 143, 143),
    "dpad_up": (191, 126, 51, 62),
    "dpad_left": (145, 172, 62, 51),
    "dpad_right": (226, 172, 62, 51),
    "dpad_down": (191, 207, 51, 62),
    "triangle_cap": (715, 106, 58, 58),
    "square_cap": (653, 168, 58, 59),
    "circle_cap": (778, 169, 58, 58),
    "cross_cap": (715, 231, 59, 58),
    "left_ring": (279, 249, 132, 130),
    "right_ring": (550, 249, 130, 130),
    "left_cap": (293, 263, 103, 102),
    "right_cap": (564, 263, 103, 102),
    "grille": (445, 246, 71, 24),
    "ps_logo": (452, 287, 55, 42),
    "mute_pill": (459, 354, 43, 10),
    "mic_off": (474, 375, 10, 11),
    "mic_hole": (471, 395, 17, 5),
    "create_pill": (270, 85, 25, 39),
    "options_pill": (666, 85, 25, 39),
    "create_mark": (271, 75 - 16 * 33 / 52 / 2, 16, 16 * 33 / 52),
    "options_mark": (673, 75 - 13 * 34 / 42 / 2, 13, 13 * 34 / 42),
}


def point(x, y):
    return LEFT + (x - REFERENCE_BODY[0]) * SCALE, TOP + (y - REFERENCE_BODY[1]) * SCALE


def box(name):
    x, y, w, h = FEATURES[name]
    px, py = point(x, y)
    return px, py, w * SCALE, h * SCALE
