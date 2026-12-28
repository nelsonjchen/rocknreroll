#!/usr/bin/env python3
# /// script
# requires-python = ">=3.11"
# ///
"""Make the Windows installer from the Windows release zip.

  uv run tools/windows_installer.py --host USER@PC
  uv run tools/windows_installer.py --host USER@PC --zip Rock-and-Reroll-0.1.0-windows-x64.zip --out DIR

Inno Setup runs on Windows only, so this sends the zip's files to a 64-bit Windows PC over ssh (OpenSSH server,
nothing else needed there), compiles tools/windows/installer.iss and brings back
Rock-and-Reroll-VERSION-windows-x64-setup.exe with its .sha256. It builds nothing of the game itself.

- The version comes from csgame/project.godot, the app's name and what a release must contain from
  tools/windows_export.py, and the list of installed files from the zip.
- Everything on the PC happens in one folder (--folder, default %LOCALAPPDATA%\\rocknreroll-installer), which is
  removed at the end unless --keep is given.
- Inno Setup: the version pinned below is downloaded into that folder, checked (SHA-256 and digital signature) and
  unpacked in its portable mode: no shortcut, no registry entry, no administrator. --iscc uses an installed one.
- The same zip and the same Inno Setup give the same installer, byte for byte.

--test NAME makes a build to try out: it installs as NAME, with its own registry entry, and its uninstaller only
knows the data folder "NAME". Never try an uninstaller on a PC with real saves in any other way.
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import re
import shutil
import subprocess
import tempfile
import uuid
import zipfile
from pathlib import Path

from windows_export import APP_NAME, EXE, ICON, PE, ROOT, RT_VERSION, ZIP_NAME, check_release

SOURCE = ROOT / "tools/windows"
FILE_LIST = "installed-files.txt"
INNO_VERSION = "7.1.1"
INNO_URL = "https://github.com/jrsoftware/issrc/releases/download/is-7_1_1/innosetup-7.1.1-x64.exe"
INNO_SHA256 = "8a5a6711c3766a6e5fb74f280ba0e3551e719ce94538d901fdbd1f8f9920b3f0"
INNO_SIGNER = "Pyrsys B.V."
MARKER = "made-by-windows_installer.txt"


def setting(name: str) -> str:
    """One quoted value of csgame/project.godot."""
    found = re.findall(rf'^{re.escape(name)}="([^"]+)"$', (ROOT / "csgame/project.godot").read_text(), re.M)
    if len(found) != 1:
        raise SystemExit(f"csgame/project.godot has {len(found)} {name} lines")
    return found[0]


class Pc:
    def __init__(self, host: str):
        self.host = host

    def ps(self, script: str) -> str:
        """Run PowerShell there; the first error stops it."""
        text = "$ProgressPreference='SilentlyContinue'; $ErrorActionPreference='Stop'\n" \
               "[Console]::OutputEncoding=[Text.Encoding]::UTF8\n" + script
        result = subprocess.run(["ssh", "-o", "BatchMode=yes", self.host, "powershell -NoProfile -NonInteractive -EncodedCommand "
                                 + base64.b64encode(text.encode("utf-16-le")).decode()],
                                stdin=subprocess.DEVNULL, capture_output=True, text=True)
        if result.returncode:
            raise SystemExit(f"{self.host} failed ({result.returncode}):\n{result.stdout[-4000:]}\n{result.stderr[-4000:]}")
        return result.stdout.strip()

    def send(self, folder: Path, to: str):
        tar = subprocess.Popen(["tar", "--no-mac-metadata", "--no-xattrs", "-czf", "-", "-C", folder, "."], stdout=subprocess.PIPE)
        subprocess.run(["ssh", "-o", "BatchMode=yes", self.host, f'tar -xzf - -C "{to}"'], stdin=tar.stdout, check=True)
        if tar.wait():
            raise SystemExit("tar failed")

    def fetch(self, path: str, to: Path):
        subprocess.run(["scp", "-q", "-o", "BatchMode=yes", f"{self.host}:{path.replace(chr(92), '/')}", to], check=True)


def unpack(archive: Path, version: str, folder: Path) -> str:
    """The zip's app folder in `folder`, with its file list. Returns the date of its newest file."""
    checksum = archive.with_name(archive.name + ".sha256")
    digest = hashlib.sha256(archive.read_bytes()).hexdigest()
    if checksum.is_file() and checksum.read_text().split()[0] != digest:
        raise SystemExit(f"{archive} is not the file that {checksum.name} describes")
    print(f"{archive.name}: sha256 {digest}")
    with zipfile.ZipFile(archive) as source:
        entries = [entry for entry in source.infolist() if not entry.is_dir()]
        if bad := [e.filename for e in entries if not e.filename.startswith(APP_NAME + "/") or ".." in e.filename.split("/")]:
            raise SystemExit(f"not a release zip: {bad[:5]}")
        source.extractall(folder)
    app = folder / APP_NAME
    problems = check_release(app)
    if not any(version.encode("utf-16-le") + b"\0\0" in r for r in PE(app / EXE).resources().get(RT_VERSION, [])):
        problems.append(f"{EXE} is not version {version}, the one in csgame/project.godot")
    if problems:
        raise SystemExit("\n".join(problems))
    names = sorted(e.filename.removeprefix(APP_NAME + "/").replace("/", "\\") for e in entries)
    (app / FILE_LIST).write_text("".join(name + "\r\n" for name in [*names, FILE_LIST]), encoding="utf-8", newline="")
    print(f"{len(names)} files, version {version}")
    return "%04d-%02d-%02d" % max(e.date_time for e in entries)[:3]


def get_inno(pc: Pc, folder: str) -> str:
    """Inno Setup in the PC's folder. Returns ISCC.exe's path there."""
    iscc = rf"{folder}\inno\ISCC.exe"
    print(pc.ps(f"""
if (!(Test-Path -LiteralPath '{iscc}')) {{
  $setup = '{folder}\\innosetup.exe'
  & curl.exe -sSfL --retry 5 -o $setup '{INNO_URL}'
  if ($LASTEXITCODE) {{ throw 'the download of Inno Setup failed' }}
  $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $setup).Hash
  if ($hash -ne '{INNO_SHA256}') {{ throw "Inno Setup's SHA-256 is $hash" }}
  $signature = Get-AuthenticodeSignature -LiteralPath $setup
  $signer = $signature.SignerCertificate.GetNameInfo('SimpleName', $false)
  if ($signature.Status -ne 'Valid' -or $signer -ne '{INNO_SIGNER}') {{ throw "Inno Setup's signature: $($signature.Status), $signer" }}
  $run = Start-Process -Wait -PassThru -FilePath $setup -ArgumentList '/PORTABLE=1','/CURRENTUSER','/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/DIR="{folder}\\inno"'
  if ($run.ExitCode) {{ throw "Inno Setup's installer ended with $($run.ExitCode)" }}
  "Inno Setup {INNO_VERSION}: SHA-256 $hash, signature $($signature.Status), $signer"
}}"""))
    return iscc


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--host", required=True, help="the Windows PC, as ssh takes it")
    parser.add_argument("--zip", type=Path, default=ROOT / "build/windows/release" / ZIP_NAME, help="the release zip (tools/windows_export.py)")
    parser.add_argument("--out", type=Path, default=ROOT / "build/windows/release", help="where the installer goes on this machine")
    parser.add_argument("--folder", help=r"work folder on the PC (default %%LOCALAPPDATA%%\rocknreroll-installer)")
    parser.add_argument("--iscc", help="path of an installed ISCC.exe on the PC, instead of the pinned Inno Setup")
    parser.add_argument("--keep", action="store_true", help="leave the work folder, with Inno Setup in it, on the PC")
    parser.add_argument("--test", metavar="NAME", help="a build to try out, which can't touch a real install or its data")
    parser.add_argument("--define", action="append", default=[], metavar="NAME=VALUE", help="with --test: set another define of installer.iss")
    args = parser.parse_args()
    if args.test == APP_NAME:
        parser.error("--test needs another name than the app's own")
    if args.define and not args.test:
        parser.error("--define is for --test builds")
    version = setting("config/version")
    if not re.fullmatch(r"\d+\.\d+\.\d+", version):
        raise SystemExit(f"version {version}: the installer compares versions as three numbers")
    defines = {"Version": version, "AppName": APP_NAME, "DataName": setting("config/custom_user_dir_name"),
               "OutName": f"{APP_NAME.replace(' ', '-')}-{version}-windows-x64-setup"}
    if args.test:
        test_id = "{" + str(uuid.uuid5(uuid.NAMESPACE_URL, args.test)).upper() + "}"
        defines |= {"AppId": test_id, "AppName": args.test, "DataName": args.test, "OutName": args.test.replace(" ", "-") + "-setup"}
        defines |= dict(d.split("=", 1) for d in args.define)
    name = defines["OutName"] + ".exe"

    pc = Pc(args.host)
    folder = args.folder or pc.ps(r"Join-Path $env:LOCALAPPDATA 'rocknreroll-installer'")
    if not re.fullmatch(r"[A-Za-z]:(\\[\w .-]+)+", folder):
        raise SystemExit(f"unusable --folder {folder}")
    pc.ps(f"""
if ((Test-Path -LiteralPath '{folder}') -and !(Test-Path -LiteralPath '{folder}\\{MARKER}')) {{ throw '{folder} exists and is not from this tool' }}
New-Item -ItemType Directory -Force '{folder}' | Out-Null
Set-Content -LiteralPath '{folder}\\{MARKER}' 'tools/windows_installer.py removes this folder'
foreach ($old in 'input', 'output') {{
  if (Test-Path -LiteralPath "{folder}\\$old") {{ Remove-Item -Recurse -Force -LiteralPath "{folder}\\$old" }}
  New-Item -ItemType Directory "{folder}\\$old" | Out-Null }}""")
    try:
        with tempfile.TemporaryDirectory(prefix="rocknreroll-installer-") as scratch:
            scratch = Path(scratch)
            stamp = unpack(args.zip.resolve(), version, scratch)
            (scratch / APP_NAME).rename(scratch / "app")
            (scratch / "art").mkdir()
            for picture in (ICON, SOURCE / "wizard.png", SOURCE / "wizard-small.png"):
                shutil.copy(picture, scratch / "art")
            # Inno Setup takes a file without a byte order mark for UTF-8 too, but say so.
            (scratch / "installer.iss").write_text((SOURCE / "installer.iss").read_text("utf-8"), encoding="utf-8-sig", newline="\r\n")
            pc.send(scratch, folder + r"\input")
        defines |= {"Stamp": defines.get("Stamp", stamp), "Payload": folder + r"\input\app", "Art": folder + r"\input\art", "Out": folder + r"\output"}
        iscc = args.iscc or get_inno(pc, folder)
        options = " ".join("'/D{}={}'".format(key, value.replace("'", "''")) for key, value in defines.items())
        print(pc.ps(f"""
$ErrorActionPreference = 'Continue'
& '{iscc}' --version
& '{iscc}' /Qp {options} '{folder}\\input\\installer.iss' 2>&1 | % {{ "$_" }} | Select-Object -Last 25
exit $LASTEXITCODE"""))
        args.out.mkdir(parents=True, exist_ok=True)
        installer = args.out / name
        pc.fetch(rf"{folder}\output\{name}", installer)
        digest = hashlib.sha256(installer.read_bytes()).hexdigest()
        if pc.ps(f"(Get-FileHash -Algorithm SHA256 -LiteralPath '{folder}\\output\\{name}').Hash").lower() != digest:
            raise SystemExit(f"{name} changed on its way back")
        installer.with_name(name + ".sha256").write_text(f"{digest}  {name}\n")
        print(f"installer {installer} ({installer.stat().st_size} bytes, sha256 {digest})")
    finally:
        if not args.keep:
            pc.ps(f"Remove-Item -Recurse -Force -LiteralPath '{folder}'")


if __name__ == "__main__":
    main()
