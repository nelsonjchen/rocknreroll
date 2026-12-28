#!/usr/bin/env python3
# /// script
# requires-python = ">=3.11"
# ///
"""Export the Windows x64 release zip: the split build that rebuilds REROLL's
game code on the player's PC (docs/release-plan.md, "Windows x64 release").

  uv run tools/windows_export.py                  # committed HEAD (a release)
  uv run tools/windows_export.py --working-tree   # tracked + untracked, not ignored (testing only)

Steps:
1. Checks: the receipt beside the two native libraries, which are built on a
   Windows PC with tools/windows_natives.py (build/windows/x86_64/BUILD.txt; never
   rebuilt here), the edit list is
   current, the names-only stub (tools/recovered_stub.py --check, needs local
   REROLL; --skip-stub-check skips it) and the third-party notices
   (--skip-notices-check skips that).
2. Copy the project into a scratch folder: `git archive HEAD`, or with
   --working-tree the files `git ls-files -co --exclude-standard` lists, so
   ignored REROLL material, imports and recovered source can't come along.
3. Export "Windows Desktop" there with RecoveredMode=alc against
   csgame/RecoveredStub/Recovered.dll. The shared preset stays shaped for
   development (console wrapper, debug symbols); the scratch copy turns the
   console wrapper and the .NET debug symbols off, so the release has one
   rocknreroll.exe that opens no console window.
4. cleanroll.dll and rerollcore.dll beside the exe (SimulationLibrary and
   NativeCore load them from there), THIRD-PARTY-NOTICES.txt and BUILD.txt.
5. Check the result: bundled .NET, no console exe, the host references
   Recovered but no Recovered.dll ships, the two libraries need nothing that
   Windows itself lacks, nothing REROLL-shaped in the folder
   or in the pack's file list, and the exe carries the seven-size icon.
6. Zip it under one top folder, "Rock and Reroll", as
   build/windows/release/Rock and Reroll-windows-x64.zip, with a .sha256.

Needs Godot's 4.8 mono Windows export templates installed. Godot writes the
icon and version resources itself (application/modify_resources); no rcedit.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import zipfile

from godot_editor import run_editor
from godot_sdk_finder import prefer_local_dotnet
import godotsharp_pin
from windows_natives import CLEANROLL_COMMAND, CLEANROLL_RUSTFLAGS, REROLLCORE_COMMAND

ROOT = Path(__file__).resolve().parents[1]
DOTNET = ROOT / "local/tools/dotnet-10"
GODOT = ROOT / "local/tools/godot-mono-4.8/Godot_mono.app/Contents/MacOS/Godot"
NATIVE = ROOT / "build/windows/x86_64"
APP_NAME = "Rock and Reroll"
ZIP_NAME = "Rock and Reroll-windows-x64.zip"
EXE = "rocknreroll.exe"
DATA_DIR = "data_KatamariReroll_windows_x86_64"
ICON = ROOT / "csgame/Art/Icon/RockAndReroll.ico"
RELEASE_OPTIONS = {"debug/export_console_wrapper": "0", "dotnet/include_debug_symbols": "false"}


def run(command, **kwargs):
    print("+", " ".join(map(str, command)), flush=True)
    subprocess.run(list(map(str, command)), check=True, **kwargs)


def git(*args) -> str:
    return subprocess.check_output(["git", "-C", ROOT, *args], text=True)


# ---------------- inputs ----------------

def native_receipt() -> str:
    receipt = NATIVE / "BUILD.txt"
    if not receipt.is_file():
        raise SystemExit(f"missing native build receipt: {receipt}; build the libraries on a Windows PC with tools/windows_natives.py")
    # Older receipts have the two projects' working names.
    text = re.sub(r"\Akatamari-sim main ", "cleanroll ", receipt.read_text().rstrip())
    text = re.sub(r"^rerollcore from katamari-recomp ", "rerollcore from rocknreroll ", text, flags=re.M)
    if not text.startswith("cleanroll "):
        raise SystemExit(f"{receipt} must start with 'cleanroll ' and the version or commit that cleanroll.dll was built from:\n{text}")
    lines = [text]
    for library in ("cleanroll.dll", "rerollcore.dll"):
        path = NATIVE / library
        if not path.is_file():
            raise SystemExit(f"missing {path}; build it on a Windows PC with tools/windows_natives.py")
        lines.append(f"{hashlib.sha256(path.read_bytes()).hexdigest()}  {library}")
    return "\n".join(lines)


def build_record(revision: str, mode: str, dirty: str, natives: str) -> str:
    """BUILD.txt, which ships in the app."""
    return (f"rocknreroll {revision[:8]} Windows x64 split release export from {mode}\n"
            "RecoveredMode=alc against csgame/RecoveredStub/Recovered.dll\n"
            f"{dirty}native libraries, from their build receipt:\n{natives}\n"
            "the release builds them on Windows with these commands, its folder names mapped to neutral ones:\n"
            f"cleanroll.dll: RUSTFLAGS='{CLEANROLL_RUSTFLAGS}' {CLEANROLL_COMMAND}\n"
            f"rerollcore.dll: {REROLLCORE_COMMAND}\n")


def check_inputs(skip_stub_check: bool, skip_notices_check: bool):
    # The app applies the edit list generated from recovered.patch: refuse a stale one.
    edits = json.loads((ROOT / "csgame/patches/recovered.editlist.json").read_text())
    # The public tree has no recovered.patch (tools/public_export.py), only the list.
    patch = ROOT / "csgame/patches/recovered.patch"
    if patch.is_file() and edits.get("patch_sha256") != hashlib.sha256(patch.read_bytes()).hexdigest():
        raise SystemExit("csgame/patches/recovered.editlist.json is older than recovered.patch; run "
                         "uv run tools/patch_editlist.py export csgame/patches/recovered.editlist.json")
    if not (ROOT / "csgame/RecoveredStub/Recovered.dll").is_file():
        raise SystemExit("missing csgame/RecoveredStub/Recovered.dll; run uv run tools/recovered_stub.py")
    if not patch.is_file():
        print("names-only reference not checked: this source tree ships it as made for the release")
    elif not skip_stub_check:
        if not (ROOT / "local/reroll").is_dir():
            raise SystemExit("local/reroll is missing, so the stub can't be checked (--skip-stub-check to trust it)")
        run([sys.executable, ROOT / "tools/recovered_stub.py", "--check"])
    if not skip_notices_check:
        run(["uv", "run", "-q", ROOT / "tools/third_party_notices.py", "--check"])


def copy_head(destination: Path) -> str:
    with subprocess.Popen(["git", "-C", ROOT, "archive", "--format=tar", "HEAD"], stdout=subprocess.PIPE) as archive:
        assert archive.stdout is not None
        run(["tar", "-xf", "-", "-C", destination], stdin=archive.stdout)
        if archive.wait() != 0:
            raise SystemExit("git archive HEAD failed")
    return ""


def copy_working_tree(destination: Path) -> str:
    """Tracked and untracked files that aren't ignored, as they are on disk."""
    listing = subprocess.check_output(["git", "-C", ROOT, "ls-files", "-z", "-co", "--exclude-standard"])
    copied = 0
    for name in sorted(set(listing.decode().split("\0")) - {""}):
        source = ROOT / name
        if source.is_symlink() or not source.is_file():
            continue  # deleted in the working tree, or the `local` link
        target = destination / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, target)
        copied += 1
    print(f"copied {copied} working-tree files")
    return git("status", "--short", "--untracked-files=all", "--", ".", ":!*.uid", ":!*.import")


def release_preset(source: Path):
    """Turn the Windows preset's development options into the release ones, in the scratch copy only."""
    preset = source / "csgame/export_presets.cfg"
    text = preset.read_text()
    start = text.index('name="Windows Desktop"')
    end = text.find("\n[preset.", text.index("\n[preset.", start) + 1)  # past this preset's .options section
    end = len(text) if end < 0 else end
    block = text[start:end]
    for key, value in RELEASE_OPTIONS.items():
        lines = [line for line in block.split("\n") if line.startswith(key + "=")]
        if len(lines) != 1:
            raise SystemExit(f"Windows preset has {len(lines)} {key} lines")
        block = block.replace(lines[0], f"{key}={value}")
    if 'application/icon="res://Art/Icon/RockAndReroll.ico"' not in block:
        raise SystemExit("the Windows preset does not use res://Art/Icon/RockAndReroll.ico")
    preset.write_text(text[:start] + block + text[end:])


# ---------------- checks on the result ----------------

class PE:
    """Just enough of a PE file to read its imports and resources (no new dependency)."""

    def __init__(self, path: Path):
        self.data = data = path.read_bytes()
        if data[:2] != b"MZ":
            raise SystemExit(f"{path} is not a PE file")
        pe = struct.unpack_from("<I", data, 0x3C)[0]
        if data[pe:pe + 4] != b"PE\0\0":
            raise SystemExit(f"{path} has no PE header")
        sections = struct.unpack_from("<H", data, pe + 6)[0]
        optional_size = struct.unpack_from("<H", data, pe + 20)[0]
        optional = pe + 24
        self.subsystem = struct.unpack_from("<H", data, optional + 68)[0]
        magic = struct.unpack_from("<H", data, optional)[0]
        directories = optional + (112 if magic == 0x20B else 96)
        self.import_rva = struct.unpack_from("<I", data, directories + 1 * 8)[0]
        self.delay_import_rva = struct.unpack_from("<I", data, directories + 13 * 8)[0]
        self.resource_rva = struct.unpack_from("<I", data, directories + 2 * 8)[0]
        self.sections = []
        table = optional + optional_size
        for index in range(sections):
            virtual_size, virtual_address, raw_size, raw_address = struct.unpack_from("<IIII", data, table + index * 40 + 8)
            self.sections.append((virtual_address, max(virtual_size, raw_size), raw_address))

    def offset(self, rva: int) -> int:
        for virtual_address, size, raw in self.sections:
            if virtual_address <= rva < virtual_address + size:
                return raw + rva - virtual_address
        raise SystemExit(f"RVA {rva:#x} is outside every section")

    def imports(self) -> list[str]:
        """The DLLs it loads, at its start or at a function's first call."""
        names = []
        for rva, entry, name_at in ((self.import_rva, 20, 12), (self.delay_import_rva, 32, 4)):
            at = self.offset(rva) if rva else None
            while at is not None and (name := struct.unpack_from("<I", self.data, at + name_at)[0]):
                start = self.offset(name)
                names.append(self.data[start:self.data.index(b"\0", start)].decode("ascii"))
                at += entry
        return names

    def resources(self):
        """{type id: [data bytes, ...]} for numeric resource types."""
        if not self.resource_rva:
            return {}
        base = self.offset(self.resource_rva)

        def entries(directory):
            named, ids = struct.unpack_from("<HH", self.data, base + directory + 12)
            for index in range(named + ids):
                name, child = struct.unpack_from("<II", self.data, base + directory + 16 + index * 8)
                yield name, child

        def leaves(child):
            if child & 0x80000000:
                for _, grandchild in entries(child & 0x7FFFFFFF):
                    yield from leaves(grandchild)
            else:
                rva, size = struct.unpack_from("<II", self.data, base + child)
                at = self.offset(rva)
                yield self.data[at:at + size]

        found = {}
        for name, child in entries(0):
            if not name & 0x80000000:
                found[name] = list(leaves(child))
        return found


# Visual C++'s runtime: many PCs have it from another program, a fresh Windows doesn't.
VC_RUNTIME = re.compile(r"(vcruntime|msvcp|msvcr|concrt|vcomp|vccorlib)\d", re.IGNORECASE)


def check_imports(library: Path) -> list[str]:
    return [f"{library.name} needs {name}, which a PC without the Visual C++ runtime lacks; build it again "
            "with that runtime linked in" for name in PE(library).imports() if VC_RUNTIME.match(name)]


def check_build_folders(library: Path) -> list[str]:
    """The account's name goes out with a library that has paths of its builder's own folders."""
    if re.search(rb"(?i)[a-z]:[\\/]users[\\/]", library.read_bytes()):
        return [f"{library.name} holds paths of the folders of whoever built it; build it again with tools/windows_natives.py"]
    return []


RT_ICON, RT_GROUP_ICON, RT_VERSION = 3, 14, 16
GUI_SUBSYSTEM = 2


# Godot's Windows exporter embeds these sizes from the .ico and drops others
# (the .ico's 24 px image stays in the file for other uses).
GODOT_ICON_SIZES = [16, 32, 48, 64, 128, 256]


def check_icon(exe: Path) -> list[str]:
    """The exe's icon group must be RockAndReroll.ico's own images at Godot's six sizes."""
    resources = PE(exe).resources()
    groups = resources.get(RT_GROUP_ICON, [])
    if len(groups) != 1:
        return [f"{exe.name}: expected one icon group, found {len(groups)}"]
    group = groups[0]
    count = struct.unpack_from("<H", group, 4)[0]
    sizes = sorted((group[6 + 14 * i] or 256) for i in range(count))
    problems = []
    if sizes != GODOT_ICON_SIZES:
        problems.append(f"{exe.name}: icon sizes {sizes}, expected {GODOT_ICON_SIZES}")
    ico = ICON.read_bytes()
    wanted = {}
    for i in range(struct.unpack_from("<H", ico, 4)[0]):
        side = ico[6 + 16 * i] or 256
        size, offset = struct.unpack_from("<II", ico, 6 + 16 * i + 8)
        if side in GODOT_ICON_SIZES:
            wanted[side] = hashlib.sha256(ico[offset:offset + size]).hexdigest()
    embedded = {hashlib.sha256(image).hexdigest() for image in resources.get(RT_ICON, [])}
    missing = sorted(side for side, digest in wanted.items() if digest not in embedded)
    if missing:
        problems.append(f"{exe.name}: RockAndReroll.ico's {missing} px images are not embedded (the stock icon?)")
    if not resources.get(RT_VERSION):
        problems.append(f"{exe.name}: no version resource")
    elif "Rock and Reroll for Katamari Damacy".encode("utf-16-le") not in resources[RT_VERSION][0]:
        problems.append(f"{exe.name}: the version resource does not name the product")
    return problems


def pack_files(pck: Path) -> list[tuple[str, int]]:
    """(path, size) for each file of a Godot 4 .pck (format 2-4, directory not encrypted)."""
    data = pck.read_bytes()
    magic, version = struct.unpack_from("<4sI", data, 0)
    if magic != b"GDPC" or version not in (2, 3, 4):
        raise SystemExit(f"{pck.name}: not a Godot 4 pack (magic {magic!r}, format {version})")
    flags = struct.unpack_from("<I", data, 20)[0]
    if flags & 1:
        raise SystemExit(f"{pck.name}: encrypted directory; can't check its contents")
    if version >= 3:  # 3 and 4 (Godot 4.7) put the directory at an offset
        at = struct.unpack_from("<Q", data, 32)[0]
    else:
        at = 32 + 16 * 4
    count = struct.unpack_from("<I", data, at)[0]
    at += 4
    paths = []
    for _ in range(count):
        length = struct.unpack_from("<I", data, at)[0]
        at += 4
        path = data[at:at + length].rstrip(b"\0").decode("utf-8")
        size = struct.unpack_from("<Q", data, at + length + 8)[0]
        paths.append((path, size))
        at += length + 8 + 8 + 16 + 4  # offset, size, md5, flags
    return paths


FORBIDDEN_NAMES = {"assembly-csharp.dll", "assembly-csharp-firstpass.dll", "recovered.dll", "katamari.exe", "unityplayer.dll"}
FORBIDDEN_PARTS = {"local", "cs-src", "katamari_data", "game-data", "recoveredstub"}
FORBIDDEN_SUFFIXES = {".assets", ".resource", ".ress", ".bundle", ".csproj", ".sln", ".acb", ".awb", ".usm", ".sfd"}


def forbidden(relative: str) -> bool:
    parts = [part.lower() for part in relative.replace("\\", "/").removeprefix("res://").split("/")]
    name = parts[-1]
    suffix = os.path.splitext(name)[1]
    return name in FORBIDDEN_NAMES or suffix in FORBIDDEN_SUFFIXES or any(part in FORBIDDEN_PARTS for part in parts)


def test_scenes(files) -> list[str]:
    """The contract and probe scenes among a pack's files (csgame/export_presets.cfg leaves them out)."""
    return [f"test scene in the pack: {path}" for path, _ in files if re.search(r"_(contract|probe)\.tscn", path)]


def check_release(app: Path) -> list[str]:
    problems = []
    exe = app / EXE
    if not exe.is_file():
        return [f"export produced no {EXE}"]
    if PE(exe).subsystem != GUI_SUBSYSTEM:
        problems.append(f"{EXE} is not a GUI-subsystem exe (it would open a console)")
    problems += [f"console wrapper shipped: {p.name}" for p in app.glob("*.console.exe")]
    for library in ("cleanroll.dll", "rerollcore.dll", "THIRD-PARTY-NOTICES.txt"):
        if not (app / library).is_file():
            problems.append(f"{library} is not beside {EXE}")
        elif library.endswith(".dll"):
            problems += check_imports(app / library) + check_build_folders(app / library)
    data = app / DATA_DIR
    for runtime in ("KatamariReroll.dll", "GodotSharp.dll", "coreclr.dll", "hostfxr.dll", "System.Private.CoreLib.dll"):
        if not (data / runtime).is_file():
            problems.append(f"{DATA_DIR}/{runtime} is missing (.NET is not bundled)")
    host = data / "KatamariReroll.dll"
    # Host/RecoveredAssembly.cs is compiled into the split host only. The name "Recovered" is no sign of it:
    # .NET stores it as the end of a longer one (ShowRecovered), and both hosts have that.
    if host.is_file() and b"RecoveredAssembly\0" not in host.read_bytes():
        problems.append("KatamariReroll.dll has no loader for Recovered.dll: not the split (RecoveredMode=alc) host")
    problems += [f"debug symbols shipped: {p.relative_to(app)}" for p in app.rglob("*.pdb")]
    for path in app.rglob("*"):
        relative = str(path.relative_to(app))
        if forbidden(relative) or path.suffix.lower() == ".cs":
            problems.append(f"REROLL-shaped or source file: {relative}")
    pck = app / "rocknreroll.pck"
    if not pck.is_file():
        problems.append("no rocknreroll.pck beside the exe")
    else:
        files = pack_files(pck)
        print(f"{pck.name}: {len(files)} files")
        problems += [f"REROLL-shaped file in the pack: {p}" for p, _ in files if forbidden(p)]
        problems += test_scenes(files)
        # C# scripts are listed by path only (dotnet/include_scripts_content=false): one-byte placeholders.
        problems += [f"C# source in the pack: {p} ({size} bytes)" for p, size in files if p.endswith(".cs") and size > 1]
    problems += check_icon(exe)
    return problems


# ---------------- packaging ----------------

def make_zip(app: Path, out: Path) -> Path:
    out.mkdir(parents=True, exist_ok=True)
    archive = out / ZIP_NAME
    if archive.exists():
        archive.unlink()
    with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as output:
        for path in sorted(app.rglob("*")):
            if path.is_file():
                output.write(path, (Path(APP_NAME) / path.relative_to(app)).as_posix())
    with zipfile.ZipFile(archive) as output:
        top = {member.split("/")[0] for member in output.namelist()}
        if top != {APP_NAME}:
            raise SystemExit(f"release zip must have exactly one top folder, got {sorted(top)}")
    digest = hashlib.sha256(archive.read_bytes()).hexdigest()
    (out / f"{ZIP_NAME}.sha256").write_text(f"{digest}  {ZIP_NAME}\n")
    print(f"release {archive} ({archive.stat().st_size} bytes, sha256 {digest})")
    return archive


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--out", type=Path, default=ROOT / "build/windows/release")
    parser.add_argument("--working-tree", action="store_true",
                        help="export the working tree (tracked and untracked, not ignored) instead of HEAD; for testing")
    parser.add_argument("--skip-stub-check", action="store_true", help="trust the committed stub without checking it")
    parser.add_argument("--skip-notices-check", action="store_true", help="ship the committed THIRD-PARTY-NOTICES.txt without checking it")
    args = parser.parse_args()
    out = args.out.resolve()
    natives = native_receipt()
    check_inputs(args.skip_stub_check, args.skip_notices_check)
    revision = git("rev-parse", "HEAD").strip()
    env = dict(os.environ, DOTNET_ROOT=str(DOTNET), PATH=f"{DOTNET}{os.pathsep}{os.environ['PATH']}",
               DOTNET_NOLOGO="1", DOTNET_SKIP_FIRST_TIME_EXPERIENCE="1", __GODOT_SHELL_ENV_SET="1")
    with tempfile.TemporaryDirectory(prefix="rocknreroll-windows-export-") as scratch:
        scratch = Path(scratch)
        source, app = scratch / "src", scratch / APP_NAME
        source.mkdir()
        dirty = copy_working_tree(source) if args.working_tree else copy_head(source)
        (source / "local").mkdir(exist_ok=True)
        (source / "local/tools").symlink_to(ROOT / "local/tools")
        release_preset(source)
        app.mkdir()
        prefer_local_dotnet()
        split = dict(env, RecoveredMode="alc", RecoveredReference=str(source / "csgame/RecoveredStub/Recovered.dll"))
        run_editor([GODOT, "--headless", "--editor", "--path", source / "csgame", "--export-release", "Windows Desktop", app / EXE], env=split)
        # Godot can return success after the .NET publish step fails.
        if not (app / DATA_DIR / "KatamariReroll.dll").is_file():
            raise SystemExit("export produced no KatamariReroll.dll; check the Godot .NET build log above")
        godotsharp_pin.verify((app / DATA_DIR / "GodotSharp.dll").read_bytes(), app / DATA_DIR)
        for library in ("cleanroll.dll", "rerollcore.dll"):
            shutil.copy2(NATIVE / library, app / library)
        shutil.copy2(source / "csgame/Licenses/THIRD-PARTY-NOTICES.txt", app / "THIRD-PARTY-NOTICES.txt")
        mode = "working tree (testing; not a release)" if args.working_tree else "HEAD"
        (app / "BUILD.txt").write_text(build_record(revision, mode, f"uncommitted:\n{dirty}" if args.working_tree else "", natives))
        problems = check_release(app)
        if problems:
            raise SystemExit("release check failed:\n  " + "\n  ".join(problems))
        print("release check: passed")
        make_zip(app, out)


if __name__ == "__main__":
    main()
