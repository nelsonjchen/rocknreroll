# DualSense tutorial art

The game shows these images while a DualSense is the pad in use. They are
rendered from a 3D model, "PS5 Controller" by Taohid Animation (CC BY 4.0), which
this project modified: its proportions were traced and measured from reference
drawings and a photograph. The shipped PNGs are in `csgame/Art/TutorialDualSense/`,
under CC BY 4.0 too, with their attribution. The model, SVGs and working renders
are not in the repository; copy a regenerated `assets` folder's PNGs (not
`antenna.png`) into `csgame/Art/TutorialDualSense/` to update the shipped art.
The white DualSense colors and control proportions follow this
[Wikimedia reference photograph](https://commons.wikimedia.org/wiki/File:Playstation_DualSense_Controller.png).
The model is **PS5 Controller** by Taohid Animation, [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/),
[original](https://sketchfab.com/3d-models/ps5-controller-b7bb9c5102a04cb0b1966c6d02bad7d6).
The model used here is the [adapted GLB](https://github.com/SafaElmali/dualsense-studio/blob/main/controller/dualsense.glb)
with [attribution and modification details](https://github.com/SafaElmali/dualsense-studio/blob/main/controller/ATTRIBUTION.md).
Its SHA-256 is `e55e172f3a6704769818954970fda2d29038a31f85ba7358a36d0549df4f9d30`.

Install the Blender Foundation's Freestyle SVG Exporter separately, or download
its [source at revision 1823b714](https://github.com/blender/blender-addons/blob/1823b714a34d80bd798fef935133654d83c2d341/render_freestyle_svg.py)
into ignored storage. Its SHA-256 is
`c922cb3f92c35a7b4087bea68bf52a045a38b8c9577f9db8343ffa586030dc33`.
The exporter is GPL-2.0-or-later and is not bundled here.

From the repository root, with Blender 5.1, and the model and exporter in a
working folder `$WORK` of your choice:

```sh
/Applications/Blender.app/Contents/MacOS/Blender -b --factory-startup -P tools/tutorial-art/render_dualsense.py -- "$WORK/dualsense.glb" "$WORK/render_freestyle_svg.py" "$WORK/rendered"
DYLD_FALLBACK_LIBRARY_PATH=/opt/homebrew/lib uv run tools/tutorial-art/assemble_dualsense.py $WORK/rendered $WORK/assets
```

The second command needs Cairo; its library path may differ on other machines.
It also reads `local/reroll/katamari_Data/sharedassets5.assets` to extract
the original PS4 tutorial antenna locally for comparisons. Use `--retail-data`
to select a different retail data directory. The original antenna PNG remains
local; the game cuts the same pixels from its loaded PS4 picture at runtime.
`correct_dualsense.py` modifies the model before rendering. It fits the separate
face caps, D-pad petals, movable stick caps, touchpad and pills to measured
top-view bounds in `dualsense_layout.py`; reconstructs closed flat front panels
as quad strips from the model's projected contours; rounds the lower grips
and their white/black seams; and adds concentric
skirts, a solid PS mark, speaker holes, a light-bar strip and a microphone port.
The corrected `dualsense-corrected.glb` remains in the render directory. These
are modifications of Taohid Animation's model made for this port.

The source dimensions follow Sony's accessories line art. Its
standard DualSense drawing supplies the shell proportions, and its larger
Edge drawing supplies shared control bounds (excluding Fn/back controls).
Sony's separate icon images supply glyph contours and stroke ratios, retaining
the physical glyph width of about 55% of a cap. For example, the triangle's
outer/inner bounds are 50×41 / 28×23, the square frame is 38/28, and the circle
ring is 46/34. Create uses three rays at 0/±30° and Options uses three 6-pixel
bars in a 42×34 silhouette. A separate DualSense diagram supplies the placement
of marks absent from the Sony top view. Those reference images are neither
loaded by generation nor bundled.
Only printed face glyphs, D-pad arrows, Create/Options marks and the mic-off
symbol are added in 2D. All control surfaces and their outlines are rendered
from Blender geometry. There are no raster patches over vacant sockets.
`KATAMARI_TUTORIAL_ART` can point the port to an alternate generated asset
folder. If any required image is missing the original controller remains. The native target width is 389.14 pixels against a
394-pixel DS4, preserving the 160:162 mm width ratio. The translucent face
caps are about 97 pixels across on a 173-pixel movable stick cap, inside a
221-pixel skirt in the 1800-pixel source canvas. The runtime aligns the
shoulder tops with the original pad, places the antenna over the touchpad,
and keeps the light anchor on its ball. Switching back restores PS4 positions.

For the virtual-pad harness only, `KATAMARI_TEST_DUALSENSE=1` forces the
DualSense picture. This does not test
physical controller discovery.

To compare two native 1280×720 page-1 captures against the local photo at the
same controller width, run:

```sh
uv run tools/tutorial-art/compare_tutorial.py DS4.png DUALSENSE.png $WORK/reference/dualsense-wikimedia.png $WORK/comparison.png
```

For a native PS4/DualSense/Sony comparison and full-source silhouette overlays:

```sh
uv run tools/tutorial-art/compare_reference.py $WORK/assets $WORK/reference/sony DUALSENSE.png DS4.png $WORK/comparison-final --diagram $WORK/reference/dualsense-diagram-user.png
```

Native crops retain their original pixel scale. The primary comparison uses
the standard DualSense; a separate panel shows the Edge drawing. Full-source
inspection panels are labelled separately, including glyph-only contours at
equal width. Add `--uncropped DEBUG.png` for a diagnostic capture that moves
the whole pad up 180 UI units and reinitializes its stick anchors; this shows
the complete grip tips at the same scale. The original page stays untouched.
All overlays use a common body width and top edge. Comparisons and the source
reference files remain local.

# PS3 controller tutorial art

REROLL ships a DualShock 4 picture but none for the PS3 pads. `draw_ps3.py`
draws one in the flat style of REROLL's controller pictures, for both the
Sixaxis and the DualShock 3: they have the same shape, and the game cannot tell
them apart. So no product name is drawn. The four player lights are drawn off.

The PS button is drawn plain. The game puts REROLL's own logo on it at runtime
(`TutorialDualSenseArt.CutLogo`): the 34x28 pixels at (486, 359) of the player's
PS4 picture, with the button behind the logo turned into transparency, at the
size REROLL draws them. No REROLL pixels are in this repository. If that picture
is not the expected 1024x626, the button stays plain and there is no antenna.

The parts in `csgame/Art/TutorialPS3/` have the DualSense set's names, canvas
(1800x1100, 256x256 stick caps), stick centres and bottom-row-first storage, so
`TutorialDualSenseArt` shows both sets with the same positions. The bridge covers
the foot of REROLL's antenna. L1/R1 are cut along the button pods, so they look
right in front of the body or behind it. L1-R2 are lower than on the real pad, to
fit the canvas. Page 2's L1/R1 arrows end on the top edge of L1/R1
(`Look.ArrowTip`, a row of the canvas).

Proportions were estimated by eye from two photographs on Wikimedia Commons;
nothing is traced:
[DualShock 3 (8092015935).jpg](https://commons.wikimedia.org/wiki/File:DualShock_3_(8092015935).jpg) and
[PlayStation 3 DualShock 3 Controller (53279128907).jpg](https://commons.wikimedia.org/wiki/File:PlayStation_3_DualShock_3_Controller_(53279128907).jpg).

```sh
uv run tools/tutorial-art/draw_ps3.py csgame/Art/TutorialPS3 --upright $WORK/ps3-upright
```

The game shows it while a PS3 pad is the one in use. A harness gets one with
`ReInput.ConnectTestJoystick(pad, "PS3 Controller", "03007a2e4c0500006802000000016800")`.
Selection, live switching and the logo are checked headless by
`csgame/Host/tutorial_pad_art_contract.tscn`.

# Meta Quest Touch tutorial art

When the Touch controllers are the pad in use, the tutorial's controller page
shows a drawn Quest 2 Touch pair in REROLL's Joy-Con pair slot ("Switch"),
which PC REROLL ships but never shows. That slot already holds two separate
controllers, each with its own antenna and light, with sticks that move on
their own (`Host/TutorialQuestArt.cs`).

`draw_quest_touch.py` draws the shipped PNGs in `csgame/Art/TutorialQuestTouch/`
from plain shapes (ellipses, rounded handles, circles) in the flat style of
REROLL's controller pictures:

- each body, on the Joy-Con sprites' 512-pixel grid;
- the grips, unpressed and pressed;
- the thumbstick cap.

The proportions were estimated by eye from a photograph,
[Budget Oculus Touch Controller Picture.jpg](https://commons.wikimedia.org/wiki/File:Budget_Oculus_Touch_Controller_Picture.jpg)
on Wikimedia Commons. Nothing is traced, and no logo is drawn: Meta's button is
a plain small button. The antennas are REROLL's own, cut from its Joy-Con
pictures at runtime and placed where they stand on the Joy-Cons, so the
slot's lights stay on the antenna balls.

```sh
uv run tools/tutorial-art/draw_quest_touch.py $WORK/quest-art
cp $WORK/quest-art/*.png csgame/Art/TutorialQuestTouch/  # all variants
```

## Other VR controllers (speculative)

The same virtual pad can be driven by other controllers, so the script also
draws three more pairs on the same geometry (stick centres, grips and
face-button places don't change; only the sprites do):

- `touchplus_*`: Quest 3/3S Touch Plus, with no ring. Touch Pro uses it too.
- `index_*`: Valve Index: dark and narrow, with a strap, a trackpad under the
  stick and unlabelled buttons.
- `frame_*`: Steam Frame: dark, a D-pad on the left and ABXY on the right.

These follow the published button layouts (Meta's, Valve's and the Steamworks
Steam Frame input pages). They were not compared with photographs. Without a
ring, the antenna and its light are lowered 52 pixels onto the head
(`ringless_antenna_drop` in `layout.json`). The game shows dark greys darker
than their PNG values, so the dark controllers use lifted greys.

`VrControllers` picks the pair from the left hand's OpenXR interaction profile.
When the runtime reports plain Touch, it uses the headset model instead
(Quest 3 means Touch Plus; Quest Pro means Touch Pro). Only the Quest build
reads controllers, so Index and Steam Frame are reachable only with
`KATAMARI_TEST_VR_CONTROLLER=index|frame` until there is a PC VR build.

`layout.json` records the stick centres, which `TutorialQuestArt` repeats.
`KATAMARI_TEST_QUEST_TOUCH=1` forces the Touch picture for the virtual-pad
harness. If any image is missing, Touch players see the Xbox picture.

# Keyboard

REROLL shows players on a keyboard one picture, `keyboard_jpn`: a full-size
Japanese Windows keyboard. The game draws the player's own kind of keyboard over
it instead (`Host/TutorialKeyboard.cs`, `Host/KeyboardPicture.cs`, and where the
keys are in `Host/KeyboardShapes.cs`), so no art is shipped for it. On a Mac it
is a compact Mac keyboard:

- The shape is the keyboard's own, as macOS names it: US (ANSI), European (ISO,
  with a tall return and a key beside the left shift) or Japanese (JIS). An
  unknown one has the US shape.
- Tab, shift, return and the like have words or symbols by the rule of the key
  pictures beside it (`MacKeyboard.Legends`, `MacKeycaps`).
- The other keys say what they type in the player's key layout, alone and with
  Shift (`Host/MacKeyLayout.cs`).
- The lettering is drawn from the Mac's own fonts, which are read at runtime and
  not shipped.

On Windows it is a PC keyboard without a number pad (`Host/PcKeyLayout.cs`):

- The legends are what the player's layout types. Windows is asked with
  `ToUnicodeEx` and the flag that leaves the keyboard's state alone, so an accent
  that waits for its letter is not lost.
- Windows names only a Japanese keyboard. Otherwise the layout tells the shape:
  one that types `\` above Enter is a US one, one with a key before the right
  Shift is Brazilian (ABNT2), and any other is European (ISO).
- The keys with the Windows logo say "Win"; no logo is drawn.
- The lettering is the engine's own font (Open Sans); Japanese words need one of
  the system's.

On Linux, Godot tells only what a key types alone, and not even that for an
accent. A US layout, or one without Latin letters, shows the US keyboard; with any
other REROLL's picture stays.

For all of them:

- A layout without Latin letters, such as Russian, shows US letters, as the key
  pictures do.
- The colours are close to REROLL's.
- The antenna is REROLL's, from the player's own picture, in its place.
- Keys that are held light up (`Host/Input/HeldKeys.cs`), by their place and with
  left and right apart. REROLL's keyboard has no such parts. On its pads L1 and R1
  go down a little and keep their colour; here a key goes down and also turns the
  yellow of the antenna, since from above that alone can't be seen. Keys that the
  system doesn't report stay dark: fn, Touch ID and Caps Lock on a Mac; Print
  Screen (Windows says only that it goes up), some keys of a Japanese keyboard,
  and the one before a Brazilian keyboard's right Shift on Windows.

It is drawn once on another thread while the tutorial opens, and again if the
player changes keyboard or layout: the keyboard, and the same with all keys held,
of which the game shows a key's part while it is down. If the expected 2000x960
picture isn't there, or the drawing fails, REROLL's picture stays.
`csgame/Tests/keyboard_picture_contract.tscn` checks this headless, and with
`KATAMARI_CONTRACT_PICTURES=<folder>` saves the drawings. The harness steps
`mackeyboard` (ANSI, ISO, JIS), `maclayout` (macOS's name, such as
`com.apple.keylayout.French`) and `pckeyboard` (a layout of `Tests/PcLayouts.cs`,
such as `German`; it shows a PC's keyboard on a Mac too) change them in the
running game.

# A flag in the credits

Not a tutorial picture, but drawn by the game's code in the same way, so no art
is shipped for it either (`Host/CreditFlags.cs`). REROLL's credits show the
Comoros with the green flag of 1996, which a new constitution replaced on
23 December 2001. In Chef's choice the game draws the new one:

- Four equal stripes (yellow, white, red, blue), a green triangle at the hoist,
  a white crescent open to the right, and four white stars in a line between its
  tips. Places and sizes follow the drawing in common use
  (https://en.wikipedia.org/wiki/Flag_of_the_Comoros); the law gives no measures.
- It is 3:5. REROLL's flags are all 2:3, so it is fitted to that: the triangle
  still ends in the middle, and the crescent and stars stay round.
- The colours are ones that other flags of REROLL's have. No pixels of REROLL's
  are used.
- It has 264x176 pixels to REROLL's 66x44. A 5K screen shows 120x80 of them, so it is sharp there.
