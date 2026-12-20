#!/usr/bin/env python3
"""Writes the Signal Jammer block's Mod SDK content (sdkmod/GridRobotics/Assets/SignalJammer).

It is the game's small antenna (Blocks/Antennas/Antennas/150): its definitions copied, ids swapped, its own name and
build menu section; the game's model, icon, placement and cost. The plugin (src/GridRobotics/Game/SignalJammer.cs) knows
its block id: once a second it switches off the antennas of hostile grids named on the jammer while the jammer is within
their range.

Usage:  python tools/signaljammer/make_signal_jammer.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
Then build with build.py (the whole sdkmod/GridRobotics project).
"""
import argparse
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_text, run_main, stable_id, swap, to_json  # noqa: E402

S = lambda name: stable_id("signal-jammer:" + name)   # noqa: E731  (its ids; the plugin knows Powerable)
NAME = "Signal Jammer"
PLUGIN = ROOT / "src" / "GridRobotics" / "Game" / "SignalJammer.cs"
AUTOMATION = "300a06f0-7d80-469c-bd3e-b19152cb6b7b"   # build menu: Automation (as the Mecha Relay's)
# the small antenna's own ids, swapped for the jammer's (its model, icon, placement and recipe stay the game's)
V = {
    "Binding": "e8970f0e-7e00-496c-a255-46905701924a",
    "ServerPrefab": "a5936a12-7c60-4b15-8a78-09356c48c4cd",
    "ServerComp": "0068e82e-91d7-4222-b0b0-ad6d3e247a5b",
    "ClientPrefab": "d3bbf295-a9c7-434c-b553-f0cdb71a5a66",
    "ClientComp": "d7d52796-c3bc-4a46-8bca-3084b29da3e1",
    "BlockModel": "9074bb3d-34a6-4d58-b097-fe8a1347cac9",
    "Breakable": "197d34c1-6bba-495a-8a31-410b0af4f069",
    "Powerable": "c9ca52af-c175-448d-98cb-d57646ec7633",
    "Effects": "48690eec-1a1a-4a7b-80b8-0b59227ef57e",
}
COPIES = [
    ("Antenna150.partialdef", "SignalJammer.partialdef", "Binding"),
    ("Antenna150_Server.partialdef", "SignalJammer_Server.partialdef", "ServerPrefab"),
    ("Antenna150_ServerComposition.partialdef", "SignalJammer_ServerComposition.partialdef", "ServerComp"),
    ("Antenna150_Client.partialdef", "SignalJammer_Client.partialdef", "ClientPrefab"),
    ("Antenna150_ClientComposition.partialdef", "SignalJammer_ClientComposition.partialdef", "ClientComp"),
    ("Antenna150_BlockModelDefinition.partialdef", "SignalJammer_BlockModelDefinition.partialdef", "BlockModel"),
    ("Antenna150_BreakableBlockDefinition.partialdef", "SignalJammer_BreakableBlockDefinition.partialdef", "Breakable"),
    ("Antenna150_AntennasPowerableBlockDefinition.partialdef", "SignalJammer_PowerableBlockDefinition.partialdef", "Powerable"),
    ("Antenna150_Antennas_BlockEffectsComponentDefinition.partialdef", "SignalJammer_BlockEffectsComponentDefinition.partialdef", "Effects"),
]


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    antenna = sdk / "GameData" / "Vanilla" / "Assets" / "Blocks" / "Antennas" / "Antennas" / "150"
    if not (antenna / "Antenna150.partialdef").exists():
        raise Fail(f"Mod SDK game data not found under {sdk}")
    for src, _, key in COPIES:
        if V[key] not in read_text(antenna / src):
            raise Fail(f"{src}: the game's small antenna changed (its {key} id isn't {V[key]}); look at it again")
    ID = {k: S(k) for k in V}
    ID.update(Subcategory=S("Subcategory"), Group=S("BlockGroup"), Kind=S("BlockKind"))
    plugin = PLUGIN.read_text(encoding="utf-8-sig") if PLUGIN.exists() else ""
    if f'new("{ID["Powerable"]}")' not in plugin:
        raise Fail(f"{PLUGIN.name} doesn't know the Signal Jammer's block id {ID['Powerable']}")
    assets = ROOT / "sdkmod" / "GridRobotics" / "Assets" / "SignalJammer"
    assets.mkdir(parents=True, exist_ok=True)
    meta(assets, S("Folder"))

    # the definitions: the small antenna's, ids swapped
    mapping = {V[k]: ID[k] for k in V}
    docs = {dst: (json.loads(swap(read_text(antenna / src), mapping)), key) for src, dst, key in COPIES}
    p = docs["SignalJammer_PowerableBlockDefinition.partialdef"][0]["$Value"]["Manipulator"]
    p["UIData"]["Name"] = NAME          # (its icon stays the antenna's)
    p["BlockKind"] = ID["Kind"]
    for dst, (doc, key) in docs.items():
        put(assets / dst, to_json(doc))
        meta(assets / dst, ID[key])

    # build menu: Automation, a Signal Jammer section, its group and kind in it
    ui = {"Game2": "2.3.0.826", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.826"}
    sub = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.SubcategoryDefinitionObjectBuilder",
           "$Value": {"Guid": ID["Subcategory"], "Name": NAME, "Tooltip": NAME, "Order": 2,
                      "Categories": [{"Key": S("subcategory:category"), "Value": AUTOMATION}]}}
    group = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockGroupDefinitionObjectBuilder",
             "$Value": {"Guid": ID["Group"], "Name": NAME, "Order": 0,
                        "Subcategories": [{"Key": S("group:subcategory"), "Value": ID["Subcategory"]}], "BlockKinds": []}}
    kind = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockKindDefinitionObjectBuilder",
            "$Value": {"Guid": ID["Kind"], "Name": NAME,
                       "Description": "A small antenna that jams. Name the hostile grids to jam on it (\"Signal Jammer: Pirate "
                                      "Frigate, Raider 2\"): while it is within an antenna's range on one of those grids, "
                                      "that antenna is switched off. Nothing else on them is touched. Needs Grid Robotics.",
                       "OrderingPriority": 0, "BlockGroups": [{"Key": S("kind:group"), "Value": ID["Group"]}]}}
    for name, doc, guid in (("SignalJammerSubcategoryDefinition.def", sub, ID["Subcategory"]), ("SignalJammerBlockGroupDefinition.def", group, ID["Group"]),
                            ("SignalJammerBlockKindDefinition.def", kind, ID["Kind"])):
        put(assets / name, to_json(doc)); meta(assets / name, guid)
    print(f"{NAME} written: {assets} (block {ID['Powerable']}, server composition {ID['ServerComp']}, client {ID['ClientComp']})")


if __name__ == "__main__":
    run_main(main)
