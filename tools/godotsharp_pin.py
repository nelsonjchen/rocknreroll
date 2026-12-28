#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.11"
# ///
"""The corrected GodotSharp.dll (docs/godotsharp-pin.md): put it in the editor, and check a shipped one.

  uv run tools/godotsharp_pin.py            # correct the local editor's copy (development runs use it)
  uv run tools/godotsharp_pin.py --check    # only say whether it is corrected

Exports need neither: the csgame build corrects the copy it exports, and the
export tools check the result with `verify`. The editor's original library is
kept beside the tools. A Mac app is then signed again, for this Mac only, because
the change breaks its signature. Close every Godot that runs from that editor first.
"""
import argparse
import hashlib
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
PROJECT = ROOT / "tools/godotsharp-pin"
DOTNET = ROOT / "local/tools/dotnet-10"
EDITOR = ROOT / "local/tools/godot-mono-4.8/Godot_mono.app"
BACKUP = ROOT / "local/tools/godot-4.8-dotnet-path-backup"


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def corrected() -> set[str]:
    lines = (PROJECT / "known.txt").read_text().splitlines()
    return {line.split()[2] for line in lines if line and not line.startswith("#")}


def verify(library: bytes, where):
    """Refuse an export whose GodotSharp.dll is not the corrected one."""
    if sha256(library) not in corrected():
        raise SystemExit(f"{where}: GodotSharp.dll is not the corrected copy; see docs/godotsharp-pin.md")


def is_corrected(library: Path) -> bool:
    return sha256(library.read_bytes()) in corrected()


def sealed(editor: Path) -> bool:
    """Whether the editor's code signature covers its files as they are. Only a Mac app has one."""
    return not mac_app(editor) or not subprocess.run(["codesign", "--verify", "--deep", "--strict", editor], capture_output=True).returncode


def mac_app(editor: Path) -> bool:
    return sys.platform == "darwin" and (editor / "Contents").is_dir()


def debug_library(editor: Path) -> Path:
    # Godot runs a project on the Debug copy, exported games on the package's.
    data = editor / "Contents/Resources" if (editor / "Contents").is_dir() else editor
    return data / "GodotSharp/Api/Debug/GodotSharp.dll"


def correct(library: Path):
    env = dict(os.environ, DOTNET_ROOT=str(DOTNET), DOTNET_NOLOGO="1")
    subprocess.run([DOTNET / "dotnet", "build", PROJECT / "GodotSharpPin.csproj", "-c", "Release", "-v", "q", "-nologo"], check=True, env=env)
    staged = library.with_suffix(".dll.new")
    try:
        subprocess.run([DOTNET / "dotnet", PROJECT / "bin/Release/net10.0/godotsharp-pin.dll", library, staged], check=True, env=env)
        BACKUP.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(library, BACKUP / "GodotSharp.dll")
        staged.replace(library)
    finally:
        staged.unlink(missing_ok=True)


def sign(app: Path):
    """Sign for this Mac only, with the entitlements and the hardened runtime the app has already."""
    def described(*options):
        return subprocess.run(["codesign", "-d", *options, app], check=True, capture_output=True)
    rights = described("--entitlements", "-", "--xml").stdout
    runtime = re.search(rb"flags=\S*\bruntime\b", described("-v").stderr)
    with tempfile.NamedTemporaryFile(suffix=".plist") as entitlements:
        entitlements.write(rights)
        entitlements.flush()
        subprocess.run(["codesign", "--force", "--sign", "-", *(["--options", "runtime"] if runtime else []),
                        *(["--entitlements", entitlements.name] if rights else []), app], check=True)
    subprocess.run(["codesign", "--verify", "--deep", "--strict", app], check=True)


def kept(editor: Path) -> Path:
    """Where the editor waits while its corrected copy takes its place. Never inside a folder that gets cleaned up."""
    return editor.with_name(editor.name + ".before-godotsharp-pin")


def restore(editor: Path):
    """Put the editor back if a run stopped between the two renames."""
    if kept(editor).exists() and not editor.exists():
        kept(editor).rename(editor)


def replace_app(editor: Path):
    """Correct and sign a copy beside the editor, then swap them: a failure leaves the editor as it was."""
    with tempfile.TemporaryDirectory(prefix=".godotsharp-pin-", dir=editor.parent, ignore_cleanup_errors=True) as work:
        copy, old = Path(work) / editor.name, kept(editor)
        subprocess.run(["cp", "-Rpc", editor, copy], check=True)
        if not is_corrected(debug_library(copy)):
            correct(debug_library(copy))
        sign(copy)
        if old.exists():  # the editor is in place too, so an earlier run stopped just before removing this
            shutil.rmtree(old)
        try:
            editor.rename(old)
            copy.rename(editor)
        except BaseException:
            restore(editor)
            raise
    shutil.rmtree(old)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--editor", type=Path, default=EDITOR, help="the Godot to correct: the .app, or its folder on Windows and Linux")
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    editor = args.editor.resolve()
    restore(editor)
    library = debug_library(editor)
    if not library.is_file():
        raise SystemExit(f"{editor}: no {library.name} for the editor here")
    if mac_app(editor) and not shutil.which("codesign"):
        raise SystemExit("codesign is missing: a corrected Mac editor must be signed again")
    done, signed = is_corrected(library), sealed(editor)
    if done and signed:
        if kept(editor).exists() and not args.check:  # a run stopped before it could remove this
            shutil.rmtree(kept(editor))
        print(f"{library}: already corrected")
        return
    if args.check:
        raise SystemExit(f"{library}: {'corrected, but the app is not signed again' if done else 'not corrected'}; run uv run tools/godotsharp_pin.py")
    try:
        if mac_app(editor):
            replace_app(editor)
        else:
            correct(library)
    except (OSError, subprocess.CalledProcessError) as error:
        raise SystemExit(f"{error}\n{editor} was not changed")
    print(f"{library}: corrected{' and signed for this Mac' if mac_app(editor) else ''}; the original library is in {BACKUP}")


if __name__ == "__main__":
    main()
