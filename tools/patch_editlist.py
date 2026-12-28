#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.11"
# ///
"""Hash-anchored edit list: the public form of csgame/patches/recovered.patch.

recovered.patch is a unified diff, so its context and removed lines are the
decompiled original text. The edit list keeps only text we wrote. Each original
line it touches is named by line number and SHA-256, never by its text:

  {"file": "AppStart.cs", "at": 253,            # 1-based line in the pristine decompile
   "remove": {"count": 1, "sha256": "..."},     # hash of the removed lines (0 lines: hash of "")
   "anchor": {"before": "...", "after": "..."}, # hashes of the neighbouring original lines
   "insert": ["our line", ...]}                 # our text, without line endings

  uv run tools/patch_editlist.py export OUT.json  # recovered.patch -> edit list
  uv run tools/patch_editlist.py apply EDITS.json SRC DEST  # pristine decompile -> patched tree
      [--anchors-only]  # skip the whole-file hashes and rely on the anchors
  uv run tools/patch_editlist.py check             # round trip + leak report against the pristine selection

`check` also lists inserted lines that are nearly the original line they stand
by or replace (see near_copies). They are a warning: put our test on a line of
its own beside the untouched original, or call into csgame/Host, unless the line
is a declaration or a one-word fix. It reads the edit list only: a condition of
REROLL's that a host method takes over with a term changed (EscPause.MayAnswer,
FinishPress.Asked) is not counted.

The list also records the SHA-256 of each pristine file it edits
(`sources`). `apply` refuses to write anything when a file or edit hash does
not match, for example an
unknown REROLL build or a different decompiler version. `check` needs the
private working copy (local/cs-src).
"""

from __future__ import annotations

import argparse
import difflib
import hashlib
import json
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
WORK = ROOT / "local/cs-src"
PATCH = ROOT / "csgame/patches/recovered.patch"
FORMAT = "rocknreroll-editlist/1"
EOL = "\n"


def digest(lines: list[str]) -> str:
    return hashlib.sha256("".join(line + EOL for line in lines).encode()).hexdigest()


def read_lines(text: str) -> list[str]:
    if "\r" in text:
        raise ValueError("CRLF input is not supported; the pinned decompiler writes LF")
    lines = text.split(EOL)
    if lines and lines[-1] == "":
        lines.pop()
    return lines


def git(*args: str, cwd: Path, capture: bool = True) -> str:
    return subprocess.run(["git", "-C", str(cwd), *args], check=True, text=True,
                          capture_output=capture).stdout


def pristine_and_patched() -> tuple[dict[str, str], dict[str, str]]:
    """Pristine selection from the working copy's first commit, patched by recovered.patch in a scratch tree."""
    if not (WORK / ".git").is_dir():
        raise SystemExit(f"missing {WORK}: export and check need the project's private working copy")
    base = git("rev-list", "--max-parents=0", "HEAD", cwd=WORK).split()[0]
    names = [n for n in git("ls-tree", "-r", "--name-only", base, cwd=WORK).splitlines() if n.endswith(".cs")]
    pristine = {n: git("show", f"{base}:{n}", cwd=WORK) for n in names}
    with tempfile.TemporaryDirectory() as scratch:
        tree = Path(scratch)
        for name, text in pristine.items():
            (tree / name).parent.mkdir(parents=True, exist_ok=True)
            (tree / name).write_text(text)
        subprocess.run(["git", "apply", "--whitespace=nowarn", "--directory=", str(PATCH)], cwd=tree, check=True)
        patched = {n: (tree / n).read_text() for n in names}
    return pristine, patched


def build_edits(pristine: dict[str, str], patched: dict[str, str]) -> list[dict]:
    edits = []
    for name in sorted(pristine):
        if pristine[name] == patched[name]:
            continue
        old, new = read_lines(pristine[name]), read_lines(patched[name])
        matcher = difflib.SequenceMatcher(a=old, b=new, autojunk=False)
        for tag, i1, i2, j1, j2 in matcher.get_opcodes():
            if tag == "equal":
                continue
            edits.append({
                "file": name,
                "at": i1 + 1,
                "remove": {"count": i2 - i1, "sha256": digest(old[i1:i2])},
                "anchor": {"before": digest(old[i1 - 1:i1]) if i1 > 0 else None,
                           "after": digest(old[i2:i2 + 1]) if i2 < len(old) else None},
                "insert": new[j1:j2],
            })
    return edits


def matches(lines: list[str], start: int, edit: dict) -> bool:
    count = edit["remove"]["count"]
    if start < 0 or start + count > len(lines):
        return False
    if digest(lines[start:start + count]) != edit["remove"]["sha256"]:
        return False
    before, after = edit["anchor"]["before"], edit["anchor"]["after"]
    if before is not None and (start == 0 or digest(lines[start - 1:start]) != before):
        return False
    if before is None and start != 0:
        return False
    end = start + count
    if after is not None and (end >= len(lines) or digest(lines[end:end + 1]) != after):
        return False
    if after is None and end != len(lines):
        return False
    return True


def apply_file(text: str, edits: list[dict]) -> tuple[str, list[str]]:
    """Apply one file's edits bottom-up; return the new text and any failures."""
    lines = read_lines(text)
    failures = []
    for edit in sorted(edits, key=lambda e: e["at"], reverse=True):
        start = edit["at"] - 1
        if not matches(lines, start, edit):
            found = [i for i in range(len(lines) + 1) if matches(lines, i, edit)]
            if len(found) != 1:
                failures.append(f"{edit['file']}:{edit['at']}: {len(found)} matching positions")
                continue
            start = found[0]
        lines[start:start + edit["remove"]["count"]] = edit["insert"]
    return "".join(line + EOL for line in lines), failures


def apply_tree(document: dict, source: dict[str, str], anchors_only: bool = False) -> dict[str, str]:
    if document.get("format") != FORMAT:
        raise SystemExit(f"unsupported edit list format {document.get('format')!r}")
    if not anchors_only:
        changed = [n for n, h in document.get("sources", {}).items()
                   if n not in source or hashlib.sha256(source[n].encode()).hexdigest() != h]
        if changed:
            raise SystemExit("decompiled files differ from the expected ones; nothing written:\n  " + "\n  ".join(changed))
    by_file: dict[str, list[dict]] = {}
    for edit in document["edits"]:
        by_file.setdefault(edit["file"], []).append(edit)
    out, failures = dict(source), []
    for name, edits in by_file.items():
        if name not in source:
            failures.append(f"{name}: missing from the decompiled source")
            continue
        out[name], file_failures = apply_file(source[name], edits)
        failures += file_failures
    if failures:
        raise SystemExit("edit list does not match this decompile; nothing written:\n  " + "\n  ".join(failures))
    return out


def sources(pristine: dict[str, str], edits: list[dict]) -> dict[str, str]:
    return {n: hashlib.sha256(pristine[n].encode()).hexdigest() for n in sorted({e["file"] for e in edits})}


# Lines that carry no original expression: braces and bare keyword statements.
TRIVIAL = {"", "{", "}", "};", "else", "try", "default:", "break;", "continue;", "return;",
           "yield break;", "yield return null;"}


def leak_report(pristine: dict[str, str], edits: list[dict]) -> dict:
    """Inserted lines that are identical to some original line of the same file."""
    trivial = TRIVIAL
    seen: dict[str, set[str]] = {}
    total, copied = 0, []
    for edit in edits:
        originals = seen.setdefault(edit["file"], {l.strip() for l in read_lines(pristine[edit["file"]])})
        for line in edit["insert"]:
            total += 1
            if line.strip() not in trivial and line.strip() in originals:
                copied.append(f"{edit['file']}:{edit['at']}: {line.strip()}")
    return {"inserted_lines": total, "copied_original_lines": len(copied), "copied": copied}


NEAR = 0.9


def near_copies(pristine: dict[str, str], edits: list[dict]) -> list[dict]:
    """Inserted lines at least NEAR alike an original line they replace or stand within three lines of."""
    found = []
    for edit in edits:
        original, start = read_lines(pristine[edit["file"]]), edit["at"] - 1
        around = {l.strip() for l in original[max(0, start - 3):start + edit["remove"]["count"] + 3]} - TRIVIAL
        for line in (l.strip() for l in edit["insert"]):
            if line in TRIVIAL or len(line) < 12:
                continue
            matcher = difflib.SequenceMatcher(None, "", line, autojunk=False)
            best = 0.0
            for other in around:
                matcher.set_seq1(other)
                if matcher.quick_ratio() >= NEAR:
                    best = max(best, matcher.ratio())
            if best >= NEAR:
                found.append({"file": edit["file"], "at": edit["at"], "alike": round(best, 2), "line": line})
    return found


def cmd_export(args: argparse.Namespace) -> int:
    pristine, patched = pristine_and_patched()
    edits = build_edits(pristine, patched)
    document = {"format": FORMAT, "source": "csgame/patches/recovered.patch",
                "patch_sha256": hashlib.sha256(PATCH.read_bytes()).hexdigest(),
                "sources": sources(pristine, edits), "edits": edits}
    Path(args.out).write_text(json.dumps(document, indent=1, ensure_ascii=False) + "\n")
    print(f"wrote {args.out}: {len(edits)} edits in {len(document['sources'])} files")
    return 0


def cmd_apply(args: argparse.Namespace) -> int:
    document = json.loads(Path(args.edits).read_text())
    src, dest = Path(args.src), Path(args.dest)
    names = {e["file"] for e in document["edits"]}
    source = {n: (src / n).read_text() for n in names if (src / n).is_file()}
    result = apply_tree(document, source, args.anchors_only)
    for name, text in result.items():
        (dest / name).parent.mkdir(parents=True, exist_ok=True)
        (dest / name).write_text(text)
    print(f"applied {len(document['edits'])} edits to {len(result)} files in {dest}")
    return 0


def cmd_check(_: argparse.Namespace) -> int:
    pristine, patched = pristine_and_patched()
    edits = build_edits(pristine, patched)
    document = {"format": FORMAT, "sources": sources(pristine, edits), "edits": edits}
    rebuilt = apply_tree(json.loads(json.dumps(document)), pristine)
    wrong = [n for n in pristine if rebuilt[n] != patched[n]]
    serialized = json.dumps(document, ensure_ascii=False)
    removed_text_leaks = 0
    for edit in edits:
        start = edit["at"] - 1
        for line in read_lines(pristine[edit["file"]])[start:start + edit["remove"]["count"]]:
            if line.strip() not in TRIVIAL and line.strip() not in {l.strip() for l in edit["insert"]} and json.dumps(line)[1:-1] in serialized:
                removed_text_leaks += 1
    report = leak_report(pristine, edits)
    near = near_copies(pristine, edits)
    print(json.dumps({"files": len({e['file'] for e in edits}), "edits": len(edits),
                      "round_trip_mismatched_files": wrong,
                      "removed_lines_present_verbatim": removed_text_leaks,
                      "inserted_lines": report["inserted_lines"],
                      "inserted_lines_identical_to_an_original_line": report["copied_original_lines"],
                      "inserted_lines_nearly_an_original_line": len(near)}, indent=1))
    for line in report["copied"]:
        print("  copied:", line)
    for hit in near:
        print(f"  near copy: {hit['file']}:{hit['at']} {hit['alike']:.2f} {hit['line'][:140]}")
    return 1 if wrong else 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    export = commands.add_parser("export")
    export.add_argument("out")
    export.set_defaults(run=cmd_export)
    apply = commands.add_parser("apply")
    apply.add_argument("edits")
    apply.add_argument("src")
    apply.add_argument("dest")
    apply.add_argument("--anchors-only", action="store_true")
    apply.set_defaults(run=cmd_apply)
    commands.add_parser("check").set_defaults(run=cmd_check)
    args = parser.parse_args()
    return args.run(args)


if __name__ == "__main__":
    raise SystemExit(main())
