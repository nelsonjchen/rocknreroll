"""Make the local Godot .NET editor use the project's own .NET SDK on a Mac.

Godot's SDK finder takes /usr/local/share/dotnet/dotnet before PATH, so an old
system-wide .NET there hides local/tools/dotnet-10 and every export fails.
Only that candidate is disabled, in the local editor's GodotTools.dll; Godot
then falls back to PATH. The original DLL is kept beside the tools, and no
system SDK is changed. A Mac without a system-wide .NET needs no change.
"""
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
GODOT_TOOLS = ROOT / "local/tools/godot-mono-4.8/Godot_mono.app/Contents/Resources/GodotSharp/Tools/GodotTools.dll"
BACKUP = ROOT / "local/tools/godot-4.8-dotnet-path-backup"
SYSTEM_DOTNET = "/usr/local/share/dotnet/dotnet"


def prefer_local_dotnet():
    if not Path(SYSTEM_DOTNET).exists():
        return
    before = GODOT_TOOLS.read_bytes()
    old = SYSTEM_DOTNET.encode("utf-16le")
    replacement = SYSTEM_DOTNET.replace("/usr/", "/xxx/").encode("utf-16le")
    if before.count(replacement) == 1:
        return
    if before.count(old) != 1:
        raise RuntimeError("Unsupported Godot SDK finder; do not patch an unknown tool version")
    BACKUP.mkdir(exist_ok=True)
    original = BACKUP / "GodotTools.dll"
    if original.exists() and original.read_bytes() != before:
        raise RuntimeError("Preserved Godot tool backup differs; inspect before updating")
    original.write_bytes(before)
    staged = GODOT_TOOLS.with_suffix(".dll.new")
    staged.write_bytes(before.replace(old, replacement))
    staged.replace(GODOT_TOOLS)
