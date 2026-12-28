#!/usr/bin/env python3
"""Make or check csgame/RecoveredStub/Recovered.dll, the names-only reference
the split host compiles against, so builds without REROLL (public CI) work.

  uv run tools/recovered_stub.py           regenerate the stub, then check it
  uv run tools/recovered_stub.py --check   check the committed stub only

Needs local REROLL (local/reroll), because the stub is cut from the real
metadata-only Recovered.dll:
1. Build the development (monolithic) host, and from it the metadata-only
   Recovered.dll (tools/recovered-rebuild --metadata-only).
2. Build the split host against it, in a scratch worktree of the working tree
   (tracked changes included), so csgame/.godot is never replaced.
3. Cut the reference down to the names that host uses (tools/recovered-stub).
4. Check: the split host built against the stub must be byte-identical to
   the one built against the real reference (both without debug info, whose
   reference list differs by design).
"""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
DOTNET = ROOT / "local/tools/dotnet-10"
STUB = ROOT / "csgame/RecoveredStub/Recovered.dll"
LISTING = ROOT / "csgame/RecoveredStub/Recovered.api.txt"
HOST_OUTPUT = "csgame/.godot/mono/temp/bin/Debug"


def run(command, **kwargs):
    print("+", " ".join(map(str, command)), flush=True)
    subprocess.run(list(map(str, command)), check=True, **kwargs)


def environment():
    return dict(os.environ, DOTNET_ROOT=str(DOTNET), PATH=f"{DOTNET}{os.pathsep}{os.environ['PATH']}",
                DOTNET_NOLOGO="1", DOTNET_SKIP_FIRST_TIME_EXPERIENCE="1", __GODOT_SHELL_ENV_SET="1")


def reference_pack():
    return sorted((DOTNET / "packs/Microsoft.NETCore.App.Ref").glob("10.*"))[-1] / "ref/net10.0"


def real_reference(out, env):
    """The metadata-only Recovered.dll from local REROLL (macos_export's old step 1)."""
    dotnet = DOTNET / "dotnet"
    run([dotnet, "build", ROOT / "csgame/KatamariReroll.csproj", "-v", "q"], env=env)
    run([dotnet, "build", ROOT / "tools/recovered-rebuild", "-c", "Release", "-v", "q"], env=env)
    host_bin = ROOT / HOST_OUTPUT
    run([dotnet, ROOT / "tools/recovered-rebuild/bin/Release/net10.0/recovered-rebuild.dll",
         "--reroll", ROOT / "local/reroll", "--out", out,
         "--sources", ROOT / "csgame/recovered-sources.json", "--edits", ROOT / "csgame/patches/recovered.editlist.json",
         "--ref", host_bin / "KatamariReroll.dll", "--ref", host_bin / "GodotSharp.dll", "--ref", host_bin / "ZstdSharp.dll",
         "--metadata-only", "--runtime-dir", reference_pack()], env=env)
    return out / "Recovered.dll"


class Worktree:
    """A scratch worktree of the working tree's tracked files."""
    def __init__(self, path):
        self.path = path

    def __enter__(self):
        snapshot = subprocess.check_output(["git", "-C", ROOT, "stash", "create"], text=True).strip() or "HEAD"
        run(["git", "-C", ROOT, "worktree", "add", "--detach", self.path, snapshot, "-q"])
        (self.path / "local").mkdir(exist_ok=True)
        (self.path / "local/tools").symlink_to(ROOT / "local/tools")
        return self

    def __exit__(self, *exc):
        run(["git", "-C", ROOT, "worktree", "remove", "--force", self.path])

    def split_host(self, reference, env, debug=True):
        extra = [] if debug else ["-p:DebugType=none", "-p:DebugSymbols=false"]
        run([DOTNET / "dotnet", "build", self.path / "csgame/KatamariReroll.csproj", "--no-incremental", "-c", "Debug", "-v", "q",
             "-p:RecoveredMode=alc", f"-p:RecoveredReference={reference}", *extra], env=env)
        return (self.path / HOST_OUTPUT / "KatamariReroll.dll").read_bytes()


def check(worktree, real, env):
    expected = worktree.split_host(real, env, debug=False)
    actual = worktree.split_host(STUB, env, debug=False)
    if expected != actual:
        raise SystemExit(f"{STUB.relative_to(ROOT)} is stale: the split host builds differently against it; "
                         "run uv run tools/recovered_stub.py")
    print(f"stub check: the split host is byte-identical against {STUB.relative_to(ROOT)}")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--check", action="store_true", help="only check the committed stub")
    args = parser.parse_args()
    if not (ROOT / "local/reroll").is_dir():
        raise SystemExit("local/reroll is missing: the stub is made and checked from REROLL's own code")
    env = dict(environment())
    with tempfile.TemporaryDirectory(prefix="recovered-stub-") as scratch:
        scratch = Path(scratch)
        real = real_reference(scratch / "reference", env)
        with Worktree(scratch / "src") as worktree:
            if not args.check:
                worktree.split_host(real, env)
                run([DOTNET / "dotnet", "build", ROOT / "tools/recovered-stub", "-c", "Release", "-v", "q"], env=env)
                STUB.parent.mkdir(parents=True, exist_ok=True)
                run([DOTNET / "dotnet", ROOT / "tools/recovered-stub/bin/Release/net10.0/recovered-stub.dll",
                     "--host", worktree.path / HOST_OUTPUT / "KatamariReroll.dll", "--reference", real,
                     "--sources", worktree.path / "csgame", "--search", reference_pack(),
                     "--search", worktree.path / HOST_OUTPUT, "--out", STUB, "--listing", LISTING], env=env)
            check(worktree, real, env)


if __name__ == "__main__":
    main()
