# The corrected GodotSharp.dll

Every build and export uses a corrected copy of Godot's C# library, `GodotSharp.dll`.
Updating Godot needs a short step here, and the build stops until it is done.

## Why

An `Array`, `Dictionary`, `StringName`, `NodePath` or `Variant` keeps its engine value
inside a .NET object. GodotSharp (4.7.2 and 4.8) frees that value by giving the engine
its bare address. A garbage collection on another thread can move the object during the
call. The engine then writes a zero into whatever moved in, and the game crashes later.
.NET's finalizer thread frees every dropped value this way, so our own code cannot avoid
it all. Compare godotengine/godot#125385.

## What changes

`tools/godotsharp-pin` edits three things in the library's IL and nothing else:

- The five free calls in `NativeFuncs` pin the value first, as C#'s `fixed` does.
- `DangerousSelfRef` returns its reference as it is. It turned it into a bare address and back.
- `GetPropertyInfoListForType` gives the engine copies of a script's class names on the
  stack. It gave addresses inside `StringName` objects that could move before they were read.

A setting cannot do this: .NET has none that stops objects from moving. Nor can code at
startup: the address is taken before any replaced engine function runs.

## Where it happens

- **Builds and exports**: `csgame/KatamariReroll.csproj` imports `GodotSharpPin.targets`,
  which swaps the NuGet package's copy for a corrected one under the build's `obj` folder. The
  package cache is not changed. This covers macOS, Windows and Android, and builds from
  the public repository.
  It happens before the app is signed. The export tools check the shipped file's hash,
  also when `tools/macos_export.py --resign` signs an app that was exported before.
- **The local editor**: a run from the project folder uses the editor's own Debug copy.
  Correct it once with `uv run tools/godotsharp_pin.py`. `Tests/FinalizerContract.cs`
  fails on an editor that was not corrected. The original library is kept in
  `local/tools/godot-4.8-dotnet-path-backup`.

On a Mac, changing the library breaks the editor's code signature. The tool therefore works
on a copy of the app, signs it for this Mac only (ad hoc, with the same entitlements and
hardened runtime), checks the signature, and only then puts it in the editor's place. If a
step fails, the editor stays as it was. Windows and Linux have nothing to sign.

**Open a downloaded Godot once before you correct it.** macOS checks a downloaded app when it
first opens, and the corrected app no longer has the Godot developers' notarized signature.

Nothing is checked while the game runs, so a player never sees an error from this.
GodotSharp is under the MIT licence; the third-party notices say that our copy is modified.

## After a Godot update

`tools/godotsharp-pin/known.txt` lists each library by its SHA-256 before and after. Any
other library stops the build with error `GDPIN1`. The tool also refuses code that is not
shaped as it expects, or a new class that holds an engine value.

1. Look at the new GodotSharp source. If it pins these values itself, delete
   `tools/godotsharp-pin`, `tools/godotsharp_pin.py`, its callers and the csproj import.
2. If not, build the tool and ask for the new lines, for the package and the editor. Run
   these from the top folder of the checkout:

       export DOTNET_ROOT=$PWD/local/tools/dotnet-10
       pin=tools/godotsharp-pin
       $DOTNET_ROOT/dotnet build $pin/GodotSharpPin.csproj -c Release
       $DOTNET_ROOT/dotnet $pin/bin/Release/net10.0/godotsharp-pin.dll --learn ~/.nuget/packages/godotsharp/VERSION/lib/net10.0/GodotSharp.dll
       $DOTNET_ROOT/dotnet $pin/bin/Release/net10.0/godotsharp-pin.dll --learn GODOT.app/Contents/Resources/GodotSharp/Api/Debug/GodotSharp.dll

   If this reports an error, the library changed: adapt `Program.cs` first.
3. Add both lines to `known.txt` with a name each, then update the paths in `tools/godotsharp_pin.py`.
4. Run `uv run tools/godotsharp_pin.py`, build the host (step 3 of `build-from-source.md`), and
   run the finalizer contract. The temporary home keeps it away from your saves.
   It needs your REROLL folder, because the host cannot draw without the game code it rebuilds:

       home=$(mktemp -d)
       env HOME=$home CFFIXED_USER_HOME=$home KATAMARI_REBUILD_FROM=PATH/TO/REROLL \
         local/tools/godot-mono-4.8/Godot_mono.app/Contents/MacOS/Godot \
         --headless --audio-driver Dummy --path csgame res://Tests/finalizer_contract.tscn

   It ends with `FinalizerContract PASS` and the number of checks, with exit code 0.
