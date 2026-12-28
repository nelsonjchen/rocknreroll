# recovered-stub

Makes `csgame/RecoveredStub/Recovered.dll`, the names-only `Recovered`
reference that the split host (`-p:RecoveredMode=alc`) compiles against.
With it the app builds without REROLL, for example on public CI. At run
time the app still loads the player's own rebuilt `Recovered.dll`
(`Host/RecoveredAssembly.cs`).

```bash
uv run tools/recovered_stub.py           # regenerate, then check
uv run tools/recovered_stub.py --check   # check the committed stub
```

Both need REROLL in `local/reroll` and its edited game code in `local/cs-src`.
The tool that makes that folder is not in the public repository. The stub is cut from the real metadata-only
`Recovered.dll` (`tools/recovered-rebuild --metadata-only`). Regenerate it
when the host starts using a REROLL type or member it didn't before. The
build fails with a missing-member error until you do. In the private checkout
`tools/macos_export.py` runs the check first; the public repository ships the
stub as made for the release.

## What it keeps

Starting from the host's IL (every type and member reference into
`Recovered`), plus `nameof(Type.Member)` in the host's sources, which leaves
no IL. Then it adds what C# needs to bind those names the same way:

- declaring, base and interface types;
- enum values, non-private constants, struct instance fields and delegate
  members;
- the whole of any property or event with a used accessor;
- the virtual members of Recovered bases (and all members of Recovered
  interfaces) that host types derive from or implement;
- custom attributes from the .NET libraries only (Flags, params, extension
  methods, ref safety, `InternalsVisibleTo`). REROLL's Unity attributes and
  their text are dropped.

Every method body is `throw null`, and resources are removed. The output is
deterministic. `Recovered.api.txt` lists the stub's whole surface for review.
Its second line gives the current counts.

## Check

The split host is built twice without debug info, against the real reference
and against the stub, and the two `KatamariReroll.dll` files must be
byte-identical. Debug builds differ in the PDB's list of referenced
assemblies, by design. Each build uses `--no-incremental`: MSBuild otherwise
skips the compile when only the reference changed.
