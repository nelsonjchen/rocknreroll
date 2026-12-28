# Credits

**Rock and Reroll for Katamari Damacy** is a fan project by one person, with
most of its code, tools and documentation written by AI coding agents
(Anthropic's Claude and OpenAI's GPT models) under that person's direction.
Copyright (C) 2026 Nelson Chen.

Katamari Damacy and Katamari Damacy REROLL are © Bandai Namco Entertainment.
This project is not affiliated with or endorsed by Bandai Namco. It contains
none of REROLL's code or content; your own copy supplies them.

Rock and Reroll is licensed under the GNU GPL, version 3 only (GPL-3.0-only). Two
folders of its source, `csgame/Shim` and `csgame/Host/Render`, are under MIT, except
for files that name another license at the top.

## Projects

- [Cleanroll](https://github.com/nelsonjchen/cleanroll): the
  simulation library the port runs on (LGPL-3.0-only).
- [Godot Engine](https://godotengine.org) with .NET (MIT). On a Mac it contains
  [MoltenVK](https://github.com/KhronosGroup/MoltenVK) (Apache License 2.0).
- [ICSharpCode.Decompiler](https://github.com/icsharpcode/ILSpy) and
  [Roslyn](https://github.com/dotnet/roslyn), which rebuild the game code on
  the player's machine (MIT).
- [AssetsTools.NET](https://github.com/nesrak1/AssetsTools.NET),
  [NVorbis](https://github.com/NVorbis/NVorbis) and
  [ZstdSharp](https://github.com/oleg-st/ZstdSharp), used by the importers.
- [UnityPy](https://github.com/K0lb3/UnityPy) by K0lb3 (MIT), whose class database
  (from AssetRipper's TypeTreeDumps) says how Unity stores its classes. The code that reads objects and meshes
  follows UnityPy's.
- [SciPy](https://scipy.org), with upfirdn (Motorola) and Stephen L. Moshier's
  Cephes in it, and [NumPy](https://numpy.org) (BSD): the import of the US voices
  follows their code.
- [Python](https://www.python.org) (PSF license): the import of the US texts follows its
  difflib.
- [FFmpeg](https://ffmpeg.org)'s vorbis_parser by Justin Ruggles (LGPL, version 2.1 or later):
  the import of the music follows a function of it.
- [AssetStudio](https://github.com/Perfare/AssetStudio)'s Texture2DDecoder by Perfare, with code of
  [mikunyan](https://github.com/Ishotihadus/mikunyan) by Ishotihadus (MIT): the import of the signs follows its DXT1 decoder.
- [Pillow](https://python-pillow.github.io) (MIT-CMU): the letters of the US signs are scaled as it does.
- [pl_mpeg](https://github.com/phoboslab/pl_mpeg) by Dominic Szablewski (MIT), which
  plays REROLL's films, with the fixes in `native/rerollcore/third_party/`.
- Unity's [built-in shaders](https://unity.com/releases/editor/archive) and
  [Post Processing v1](https://github.com/Unity-Technologies/PostProcessing/tree/v1)
  (MIT), [KinoObscurance](https://github.com/keijiro/KinoObscurance) by Keijiro
  Takahashi (MIT) and the Academy's [ACES](https://github.com/ampas/aces-dev) (its own
  license): some of the drawing code follows them.
- [Inno Setup](https://jrsoftware.org/isinfo.php) by Jordan Russell and Martijn Laan, which
  makes the Windows installer (its own license).
- Fonts in the macOS disk image: Mochiy Pop One and Nunito (SIL Open Font
  License).

The fonts' licence texts are in `tools/macos/fonts/`, Inno Setup's is on
[its website](https://jrsoftware.org/files/is/license.txt), and the others are in
`csgame/Licenses/THIRD-PARTY-NOTICES.txt`.

## Art

- On screens wider than 16:9 the Earth in the corner goes on past REROLL's picture.
  An AI image model painted that part: FLUX.2 [klein] 4B by Black Forest Labs (Apache
  License 2.0; the model itself is not in the app). It was shown REROLL's picture as the
  reference. The app joins it to the picture from your own copy; see
  `csgame/Art/WideScreen/README.md`.
- The DualSense controller picture in the tutorial is rendered from a modified
  "PS5 Controller" model by Taohid Animation, with traced and measured
  proportions; see `csgame/Art/TutorialDualSense/ATTRIBUTION.md` (CC BY 4.0) and
  `tools/tutorial-art/README.md`.
- The Godot Engine logo in the start picture is by Andrea Calabró;
  see `csgame/Art/Splash/ATTRIBUTION.md` (CC BY 4.0).
- The Comoros' flag in the playable credits is drawn by our own code, after the
  drawing in common use (Wikipedia, "Flag of the Comoros").

## Thanks

- [The0x539's KatamariMods](https://github.com/The0x539/KatamariMods) for
  REROLL, for documenting what REROLL lost from the PS2 game. The port's own fixes
  are separate and take no code from it: the shadow works another way, and the
  depth-of-field blur borrows a few ideas.
- [OpenKDSim](https://github.com/graftss/OpenKDSim) by graftss, the base and
  proof of concept for early versions of the port's simulation. Cleanroll
  takes no code from it.
