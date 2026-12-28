#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.11"
# ///
"""Start an exported Mac app (tools/macos_export.py) as a new player would, headless.

  uv run tools/first_start_check.py "build/macos/Rock and Reroll.app" --reroll local/reroll

Three starts with an empty home whose name has spaces, accents, Japanese and an
emoji, and with REROLL where Steam for Mac should download it (below its own program, as
the client's code builds the path; the first-run contract tries setup's other place):
1. KATAMARI_REBUILD_FROM: the game code is rebuilt from REROLL and loaded.
2. Setup finds REROLL, builds everything, and Play goes on to the title.
3. The same home again, as if an older app had built its game code: only that is
   rebuilt, without a click, and the title follows.
None may crash, log an error or miss a step. The game is then stopped dead at the
title, as by a crash: its log file must hold everything up to there, with the
version macOS shows for the app. These starts are muted; one more has no options at all,
as a player's: its sound must be on (the Dummy driver plays it to nothing), and the same
start with a real device must be muted, because its home is not the account's. About a minute; the homes
(some 300 MB) are deleted. --home NAME tries another name for the home folder.
"""
import argparse
import json
import os
from pathlib import Path
import plistlib
import shutil
import subprocess
import tempfile
import time


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("app", type=Path)
    parser.add_argument("--reroll", type=Path, required=True)
    parser.add_argument("--home", default="ホーム é 😀 player one")
    parser.add_argument("--timeout", type=int, default=600)
    args = parser.parse_args()
    binary = next((args.app.resolve() / "Contents/MacOS").iterdir())
    reroll = args.reroll.resolve()
    failed = False
    with tempfile.TemporaryDirectory(prefix="rocknreroll-first-start-") as scratch:
        for name, extra, game_args, expected in (
            ("rebuild the game code", {"KATAMARI_REBUILD_FROM": str(reroll)}, ["--quit-after", "60", "--", "--mute"],
             ["[recovered] rebuilding", "[rebuild] compile", "[recovered] loaded"]),
            ("setup, then the title", {}, ["--", "--mute", "--qa-output", "QA", "--qa-build", "--trace-scenes", "--frames", "900"],
             ["[launcher] opening setup: first", "[recovered] loaded", "[scene] loaded Title"]),
            ("an app update", {}, ["--", "--mute", "--trace-scenes", "--frames", "900"],
             ["[launcher] opening setup: code", "[rebuild] compile", "[recovered] loaded", "[scene] loaded Title"]),
        ):
            home = Path(scratch) / args.home
            depot = home / "Library/Application Support/Steam/Steam.AppBundle/Steam/Contents/MacOS/steamapps/content/app_848350/depot_848351"
            record = home / "Library/Application Support/Rock and Reroll/game-data/build.json"
            if name == "an app update":
                record.write_text(json.dumps(json.loads(record.read_text()) | {"codeKey": "an older app"}))
            else:
                shutil.rmtree(home, ignore_errors=True)
                depot.parent.mkdir(parents=True)
                depot.symlink_to(reroll)
            # A player's environment: no development overrides, no .NET of their own, not started from a checkout.
            env = {k: v for k, v in os.environ.items() if not k.startswith(("KATAMARI_", "DOTNET"))}
            env.update(HOME=str(home), CFFIXED_USER_HOME=str(home), **extra)
            game_args = [str(Path(scratch) / "qa") if a == "QA" else a for a in game_args]
            run = subprocess.run([str(binary), "--headless", "--audio-driver", "Dummy", *game_args], env=env, cwd=scratch,
                                 stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=args.timeout)
            log = run.stdout.decode(errors="replace")
            problems = [f"exit {run.returncode}"] if run.returncode else []
            problems += [f"never printed {text!r}" for text in expected if text not in log]
            problems += [line for line in log.splitlines() if "xception" in line or line.startswith(("ERROR", "SCRIPT ERROR"))]
            print(f"{name}: {'FAIL' if problems else 'ok'}")
            if problems:
                failed = True
                print("\n".join("  " + p for p in problems[:20]) + "\n---\n" + log[-4000:])
        # The last home and environment again. Godot's own output goes nowhere: only the file counts.
        version = plistlib.loads((args.app / "Contents/Info.plist").read_bytes())["CFBundleShortVersionString"]
        logged = home / "Library/Application Support/Rock and Reroll/logs/godot.log"
        logged.unlink()
        game = subprocess.Popen([str(binary), "--headless", "--audio-driver", "Dummy", "--", "--mute", "--trace-scenes"], env=env, cwd=scratch,
                                stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            limit = time.monotonic() + 60
            while time.monotonic() < limit and not (logged.is_file() and b"[scene] loaded Title" in logged.read_bytes()):
                time.sleep(0.5)
        finally:
            game.kill()
            game.wait()
        log = logged.read_text(errors="replace") if logged.is_file() else ""
        problems = [f"the log file never held {text!r}" for text in (f"[launcher] version {version}\n", "[scene] loaded Title") if text not in log]
        print(f"the log after a crash: {'FAIL' if problems else 'ok'}")
        if problems:
            failed = True
            print("\n".join("  " + p for p in problems) + f"\n  ({len(log)} characters in {logged.name})")
        logged.unlink(missing_ok=True)
        game = subprocess.Popen([str(binary), "--headless", "--audio-driver", "Dummy"], env=env, cwd=scratch,
                                stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            limit = time.monotonic() + 60
            while time.monotonic() < limit and not (logged.is_file() and b"[audio] " in logged.read_bytes()):
                time.sleep(0.5)
        finally:
            game.kill()
            game.wait()
        said = [line for line in (logged.read_text(errors="replace") if logged.is_file() else "").splitlines() if line.startswith("[audio] ")]
        expected = "[audio] on to no device; one would be muted: HOME isn't this account's home, without --enable-audio"
        print(f"a player's start has sound: {'ok' if said == [expected] else 'FAIL'}")
        if said != [expected]:
            failed = True
            print(f"  it said {said}")
    raise SystemExit(1 if failed else 0)


if __name__ == "__main__":
    main()
