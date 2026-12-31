# Rock and Reroll for Katamari Damacy

Rock and Reroll converts your own Steam copy of **Katamari Damacy REROLL** for
Windows into a native app for Apple silicon Macs (and, best effort, for
Windows x64). It runs on Godot 4 with C# and on
[Cleanroll](https://github.com/nelsonjchen/cleanroll), a separate rewrite of
REROLL's simulation library.

**Website:** [rocknreroll.mindflakes.com](https://rocknreroll.mindflakes.com/)

**Download:** [version 0.1.1 on the releases page](https://github.com/nelsonjchen/rocknreroll/releases).

**Requires your own copy of REROLL from Steam.**
[Buy Katamari Damacy REROLL on Steam](https://store.steampowered.com/app/848350/).

**Built with AI assistance.** Most of the code, tools and documentation were
written by AI coding agents (Anthropic's Claude and OpenAI's GPT models), with
one person directing, playing and checking the work. One picture, the part of the
Earth that only screens wider than 16:9 show, was painted by an AI image model
(FLUX.2 [klein] 4B); see [CREDITS.md](CREDITS.md). The code is checked by
testing against the original game, not by line-by-line human review.

**A personal fan project, provided as is.** It already does what it was made
for, so consider it abandoned. The author may still fix what they run into while
playing, but don't expect more. There is no warranty and no promise of updates,
fixes or support. Bug reports are welcome as a record for everyone, but may get
no reply, and pull requests may not be looked at. If you want a change, fork it.
It is not affiliated with or endorsed by Bandai Namco.

## State

Version 0.1.1, an alpha, released in December 2026.

- The single-player game is the focus. Test runs have gone through all the Make a
  Star levels, some of the constellations, the Moon, an ending and the credits.
  They used debug shortcuts to skip ahead; a whole game played without them has
  not been recorded yet.
- Two-player VS works, but has had much less testing.
- The Windows version is far less polished and may not even run. We tried test builds
  of this version, made in the days before its release, on one PC: setup, the tutorial,
  the first level, the Prince's planet and autosave. Automatic tests did the playing.
  The [Windows guide](docs/windows-guide.md) says more.
- Expect some bugs, and some screens that look a little different from REROLL.
  Back up your saves. The [release notes](docs/release-notes.md) list what is new and the known problems.

## Get the app and play

On a Mac:

1. Download the disk image (`.dmg`) from the
   [releases page](https://github.com/nelsonjchen/rocknreroll/releases). Open it and drag
   Rock and Reroll to Applications. You can also
   [build it from source](docs/build-from-source.md).
2. [Get REROLL's files with Mac Steam](docs/get-reroll-with-mac-steam.md).
3. Open Rock and Reroll and follow its [setup screen](docs/builder-help.md).

On Windows, download the installer (the `windows-x64-setup.exe` file) or the
`windows-x64.zip` file from the same page and follow the
[Windows guide](docs/windows-guide.md). The Windows version is far less polished than the
Mac version and may not even run.

## How it works

The app contains no REROLL code or content. When you first open it, its setup
screen finds your REROLL files, then on your own computer:

1. decompiles your copy's game code with a pinned decompiler,
2. applies this project's edits (the hash-anchored edit list in
   `csgame/patches/recovered.editlist.json`: the lines this project puts in, some
   of which repeat most of the line they replace),
3. compiles the result, and
4. converts some of the game's data for Godot. The art, sound and films stay in
   your REROLL folder, and the game reads them from there each time.

**Keep your REROLL folder** (about 3 GB) after setup: the game does not start
without it.

Everything setup makes stays in your app data folder
(`~/Library/Application Support/Rock and Reroll` on a Mac,
`%APPDATA%\Rock and Reroll` on Windows). The decompiled source is
not in the app or in this repository.

- [Get REROLL's files with Mac Steam](docs/get-reroll-with-mac-steam.md)
- [Setup screen help](docs/builder-help.md)
- [Windows guide](docs/windows-guide.md)
- [Build from source](docs/build-from-source.md)
- [Release notes](docs/release-notes.md) and [release plan](docs/release-plan.md)
- [Credits](CREDITS.md)

## Sound

Sound is on from the first start:
[how to turn it off](docs/builder-help.md#turn-the-sound-off-or-on).

## Requirements

- An Apple silicon Mac with macOS 15 or later. We test on macOS 27 only. Intel Macs are not supported.
- Or, best effort, Windows 10 or 11 on x64.
- REROLL for Windows from Steam (Steam app 848350).
- Optionally, the US PS2 disc of Katamari Damacy (SLUS-21008) as an `.iso`
  image or in a USB DVD drive, for the US dub, voices and signs.

The code also has parts for Android and Meta Quest. Those builds are not
supported, and the tools that make them are not included.

## Layout

- `csgame/` — the Godot C# project: the Unity-compatible host, the setup
  screen, the importers and the build that runs on the player's machine.
- `native/rerollcore/` — the native gameplay core (C++).
- `cleanroll/` — Cleanroll, as a Git submodule at the version this port was tested with.
- `tools/` — build, export and edit-list tooling.

## License

Copyright (C) 2026 Nelson Chen

The code and tools in this repository are licensed under the GNU GPL,
version 3 only (GPL-3.0-only, `LICENSE`), except for:

- `csgame/Shim/` (a stand-in for Unity's C# interface) and `csgame/Host/Render/`
  (the drawing code): MIT, unless the line at the top of a file names another license.
  They are meant for other Godot projects, but do not build without the GPL
  parts yet,
- the DualSense pictures in `csgame/Art/TutorialDualSense/` (CC BY 4.0),
- the Godot logo in `csgame/Art/Splash/` and `tools/splash/` (CC BY 4.0),
- the two fonts in `tools/macos/fonts/` (SIL Open Font License 1.1),
- `pl_mpeg` in `native/rerollcore/third_party/` (MIT),
- `csgame/Import/unity-2018.1.9f2-classes.json` (from UnityPy, MIT).

Some of the drawing code follows Unity's built-in shaders, Unity's Post Processing
v1 and KinoObscurance (all MIT), and the Academy's ACES (its own license).
Some of the import code follows UnityPy and AssetStudio's Texture2DDecoder (MIT), Pillow (MIT-CMU), SciPy (with upfirdn and Cephes) and NumPy (BSD)
and Python's difflib (PSF license), and in one function FFmpeg (LGPL 2.1 or later).
In the Windows app, two files of Microsoft's .NET runtime are under Microsoft's
own terms, which the notices name. As an additional permission under section 7 of the
GNU GPL, version 3, you may combine the GPL-3.0-only code here with those two files,
`coreclr.dll` and `Microsoft.DiaSymReader.Native.amd64.dll`, and pass on the result.
Third-party notices are in `csgame/Licenses/THIRD-PARTY-NOTICES.txt`, those of the
drawing code also in `csgame/Host/Render/THIRD-PARTY-NOTICES.md`; the fonts'
licenses are beside the fonts. REROLL's code and content are not
included and not covered. Cleanroll (`cleanroll/`) is a separate project under
the GNU LGPL, version 3 only (LGPL-3.0-only), with the same copyright line.

### Use your own Cleanroll

In the downloaded Mac app you can swap Cleanroll for a version you built. Work on a
copy of the app: replace `Contents/Frameworks/libcleanroll.dylib` in it, then sign it
again in Terminal, in the folder with that copy:

```sh
codesign --force --deep --sign - "Rock and Reroll.app"
```

This replaces the app's signature with one for your own Mac. Without it, macOS refuses
the new library and the game does not start. On Windows, replace `cleanroll.dll` beside
`rocknreroll.exe`. Or [build the app yourself](docs/build-from-source.md).

Apple has not checked an app that you signed yourself, so macOS can block a copy that came
from a download. If you trust it, try to open it once, then go to System Settings →
Privacy & Security and choose **Open Anyway**
([Apple's help page](https://support.apple.com/en-us/102445)).

The complete source of the released app, for its GPL and LGPL parts, is this
repository at tag `v0.1.1`: <https://github.com/nelsonjchen/rocknreroll/tree/v0.1.1>.
Its `cleanroll` submodule names the exact Cleanroll version.
