#!/usr/bin/env python3
"""Writes the Mecha Relay block's Mod SDK content (sdkmod/GridRobotics/Assets/MechaRelay).

It is the game's Sensor (Blocks/Sensor/25): its definitions copied, ids swapped, its own name and build menu section;
the game's sensor model, icon, placement and cost. The plugin (src/GridRobotics/Game/GridNpcRelay.cs) knows its block
id: while its sensor detects something, its grid runs the saved program and plays the custom state picked in its control
panel.

Usage:  python tools/mecharelay/make_mecha_relay.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
Then build with build.py (the whole sdkmod/GridRobotics project).
"""
import argparse
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_text, run_main, stable_id, swap, to_json  # noqa: E402

S = lambda name: stable_id("mecha-relay:" + name)   # noqa: E731  (its ids; the plugin knows Powerable)
NAME = "Mecha Relay"
PLUGIN = ROOT / "src" / "GridRobotics" / "Game" / "GridNpcRelay.cs"
AUTOMATION = "300a06f0-7d80-469c-bd3e-b19152cb6b7b"   # build menu: Automation (the Timer's Inputs section's category)
# the Sensor's own ids, swapped for the relay's (its model, icon, placement and recipe stay the game's)
V = {
    "Binding": "78292a09-7755-4c59-b6ee-955d2619cc62",
    "ServerPrefab": "17918113-bdb8-4bb3-8fc8-d6327f9a7988",
    "ServerComp": "7f6263ef-4fc4-4a87-9007-9fe8296b4a32",
    "ClientPrefab": "452e2849-b7c3-4dff-9fd5-0cd9e68a61a8",
    "ClientComp": "8537e356-f4c5-4826-8ab7-bf80c48085da",
    "BlockModel": "c567b69c-f33d-4c93-9ee5-d0dbbd0b7e3e",
    "Breakable": "dd11aebf-a094-4761-a512-8ea5a545b0ae",
    "Powerable": "01b8d204-6c57-4ded-b501-07b90f89923e",
}
COPIES = [
    ("Sensor25.partialdef", "MechaRelay.partialdef", "Binding"),
    ("Sensor25_Server.partialdef", "MechaRelay_Server.partialdef", "ServerPrefab"),
    ("Sensor25_ServerComposition.partialdef", "MechaRelay_ServerComposition.partialdef", "ServerComp"),
    ("Sensor25_Client.partialdef", "MechaRelay_Client.partialdef", "ClientPrefab"),
    ("Sensor25_ClientComposition.partialdef", "MechaRelay_ClientComposition.partialdef", "ClientComp"),
    ("Sensor25_BlockModelDefinition.partialdef", "MechaRelay_BlockModelDefinition.partialdef", "BlockModel"),
    ("Sensor25_BreakableBlockDefinition.partialdef", "MechaRelay_BreakableBlockDefinition.partialdef", "Breakable"),
    ("Sensor25_SensorPowerableBlockDefinition.partialdef", "MechaRelay_PowerableBlockDefinition.partialdef", "Powerable"),
]


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    sensor = sdk / "GameData" / "Vanilla" / "Assets" / "Blocks" / "Sensor" / "25"
    if not (sensor / "Sensor25.partialdef").exists():
        raise Fail(f"Mod SDK game data not found under {sdk}")
    for src, _, key in COPIES:
        if V[key] not in read_text(sensor / src):
            raise Fail(f"{src}: the game's Sensor changed (its {key} id isn't {V[key]}); look at it again")
    ID = {k: S(k) for k in V}
    ID.update(Subcategory=S("Subcategory"), Group=S("BlockGroup"), Kind=S("BlockKind"))
    plugin = PLUGIN.read_text(encoding="utf-8-sig") if PLUGIN.exists() else ""
    if f'new("{ID["Powerable"]}")' not in plugin:
        raise Fail(f"{PLUGIN.name} doesn't know the Mecha Relay's block id {ID['Powerable']}")
    assets = ROOT / "sdkmod" / "GridRobotics" / "Assets" / "MechaRelay"
    assets.mkdir(parents=True, exist_ok=True)
    meta(assets, S("Folder"))

    # the definitions: the Sensor's, ids swapped
    mapping = {V[k]: ID[k] for k in V}
    docs = {dst: (json.loads(swap(read_text(sensor / src), mapping)), key) for src, dst, key in COPIES}
    p = docs["MechaRelay_PowerableBlockDefinition.partialdef"][0]["$Value"]["Manipulator"]
    p["UIData"]["Name"] = NAME          # (its icon stays the Sensor's)
    p["BlockKind"] = ID["Kind"]
    for dst, (doc, key) in docs.items():
        put(assets / dst, to_json(doc))
        meta(assets / dst, ID[key])

    # build menu: Automation, a Mecha Relay section, its group and kind in it
    ui = {"Game2": "2.3.0.826", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.826"}
    sub = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.SubcategoryDefinitionObjectBuilder",
           "$Value": {"Guid": ID["Subcategory"], "Name": NAME, "Tooltip": NAME, "Order": 1,
                      "Categories": [{"Key": S("subcategory:category"), "Value": AUTOMATION}]}}
    group = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockGroupDefinitionObjectBuilder",
             "$Value": {"Guid": ID["Group"], "Name": NAME, "Order": 0,
                        "Subcategories": [{"Key": S("group:subcategory"), "Value": ID["Subcategory"]}], "BlockKinds": []}}
    kind = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockKindDefinitionObjectBuilder",
            "$Value": {"Guid": ID["Kind"], "Name": NAME,
                       "Description": "A sensor that gives its grid a saved program and a custom state of yours (picked in its "
                                      "control panel) while it detects something in its area. It works on mechs, robots and "
                                      "regular grids; a mech or robot still needs a working Mecha Brain to act by itself.",
                       "OrderingPriority": 0, "BlockGroups": [{"Key": S("kind:group"), "Value": ID["Group"]}]}}
    for name, doc, guid in (("MechaRelaySubcategoryDefinition.def", sub, ID["Subcategory"]), ("MechaRelayBlockGroupDefinition.def", group, ID["Group"]),
                            ("MechaRelayBlockKindDefinition.def", kind, ID["Kind"])):
        put(assets / name, to_json(doc)); meta(assets / name, guid)
    print(f"{NAME} written: {assets} (block {ID['Powerable']}, server composition {ID['ServerComp']}, client {ID['ClientComp']})")


if __name__ == "__main__":
    run_main(main)
