# The streak behind a knocked-off prop

What a viewer sees, and what the rest of the port needs from the code that draws it. The code that draws the
strip (`csgame/Host/Render/TrailRibbon.cs`) was written from this page alone.

Sources: Unity's public manual and scripting pages for the Trail Renderer (2018.1), the effect's own settings as
the port reads them from the player's REROLL, pictures of the port, and plain geometry. There is no REROLL picture
of a streak. Where the manual says nothing, this page asks for what looks right, and says so.

## What it is

When the katamari loses a prop, the prop flies off and leaves a soft white streak of light. The streak stays in
the world where the prop has been; it does not move with the prop. It is widest and brightest right behind the
prop, narrows to a point and fades to nothing at its old end, and any part of it is gone 0.4 seconds after the prop
passed.

The player's effect (`Ef_Trail`) says:

| Setting | Value | What it means to a viewer |
| --- | --- | --- |
| Life time | 0.4 s | the length: the path of the last 0.4 seconds |
| Smallest step | 0.001 units | in play nearly every frame adds a sample |
| Width | 0.018 units, scaled by the stage and the katamari's size | full width, from rim to rim, at the prop |
| Width along the length | 1 at the prop to 0 at the old end, a curve, still above 0.7 halfway | a long, slim taper |
| Colour along the length | white, opacity 0.451 to 0, even | light that fades out |
| Corner vertices | 50 | bends are round |
| End cap vertices | 0 | both ends are cut off straight |
| Alignment | View | it faces whoever looks at it |
| Texture | stretched once over the whole length, soft at the rims | no hard edge at the sides |
| Blending | additive | it only brightens what is behind it |

`TrailBridge` already does the following, and stays: collecting the samples, ending them after their life time, the
width and colour of each sample, the texture, the blending, the drawing order, hiding. This page is about the shape.

## What must be true of the picture

Measured with the probe below, where 1 width is about 103 to 206 pixels. "Path" is the line through the samples as
the camera sees it. A "layer" is the light the strip adds where it lies once.

1. **Width.** The strip reaches half its width to each side of the path, measured at right angles to the path on the
   screen. In numbers: full width in pixels = width in units x the pixels one unit has at that sample's distance.
   Within 1 pixel. Between two samples it changes evenly.
2. **It faces the viewer.** Each camera that draws it, also a mirror, a texture camera or the second eye of a
   headset, sees its own correctly turned strip in the same frame. One shape made for the main camera is not enough.
3. **Colour, opacity and texture.** Each sample has its own colour with opacity; between two samples they change
   evenly. The texture runs along the length by the number given with each sample, and across from 0 at one rim to 1
   at the other. Which rim is 0 does not matter, but it may not swap along the way.
4. **No bright bends.** Pieces that follow each other never add their light twice, also when they are far shorter
   than the strip is wide. As long as the path turns with a radius of at least half a width, no place is brighter
   than one layer. No bright lines, dots, fans or stars at samples.
5. **Tighter turns.** A path that turns back on itself may lie over itself: where the way out and the way back cover
   the same place, two layers are right, and one is also accepted. More than two is wrong, since the path passes
   only twice. This includes the top of a thrown prop's flight, the most common tight turn in play. A single corner of up to 90 degrees between
   straight stretches still shows one layer (`sharp-bend`).
6. **No gaps.** No dark notch or slit between pieces. The outside of a bend is filled and round (corner vertices
   above 0): the rim is an arc of half a width around the bend's corner, within 1 pixel. With 0 corner vertices the
   outside may be a straight cut, but not open.
7. **Nothing sticks out.** No spike or corner reaches further from the path than half a width plus 1 pixel.
8. **Ends.** Both ends are cut straight at right angles to the last piece that has a direction, and do not
   reach past the first and last sample.
9. **Pieces of no length.** Samples may coincide, or lie so close that no direction can be read from them; a prop
   coming to rest does this every frame. Such pieces show nothing of their own and do not disturb their neighbours:
   the strip looks as if the doubled samples were not there. If no piece has a direction, nothing has to be drawn.
10. **Moving straight to or from the viewer.** The path is then a point on the screen and has no direction. Allowed is
    anything from nothing to a spot no wider than the strip. It must stay calm: no flicker or spinning from frame to
    frame, no far-off corners. For paths nearly along the line of sight, rules 1 and 7 hold where the path on screen
    is longer than a pixel.
11. **Near the camera.** The strip grows as any object does, and is cut off at the camera's near plane. A path that
    passes the camera shows its part in front correctly; the part behind shows nothing, and no triangle flips across
    the picture.
12. **At the picture's edge.** If the path is outside the picture but a rim is inside, the rim is drawn. The bounds
    given for culling must hold the whole strip from every direction. They may be generous.
13. **Never** a value that is not a number or infinite, whatever the samples.
14. **Steady.** The same samples give the same picture. A new sample at the
    prop does not make the older part of the streak jump or shimmer.

**Local alignment.** A trail can also lie in its own plane (`LineAlignment.TransformZ`) in place of facing the viewer.
The strip's width then lies in the plane that the trail's object spans with its X and Y axes, at right angles to the path
within that plane, and the camera has no say in it. Facing the camera it has its full width; tilted by 60 degrees
about the path, half; seen edge-on, nothing (at most a pixel). Rules 3 to 9 and 11 to 14 hold there too, measured in the
plane. The path itself stays where it is.

## Tolerances

`csgame/Tests/TrailLook.cs` draws every case twice: "flat" (one width, 30% white, so layers can be counted) and
"prop" (the player's effect). It judges nothing, it prints:
`lit` pixels, `twiceLit` (above 1.5 layers), `thriceLit` (above 2.5), `mostLayers`, and, against plain geometry (all
points within half a width of the path), `shouldBeLit`, `holes` and `stray`. Two pixels at the rim are left out.
Everything is a share of `lit`, on both renderers. The table is the bar to pass; the pixel figures in the rules above are the aim.
After the cases the probe times its crowds of streaks and prints one line for each, with a picture `crowd-NAME.png` ("Cost" below).

| Cases | twiceLit | thriceLit | holes | stray |
| --- | --- | --- | --- | --- |
| straight, slanted, coming-to-rest, fading, outside-the-picture, across-in-perspective | 0 | 0 | 0.1% | 0.1% |
| gentle-bend, short-pieces | 0.1% | 0 | 0.2% | 0.1% |
| sharp-bend | 0.5% | 0 | 0.5% | 0.2% |
| sharp-bend-150, tight-turn, doubling-back | two layers allowed | 0.2% | 1% | 0.5% |
| same-way-back | two layers allowed | 0.2% | 6.5% | 0.5% |
| near-the-camera, past-the-camera, away-from-the-viewer | 0.1% | 0 | by eye | by eye |
| along-the-line-of-sight | 0 | 0 | at most a spot one width wide | |

The figures come from the geometry of the test paths, with some room for rounding to pixels. A shape that follows the
rules has next to no holes. In `same-way-back` the round end at the point of return may be there or not: half a disc
one width across is about 6% of `lit`. The strip still reaches the point of return.
`straight`: `lit` within 1.5% of 121,700 pixels (11.5 widths of 102.9 pixels each, one width high) and 102 to 104 in the middle column at 2560x1440. `fading`: the old end
moves toward the prop evenly, and at 410 ms nothing is left.

`TrailContract` (`csgame/Host/Render/trail_contract.tscn`) must pass, headless and in a window, on both renderers.

In play (Make a Star 1, the first prop lost by itself), the streak shows no star, beam or hard-edged shape
at the top of the prop's flight: only the streak folding over.

## Cost

- At most a few dozen streaks at once, each with about life time x frames per second + 2 samples: about 26
  at 60 a second, 50 at 120, 100 at 240. More samples must work too (another effect may live 10 seconds); none are dropped.
- 40 gently bent streaks with 25 samples each (the crowd `bending`), as the probe times them on the M-series Mac at 2560x1440 (Metal): `Flush` at most 0.2 ms
  per frame for all, and at most 1.8 ms of GPU time for the whole picture. Earlier runs gave 0.10 to 0.14 and 1.2 ms.
- 40 streaks that fold over within their own width, 25 samples each, on the same machine and picture size: at most 1.8 ms of
  GPU time for the whole picture if possible, and never above 2.5 ms. `Flush` stays within 0.2 ms. This holds for each of
  the three folding crowds of the probe, where every path goes round a circle with a radius of 0.2 widths, not quite half
  way round in a streak's life: `folding` (1 width is 103 pixels, all in the picture), `folding-near` (the camera close,
  514 pixels, two in the picture and the others outside it) and `folding-near-together` (as close, all 40 in the picture
  and over each other). The picture without a streak (`empty`) takes 0.7 ms of that.
- Meeting the limit changes nothing to look at: all rules and the whole table above still hold, on both renderers, and the
  probe's pictures, `crowd-*.png` too, look as they did before. The same code gives the same pictures to the last pixel from
  run to run, so they can be compared directly; more than a few of 255 levels at any place needs a look by eye.
- No garbage per frame: 0 bytes allocated once a streak has reached its number of samples. Buffers grow by doubling
  or so and are kept. What is made is freed in `Dispose`; the garbage collector should find nothing to finalize
  (`FinalizerContract`).
- No new shader program, vertex format or pipeline during play. Both blend modes are compiled at the first loading
  screen, from `Strip(FirstCapacity)`; drawing later must use the same format.
- It must work on Godot 4.8's Forward+ and Mobile (Metal, Vulkan) and Compatibility (OpenGL ES 3.0): no
  geometry or compute stage.

## What the port calls

`TrailRibbon`, namespace `KatamariReroll.Host.Render`, one per trail:

```csharp
sealed class TrailRibbon : IDisposable
{
    internal const int FirstCapacity;                 // samples the first buffer holds, 32
    internal static ArrayMesh Strip(int samples);     // the mesh for up to this many samples, shared and kept
    internal static float[] RimsOf(Texture2D texture);  // how far from the middle this texture shows anything
    internal float[] Rims;                            // the same for the texture in use, or null: the whole strip may show
    internal void Begin(int samples);                 // start a new shape; exactly this many Point calls follow
    internal void Point(U.Vector3 position, float along, float halfWidth, U.Color color);
    internal void Publish(Rid instance, ShaderMaterial material, int corners);
    internal static readonly string ShaderCode;       // pasted into both spatial shaders, after trail_look()
    public void Dispose();
}
```

- `Point`: **oldest sample first**, the prop's end last. `position` is in the world, in Unity's coordinates: Godot's is (x, y, -z).
  `along` is the texture's place along the length. `halfWidth` is in world units. `color` holds opacity in `a` and is
  passed on as it is.
- `RimsOf`: 64 numbers, one for each 1/64 of the texture's length, from its start (`along` 0) to its end. Each is the
  farthest place from the middle with any opacity there, as a share of half the texture's height: 0 for nothing at all, 1 for
  up to the edge. Count one texel more to each side, as the filter spreads them. Read a texture once and keep the answer; it is
  asked for at the first loading screen. All 1 for a texture that has no picture to read.
- `Rims`: what lies farther out than this shows nothing, so the mesh can leave it out. That is what keeps folding crowds within the
  limit above; the look must not change by it. `TrailBridge` sets it before `Begin`, to null when the material scales or moves the texture.
- `Publish`: gives `instance` (a RenderingServer instance with an identity transform) its mesh, `material` and bounds.
  `corners` is the corner vertex setting. `TrailBridge` calls Begin, Point and Publish on each frame in which the trail shows, with at
  least 2 samples. The material always belongs to the same ribbon; its shader can change between the two blend modes.
- `ShaderCode` holds `vertex()` and a function
  `vec4 trail_light(mat4 projection, mat4 camera, vec2 uv, float here, out float depth)` for `fragment()`: called with
  `PROJECTION_MATRIX`, `VIEW_MATRIX`, `UV` and `FRAGCOORD.z`, it returns the light there, multiplied by its opacity, and the
  depth to write. The shader it is pasted into declares `vec4 trail_look(vec2 uv, vec4 color)` before it: the texture and
  tint at a place of the strip. `TrailBridge.Program` does both. `ShaderCode` also declares the two uniforms that
  `TrailBridge` sets: `uniform bool transform_alignment` (local alignment) and `uniform vec3 plane_normal` (for local
  alignment: the direction at right angles to the trail's plane, length 1, in Godot's world). Other names in it are free; `main_texture`, `texture_st`,
  `tint` and `trail_color` are taken. Culling is off, so the winding does not matter.
- Outside `TrailBridge` two tests use the class: `FinalizerContract` calls `Strip`, and `TrailShapeContract` makes ribbons of its own
  and uses all but `Strip`, `FirstCapacity` and `RimsOf`.

## Open

- Nobody has a REROLL picture of a streak. How REROLL looks at the top of a flight is unknown; rule 5 is our choice.
- End caps (above 0) are not drawn: the only effect in play that uses a trail has none.
