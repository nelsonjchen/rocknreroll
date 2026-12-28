"""Start Godot's editor (every export does) with a throwaway home.

Opening the csgame project makes Godot create and touch its user folder, which
is the player's own "Rock and Reroll" folder with their saves. An export has no
business there, so the editor gets an empty home for that one process. Linked
from the real home: the export templates, the debug keystore (another one would
make an APK that can't update an installed app) and the keychains. The editor
settings (Android SDK and Java paths) are copied, since the editor writes them.
Only the editor's process is moved: uv, codesign and notarytool keep the real home.
"""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


def run_editor(command, env):
    """Run `command` (Godot and its arguments) with `env`, and raise if it fails."""
    command = list(map(str, command))
    if sys.platform != "darwin":
        print("+", *command, flush=True)
        subprocess.run(command, check=True, env=env)
        return
    import pwd
    # The account's home, even when this already runs in another one.
    real = Path(pwd.getpwuid(os.getuid()).pw_dir)
    # An Intel Python would start Godot under Rosetta, where the arm64 .NET can't load.
    if subprocess.run(["sysctl", "-n", "hw.optional.arm64"], capture_output=True, text=True).stdout.strip() == "1":
        command = ["arch", "-arm64", *command]
    with tempfile.TemporaryDirectory(prefix="rocknreroll-home-", ignore_cleanup_errors=True) as directory:
        home = Path(directory)
        library, godot = real / "Library", Path("Application Support/Godot")
        (home / "Library" / godot).mkdir(parents=True)
        for name in (godot / "export_templates", godot / "keystores", Path("Keychains")):
            if (library / name).is_dir():
                (home / "Library" / name).symlink_to(library / name)
        for settings in (library / godot).glob("editor_settings-*.tres"):
            shutil.copy2(settings, home / "Library" / godot)
        env = dict(env, HOME=str(home), CFFIXED_USER_HOME=str(home))
        # The shared caches stay where they are.
        env.setdefault("NUGET_PACKAGES", str(real / ".nuget/packages"))
        env.setdefault("GRADLE_USER_HOME", str(real / ".gradle"))
        print("+", *command, f"(home: {home})", flush=True)
        subprocess.run(command, check=True, env=env)
        made = sorted(p.name for p in (home / "Library/Application Support").iterdir() if p.name != "Godot")
        print(f"the editor's own user folder went to its throwaway home: {', '.join(made) or 'none made'}", flush=True)
