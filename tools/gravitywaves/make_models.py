#!/usr/bin/env python3
"""Makes the Gravity Waves content the plugin carries (the Gravity Wave Gun, the Tractor Beam Turret, the Ship Gravity
Wave Gun) from your own copy of the game, then copies it into sdkmod/GridRobotics/Assets.

This folder is a copy of the Gravity Waves mod's own model tools (tools/gravitywaves/tools, laid out as in that mod's
workspace, so they run unchanged). Their models are made from the game's own (the Mod SDK's copy of its content), so the
results are not kept in this repository. Each forge runs in Blender, each make script in Python; then
tools/sync_script_mods.py --content-only copies the three content folders into the plugin's, with ids of its own.

Usage:  python tools/gravitywaves/make_models.py [--blender <blender.exe>] [--sdk "<Space Engineers 2 - Mod SDK folder>"]
                                                 [--workspace <folder>] [--no-sync]
"""
import argparse
import os
import shutil
import subprocess
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent   # the plugin's repository

STEPS = [   # (Blender?, script, its arguments): the order the mod's own tools ask for
    (True, "tools/gravity/forge_gravity_gun.py", ["sdkmod/GravityWaves/Assets/GravityWaveGun"]),
    (False, "tools/gravity/tint_icons.py", []),
    (False, "tools/gravity/make_gravity_gun.py", []),
    (True, "tools/tractor/forge_tractor_turret.py", ["sdkmod/GravityWaves/Assets/TractorTurret"]),
    (False, "tools/tractor/make_tractor_turret.py", []),
    (True, "tools/shipgun/forge_ship_gravity_gun.py", ["sdkmod/GravityWaves/Assets/ShipGravityGun"]),
    (False, "tools/shipgun/make_ship_gravity_gun.py", []),
]


def find_blender(given):
    for c in (given, os.environ.get("BLENDER")):
        if c and Path(c).is_file():
            return c
    found = shutil.which("blender")
    if found:
        return found
    for c in (r"C:\Program Files (x86)\Steam\steamapps\common\Blender\blender.exe", r"C:\Program Files\Steam\steamapps\common\Blender\blender.exe"):
        if Path(c).is_file():
            return c
    sys.exit("Blender not found: pass --blender <blender.exe> or set BLENDER")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--blender")
    ap.add_argument("--sdk", help="the Space Engineers 2 Mod SDK's folder (default: found through Steam)")
    ap.add_argument("--workspace", default=str(HERE), help="the Gravity Waves tools' workspace (default: this folder)")
    ap.add_argument("--no-sync", action="store_true", help="make the content only; don't copy it into the plugin's")
    a = ap.parse_args()
    ws = Path(a.workspace).resolve()
    blender = find_blender(a.blender)
    # (the make scripts also write the ids the mod's scripts know its content by, there: not copied, the plugin's are in src/)
    (ws / "sdkmod" / "GravityWaves" / "Scripts" / "Simulation").mkdir(parents=True, exist_ok=True)
    sdk = ["--sdk", a.sdk] if a.sdk else []
    for in_blender, script, args in STEPS:
        if in_blender:
            cmd = [blender, "--background", "--factory-startup", "--python", str(ws / script), "--", *[str(ws / x) for x in args], *sdk]
        else:
            cmd = [sys.executable, str(ws / script), *sdk]
        print(f"== {script}", flush=True)
        (ws / args[0]).mkdir(parents=True, exist_ok=True) if args else None
        r = subprocess.run(cmd, cwd=ws)
        if r.returncode != 0:
            sys.exit(f"{script} failed ({r.returncode})")
    if a.no_sync:
        print(f"made in {ws / 'sdkmod' / 'GravityWaves' / 'Assets'}")
        return
    r = subprocess.run([sys.executable, str(ROOT / "tools" / "sync_script_mods.py"), "gravity_waves", "--from", str(ws), "--content-only", *sdk], cwd=ROOT)
    if r.returncode != 0:
        sys.exit("tools/sync_script_mods.py failed")


if __name__ == "__main__":
    main()
