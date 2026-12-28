# Build from source

This builds the Mac app and the [Windows app](#the-windows-app). Neither contains
REROLL code: the C# host compiles against `csgame/RecoveredStub/Recovered.dll`, a
names-only reference (types and members, no code), and the app rebuilds the
real game code from the player's copy at setup.

## Get the source

Clone this repository with Git (it comes with Xcode's command-line tools), and
run every command on this page from the clone's top folder:

```sh
git clone --recurse-submodules https://github.com/nelsonjchen/rocknreroll
cd rocknreroll
```

`--recurse-submodules` also gets [Cleanroll](https://github.com/nelsonjchen/cleanroll),
the game's simulation library, into the `cleanroll` folder, at the exact version this
port was tested with. If that folder is empty, or after you update the clone, run
`git submodule update --init`.

That gets the newest source. For the source of a release, add its tag, such as
`--branch v0.1.0`, after `clone`.

A source ZIP is not enough: it lacks Cleanroll, and step 4 needs the Git checkout.

## What you need

- An Apple silicon Mac with macOS 27 or later. The app is made for that version
  and does not support older ones.
- [uv](https://docs.astral.sh/uv/) for the Python tools. They need Python 3.11 or later; uv downloads one
  if your Mac has only an older Python.
- The .NET 10 SDK and Godot 4.8 .NET, in this checkout's ignored `local/tools`:
  - `local/tools/dotnet-10/` (the .NET SDK, for example from
    [dotnet-install](https://learn.microsoft.com/dotnet/core/tools/dotnet-install-script)
    with `--channel 10.0 --install-dir local/tools/dotnet-10`),
  - `local/tools/godot-mono-4.8/Godot_mono.app`: exactly Godot 4.8-stable, the
    .NET build for macOS, not a later 4.8.x. It is in Godot's
    [download archive](https://godotengine.org/download/archive/).
  - Godot's export templates for the same .NET version: download the `.tpz` file
    (it is a ZIP) and put what is in its `templates` folder into
    `~/Library/Application Support/Godot/export_templates/4.8.stable.mono`.

  Set `DOTNET_ROOT` to `local/tools/dotnet-10` whenever you run Godot.
  The build uses a corrected copy of Godot's `GodotSharp.dll`; for the tests,
  open the downloaded Godot once (the project list is far enough), then correct its copy too: `uv run tools/godotsharp_pin.py`
  ([why, and what a Godot update needs](godotsharp-pin.md)).
- Xcode's command-line tools (clang) for the native gameplay core.
- [Rust](https://rustup.rs) to build Cleanroll.

## Steps

1. Build the native gameplay core into `build/bin/librerollcore.dylib`:

   ```sh
   uv run tools/build_rerollcore.py
   ```

2. Build Cleanroll and copy its library here:

   ```sh
   (cd "${KATAMARI_SIM_DIR:-cleanroll}" && cargo build --release --locked --lib --no-default-features)
   cp "${KATAMARI_SIM_DIR:-cleanroll}/target/release/libcleanroll.dylib" build/bin/
   ```

   This builds the `cleanroll` folder. To use your own changed Cleanroll, first set
   `KATAMARI_SIM_DIR` to its folder: `export KATAMARI_SIM_DIR=/path/to/your/cleanroll`.
   A Mac app signed for release loads only libraries signed by the same developer. To put
   your library into the downloaded app instead,
   [sign that app again](../README.md#use-your-own-cleanroll).

3. Compile the host against the names-only reference:

   ```sh
   export DOTNET_ROOT=$PWD/local/tools/dotnet-10
   $DOTNET_ROOT/dotnet build csgame/KatamariReroll.csproj -p:RecoveredMode=alc \
     -p:RecoveredReference=$PWD/csgame/RecoveredStub/Recovered.dll
   ```

4. Export the app. `--ad-hoc` signs it for your own Mac only:

   ```sh
   uv run tools/macos_export.py --ad-hoc
   ```

   It exports your last commit. Commit your own changes first; it lists what it leaves out.

   The app is `build/macos/Rock and Reroll.app`. Open it and follow the
   [setup screen](builder-help.md).

   The export copies the license notices this tree ships
   (`csgame/Licenses/THIRD-PARTY-NOTICES.txt`) without checking them. If you change a
   library and pass your app on, write them again with
   `uv run tools/third_party_notices.py --source "ADDRESS"`, where the address is that of your
   own source: without it they send people to this project's v0.1.0, which lacks your changes. Do the same
   for the address on the About page (`csgame/Host/Setup/SetupScreen.cs`).
   It reads the `cleanroll` folder too, or the one `KATAMARI_SIM_DIR` names, and
   says which crate source it misses: `cargo fetch --locked` in that folder gets them all.

## The Windows app

It takes a Windows x64 PC for two libraries, then the Mac for the rest.

1. On the PC, install Git, [uv](https://docs.astral.sh/uv/), [Rust](https://rustup.rs) and the
   "Desktop development with C++" part of Visual Studio or its Build Tools. Clone this
   repository there as above, at the same version, and run in the clone:

   ```sh
   uv run tools/windows_natives.py
   ```

   It builds `cleanroll.dll` and `rerollcore.dll` and writes them, with a build record, to
   `build/windows/x86_64`.
2. Copy that folder to `build/windows/x86_64` in the clone on the Mac.
3. On the Mac, with everything from "What you need" and steps 1 to 3 above done:

   ```sh
   uv run tools/windows_export.py --skip-stub-check
   ```

   It exports your last commit to `build/windows/release/Rock and Reroll-windows-x64.zip`.
4. For an installer too, name a Windows PC that you can reach with `ssh`:

   ```sh
   uv run tools/windows_installer.py --host USER@PC
   ```

   It puts the zip's files into `Rock-and-Reroll-VERSION-windows-x64-setup.exe`, beside the
   zip. The PC downloads [Inno Setup](https://jrsoftware.org/isinfo.php) for it into a folder
   of its own, which is removed at the end.

## The edit list

`csgame/patches/recovered.editlist.json` is the port's change to REROLL's game
code. Each entry names an original line only by its number and SHA-256 and
carries just the lines this project puts there. Some of them repeat most of the
line they replace. `tools/patch_editlist.py apply`
applies it to a decompile (the setup screen does the same in C#,
`csgame/Import/RecoveredBuild.cs`). It refuses to apply on any hash mismatch,
for example another REROLL version or decompiler. The decompiler is pinned
(ICSharpCode.Decompiler 8.2.0.7535) because the hashes depend on its output.

`tools/recovered-rebuild` runs the setup screen's rebuild from the command line:

```sh
$DOTNET_ROOT/dotnet build tools/recovered-rebuild -c Release
$DOTNET_ROOT/dotnet tools/recovered-rebuild/bin/Release/net10.0/recovered-rebuild.dll \
  --reroll PATH/TO/REROLL --out /tmp/recovered \
  --sources csgame/recovered-sources.json --edits csgame/patches/recovered.editlist.json \
  --ref csgame/.godot/mono/temp/bin/Debug/KatamariReroll.dll \
  --ref csgame/.godot/mono/temp/bin/Debug/GodotSharp.dll \
  --ref csgame/.godot/mono/temp/bin/Debug/ZstdSharp.dll
```

## Developer storage

Some tools and tests look for ignored folders under `local/`:
`local/reroll` (a copy of REROLL's game folder), `local/imported/cs` (game data
converted by the importer), `local/cs-src` (a decompile, for development
builds that compile REROLL's code into the host) and `local/tools`. Never
commit them.

## Tests

The C# checks are Godot scenes under `csgame/Tests` and `csgame/Host`
(`*_contract.tscn`). They need steps 1 to 3 above, and your REROLL folder: the host
loads the game code that it rebuilds from it. The temporary home keeps a test
away from your saves.

Import the project once first, or tests that load the project's own pictures
fail: run the command below with `--import` in place of the scene. Godot leaves
some new `.uid` and `.import` files behind; you need not commit them.

Run one test headless, for example:

```sh
home=$(mktemp -d)
env HOME=$home CFFIXED_USER_HOME=$home KATAMARI_REBUILD_FROM=PATH/TO/REROLL \
  DOTNET_ROOT=$PWD/local/tools/dotnet-10 \
  local/tools/godot-mono-4.8/Godot_mono.app/Contents/MacOS/Godot \
  --headless --audio-driver Dummy --path csgame res://Tests/persistence_contract.tscn
```

It ends with `persistence-contract: PASS` and exit code 0. Look for the PASS line:
Godot also ends with exit code 0 when the scene's path is mistyped.

Many others need imported game data too. For those, finish the app's setup once,
then add these two to the same command, after `env`:

```sh
KATAMARI_IMPORT="$HOME/Library/Application Support/Rock and Reroll/game-data/cs"
KATAMARI_DATA=PATH/TO/REROLL/katamari_Data
```

Some need more, such as extracted sound, the US films, a window or an output
folder. Read a test's first lines if it stops with exit code 1 and no message.
Some don't pass in this build at all:
they are written for the project's own development build, which has the game code
compiled in. `setup_settings_contract` is one; it prints `Could not load file or
assembly 'Recovered'` and does not end by itself.

Tests are silent. The exported app has sound; a game started from this checkout is
muted unless you add `-- --enable-audio`.
