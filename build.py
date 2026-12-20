#!/usr/bin/env python3
"""Builds Grid Robotics from source (Windows or Linux).

Output:
  dist/SE2GridRobotics/               the mod, ready to play (point the -plugins: launch option at its DLL)
  dist/SE2GridRobotics-<version>.zip  the same folder zipped, for a GitHub release

Needs: Python 3.9+ and Space Engineers 2 installed through Steam. No .NET SDK: the plugin is compiled with the game's
own C# compiler (its Roslyn, tools/Compiler) on the .NET runtime the game installs, against the game's own DLLs
(nothing from the game is ever copied into the output). The game content (the grid NPCs' puppet, the beacon and the
NPC Spawner) also needs the Space Engineers 2 Mod SDK (Steam tool); without it the plugin is still built.

Usage:  python build.py                    (finds the game through Steam)
        python build.py --game2 "<Steam library>/steamapps/common/SpaceEngineers2/Game2"
        python build.py --no-sdk-content   (skip the Mod SDK content)
"""
import argparse
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent / "tools"))
from rmtools import ROOT, Fail, compile_cs, find_dotnet, find_game2, put, read_text, remove, run_main  # noqa: E402
import sheets  # noqa: E402
import script_build  # noqa: E402

# players install from the zip with Python 3: install.py (assets/player: Install.bat and Uninstall.bat run it on a
# double-click on Windows; install.sh and uninstall.sh on Linux). No PowerShell
PLAYER_FILES = ("install.py", "install.sh", "uninstall.sh")


def game_build(game2: Path) -> str | None:
    """The game build the plugin is compiled against (Game2.Simulation.dll's file version), for the launcher's check."""
    dll = game2 / "Game2.Simulation.dll"
    if not dll.exists() or sys.platform != "win32":
        return None
    try:
        out = subprocess.run(["powershell", "-NoProfile", "-Command", f"(Get-Item -LiteralPath '{dll}').VersionInfo.FileVersion"],
                             capture_output=True, text=True, timeout=60).stdout.strip()
        return out or None
    except (OSError, subprocess.SubprocessError):
        return None


def main():
    ap = argparse.ArgumentParser(description="Builds Grid Robotics from source.")
    ap.add_argument("--game2", help="Space Engineers 2's Game2 folder (default: SE2_GAME2 or found through Steam)")
    ap.add_argument("--no-sdk-content", action="store_true", help="skip the Mod SDK content (the puppet, the beacon, the NPC Spawner)")
    a = ap.parse_args()

    game2 = find_game2(a.game2)
    print(f"Space Engineers 2: {game2}")
    dotnet = find_dotnet()
    print(f".NET runtime: {dotnet}")

    # 1) The design sheets generate the data the mod reads (Sheets.g.cs); a broken sheet stops the build here.
    if not sheets.run(ROOT / "design" / "sheets", ROOT / "src" / "GridRobotics" / "Generated" / "Sheets.g.cs"):
        raise Fail("Design sheets failed their checks (see above).")

    # 1b) The plugin's copies of scripted Workshop mods (src/GravityWaves, src/HostileShips, src/TankTreads), compiled as the game compiles a
    #     mod's scripts.
    gravity = script_build.build(dotnet, game2)

    # 2) The plugin, as GridRobotics.csproj describes it (its game references, version, warnings): compiled with the game's
    #    own C# compiler, so no .NET SDK is needed (the csproj still builds with one, in an IDE).
    proj = ROOT / "src" / "GridRobotics" / "GridRobotics.csproj"
    root = ET.parse(proj).getroot()
    prop = lambda tag: next((e.text for e in root.iter(tag) if e.text), None)
    version = prop("Version")
    game_refs = [e.get("Include") for e in root.iter("Reference") if "$(Game2)" in (e.findtext("HintPath") or "")]
    print(f"Compiling Grid Robotics {version} with the game's C# compiler")
    if not compile_cs(dotnet, game2, ROOT / "src" / "GridRobotics", ROOT / "src" / "GridRobotics" / "bin" / "Release" / "net9.0" / "SE2GridRobotics.dll",
                      "SE2GridRobotics", refs=[ROOT / "lib" / "0Harmony.dll", *gravity], game_refs=game_refs, version=version,
                      unsafe=(prop("AllowUnsafeBlocks") or "").lower() == "true", x64=prop("PlatformTarget") == "x64",
                      nowarn=[w.strip() for w in (prop("NoWarn") or "").split(";") if w.strip()],
                      pathmap=f"{ROOT}=/GridRobotics/"):
        raise Fail("Build failed.")

    # 3) The mod folder: plugin + Harmony + notices. Sounds are the game's own audio events (design/sheets/sounds.json).
    bin_dir = ROOT / "src" / "GridRobotics" / "bin" / "Release" / "net9.0"
    out = ROOT / "dist" / "SE2GridRobotics"
    remove(out)
    out.mkdir(parents=True)
    shutil.copy2(bin_dir / "SE2GridRobotics.dll", out)
    shutil.copy2(ROOT / "lib" / "0Harmony.dll", out)
    for g in gravity:
        shutil.copy2(g, out)
    shutil.copy2(ROOT / "assets" / "0Harmony-LICENSE.txt", out)
    shutil.copy2(ROOT / "THIRD-PARTY.txt", out)
    for f in (ROOT / "assets" / "player").iterdir():
        shutil.copy2(f, out)
    for f in PLAYER_FILES:
        shutil.copy2(ROOT / f, out)
    shutil.copy2(ROOT / "tools" / "rmtools.py", out)   # install.py's helpers
    built = game_build(game2)
    if built:
        put(out / "built-for.txt", built + "\n")   # (the game build it was made for: an older one refuses it)
    put(out / "README.txt", read_text(ROOT / "assets" / "README.txt").replace("{version}", version))

    # 3b) Game content built with the Space Engineers 2 Mod SDK (the grid NPCs' puppet, the orbital beacon, the NPC Spawner),
    # beside the DLL (the plugin's folder is self-contained), when the SDK is installed.
    if not a.no_sdk_content:
        sdk_content = out / "SdkMods" / "GridRobotics"
        try:
            sys.path.insert(0, str(ROOT / "tools" / "robot"))
            import build_robot_mod
            build_robot_mod.build(publish=sdk_content, game=str(game2.parent))
        except Fail as e:
            print(f"Game content skipped: {e}")
        if not (sdk_content / "GridRobotics.vrgproj").exists():
            print("Grid Robotics game content not built (Mod SDK missing or its build failed); grid NPCs, beacons and NPC Spawners won't work.")

    # 4) Release zip.
    zpath = ROOT / "dist" / f"SE2GridRobotics-{version}.zip"
    zpath.unlink(missing_ok=True)
    with zipfile.ZipFile(zpath, "w", zipfile.ZIP_DEFLATED) as z:
        for f in sorted(out.rglob("*")):
            z.write(f, f.relative_to(out).as_posix())
    print()
    print(f"Built Grid Robotics {version}")
    print(f"  mod folder: {out}")
    print(f"  zip:        {zpath} ({zpath.stat().st_size / 1048576:.1f} MB)")
    print("Next: python install.py (or double-click Install.bat in the mod folder; Linux: ./install.sh)")


if __name__ == "__main__":
    run_main(main)
