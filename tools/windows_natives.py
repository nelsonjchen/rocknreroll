#!/usr/bin/env python3
# /// script
# requires-python = ">=3.11"
# ///
"""Build the Windows app's two native libraries. Run it on a Windows x64 PC, in a
clone of this repository with its cleanroll submodule:

  uv run tools/windows_natives.py

It makes, in build/windows/x86_64/:
- cleanroll.dll, the game's simulation, from the cleanroll folder (--cleanroll names another one);
- rerollcore.dll, the native gameplay core, from native/rerollcore;
- BUILD.txt, which says what they were built from. The app ships it.

Copy that folder to the same place on the Mac: tools/windows_export.py makes the app there.

Needs Rust (https://rustup.rs) and the C++ tools of Visual Studio or its Build Tools.
"""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "build/windows/x86_64"
TARGET = "x86_64-pc-windows-msvc"
# Visual C++'s own runtime (VCRUNTIME140.dll) goes into cleanroll.dll: a PC without it could not load the library.
# The C library stays Windows' own (ucrt), with the same maths functions as before; a static one could change results.
# /Brepro: the same source gives the same file.
CLEANROLL_RUSTFLAGS = "-C target-feature=+crt-static -C link-arg=/NODEFAULTLIB:libucrt.lib -C link-arg=/DEFAULTLIB:ucrt.lib -C link-arg=/Brepro"
CLEANROLL_COMMAND = f"cargo build --release --locked --lib --no-default-features --target {TARGET}"
# /fp:precise and no fused multiply-add: results must be the same as on the Mac.
REROLLCORE_COMMAND = "cl /nologo /std:c++17 /O2 /fp:precise /MT /LD /EHs-c- /GR- /W3 /WX rerollcore.cpp rerollcore_movie.cpp /Fe:rerollcore.dll"


def cleanroll_env(environ: dict, source) -> dict:
    """The environment for cargo. Rust writes its sources' paths into the library, for its messages: the builder's own
    folders, and so the account's name, become cleanroll, cargo and rustup. Cargo reads this form of the flags with
    spaces in them, and before RUSTFLAGS."""
    home = environ.get("USERPROFILE", "")
    folders = {str(source): "cleanroll", environ.get("CARGO_HOME") or home + r"\.cargo": "cargo", environ.get("RUSTUP_HOME") or home + r"\.rustup": "rustup"}
    flags = CLEANROLL_RUSTFLAGS.split() + [f"--remap-path-prefix={folder}={name}" for folder, name in folders.items()]
    return {**{k: v for k, v in environ.items() if k != "RUSTFLAGS"}, "CARGO_ENCODED_RUSTFLAGS": "\x1f".join(flags)}


def receipt(cleanroll: str, port: str) -> str:
    return (f"cleanroll {cleanroll}\nRUSTFLAGS {CLEANROLL_RUSTFLAGS}, and --remap-path-prefix for the build, cargo and rustup folders\n"
            f"rerollcore from rocknreroll {port}\n")


def run(command, **kwargs):
    print("+", command, flush=True)
    subprocess.run(command, check=True, **kwargs)


def commit(folder: Path) -> str:
    found = subprocess.run(["git", "-C", str(folder), "rev-parse", "--short", "HEAD"], capture_output=True, text=True)
    if found.returncode:
        sys.exit(f"{folder} is not a Git checkout; name its version with --cleanroll-version or --port-version")
    changed = subprocess.run(["git", "-C", str(folder), "status", "--porcelain", "--untracked-files=no"], capture_output=True, text=True).stdout
    return found.stdout.strip() + (" with uncommitted changes" if changed.strip() else "")


def vcvars() -> Path:
    vswhere = Path(os.environ["ProgramFiles(x86)"]) / "Microsoft Visual Studio/Installer/vswhere.exe"
    if vswhere.is_file():
        folder = subprocess.run([str(vswhere), "-latest", "-products", "*", "-requires", "Microsoft.VisualStudio.Component.VC.Tools.x86.x64",
                                 "-property", "installationPath"], capture_output=True, text=True).stdout.strip()
        script = Path(folder) / "VC/Auxiliary/Build/vcvars64.bat"
        if folder and script.is_file():
            return script
    sys.exit("no C++ tools found; install Visual Studio's or its Build Tools' 'Desktop development with C++'")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--cleanroll", type=Path, default=ROOT / "cleanroll", help="Cleanroll's source (default: the submodule)")
    parser.add_argument("--cleanroll-version", help="its version for BUILD.txt, if it is not a Git checkout")
    parser.add_argument("--port-version", help="this repository's, likewise")
    args = parser.parse_args()
    if os.name != "nt":
        sys.exit("this runs on Windows")
    cleanroll = args.cleanroll.resolve()
    if not (cleanroll / "Cargo.toml").is_file():
        sys.exit(f"no Cleanroll in {cleanroll}; get it with: git submodule update --init")
    versions = args.cleanroll_version or commit(cleanroll), args.port_version or commit(ROOT)
    tools = vcvars()
    OUT.mkdir(parents=True, exist_ok=True)
    # The linker's telemetry program would outlive the build.
    env = dict(os.environ, VSCMD_SKIP_SENDTELEMETRY="1")
    run(CLEANROLL_COMMAND, cwd=cleanroll, env=cleanroll_env(env, cleanroll))
    shutil.copy2(cleanroll / "target" / TARGET / "release/cleanroll.dll", OUT)
    work = ROOT / "build/windows/rerollcore"
    shutil.copytree(ROOT / "native/rerollcore", work, dirs_exist_ok=True)
    run(f'call "{tools}" >nul && {REROLLCORE_COMMAND}', cwd=work, env=env, shell=True)
    shutil.copy2(work / "rerollcore.dll", OUT)
    (OUT / "BUILD.txt").write_text(receipt(*versions), newline="\n")
    print(f"{OUT}: cleanroll.dll, rerollcore.dll, BUILD.txt")


if __name__ == "__main__":
    main()
