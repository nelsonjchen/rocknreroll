# Wide-screen compatibility art

REROLL's picture of the Earth in the HUD (`earth_back`, 512x256) ends at its 16:9
edge, so on wider screens it stops short of the corner. The two files here continue
it. `Host/WideArt.cs` puts them together with the player's own picture at runtime.

| File | Size | What it is |
|---|---|---|
| `earth_back_extension.png` | 986x256 | New columns, painted by an AI image model. 960 go to the right of REROLL's picture; the first 26 lie over its last columns, and their alpha says how much they cover it. |
| `earth_back_correction.png` | 112x256 | Slow changes of tone, added to the player's own columns 400..511: each channel is `128 + delta/2`. They take away steps in brightness. |

REROLL's picture also has a darker painted patch right of column 411. `WideArt.cs`
brightens the player's own pixels there, with one number for every fourth row.

Neither file has pixels of REROLL's in it. Laid over REROLL's Earth in any place, also
mirrored, the new columns fit no better than over the same picture upside down. The 26
that lie over it go on with the clouds beside them, as they were painted to, and are
alike to that degree (a correlation of about 0.4 in the detail). The tones hold no detail of the
picture: in windows of 24x24 pixels they match it no better than rows shifted by a few
pixels do.

## How they were made

The working files and scripts are kept outside the repository, since they hold
REROLL's own pixels.

- **Model:** FLUX.2 [klein] 4B by Black Forest Labs
  ([black-forest-labs/FLUX.2-klein-4B](https://huggingface.co/black-forest-labs/FLUX.2-klein-4B),
  Apache License 2.0), run with diffusers' inpainting. The model is not shipped. It was
  shown REROLL's picture, from the developer's own copy, as the reference, and painted
  over a blurred fill.
- **Earth:** the planet's edge is a fitted circle and its glow the measured falloff,
  so only the surface comes from the model. The planet is unrolled along its edge, the
  model continues the cloud band (seed 32), and the result is matched to REROLL's tone
  and lightness, flattened to its soft look and freed of steps at the seams. Land from
  a second picture of the model's (seed 285) is set into open ocean.

## The King's cape

The King's cape on the judgement screen (`king_result`) also ends at the 16:9 edge.
No picture ships for it: `Host/WideArt.cs` continues it at runtime with the player's
own pixels, mirrored along the cape, and finishes it with REROLL's own end.
