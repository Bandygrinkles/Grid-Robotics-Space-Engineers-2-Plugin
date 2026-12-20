#!/usr/bin/env python3
"""Writes the Gearforge's list of the orbital beacons (sdkmod/GridRobotics/Assets/OrbitalItems): the throwable beacons'
recipes (make_beacon_throwables.py: the flashbang copies, beacon_list.LISTED) beside the game's own consumables (the
Medikit's list, by an Override of the Gearforge's recipes), each for what the game's assault rifle magazine costs, and
the Gearforge's output inventory holding them. (the beacons were consumable items written here)

Usage:  python tools/orbitals/make_beacon_throwables.py
        python tools/orbitals/make_orbital_items.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
Then build with build.py (the whole sdkmod/GridRobotics project).
"""
import argparse
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
sys.path.insert(0, str(Path(__file__).resolve().parent))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_json, read_text, run_main, stable_id, to_json  # noqa: E402
from beacon_list import LISTED  # noqa: E402
from make_beacon_throwables import item_id as throwable_item, recipe_id as throwable_recipe  # noqa: E402

MEDIKIT = "3042ad6b-e888-4ee0-9e04-bf7cf77afd4a"          # the game's Medikit (the consumable the beacons copy)
MEDIKIT_RECIPE = "aa388367-984b-4cc5-8cfc-899874d1b70d"   # its recipe (finds the Gearforge's consumables list)
RIFLE_RECIPE = "3b7fe44f-bcb5-444d-8b1c-9da6985e1a3d"     # the assault rifle magazine's recipe (the beacons' cost)
GEARFORGE_CONVERTER = "eef494a8-77e2-4bd9-874d-f61089a6a7a5"   # what the Gearforge makes (its recipe lists)
GEARFORGE_OUT = "e5ae1e13-4966-4d98-a0bb-4bf891c6dc86"     # the Gearforge's output inventory (what it may hold)
MASS = 1             # kg each (the assault rifle magazine's)
NAMES = {"8b0ac095": "lead ore", "292eba9e": "steel plate", "b51dc4d7": "copper ore", "34bac8be": "magnesium ore"}
NEEDS = {   # what a call needs besides an Orbital Relay in range (the item's description)
    "salvo": " and turrets in the block group Salvo Group {group} on its ship: they fire at the area for {fire:g} s",
    "planet_buster": " and turrets in Salvo Groups 1-3 on its ship: they fire everything they hold at the area",
    "teleport": " and a Teleporter on its ship; stand still while it triangulates",
    "warp": " and a turret built on a Turret Teleporter on its ship: it is warped here to fight, then back",
    "ship_warp": " linked to the grid with Grid Warper {group} on it (no longer made: the Grid Warp Remote warps grids now): that ship warps in above it, or that powered-on grid mech stands up there",
}
UNLISTED = {"ship_warp"}   # (effects whose beacons the Gearforge no longer lists: their items kept for the ones held)


def pascal(s: str) -> str:
    return "".join(p[:1].upper() + p[1:] for p in s.split("_"))


def item_id(row_id: str) -> str:
    """The beacon item's id (OrbitalItems.cs works it out the same way: StableId("orbital-item:<id>:item"))."""
    return stable_id(f"orbital-item:{row_id}:item")


def override(target: str, definition_type: str, manipulator: dict, bundles: dict) -> dict:
    """An Override partial definition: changes to one of the game's own definitions (here, additions to its tables)."""
    return {"$Bundles": bundles,
            "$Type": "VRage:Keen.VRage.ContentPipeline.Definitions.PartialDefinitionDiff",
            "$Value": {"BaseDefinition": target, "PartialDefinitionKind": "Override", "Manipulator": manipulator,
                       "DefinitionType": definition_type, "PriorityOverride": False}}


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    vanilla = sdk / "GameData" / "Vanilla" / "Assets"
    medikit_dir = vanilla / "Items" / "Consumables" / "Medikit"
    forge = vanilla / "Blocks" / "Gearforge" / "250"
    if not (medikit_dir / "ConsumableMedikitSmall.def").exists() or not forge.exists():
        raise Fail(f"Mod SDK game data not found under {sdk}")
    rows = read_json(ROOT / "design" / "sheets" / "orbitals.json")["rows"]
    assets = ROOT / "sdkmod" / "GridRobotics" / "Assets" / "OrbitalItems"
    written = set()   # (every file of the folder this run makes or keeps: the rest is left from orbitals gone or renamed)

    def put_def(name, doc, guid):
        put(assets / name, to_json(doc))
        meta(assets / name, guid)
        written.update((name, name + ".meta"))

    # the game's own: the Medikit (its item, cooldown category and toolbar tile), the rifle magazine's recipe
    medikit = read_json(medikit_dir / "ConsumableMedikitSmall.def")
    if medikit["$Value"]["Guid"] != MEDIKIT:
        raise Fail("the game's Medikit isn't where it was (Items/Consumables/Medikit)")
    category = read_json(medikit_dir / "MedikitConsumableCooldownCategory.def")
    tile = read_json(vanilla / "UI" / "Screens" / "GScreen" / "CharacterGear" / "MedikitTileDefinition.def")
    if tile["$Value"]["Consumable"] != MEDIKIT:
        raise Fail("the game's Medikit toolbar tile isn't where it was (UI/Screens/GScreen/CharacterGear)")
    rifle = read_json(vanilla / "Items" / "Ammo" / "RifleMagazine" / "RifleMagazineItemRecipeDefinition.def")
    if rifle["$Value"]["Guid"] != RIFLE_RECIPE:
        raise Fail("the game's assault rifle magazine recipe isn't where it was (Items/Ammo/RifleMagazine)")
    cost = ", ".join(f"{e['Value']['Amount']} {NAMES.get(e['Value']['Item'][:8], e['Value']['Item'])}"
                     for e in rifle["$Value"]["Inputs"]) + f" in {rifle['$Value']['TimeToConvert'] / 1e7:g} s"

    meta(assets, stable_id("orbital-items:folder"))
    # (So no consumable beacon items any more: only the Gearforge's list of the throwables' recipes and its output
    # inventory holding them.)
    rows = [r for r in rows if r["effect"] in LISTED]
    recipes = [throwable_recipe(r["id"]) for r in rows]
    items = [throwable_item(r["id"]) for r in rows]
    for r in rows:
        print(f"  {r['item']}: made at the Gearforge from {cost}")

    # the Gearforge: a list of the beacons' recipes beside its own consumables list (the Medikit's), and its output
    # inventory holding them
    list_id = stable_id("orbital-items:recipes")
    lists = [read_json(f) for f in forge.glob("*.def") if "ItemRecipesDefinition" in read_text(f)]
    template = next((d for d in lists if any(e["Value"] == MEDIKIT_RECIPE for e in d["$Value"]["Recipes"])), None)
    if template is None:
        raise Fail("the Gearforge's consumables recipes (the list with the Medikit's) weren't found")
    put_def("OrbitalBeacons_ItemRecipes.def",
            {"$Bundles": template["$Bundles"], "$Type": template["$Type"],
             "$Value": {"Guid": list_id, "Recipes": [{"Key": stable_id(f"orbital-items:recipes:{r['id']}"), "Value": g}
                                                     for r, g in zip(rows, recipes)]}}, list_id)
    converter = read_json(forge / "Gearforge250_ItemConverterDefinition.partialdef")
    cv = converter["$Value"]
    if cv["Manipulator"]["Guid"] != GEARFORGE_CONVERTER:
        raise Fail("the Gearforge's recipes aren't where they were")
    cat_entry = next((e for e in cv["Manipulator"]["RecipeDefinitions"]["ModifiedKeys"] if template["$Value"]["Guid"] in e["$Value"]), None)
    if cat_entry is None:
        raise Fail("the Gearforge's consumables category wasn't found")
    put_def("OrbitalBeacons_GearforgeRecipes_Override.partialdef",
            override(GEARFORGE_CONVERTER, cv["DefinitionType"],
                     {"RecipeDefinitions": {"$DeltaEncoded": True, "RemovedKeys": [], "ModifiedKeys": [
                         {"$Key": cat_entry["$Key"], "$Value": list(cat_entry["$Value"]) + [list_id]}]}},
                     converter["$Bundles"]),
            stable_id("orbital-items:override:gearforge-recipes"))
    out = read_json(forge / "Gearforge250_InventoryOutDefinition.partialdef")
    ov = out["$Value"]
    if ov["Manipulator"]["Guid"] != GEARFORGE_OUT:
        raise Fail("the Gearforge's output inventory isn't where it was")
    put_def("OrbitalBeacons_GearforgeOutput_Override.partialdef",
            override(GEARFORGE_OUT, ov["DefinitionType"],
                     {"WhitelistedItems": {"$DeltaEncoded": True, "Removed": [], "Added": items}}, out["$Bundles"]),
            stable_id("orbital-items:override:gearforge-output"))
    # what an orbital no longer in the sheet (or renamed: its id) left behind: its item, recipe, tile, icon
    for f in sorted(assets.iterdir()):
        if f.is_file() and f.name not in written:
            f.unlink()
            print(f"  removed {f.name} (no orbital of the sheet's has it now)")
    print(f"orbital beacons listed at the Gearforge: {assets} ({len(rows)} throwable beacons)")


if __name__ == "__main__":
    run_main(main)
