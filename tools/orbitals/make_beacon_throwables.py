#!/usr/bin/env python3
"""Writes the throwable orbital beacons' Mod SDK content (sdkmod/GridRobotics/Assets/BeaconThrowables).


Each listed orbital's beacon (beacon_list.LISTED: the Salvo, Planet Buster, Turret Warp and Teleport Beacons) is the game's
flashbang (CharacterTools/Grenades/Flash), copied with ids of its own: held, aimed (its arc) and thrown as the flashbang is,
bouncing and rolling on the flashbang's physics (its physics material the flashbang's own: the game's table of them is
small), with
- its model: the flashbang's meshes (copied once, shared by every beacon) with its yellow stripes and ring in the orbital's
  beacon colour and glowing it (tools/orbitals/paint_beacon_flash.py: the colour pictures, a glow mask per level);
- no flash, bang or scorch: its fuse (FUSE s from the throw) only ends it, and the plugin (Game/BeaconThrowables.cs) calls
  the orbital in where it is then (Orbitals.ArriveAt), and keeps a beacon whose call can't be made from being thrown;
- made at the Gearforge (make_orbital_items.py lists these recipes where the old consumable beacons were).
The old consumable beacon items (make_orbital_items.py) stay, unlisted, so the ones players hold still load and work.

Usage:  blender --background --factory-startup --python tools/orbitals/paint_beacon_flash.py
        python tools/orbitals/make_beacon_throwables.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
        python tools/orbitals/make_orbital_items.py
"""
import argparse
import json
import shutil
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
sys.path.insert(0, str(Path(__file__).resolve().parent))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_json, read_text, run_main, stable_id, swap, to_json  # noqa: E402
from beacon_list import LISTED  # noqa: E402

FLASH = "CharacterTools/Grenades/Flash"
ASSETS = ROOT / "sdkmod" / "GridRobotics" / "Assets" / "BeaconThrowables"
PICTURES = ASSETS / "Pictures"
FUSE = 5.0            # s from the throw till its call arrives (the old beacons' beacon_fuse_s)
GLOW = 20             # its coloured parts' glow (EmissivityMultiplier: about x16-25 stays its colour; x80 goes white)
MASS = 1              # kg (the old beacons')
UNITS = 10_000_000    # ticks a second
# (its models' first level is over the Mod SDK's triangle limit: the flashbang's own 5153 / 5157, which the game's content
# isn't held to; unlocked in their metas, as L.A.S.E.R's Plasma Grenade's)
UNLOCK_LOD0 = {"VRage:Keen.VRage.ContentPipeline.Models.ModelAssetSettings": {
    "UnlockLOD0TriangleLimits": True, "UnlockAllLODTriangleLimits": False, "UnlockHigherLODMaterialLimits": False,
    "UnlockMaterialLimits": False, "UnlockMeshPartLimits": False, "UnlockColliderLimits": False,
    "UnlockFracturesLimits": False, "UnlockLODCountLimits": False}}
TOOLS_CONFIG = "e4de8d3f-b37e-4427-8fff-0e13a28ff3b7"
FLOATING_CONFIG = "f26ed8fd-6e7c-48ee-84ed-1d978040ae54"
FLASH_ITEM = "23b6bb19-7891-40ea-8497-f20f06ca6362"
FLASH_TOOL_PREFAB = "1f7dfae7-3173-4a74-a626-a9b77dc00d26"
FLASH_THROWN_PREFAB = "90264a77-f7ae-4f2b-a372-c585da6f2a0b"
FLASH_SLOT = "425d0937-70bb-48d1-a815-eddb1e5973ea"     # its ThrowableFlashComponent (blinds, deafens, its blast)
BLAST_LOOK_SLOT = "e352aeec-59bb-4ec9-91f6-c2457012a693"  # its BlockExplosionEffectComponent (its bang's look and scorch)
# the flashbang's files each beacon has a copy of (the rest it names stay the game's: its throw, arc, physics, flight trail)
COPIES = ["FlashGrenade.partialdef", "FlashGrenade_Server.partialdef", "FlashGrenade_ServerComposition.partialdef",
          "FlashGrenade_Client.partialdef", "FlashGrenade_ClientComposition.partialdef",
          "FlashGrenade_HandToolModelComponentDefinition.partialdef", "FlashGrenade_ToolComponentDefinition.partialdef",
          "FlashGrenade_ToolTileDefinition.def",
          "Item/FlashGrenadeItem.partialdef", "Item/FlashGrenadeItem_Server.partialdef",
          "Item/FlashGrenadeItem_ServerComposition.partialdef", "Item/FlashGrenadeItem_Client.partialdef",
          "Item/FlashGrenadeItem_ClientComposition.partialdef", "Item/FlashGrenadeItem_FloatingObjectModelComponent.partialdef",
          "Item/FlashGrenadeItem_ThrowableFuseDefinition.def", "Item/FlashGrenade_ItemDefinition.def",
          "Item/FlashbangItemRecipeDefinition.def",
          "Models/FlashGrenade.model", "Models/FloatingObjectFlash/FlashGrenadeFO.model"]
# its materials, a level each: (folder, material, our pictures' tag)
LEVELS = [("LOD0", "FlashGrenade", ""), ("LOD1", "FlashGrenade_LOD1", "_LOD1"), ("LastLOD", "FlashGrenade_LastLOD", "_LastLOD")]
MESHES = ["Models/FlashGrenade.fbx", "Models/FlashGrenade_LOD1.fbx", "Models/FlashGrenade_LOD2.fbx",
          "Models/FlashGrenade_Collision.gltf", "Models/FlashGrenade_Collision.bin",
          "Models/FloatingObjectFlash/FlashGrenadeFO.fbx", "Models/FloatingObjectFlash/FlashGrenadeFO_LOD1.fbx",
          "Models/FloatingObjectFlash/FlashGrenadeFO_LOD2.fbx"]


def pascal(s: str) -> str:
    return "".join(p[:1].upper() + p[1:] for p in s.split("_"))


def item_id(row_id: str) -> str:
    """The throwable beacon's item id (BeaconThrowables.cs works it out the same way)."""
    return stable_id(f"beacon-throwable:{row_id}:item")


def recipe_id(row_id: str) -> str:
    return stable_id(f"beacon-throwable:{row_id}:recipe")


def own(doc):
    v = doc["$Value"]
    return v["Manipulator"]["Guid"] if "Manipulator" in v else v["Guid"]


def body(doc):
    v = doc["$Value"]
    return v["Manipulator"] if "Manipulator" in v else v


def drop_slot(lst: dict, key: str):
    """Takes a component slot out of a delta-encoded list (a composition's Components, a prefab's ObjectBuilders): its key,
    its insertion, the later insertions' places moved up one."""
    keys = lst["Keys"]
    if key not in keys:
        raise Fail(f"the flashbang's slot {key} isn't where it was")
    at = keys.index(key)
    keys.pop(at)
    changed = []
    for c in lst["Changed"]:
        if c["Index"] == at:
            if c["Kind"] != "Insert":
                raise Fail(f"the flashbang's slot {key} isn't one of its own (not inserted)")
            continue
        if c["Index"] > at:
            c["Index"] -= 1
        changed.append(c)
    lst["Changed"] = changed


def drop_tag(m: dict, key: str):
    tags = m["TagSlots"]["ModifiedKeys"]
    left = [t for t in tags if t["$Value"] != key]
    if len(left) != len(tags) - 1:
        raise Fail(f"the flashbang's tag for slot {key} isn't where it was")
    m["TagSlots"]["ModifiedKeys"] = left


def override(target, kind, manipulator, bundles):
    return {"$Bundles": bundles, "$Type": "VRage:Keen.VRage.ContentPipeline.Definitions.PartialDefinitionDiff",
            "$Value": {"BaseDefinition": target, "PartialDefinitionKind": "Override", "Manipulator": manipulator,
                       "DefinitionType": kind, "PriorityOverride": False}}


def added(pairs):
    return {"$DeltaEncoded": True, "RemovedKeys": [], "ModifiedKeys": [{"$Key": k, "$Value": v} for k, v in pairs]}


def type_of(doc):
    t = doc["$Type"]
    return t[:-len("ObjectBuilder")] if t.endswith("ObjectBuilder") else t


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    vanilla = sdk / "GameData" / "Vanilla" / "Assets"
    flash = vanilla / FLASH
    if not (flash / "FlashGrenade.partialdef").exists():
        raise Fail(f"Mod SDK game data not found under {sdk} (no {FLASH})")
    rows = [r for r in read_json(ROOT / "design" / "sheets" / "orbitals.json")["rows"] if r["effect"] in LISTED]
    need = [f"{pascal(r['id'])}{t}" for r in rows for t in ("_albedo.png", "_LOD1_albedo.png", "_LastLOD_albedo.png", "_Icon_200.png", "_Bundle_200.png")]
    need += [f"Flash{t}_emissive.png" for _, _, t in LEVELS]
    missing = [n for n in need if not (PICTURES / n).exists()]
    if missing:
        raise Fail("paint the pictures first (" + ", ".join(missing[:4]) + " ...): blender --background --factory-startup "
                   "--python tools/orbitals/paint_beacon_flash.py")

    def asset_id(rel):
        return read_json(Path(str(flash / rel) + ".meta"))["$Value"]["AssetID"]

    written = set()

    def put_def(path, doc, guid):
        put(path, to_json(doc))
        meta(path, guid)
        written.update((path, Path(str(path) + ".meta")))

    def keep(path, guid):
        meta(path, guid)
        written.update((path, Path(str(path) + ".meta")))

    keep(ASSETS, stable_id("beacon-throwables:folder"))
    keep(PICTURES, stable_id("beacon-throwables:pictures"))
    # ---- the flashbang's meshes, copied once with ids of their own (every beacon's models name these)
    meshes = ASSETS / "Meshes"
    meshes.mkdir(parents=True, exist_ok=True)
    keep(meshes, stable_id("beacon-throwables:meshes"))
    mesh_ids = {}
    for rel in MESHES:
        dst = meshes / Path(rel).name
        if not dst.exists() or dst.stat().st_size != (flash / rel).stat().st_size:
            shutil.copyfile(flash / rel, dst)
        mesh_ids[asset_id(rel)] = stable_id("beacon-throwables:mesh:" + Path(rel).name)
        keep(dst, mesh_ids[asset_id(rel)])
    # ---- the glow masks, shared
    masks = {}
    for _, _, tag in LEVELS:
        masks[tag] = stable_id(f"beacon-throwables:mask{tag}")
        keep(PICTURES / f"Flash{tag}_emissive.png", masks[tag])

    # the flashbang's own ids of what each beacon copies (definitions, the two models, the three materials and their
    # colour and glow pictures' textures)
    copied = {}
    for rel in COPIES:
        if rel.endswith(".model"):
            copied[asset_id(rel)] = rel
        else:
            copied[own(read_json(flash / rel))] = rel
    mats = {}
    for folder, name, tag in LEVELS:
        m = read_json(flash / "Material" / folder / f"{name}.def")
        mats[tag] = m
        copied[m["$Value"]["Guid"]] = f"Material/{folder}/{name}.def"
        for k in ("cm", "add"):
            copied[asset_id(f"Material/{folder}/{name}_{k}.comptex")] = f"Material/{folder}/{name}_{k}.comptex"

    items, recipes = [], []
    for r in rows:
        rid, P = r["id"], pascal(r["id"])
        out = ASSETS / P
        out.mkdir(parents=True, exist_ok=True)
        keep(out, stable_id(f"beacon-throwable:{rid}:folder"))
        S = lambda what: stable_id(f"beacon-throwable:{rid}:{what}")   # noqa: E731
        mapping = {g: S("copy:" + rel) for g, rel in copied.items()}
        mapping[FLASH_ITEM] = item_id(rid)
        mapping[own(read_json(flash / "Item/FlashbangItemRecipeDefinition.def"))] = recipe_id(rid)
        mapping.update(mesh_ids)
        pics = {}
        for kind in ("_albedo", "_LOD1_albedo", "_LastLOD_albedo", "_Icon_200", "_Bundle_200"):
            pics[kind] = S("picture" + kind)
            keep(PICTURES / f"{P}{kind}.png", pics[kind])
        mapping[asset_id("Icons/FlashGrenade_Icon_200.png")] = pics["_Icon_200"]
        mapping[asset_id("Icons/FlashGrenade_Icon_Bundle_200.png")] = pics["_Bundle_200"]
        docs = {}
        for rel in COPIES:
            raw = read_text(flash / rel)
            docs[rel] = json.loads(swap(raw, mapping))

        # its materials: the flashbang's, their colour pictures ours, a glow mask added, glowing
        for folder, name, tag in LEVELS:
            albedo_theirs = asset_id(f"Material/{folder}/{name}_albedo.png")
            cm = read_json(flash / "Material" / folder / f"{name}_cm.comptex")
            if albedo_theirs not in json.dumps(cm):
                raise Fail(f"the flashbang's {name}_cm.comptex no longer names its colour picture")
            cm = json.loads(json.dumps(cm).replace(albedo_theirs, pics[tag + "_albedo"]))
            cm_id = mapping[asset_id(f"Material/{folder}/{name}_cm.comptex")]
            put_def(out / f"{P}{tag}_cm.comptex", cm, cm_id)
            add = read_json(flash / "Material" / folder / f"{name}_add.comptex")
            src = add["$Value"]["PresetModel"]["TextureSourceModels"]
            if len(src) < 2 or add["$Value"]["PresetReference"] != "{G}aa524acf-9017-43ff-a5d8-48fcbc48cade":
                raise Fail(f"the flashbang's {name}_add.comptex isn't as it was (AO, then glow)")
            src[1]["Texture"] = "{G}" + masks[tag]
            add_id = mapping[asset_id(f"Material/{folder}/{name}_add.comptex")]
            put_def(out / f"{P}{tag}_add.comptex", add, add_id)
            m = json.loads(json.dumps(mats[tag]))
            v = m["$Value"]
            v.update({"Guid": mapping[v["Guid"]], "ColorMetalTexture": "{G}" + cm_id, "ExtensionsTexture": "{G}" + add_id,
                      "EmissivityMultiplier": GLOW})
            put_def(out / f"{P}{tag}_Material.def", m, v["Guid"])

        # its models: the flashbang's, our meshes and materials
        for rel in ("Models/FlashGrenade.model", "Models/FloatingObjectFlash/FlashGrenadeFO.model"):
            d = docs.pop(rel)
            for g in d["$Value"]["GeometryAssets"]:
                if g["AssetReference"][3:] not in mesh_ids.values():
                    raise Fail(f"the flashbang's {rel} names a mesh that isn't copied ({g['AssetReference']})")
            name = f"{P}_Held.model" if "FO" not in rel else f"{P}_Thrown.model"
            put(out / name, to_json(d))
            meta(out / name, mapping[asset_id(rel)], UNLOCK_LOD0)
            written.update((out / name, Path(str(out / name) + ".meta")))

        def the(rel):
            return body(docs[rel])

        # no flash, no bang: its thrown object without the flashbang's flash (server) and its blast's look (client)
        sc, sp = the("Item/FlashGrenadeItem_ServerComposition.partialdef"), the("Item/FlashGrenadeItem_Server.partialdef")
        drop_slot(sc["Components"], FLASH_SLOT)
        drop_tag(sc, FLASH_SLOT)
        drop_slot(sp["_entity"]["ObjectBuilders"], FLASH_SLOT)
        cc, cp = the("Item/FlashGrenadeItem_ClientComposition.partialdef"), the("Item/FlashGrenadeItem_Client.partialdef")
        drop_slot(cc["Components"], BLAST_LOOK_SLOT)
        drop_tag(cc, BLAST_LOOK_SLOT)
        drop_slot(cp["_entity"]["ObjectBuilders"], BLAST_LOOK_SLOT)
        for d in (sc, sp, cc, cp):
            text = json.dumps(d)
            if "318b89ea-a9c3-4175-ac35-c22253505a8a" in text or "dbc24419-7995-4c70-bd0b-ea692d5b147a" in text:
                raise Fail("the flashbang's flash or blast look is still named by a beacon's thrown object")

        fuse = the("Item/FlashGrenadeItem_ThrowableFuseDefinition.def")
        if "Fuse" not in fuse:
            raise Fail("the flashbang's fuse isn't as it was")
        fuse["Fuse"] = round(FUSE * UNITS)
        desc = f"Throw it: {FUSE:g} s later the {r['name']} arrives where it lies. Needs an Orbital Relay in range."
        tool = the("FlashGrenade_ToolComponentDefinition.partialdef")
        tool["DisplayName"] = r["item"]   # (its Name kept: the characters' grenade clips play by it)
        tile = the("FlashGrenade_ToolTileDefinition.def")
        if tile.get("ToolPrefab") != mapping[FLASH_TOOL_PREFAB]:
            raise Fail("the flashbang's tile doesn't name its tool")
        tile.update({"Name": r["item"], "Description": desc, "Order": tile.get("Order", 0) + 10 + len(items)})
        tile["Subcategories"] = [{"Key": S(f"tile:sub:{i}"), "Value": e["Value"]} for i, e in enumerate(tile["Subcategories"])]
        item = the("Item/FlashGrenade_ItemDefinition.def")
        item.update({"DisplayName": r["item"], "Description": desc, "MassPerUnit": MASS, "ExplosiveRisk": 0,
                     "ShowDiscoveryFanfare": False})
        recipe = the("Item/FlashbangItemRecipeDefinition.def")
        if [o["Value"]["Item"] for o in recipe["Outputs"]] != [item_id(rid)]:
            raise Fail("the flashbang's recipe isn't as it was (one output, the flashbang)")
        recipe.update({"DisplayNameOverride": r["item"], "DescriptionOverride": desc,
                       "Inputs": [{"Key": S(f"recipe:input:{i}"), "Value": dict(e["Value"])} for i, e in enumerate(recipe["Inputs"])],
                       "Outputs": [{"Key": S("recipe:output"), "Value": {"Item": item_id(rid), "Amount": 1}}]})
        for rel, d in docs.items():
            put_def(out / (P + "_" + (Path(rel).name.replace("FlashGrenade", "").replace("Flashbang", "").lstrip("_").replace(".partialdef", "Tool.partialdef", 1) if Path(rel).name == "FlashGrenade.partialdef" else Path(rel).name.replace("FlashGrenade", "").replace("Flashbang", "").lstrip("_"))), d, own(d))
        items.append((mapping[FLASH_TOOL_PREFAB], item_id(rid), mapping[FLASH_THROWN_PREFAB]))
        recipes.append(recipe_id(rid))
        print(f"  {r['item']}: item {item_id(rid)}, colour #{r['beaconColor']}")

    # ---- the game's tables (Overrides: additions): its tool by its item, its thrown look
    configs = vanilla / "System" / "Configurations"
    tools, floating = read_json(configs / "ToolsConfiguration.def"), read_json(configs / "FloatingObjectPrefabsConfiguration.def")
    if (tools["$Value"]["Guid"], floating["$Value"]["Guid"]) != (TOOLS_CONFIG, FLOATING_CONFIG):
        raise Fail("the game's tools or dropped-item tables aren't where they were (System/Configurations)")
    if tools["$Value"]["ItemPrefabs"].get(FLASH_TOOL_PREFAB) != FLASH_ITEM or floating["$Value"]["ItemPrefabs"].get(FLASH_ITEM) != FLASH_THROWN_PREFAB:
        raise Fail("the game's tools or dropped-item tables aren't as they were (the flashbang's entries)")
    put_def(ASSETS / "BeaconThrowables_Tools_Override.partialdef",
            override(TOOLS_CONFIG, type_of(tools), {"ItemPrefabs": added([(t, i) for t, i, _ in items])}, tools["$Bundles"]),
            stable_id("beacon-throwables:override:tools"))
    put_def(ASSETS / "BeaconThrowables_ThrownLook_Override.partialdef",
            override(FLOATING_CONFIG, type_of(floating), {"ItemPrefabs": added([(i, p) for _, i, p in items])}, floating["$Bundles"]),
            stable_id("beacon-throwables:override:thrown-look"))

    for f in sorted(ASSETS.rglob("*")):   # (what this no longer writes)
        if f.is_file() and f not in written and f.suffix.lower() not in (".png",) and not f.name.endswith(".png.meta"):
            if f.suffix.lower() in (".fbx", ".gltf", ".bin") and f.parent == meshes:
                continue
            f.unlink()
            print(f"  removed {f.relative_to(ASSETS)} (no longer written)")
    print(f"beacon throwables written: {ASSETS} ({len(rows)} beacons, fuse {FUSE:g} s)")


if __name__ == "__main__":
    run_main(main)
