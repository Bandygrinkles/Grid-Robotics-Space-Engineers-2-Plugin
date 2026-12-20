#!/usr/bin/env python3
"""Writes the NPC Spawner block's Mod SDK content (sdkmod/GridRobotics/Assets/NpcSpawner).

The NPC Spawner is Space Engineers 2's own Timer Block (Blocks/Timer/50) under another name: the same model, the same
recipe (so the same materials, build time and durability), the same fracture pieces (it breaks apart like a timer),
the same timer (duration, start, stop, trigger now, its toolbar of actions). It gets a block kind of its own, "NPC
Spawner", in the Timer's block group (build menu: Automation > Inputs, beside the Timer Block). The plugin
(Game/NpcSpawner.cs) spawns NPCs on top of it each time its timer fires.

Usage:  python tools/spawner/make_spawner_mod.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
Then build with tools/robot/build_robot_mod.py (the whole sdkmod/GridRobotics project; build.py does this).
"""
import argparse
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_json, read_text, run_main, stable_id, swap, to_json  # noqa: E402

# the mod's own ids (fixed: the plugin knows Powerable and Kind)
ID = {k: stable_id("npc-spawner:" + k) for k in (
    "Folder", "Binding", "ServerPrefab", "ServerComp", "ClientPrefab", "ClientComp", "Powerable", "Kind", "KindGroupKey")}
# the Timer Block's ids the copies start from
V = dict(
    Binding="ef424150-fe16-4098-980f-90cfa7f08f94",
    ServerPrefab="598c333c-06f0-4df7-9874-27cf3c586ff5",
    ServerComp="1b539a1f-73a4-408d-907a-47e2351d97ce",
    ClientPrefab="93804187-d101-43a9-a3dc-a6399d0af74a",
    ClientComp="edf1056d-136d-486d-80d6-2096b6e1d674",
    Powerable="d43f2bae-477f-4e4a-b40a-bad8ffa3f2ab",
    TimerGroup="afe584d6-c210-4c0c-b13d-2045f857bdbb",   # the build menu's Timer group (Automation > Inputs)
)


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    timer = sdk / "GameData" / "Vanilla" / "Assets" / "Blocks" / "Timer" / "50"
    if not (timer / "Timer50.partialdef").exists():
        raise Fail(f"Mod SDK game data not found under {sdk}")
    assets = ROOT / "sdkmod" / "GridRobotics" / "Assets" / "NpcSpawner"
    assets.mkdir(parents=True, exist_ok=True)
    meta(assets, ID["Folder"])

    # the timer's prefabs and compositions, every id of them swapped for the spawner's (the block model, its fracture
    # pieces, its indicator and its timer stay the Timer's own)
    mapping = {V[k]: ID[k] for k in ("Binding", "ServerPrefab", "ServerComp", "ClientPrefab", "ClientComp", "Powerable")}
    for src, (dst, i) in {
        "Timer50.partialdef": ("NpcSpawner.partialdef", ID["Binding"]),
        "Timer50_Server.partialdef": ("NpcSpawner_Server.partialdef", ID["ServerPrefab"]),
        "Timer50_ServerComposition.partialdef": ("NpcSpawner_ServerComposition.partialdef", ID["ServerComp"]),
        "Timer50_Client.partialdef": ("NpcSpawner_Client.partialdef", ID["ClientPrefab"]),
        "Timer50_ClientComposition.partialdef": ("NpcSpawner_ClientComposition.partialdef", ID["ClientComp"]),
    }.items():
        put(assets / dst, swap(read_text(timer / src), mapping))
        meta(assets / dst, i)

    # its block definition: the Timer's (same recipe, PCU, power), named NPC Spawner, of its own block kind
    pw = read_json(timer / "Timer50_TimerPowerableBlockDefinition.partialdef")
    m = pw["$Value"]["Manipulator"]
    m["Guid"] = ID["Powerable"]
    m["UIData"]["Name"] = "NPC Spawner"
    m["BlockKind"] = ID["Kind"]
    f = assets / "NpcSpawner_PowerableBlockDefinition.partialdef"
    put(f, to_json(pw)); meta(f, ID["Powerable"])

    # its block kind, in the Timer's group of the build menu (Automation > Inputs)
    kind = read_json(sdk / "GameData" / "Vanilla" / "Assets" / "UI" / "Screens" / "GScreen" / "Automation" / "Inputs" / "Timer" / "TimerBlockKindDefinition.def")
    v = kind["$Value"]
    v["Guid"] = ID["Kind"]
    v["Name"] = "NPC Spawner"
    v["Description"] = "A timer block that spawns NPCs standing on top of it each time it fires. Name it to choose them: NPC Spawner: 2x Rifleman, Sentry Bot (or Rifleman | Sentry Bot for one of them at random; a grid NPC by its design name; add ally for allies; add weapon: <name> to arm them, names in GridRobotics/npc weapons.txt)."
    v["OrderingPriority"] = 1
    v["BlockGroups"] = [{"Key": ID["KindGroupKey"], "Value": V["TimerGroup"]}]
    f = assets / "NpcSpawnerBlockKindDefinition.def"
    put(f, to_json(kind)); meta(f, ID["Kind"])

    print(f"NPC Spawner content written: {assets} (block definition {ID['Powerable']}, kind {ID['Kind']})")


if __name__ == "__main__":
    run_main(main)
