#!/usr/bin/env python3
"""Writes the Guided Rocket Launcher's Mod SDK content (sdkmod/GridRobotics/Assets/GuidedRocketLauncher).

It is the game's hand Rocket Launcher (CharacterTools/RocketLauncher) copied: every definition it has of its own
(binding, prefabs, compositions, gun, hands, effects, sounds, magazine animation, tile, item, dropped look, recipe) with
ids of its own; the game's model and rockets. Its icon is the launcher's, tinted blue.

It fires the game's rockets as guided-rocket:Round, an exact copy of the launcher's rocket round (the gun's
AmmoProjectileOverrides swap it in), so the plugin can tell its rockets apart and steer them while Ctrl is held.

Made at the Gearforge, in the Grid Robotics tab (tools/commandpad/make_command_pad.py lists its recipes there), for the
rocket launcher's recipe plus a little electronics.

Usage:  python tools/guidedrocket/make_guided_rocket.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
        python tools/commandpad/make_command_pad.py   (the Grid Robotics tab: lists this launcher's recipes)
"""
import argparse
import colorsys
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_json, read_text, run_main, stable_id, swap, to_json  # noqa: E402
from rmblock import added, override  # noqa: E402
from rmpng import read_png, write_png  # noqa: E402

S = lambda name: stable_id("guided-rocket:" + name)   # noqa: E731
NAME = "Guided Rocket Launcher"
STEM = "GuidedRocketLauncher"
DESCRIPTION = "A rocket launcher whose rockets can be steered"
TILE = ("Fires the game's rockets. Fire with Ctrl held and keep holding it to steer the rocket to where you aim, until it "
        "reaches its range; fired without Ctrl, it flies straight. Needs Grid Robotics to steer.")
EXTRA = [("Components/Simple/ElectronicParts/ItemRecipeSmelterElectronicParts.def", 2)]   # (a little electronics: 2 Electronic Parts)
ICON_HUE = 0.58              # the icon tinted blue

TOOLS_CONFIG = "e4de8d3f-b37e-4427-8fff-0e13a28ff3b7"
FLOATING_CONFIG = "f26ed8fd-6e7c-48ee-84ed-1d978040ae54"
GEARFORGE_OUT = "e5ae1e13-4966-4d98-a0bb-4bf891c6dc86"
ROCKET_AMMO = "158ea0f6-0466-4570-8e4a-8bc1f4e7f6be"

# the launcher's own ids (each of its definitions'), the copies get their own
P = dict(
    Binding="22edd648-0d6d-48d5-ae21-22a6401c30e8", ServerPrefab="a2b476b8-6a2c-4df9-b200-96b81785a8ff",
    ServerComp="0bab94df-8043-4c62-b951-6a67918f6e91", ClientPrefab="dea54a54-19a3-4ad9-b41b-14660e70df21",
    ClientComp="4718d43d-7bf3-466c-b527-4bd2fff5431a", Effects="0011d6e3-4b72-4bd4-9f95-e21a49bdc6f6",
    Controllable="d3f98852-33b9-4a48-949e-c155d37ac4e5", GunTool="4f74a415-652c-4142-90dc-4431e7d821a2",
    HandModel="ad95326d-3dcc-4027-abd4-77b7027aed40", Audio="7a16ccdc-6c9b-4cd2-98a0-d8777520fd30",
    ToolComp="3f4f5537-9e5b-4a89-88f6-5fdb1eb3926b", BoneParented="6a9d2783-1f36-494a-8ded-11eb6183e4a8",
    Animation="2dfa1577-db8f-4ff9-9e77-536a348a425a", Tile="2bfb5a39-43ea-4d63-b8de-366e161480ef",
    Round="c598c604-0c24-4ec4-b491-7364afce5943",
    ItemBinding="72f43d54-72c5-42d2-b4e1-b4e923518c89", ItemServerPrefab="67781767-d071-44a2-9444-0e3425019590",
    ItemServerComp="0269126c-4825-4865-b2bb-7b4dd267c336", ItemClientPrefab="9f9a767f-4b42-4a28-9290-4e67c6ee3fc7",
    ItemClientComp="9c5ac327-5955-41dd-a84d-cf30a2a6120e", ItemModelComp="760fb55a-5dc5-494d-8fa9-7833e1df75c8",
    Item="081f7c14-9d34-4552-9fae-27600e9311eb", Recipe="838540b5-b264-44be-bbc7-daea390f3a46",
)
ICON = "47d160b0-9b9a-46ae-8be5-efa486f8cefc"   # RocketLauncher_Icon.png (its tile's and item's)
# its files: (under the launcher's folder, ours)
FILES = [("RocketLauncher.partialdef", "GuidedRocketLauncher.partialdef"),
         ("RocketLauncher_Server.partialdef", "GuidedRocketLauncher_Server.partialdef"),
         ("RocketLauncher_ServerComposition.partialdef", "GuidedRocketLauncher_ServerComposition.partialdef"),
         ("RocketLauncher_Client.partialdef", "GuidedRocketLauncher_Client.partialdef"),
         ("RocketLauncher_ClientComposition.partialdef", "GuidedRocketLauncher_ClientComposition.partialdef"),
         ("RocketLauncher_ProjectileWeaponEffectsDefinition.partialdef", "GuidedRocketLauncher_EffectsDefinition.partialdef"),
         ("RocketLauncher_GunToolControllableDefinition.partialdef", "GuidedRocketLauncher_GunToolControllableDefinition.partialdef"),
         ("RocketLauncher_RocketLauncherGunToolDefinition.partialdef", "GuidedRocketLauncher_GunToolDefinition.partialdef"),
         ("RocketLauncher_HandToolModelComponentDefinition.partialdef", "GuidedRocketLauncher_HandToolModelComponentDefinition.partialdef"),
         ("RocketLauncher_ProjectileWeaponAudioDefinition.partialdef", "GuidedRocketLauncher_ProjectileWeaponAudioDefinition.partialdef"),
         ("RocketLauncher_ToolComponentDefinition.partialdef", "GuidedRocketLauncher_ToolComponentDefinition.partialdef"),
         ("RocketLauncher_ToolBoneParentedPositionComponentDefinition.partialdef", "GuidedRocketLauncher_ToolBoneParentedPositionComponentDefinition.partialdef"),
         ("RocketLauncher_Client_ProjectileWeaponAnimationDefinition.def", "GuidedRocketLauncher_ProjectileWeaponAnimationDefinition.def"),
         ("RocketLauncherToolTileDefinition.def", "GuidedRocketLauncher_ToolTileDefinition.def"),
         ("RocketLauncher_SimulatedProjectileDefinition.partialdef", "GuidedRocketLauncher_Round.partialdef"),
         ("Item/RocketLauncher.partialdef", "GuidedRocketLauncherItem.partialdef"),
         ("Item/RocketLauncher Base_Server.partialdef", "GuidedRocketLauncherItem_Server.partialdef"),
         ("Item/RocketLauncher Base_ServerComposition.partialdef", "GuidedRocketLauncherItem_ServerComposition.partialdef"),
         ("Item/RocketLauncher Base_Client.partialdef", "GuidedRocketLauncherItem_Client.partialdef"),
         ("Item/RocketLauncher Base_ClientComposition.partialdef", "GuidedRocketLauncherItem_ClientComposition.partialdef"),
         ("Item/RocketLauncher_FloatingObjectModelComponent.partialdef", "GuidedRocketLauncherItem_ModelComponent.partialdef"),
         ("Item/RocketLauncherItemDefinition.def", "GuidedRocketLauncher_Item.def"),
         ("Item/RocketLauncherItemRecipeDefinition.def", "GuidedRocketLauncher_ItemRecipeDefinition.def")]


def ids():
    ID = {k: S(k) for k in P}
    ID.update(Folder=S("Folder"), Icon=S("Icon"), Recipes=S("Recipes"))
    return ID


def own(doc):
    v = doc["$Value"]
    return v["Manipulator"]["Guid"] if "Manipulator" in v else v["Guid"]


def blue(rgba):
    """A pixel tinted blue: greys towards a steel blue, colours turned blue, alpha kept."""
    r, g, b, a = rgba
    h, s, v = colorsys.rgb_to_hsv(r / 255, g / 255, b / 255)
    out = colorsys.hsv_to_rgb(ICON_HUE, 0.45 + 0.3 * s, min(1.0, v * 1.08))
    return tuple(round(c * 255) for c in out) + (a,)


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    vanilla = sdk / "GameData" / "Vanilla" / "Assets"
    rl = vanilla / "CharacterTools" / "RocketLauncher"
    if not (rl / "RocketLauncher.partialdef").exists():
        raise Fail(f"Mod SDK game data not found under {sdk}")
    assets = ROOT / "sdkmod" / "GridRobotics" / "Assets" / STEM
    assets.mkdir(parents=True, exist_ok=True)
    ID = ids()
    written = set()

    def put_doc(name, doc, guid):
        put(assets / name, to_json(doc))
        meta(assets / name, guid)
        written.update((name, name + ".meta"))

    meta(assets, ID["Folder"])

    # ---- its icon: the launcher's, blue
    w, h, px = read_png(rl / "RocketLauncher_Icon.png")
    icon = assets / f"{STEM}_Icon.png"
    write_png(icon, w, h, [blue(p) for p in px])
    meta(icon, ID["Icon"])
    written.update((icon.name, icon.name + ".meta"))

    # ---- the launcher's definitions, ids swapped (its round ours: AmmoProjectileOverrides, the gun's and the loaded one)
    mapping = {P[k]: ID[k] for k in P} | {ICON: ID["Icon"]}
    for src, dst in FILES:
        f = rl / src
        if not f.exists():
            raise Fail(f"the game's rocket launcher isn't as it was ({f} missing)")
        doc = json.loads(swap(read_text(f), mapping))
        v = doc["$Value"]
        m = v.get("Manipulator", v)
        if own(doc) not in ID.values():
            raise Fail(f"{src}: its own id isn't one the {NAME} knows (the launcher changed?)")
        if src == "RocketLauncher_RocketLauncherGunToolDefinition.partialdef":
            overrides = {k["$Key"]: k["$Value"] for k in m.get("AmmoProjectileOverrides", {}).get("ModifiedKeys", [])}
            if overrides.get(ROCKET_AMMO) != ID["Round"] or m.get("Projectile") != ID["Round"]:
                raise Fail("the launcher's gun isn't as it was (its rocket round override)")
        elif src == "RocketLauncher_Server.partialdef":
            if ID["Round"] not in json.dumps(m):
                raise Fail("the launcher's server prefab isn't loaded with its round any more")
        elif src == "RocketLauncher_ToolComponentDefinition.partialdef":
            m["DisplayName"] = NAME   # (its Name, HandRocketLauncher, stays: the launcher's hands and poses)
        elif src == "RocketLauncherToolTileDefinition.def":
            m.update({"Name": NAME, "Description": TILE})
            m["Subcategories"] = [{"Key": S(f"tile:sub:{i}"), "Value": e["Value"]} for i, e in enumerate(m["Subcategories"])]
        elif src == "Item/RocketLauncherItemDefinition.def":
            m.update({"DisplayName": NAME, "Description": DESCRIPTION})
        elif src == "Item/RocketLauncherItemRecipeDefinition.def":
            m["Inputs"] = [{"Key": S(f"recipe:input:{i}"), "Value": dict(e["Value"])} for i, e in enumerate(m["Inputs"])]
            for rel, n in EXTRA:   # (the part's item: what its recipe makes)
                outs = read_json(vanilla / rel)["$Value"]["Outputs"]
                if len(outs) != 1:
                    raise Fail(f"{rel} makes {len(outs)} things, not one")
                m["Inputs"].append({"Key": S(f"recipe:extra:{rel}"), "Value": {"Item": outs[0]["Value"]["Item"], "Amount": n}})
            m["Outputs"] = [{"Key": S("recipe:output"), "Value": {"Item": ID["Item"], "Amount": 1}}]
        put_doc(dst, doc, own(doc))
    text = "".join(read_text(assets / dst) for _, dst in FILES)
    for k, v in list(P.items()) + [("icon", ICON)]:
        if v in text:
            raise Fail(f"the launcher's own {k} ({v}) is still in the {NAME}'s definitions")

    # ---- the game's tables: which item the tool and gun are, its dropped look
    configs = vanilla / "System" / "Configurations"
    tools = read_json(configs / "ToolsConfiguration.def")
    floating = read_json(configs / "FloatingObjectPrefabsConfiguration.def")
    if (tools["$Value"]["Guid"], floating["$Value"]["Guid"]) != (TOOLS_CONFIG, FLOATING_CONFIG):
        raise Fail("the game's tools or dropped-item tables aren't where they were")
    if tools["$Value"]["ItemPrefabs"].get(P["ServerPrefab"]) != P["Item"] or tools["$Value"]["GunItems"].get(P["GunTool"]) != P["Item"]:
        raise Fail("the game's tools table isn't as it was (the rocket launcher's entries)")
    if floating["$Value"]["ItemPrefabs"].get(P["Item"]) != P["ItemServerPrefab"]:
        raise Fail("the dropped rocket launcher's look isn't as it was (FloatingObjectPrefabsConfiguration)")

    def table(target, doc, manipulator):
        o = override(target, doc["$Type"][:-len("ObjectBuilder")], manipulator)
        o["$Bundles"] = doc["$Bundles"]
        return o
    put_doc(f"{STEM}_Tools_Override.partialdef",
            table(TOOLS_CONFIG, tools, {"ItemPrefabs": added([(ID["ServerPrefab"], ID["Item"])]), "GunItems": added([(ID["GunTool"], ID["Item"])])}),
            S("override:tools"))
    put_doc(f"{STEM}_DroppedLook_Override.partialdef",
            table(FLOATING_CONFIG, floating, {"ItemPrefabs": added([(ID["Item"], ID["ItemServerPrefab"])])}), S("override:dropped-look"))

    # ---- the Gearforge: its recipe list (the Grid Robotics tab lists it: make_command_pad.py), its output takes it
    forge = vanilla / "Blocks" / "Gearforge" / "250"
    lists = [read_json(f) for f in forge.glob("*.def") if "ItemRecipesDefinition" in read_text(f)]
    weapons = next((d for d in lists if any(e["Value"] == P["Recipe"] for e in d["$Value"]["Recipes"])), None)
    if weapons is None:
        raise Fail("the Gearforge's recipe list with the rocket launcher's wasn't found")
    put_doc(f"{STEM}_ItemRecipes.def", {"$Bundles": weapons["$Bundles"], "$Type": weapons["$Type"],
                                        "$Value": {"Guid": ID["Recipes"], "Recipes": [{"Key": S("recipes:launcher"), "Value": ID["Recipe"]}]}},
            ID["Recipes"])
    out = read_json(forge / "Gearforge250_InventoryOutDefinition.partialdef")
    if out["$Value"]["Manipulator"]["Guid"] != GEARFORGE_OUT:
        raise Fail("the Gearforge's output inventory isn't where it was")
    o = override(GEARFORGE_OUT, out["$Value"]["DefinitionType"], {"WhitelistedItems": {"$DeltaEncoded": True, "Removed": [], "Added": [ID["Item"]]}})
    o["$Bundles"] = out["$Bundles"]
    put_doc(f"{STEM}_GearforgeOutput_Override.partialdef", o, S("override:gearforge-output"))

    for f in sorted(assets.iterdir()):
        if f.is_file() and f.name not in written:
            f.unlink()
            print(f"  removed {f.name} (no longer written)")
    print(f"{NAME} written: {assets}")
    print(f"  item {ID['Item']}, tool binding {ID['Binding']}, server prefab {ID['ServerPrefab']}, server composition {ID['ServerComp']}, "
          f"client composition {ID['ClientComp']}")
    print(f"  gun {ID['GunTool']}, round {ID['Round']} (rocket ammo {ROCKET_AMMO} -> it), recipe list {ID['Recipes']} (the Grid Robotics tab)")


if __name__ == "__main__":
    run_main(main)
