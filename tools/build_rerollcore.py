#!/usr/bin/env python3
# /// script
# requires-python = ">=3.11"
# ///
"""Build the port's native gameplay-core library (native/rerollcore).

A small C ABI library the C# port calls through P/Invoke (csgame/Host/NativeCore.cs).

  python3 tools/build_rerollcore.py            # macOS arm64: build/bin/librerollcore.dylib
  python3 tools/build_rerollcore.py --android  # build/android/arm64-v8a/librerollcore.so

Results must stay bit-identical to the C# reference, so the build never
contracts floating-point operations (no FMA) and never uses fast-math.
"""
import argparse
from pathlib import Path
import subprocess

ROOT = Path(__file__).resolve().parents[1]
# rerollcore_movie.cpp plays REROLL's .usm films (pl_mpeg, MIT, vendored and
# patched in native/rerollcore/third_party/).
SOURCES = [ROOT / "native/rerollcore/rerollcore.cpp", ROOT / "native/rerollcore/rerollcore_movie.cpp"]
FLAGS = ["-std=c++17", "-O2", "-shared", "-fPIC", "-fvisibility=hidden", "-ffp-contract=off", "-fno-fast-math",
         "-fno-exceptions", "-fno-rtti", "-Wall", "-Werror"]


def run(command):
    print("+", " ".join(map(str, command)), flush=True)
    subprocess.run(list(map(str, command)), check=True)


def build_android(sdk: Path) -> Path:
    ndk = sdk / "ndk/28.1.13356709/toolchains/llvm/prebuilt/darwin-x86_64/bin"
    compiler = ndk / "aarch64-linux-android24-clang++"
    if not compiler.is_file():
        raise SystemExit("Install Android NDK 28.1.13356709 using sdkmanager")
    output = ROOT / "build/android/arm64-v8a/librerollcore.so"
    output.parent.mkdir(parents=True, exist_ok=True)
    staged = output.with_suffix(".so.new")
    run([compiler, *FLAGS, "-static-libstdc++", "-Wl,-z,max-page-size=16384", "-Wl,--build-id=sha1", *SOURCES, "-o", staged])
    staged.replace(output)
    return output


# The oldest macOS the app runs on (application/min_macos_version_arm64 in csgame/export_presets.cfg).
# Without it the library asks for the macOS it was built on. 15 is the oldest that both .NET 10 and
# libcleanroll.dylib are made for.
MACOS = "15.0"


def build_macos() -> Path:
    output = ROOT / "build/bin/librerollcore.dylib"
    output.parent.mkdir(parents=True, exist_ok=True)
    staged = output.with_suffix(".dylib.new")
    run(["/usr/bin/clang++", *FLAGS, "-arch", "arm64", f"-mmacosx-version-min={MACOS}", "-install_name", "@rpath/librerollcore.dylib", *SOURCES, "-o", staged])
    staged.replace(output)
    return output


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--android", action="store_true", help="build for Android arm64 with the NDK")
    parser.add_argument("--sdk", type=Path, default=Path.home() / "Library/Android/sdk")
    args = parser.parse_args()
    print(build_android(args.sdk) if args.android else build_macos())


if __name__ == "__main__":
    main()
