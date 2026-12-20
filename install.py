#!/usr/bin/env python3
"""Installs Grid Robotics for Space Engineers 2 (Windows, or Linux through Steam's Proton), without the Prototype Hub.
Nothing is written into the game's own folder.

  1. Copies the plugin folder (the DLL, Harmony and the game content in SdkMods) to %LOCALAPPDATA%\\SE2GridRobotics\\Mod.
     On Linux that is inside the game's Proton prefix (steamapps/compatdata/1133870/pfx): start the game once first.
  2. Puts a "Grid Robotics SE2 Prototype" shortcut on your Desktop (and, on Linux, in your applications menu) that starts the game
     through Steam with the plugin loaded (-plugins:).
  3. Shows the Steam launch option, if you would rather start the game from your Steam library.

Run from the repository after `python build.py`, or from an extracted release zip.
Uninstall: python install.py --uninstall
"""
import argparse
import os
import shutil
import subprocess
import sys
import tempfile
import urllib.parse
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE / "tools"))   # in the repository
sys.path.insert(0, str(HERE))             # in a release folder (rmtools.py sits beside this file)
from rmtools import SE2_APP, WINDOWS, Fail, game_local_appdata, put, remove, run_main, steam_exe, windows_path_in_game  # noqa: E402

PLAYER_FILES = {"install.py", "rmtools.py", "Install.bat", "Uninstall.bat", "install.ps1", "install.sh", "uninstall.sh", "__pycache__"}


def desktop() -> Path:
    if WINDOWS:
        import winreg
        try:
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders") as k:
                return Path(os.path.expandvars(winreg.QueryValueEx(k, "Desktop")[0]))
        except OSError:
            pass
    try:
        d = subprocess.run(["xdg-user-dir", "DESKTOP"], capture_output=True, text=True).stdout.strip()
        if d:
            return Path(d)
    except OSError:
        pass
    return Path.home() / "Desktop"


SHORTCUT = "Grid Robotics SE2 Prototype"  # the Desktop shortcut's name (before: OLD_SHORTCUT)
OLD_SHORTCUT = "Play Grid Robotics"


def shortcuts(names=(SHORTCUT, OLD_SHORTCUT)):
    d = desktop()
    out = [d / f"{n}{ext}" for n in names for ext in (".lnk", ".url", ".desktop")]
    if not WINDOWS:
        out.append(Path.home() / ".local" / "share" / "applications" / "gridrobotics.desktop")
    return out


def make_shortcut(arg: str):
    for old in shortcuts((OLD_SHORTCUT,)):   # (the shortcut under its old name)
        if old.exists() and old.parent == desktop():
            old.unlink()
    steam = steam_exe()
    if WINDOWS:
        lnk = desktop() / f"{SHORTCUT}.lnk"
        if steam:
            # Steam's own -applaunch starts the game through Steam with the mod (no prompt); Windows Script Host writes the .lnk
            def vb(s):
                return s.replace('"', '""')
            script = (f'Set s = CreateObject("WScript.Shell").CreateShortcut("{vb(str(lnk))}")\n'
                      f's.TargetPath = "{vb(steam)}"\n'
                      f's.Arguments = "-applaunch {SE2_APP} {vb(arg)}"\n'
                      's.Description = "Space Engineers 2 with Grid Robotics"\n'
                      's.Save\n')
            with tempfile.NamedTemporaryFile("w", suffix=".vbs", delete=False, encoding="utf-16") as f:
                f.write(script)
            try:
                ok = subprocess.run(["cscript", "//nologo", f.name], capture_output=True).returncode == 0
            finally:
                os.unlink(f.name)
            if ok and lnk.exists():
                return lnk
        # without Steam's path: a steam://run link (Steam asks once whether to allow the launch option)
        url = desktop() / f"{SHORTCUT}.url"
        put(url, f"[InternetShortcut]\r\nURL=steam://run/{SE2_APP}//{urllib.parse.quote(arg, safe='')}/\r\n")
        return url
    # Linux: a desktop entry that asks Steam to start the game (through Proton) with the launch option
    # (the game's path has no spaces here, so the argument goes without the quotes a Windows command line needs;
    # a desktop entry writes each backslash as four: once for the quoted argument, once for the file's string)
    exec_arg = arg.replace('"', "").replace("\\", "\\\\\\\\")
    entry = (f"[Desktop Entry]\nType=Application\nName={SHORTCUT}\nComment=Space Engineers 2 with Grid Robotics\n"
             f'Exec={steam or "steam"} -applaunch {SE2_APP} "{exec_arg}"\nIcon=steam\nTerminal=false\nCategories=Game;\n')
    apps = Path.home() / ".local" / "share" / "applications"
    apps.mkdir(parents=True, exist_ok=True)
    made = apps / "gridrobotics.desktop"
    put(made, entry)
    d = desktop()
    if d.exists():
        put(d / f"{SHORTCUT}.desktop", entry)
        os.chmod(d / f"{SHORTCUT}.desktop", 0o755)
        made = d / f"{SHORTCUT}.desktop"
    return made


def copy_to_clipboard(text: str) -> bool:
    for cmd in ([["clip"]] if WINDOWS else [["wl-copy"], ["xclip", "-selection", "clipboard"]]):
        try:
            if subprocess.run(cmd, input=text.encode("utf-16-le" if WINDOWS else "utf-8"), capture_output=True).returncode == 0:
                return True
        except OSError:
            continue
    return False


def main():
    ap = argparse.ArgumentParser(description="Installs Grid Robotics for Space Engineers 2.")
    ap.add_argument("--uninstall", action="store_true", help="remove the installed mod and its shortcuts")
    ap.add_argument("--source", help="the built mod folder (default: dist/SE2GridRobotics in the repository, or this folder)")
    a = ap.parse_args()

    root = game_local_appdata() / "SE2GridRobotics"
    target = root / "Mod"

    if a.uninstall:
        if target.exists():
            remove(target); print(f"Removed {target}")
        for s in shortcuts():
            if s.exists():
                s.unlink(); print(f"Removed {s}")
        print("If you added the Steam launch option, remove it in Steam: Space Engineers 2 > Properties > Launch Options.")
        print(r"Your log, tuning.ini and NPC designs stay in %APPDATA%\SpaceEngineers2\GridRobotics (delete that folder to remove them too).")
        return

    # where the built mod is: given, the repository's dist folder, or this folder (an extracted release zip)
    source = Path(a.source) if a.source else next((c for c in (HERE / "dist" / "SE2GridRobotics", HERE) if (c / "SE2GridRobotics.dll").exists()), None)
    if not source or not (source / "SE2GridRobotics.dll").exists():
        raise Fail("No built mod found. Run `python build.py` first (or run this from an extracted release zip).")

    remove(target)
    target.mkdir(parents=True)
    for f in source.iterdir():
        if f.name in PLAYER_FILES:
            continue
        (shutil.copytree if f.is_dir() else shutil.copy2)(f, target / f.name)
    print(f"Installed to {target}")
    if not (target / "SdkMods").exists():
        print("Note: this build has no game content (SdkMods); grid NPCs, beacons and NPC Spawners won't work.")

    arg = f'-plugins:"{windows_path_in_game(target / "SE2GridRobotics.dll")}"'
    print(f"Shortcut: {make_shortcut(arg)}")

    print()
    print("Or set it as a Steam launch option (Space Engineers 2 > Properties > Launch Options):")
    print(f"  {arg}")
    if copy_to_clipboard(arg):
        print("(copied to the clipboard)")
    print()
    print(f"In game: load or start a planet world, make the calls' beacons at a Gearforge and throw them from your hotbar. See README.txt in {target}.")


if __name__ == "__main__":
    run_main(main)
