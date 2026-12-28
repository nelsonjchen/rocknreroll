#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.11"
# ///
"""Export the macOS app (Apple silicon only; see step 3): the split build that rebuilds REROLL's game
code on the player's Mac (docs/release-plan.md, "Build").

  uv run tools/macos_export.py [--out build/macos]

Steps:
1. The split host compiles against csgame/RecoveredStub/Recovered.dll, the
   committed names-only reference, so no REROLL code is needed. In the private
   tree, with local REROLL present, the stub is checked first
   (tools/recovered_stub.py --check; --skip-stub-check skips it). The public
   tree can't check it: that needs a build with REROLL's code in it.
2. Export "macOS" from a clean worktree of HEAD with RecoveredMode=alc, so
   the shared csgame/.godot build output is never replaced by a split build.
   Uncommitted changes are not exported.
3. Copy libcleanroll.dylib and librerollcore.dylib into Contents/Frameworks.
   Strip the Intel half Godot's universal template brings (the x86_64
   slices and .NET data folder): the native libraries are arm64 only, so
   the app is Apple silicon only. Sign every Mach-O file inside out, then
   the bundle, with the
   hardened runtime, a secure timestamp and tools/macos/entitlements.plist.
   The identity is the keychain's "Developer ID Application" certificate
   (--identity to pick one; --ad-hoc for a local-only build). Then every
   file is made readable for all accounts, whatever rights it was copied with.
4. With --notarize, zip the app, submit it with notarytool (keychain profile
   "rocknreroll", see --profile), staple the ticket and write the release zip
   "Rock and Reroll.zip" and its SHA-256 next to the app. Then make the disk
   image "Rock and Reroll.dmg" (tools/macos/make_dmg.py: the app, an
   Applications link and the background art), and sign, notarize and staple it.

One-time setup for notarizing (the password is an app-specific password):
  xcrun notarytool store-credentials rocknreroll --apple-id EMAIL --team-id TEAM

Needs Godot's 4.8 mono macOS export template (macos.zip) installed.
"""
import argparse
import os
from pathlib import Path
import plistlib
import shutil
import subprocess
import sys
import tempfile

from godot_editor import run_editor
from godot_sdk_finder import prefer_local_dotnet
import godotsharp_pin
from windows_export import pack_files, test_scenes

ROOT = Path(__file__).resolve().parents[1]
DOTNET = ROOT / "local/tools/dotnet-10"
GODOT = ROOT / "local/tools/godot-mono-4.8/Godot_mono.app/Contents/MacOS/Godot"
APP_NAME = "Rock and Reroll.app"


def run(command, **kwargs):
    print("+", " ".join(map(str, command)), flush=True)
    subprocess.run(list(map(str, command)), check=True, **kwargs)


ENTITLEMENTS = ROOT / "tools/macos/entitlements.plist"


def developer_id():
    listing = subprocess.check_output(["security", "find-identity", "-v", "-p", "codesigning"], text=True)
    found = sorted({line.split('"')[1] for line in listing.splitlines() if '"Developer ID Application:' in line})
    if len(found) != 1:
        raise SystemExit(f"expected one Developer ID Application identity, found {found}; pass --identity or --ad-hoc")
    return found[0]


def is_macho(path):
    with open(path, "rb") as f:
        magic = f.read(4)
    return magic in (b"\xcf\xfa\xed\xfe", b"\xce\xfa\xed\xfe", b"\xca\xfe\xba\xbe", b"\xbe\xba\xfe\xca")


def sign(app, identity):
    """Inside out: nested Mach-O files first (deepest first), then the bundle."""
    base = ["codesign", "--force", "--sign", identity]
    if identity != "-":
        base += ["--options", "runtime", "--timestamp"]
    main_executable = app / "Contents/MacOS"
    nested = [p for p in app.rglob("*") if p.is_file() and not p.is_symlink()
              and p.parent != main_executable and is_macho(p)]
    for path in sorted(nested, key=lambda p: -len(p.parts)):
        run(base + [path])
    run(base + ["--entitlements", ENTITLEMENTS, app])
    run(["codesign", "--verify", "--strict", "--deep", "--verbose=2", app])


def apple_silicon_only(app):
    """Godot's mono macOS template is universal, but the simulation libraries
    are arm64 only, so an Intel Mac couldn't play anyway: drop the x86_64
    slices and the x86_64 .NET data folder (about 100 MB)."""
    for data in (app / "Contents/Resources").glob("data_*_macos_x86_64"):
        shutil.rmtree(data)
        print(f"removed {data.name}")
    for path in app.rglob("*"):
        if path.is_file() and not path.is_symlink() and is_macho(path):
            archs = subprocess.run(["lipo", "-archs", path], capture_output=True, text=True).stdout.split()
            if "x86_64" in archs and "arm64" in archs:
                run(["lipo", path, "-thin", "arm64", "-output", path])
            elif "arm64" not in archs:
                raise SystemExit(f"{path} has no arm64 code ({archs})")


def open_to_all(app):
    """Every account on a Mac starts the same installed app, but a copied file keeps its rights, and the
    simulation library came as 0600: only the account that installed the app could load it. A signature
    doesn't cover rights, so this comes after the tools that write files, and before anything is packed."""
    for path in [app, *app.rglob("*")]:
        if path.is_symlink():
            continue
        rights = path.stat().st_mode & 0o7777
        wanted = rights | 0o444 | (0o111 if path.is_dir() or rights & 0o100 else 0)
        if rights != wanted:
            path.chmod(wanted)
            print(f"opened to every account: {path.relative_to(app.parent)} ({rights:04o} -> {wanted:04o})")


def notarize(app, out, profile, identity):
    release = out / "Rock and Reroll.zip"
    with tempfile.TemporaryDirectory(prefix="rocknreroll-notary-") as scratch:
        upload = Path(scratch) / "upload.zip"
        run(["ditto", "-c", "-k", "--keepParent", app, upload])
        run(["xcrun", "notarytool", "submit", upload, "--keychain-profile", profile, "--wait"])
    run(["xcrun", "stapler", "staple", app])
    open_to_all(app)  # the ticket
    run(["xcrun", "stapler", "validate", app])
    run(["spctl", "--assess", "--type", "execute", "--verbose=4", app])
    if release.exists():
        release.unlink()
    run(["ditto", "-c", "-k", "--keepParent", app, release])
    import hashlib
    digest = hashlib.sha256(release.read_bytes()).hexdigest()
    (out / "Rock and Reroll.zip.sha256").write_text(f"{digest}  {release.name}\n")
    print(f"notarized {release} ({digest})")
    # The disk image, around the stapled app: signed, notarized and stapled too.
    image = out / "Rock and Reroll.dmg"
    run(["uv", "run", ROOT / "tools/macos/make_dmg.py", app, image])
    run(["codesign", "--force", "--sign", identity, "--timestamp", image])
    run(["xcrun", "notarytool", "submit", image, "--keychain-profile", profile, "--wait"])
    run(["xcrun", "stapler", "staple", image])
    run(["xcrun", "stapler", "validate", image])
    run(["spctl", "--assess", "--type", "open", "--context", "context:primary-signature", "--verbose=4", image])
    digest = hashlib.sha256(image.read_bytes()).hexdigest()
    (out / "Rock and Reroll.dmg.sha256").write_text(f"{digest}  {image.name}\n")
    print(f"notarized {image} ({digest})")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--out", type=Path, default=ROOT / "build/macos")
    parser.add_argument("--identity", help="codesign identity (default: the keychain's Developer ID Application)")
    parser.add_argument("--ad-hoc", action="store_true", help="sign ad hoc, for this Mac only")
    parser.add_argument("--notarize", action="store_true", help="notarize, staple and write the release zip")
    parser.add_argument("--profile", default="rocknreroll", help="notarytool keychain profile")
    parser.add_argument("--skip-stub-check", action="store_true", help="trust the committed stub without checking it")
    parser.add_argument("--resign", action="store_true", help="skip the export: sign (and notarize) the existing app in --out")
    args = parser.parse_args()
    identity = "-" if args.ad_hoc else args.identity or developer_id()
    if args.notarize and identity == "-":
        raise SystemExit("--notarize needs a Developer ID signature, not --ad-hoc")
    if args.resign:
        app = args.out.resolve() / APP_NAME
        if not app.is_dir():
            raise SystemExit(f"no {app} to sign")
        finish(app, args, identity)
        return
    # A source ZIP inside another checkout would export that one's commit, so look here only.
    if not (ROOT / ".git").exists():
        raise SystemExit(f"{ROOT} is not a Git checkout (a source ZIP isn't one), and the export uses its last commit; get the source with git clone")
    # Not the cleanroll folder: the app gets the library built from it, whatever is committed.
    if changed := subprocess.check_output(["git", "-C", ROOT, "status", "--porcelain", "--ignore-submodules=all"], text=True).splitlines():
        print(f"NOT in this export, as they are not committed ({len(changed)} files):", *changed[:10], *(["..."] if len(changed) > 10 else []), sep="\n  ")
    for library in ("libcleanroll.dylib", "librerollcore.dylib"):
        if not (ROOT / "build/bin" / library).is_file():
            raise SystemExit(f"missing build/bin/{library}")
    # The app applies the edit list, generated from recovered.patch: refuse a
    # stale one (tools/patch_editlist.py export).
    import hashlib, json
    edits = json.loads((ROOT / "csgame/patches/recovered.editlist.json").read_text())
    # The public tree has no recovered.patch (tools/public_export.py), only the list.
    patch = ROOT / "csgame/patches/recovered.patch"
    if patch.is_file() and edits.get("patch_sha256") != hashlib.sha256(patch.read_bytes()).hexdigest():
        raise SystemExit("csgame/patches/recovered.editlist.json is older than recovered.patch; run "
                         "uv run tools/patch_editlist.py export csgame/patches/recovered.editlist.json")
    env = dict(os.environ, DOTNET_ROOT=str(DOTNET), PATH=f"{DOTNET}{os.pathsep}{os.environ['PATH']}",
               DOTNET_NOLOGO="1", DOTNET_SKIP_FIRST_TIME_EXPERIENCE="1", __GODOT_SHELL_ENV_SET="1")

    # 1. The names-only reference.
    stub = ROOT / "csgame/RecoveredStub/Recovered.dll"
    if not stub.is_file():
        raise SystemExit("missing csgame/RecoveredStub/Recovered.dll; run uv run tools/recovered_stub.py")
    if (ROOT / "local/reroll").is_dir() and not args.skip_stub_check:
        if patch.is_file():
            run([sys.executable, ROOT / "tools/recovered_stub.py", "--check"])
        else:
            print("names-only reference not checked: this source tree ships it as made for the release")
    # The license notices, before the minutes of exporting.
    run(["uv", "run", "-q", ROOT / "tools/third_party_notices.py", "--check"])

    with tempfile.TemporaryDirectory(prefix="rocknreroll-export-") as scratch:
        scratch = Path(scratch)
        # 2. Export the split host from a clean worktree.
        source = scratch / "src"
        run(["git", "-C", ROOT, "worktree", "add", "--detach", source, "HEAD", "-q"])
        try:
            (source / "local").mkdir(exist_ok=True)
            (source / "local/tools").symlink_to(ROOT / "local/tools")
            args.out.mkdir(parents=True, exist_ok=True)
            app = args.out.resolve() / APP_NAME
            if app.exists():
                shutil.rmtree(app)
            prefer_local_dotnet()
            split = dict(env, RecoveredMode="alc", RecoveredReference=str(source / "csgame/RecoveredStub/Recovered.dll"))
            run_editor([GODOT, "--headless", "--editor", "--path", source / "csgame", "--export-release", "macOS", app], env=split)
            if not app.is_dir():
                raise SystemExit("export produced no app bundle")
            # Godot can return success after the .NET publish step fails.
            if not any((app / "Contents/Resources").glob("data_*_macos_arm64/KatamariReroll.dll")):
                raise SystemExit("export produced no KatamariReroll.dll; check the Godot .NET build log above")
            # macOS keeps large blocks that the game has freed, up to 0.4 GB, unless its environment says otherwise.
            if plistlib.loads((app / "Contents/Info.plist").read_bytes()).get("LSEnvironment", {}).get("MallocLargeCache") != "0":
                raise SystemExit("the app's Info.plist lacks MallocLargeCache=0 (csgame/export_presets.cfg, additional_plist_content)")
        finally:
            run(["git", "-C", ROOT, "worktree", "remove", "--force", source])

    # 3. Native libraries.
    frameworks = app / "Contents/Frameworks"
    frameworks.mkdir(exist_ok=True)
    for library in ("libcleanroll.dylib", "librerollcore.dylib"):
        shutil.copy2(ROOT / "build/bin" / library, frameworks / library)
    # License notices beside the app's resources too (Settings → About shows
    # the same file).
    shutil.copy2(ROOT / "csgame/Licenses/THIRD-PARTY-NOTICES.txt", app / "Contents/Resources/THIRD-PARTY-NOTICES.txt")
    head = subprocess.check_output(["git", "-C", ROOT, "rev-parse", "--short", "HEAD"], text=True).strip()
    (args.out / "BUILD.txt").write_text(f"rocknreroll {head} macOS split export\n")
    finish(app, args, identity)


def finish(app, args, identity):
    # An app from before the correction, or one without the library, is not signed (--resign).
    libraries = list((app / "Contents/Resources").glob("data_*/GodotSharp.dll"))
    if not libraries:
        raise SystemExit(f"{app} has no GodotSharp.dll")
    for library in libraries:
        godotsharp_pin.verify(library.read_bytes(), library)
    for pack in (app / "Contents/Resources").glob("*.pck"):
        files = pack_files(pack)
        print(f"{pack.name}: {len(files)} files")
        if found := test_scenes(files):
            raise SystemExit("\n".join(found))
    # 3. Apple silicon only, sign; 4. notarize.
    apple_silicon_only(app)
    sign(app, identity)
    open_to_all(app)
    with open(args.out / "BUILD.txt", "a") as build:
        build.write(f"signed: {'ad hoc' if identity == '-' else identity}\n")
    if args.notarize:
        notarize(app, args.out.resolve(), args.profile, identity)
    print(f"exported {app}")


if __name__ == "__main__":
    main()
