#!/usr/bin/env python3
"""Writes the Ship Gravity Wave Gun's Mod SDK content (sdkmod/GravityWaves/Assets/ShipGravityGun) next to its forged model.

A 2 m ship tool:
- a copy of the game's 2 m Rocket Launcher (its definitions, ids swapped): fired from the ship's controls along its front, its
  ammo (Tractor Beam Ammo, one a clip) through the small conveyor port underneath, its inventory opened at its back;
- the mod's scripts make it a tractor beam (Scripts/Simulation/TractorTurret.cs ShipGunFrame, Client/TractorTurretClient.cs):
  fire takes the loose grid ahead, fire again lets go, the ship tows what it holds; this writes their ids and numbers
  (ShipGunIds.g.cs, from the projectiles sheet's ship_tractor_beam row);
- the Tractor Beam Turret's light (light menu; its glow follows the light colour) and orb: the game's small gyroscope's sphere
  as a part of its own (the gyroscope's way: a part the game adds at a dummy once the block is built), spinning while it works,
  in every palette colour (the scripts show the one nearest its light's colour).

Usage: run tools/gravity/make_gravity_gun.py first (shared glow materials and ammo), then
        blender --background --factory-startup --python tools/shipgun/forge_ship_gravity_gun.py -- sdkmod/GravityWaves/Assets/ShipGravityGun
        python tools/shipgun/make_ship_gravity_gun.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
"""
import argparse
import copy
import json
import math
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from gwtools import Fail, find_sdk, meta, projectile, put, read_json, read_text, ROOT, run_main, stable_id, swap, to_json  # noqa: E402
from gwblockdefs import MIN_BLOCK_MASS, MORE_MATERIALS, block_space, by_guid, collision_cells, mass_of, material_unlock, vec  # noqa: E402
from gravity.make_gravity_gun import HIDDEN, PALETTE, SHOT_SOUND  # noqa: E402
from tractor.make_tractor_turret import (ANIMATION_KEY, ANIMATION_TYPE, AMMO_FILE, GLOW_FILE, GLOW_MATERIAL, GRAVITY_ROUND, GYRO,  # noqa: E402
                                         LATE, LIGHT, LIGHT_COLOUR, LIGHT_KEY, LIGHT_START, MATERIAL_SOURCES, METAL, MODEL_SETTINGS,
                                         NO_UNLOCKS, ORB_SPIN, ORB_SPIN_FAST, ORB_SPINDOWN, ORB_SPINUP, PAINT_GUN, PAINTED,
                                         POINT_LIGHT_RENDER, POINT_LIGHT_TYPE, RENDER_KEY, RENDER_TYPE, ROCKET, ROCKET_ROUND,
                                         SWAPPER_KEY, SWAPPER_TYPE, TOGGLE_KEY, TOGGLE_TYPE, TRACTOR_AMMO, child_of, extra_inputs,
                                         glow_material, keyed_insert, light_range, object_builder_keys, tag_slots,
                                         weapon_object_builder)

STEM = "ShipGravityGun"
S = lambda name: stable_id("ship-gravity-gun:" + name)   # noqa: E731  (its ids)
NAME = "Ship Gravity Wave Gun"
ROW = "ship_tractor_beam"   # its numbers: the projectiles sheet's row
TIMES = 2            # it costs and weighs this many times the game's 2 m Rocket Launcher
POWER = 50           # what it draws (the Tractor Beam Turret's)
EXTRA = [("GravityCore", 1), ("PlatinumElectrode", 2)]   # besides the launcher's mix: the hand gun's gravity
LAUNCHER = "Blocks/RocketLauncher/200"
SUBCATEGORY = "57d383fb-b3f3-4ce9-bc56-35b1b1ccae92"   # build menu: Tools, Construction (the game's ship welders and grinders)
PROJECT = ROOT / "sdkmod" / "GravityWaves"
IDS_CS = PROJECT / "Scripts" / "Simulation" / "ShipGunIds.g.cs"
# the 2 m Rocket Launcher's definitions the copies start from (their own ids)
V = dict(
    Binding="941a3934-bce0-4993-aea0-6870e4928b3d", ServerPrefab="859aba43-4f55-43e9-9171-75ca91f83bf9",
    ServerComp="94eac795-edf5-48eb-8837-6618972b08bf", ClientPrefab="1075a9b1-0335-4fec-9aa2-da2e85d4b0a5",
    ClientComp="72c0119b-65cc-4886-995b-3e592f49fff5", Powerable="8823b61e-a47f-4955-820c-7f746495bbe1",
    BlockModel="386f0df1-3901-4527-99b6-db5c19cdd3f7", Breakable="6954fc52-6a81-436a-92dc-73313f66f53c",
    Weapon="b8e8c23b-d74d-4892-8f23-226ee5bec2ce", Inventory="518b319c-5393-46a2-aaa1-53de0d04af49",
    WeaponFx="40bb0794-f9f5-4bc7-bf52-cb78b8c0ffeb", Audio="d350977c-9ca1-4200-b0e0-c858beb5d7ce",
    BlockFx="717a6586-0d54-4279-abd7-4ebb6c875a49",
    BaseModel="19f69bfb-12d9-48f6-b36a-6d56ad584308", FracturedModel="33956d9f-155e-4c7b-b2ce-67060272f532",
    DeformedModel="3f0ea357-6bf3-4958-b800-0df9775e0493", Icon="fcc51198-1bc4-4242-9b04-bbf4119de220",
    # the small Interior Light's light and lit-material swap (its light menu)
    PointLight="43dbdec4-ab9c-49ff-847d-e228680f85f3", Swapper="624382bd-d060-4294-ae0c-977f48e3d797",
)
COPIES = [   # (folder, the game's file, ours, its own id's key)
    (LAUNCHER, "RockerLauncher200.partialdef", f"{STEM}.partialdef", "Binding"),
    (LAUNCHER, "RockerLauncher200_Server.partialdef", f"{STEM}_Server.partialdef", "ServerPrefab"),
    (LAUNCHER, "RockerLauncher200_ServerComposition.partialdef", f"{STEM}_ServerComposition.partialdef", "ServerComp"),
    (LAUNCHER, "RockerLauncher200_Client.partialdef", f"{STEM}_Client.partialdef", "ClientPrefab"),
    (LAUNCHER, "RockerLauncher200_ClientComposition.partialdef", f"{STEM}_ClientComposition.partialdef", "ClientComp"),
    (LAUNCHER, "RockerLauncher200_RocketLauncherPowerableBlockDefinition.partialdef", f"{STEM}_PowerableBlockDefinition.partialdef", "Powerable"),
    (LAUNCHER, "RockerLauncher200_BlockModelDefinition.partialdef", f"{STEM}_BlockModelDefinition.partialdef", "BlockModel"),
    (LAUNCHER, "RockerLauncher200_BreakableBlockDefinition.partialdef", f"{STEM}_BreakableBlockDefinition.partialdef", "Breakable"),
    (LAUNCHER, "RockerLauncher200_RocketTurret_ProjectileWeaponDefinition.partialdef", f"{STEM}_ProjectileWeaponDefinition.partialdef", "Weapon"),
    (LAUNCHER, "RockerLauncher200_Rocket_InventoryDefinition.partialdef", f"{STEM}_InventoryDefinition.partialdef", "Inventory"),
    (LAUNCHER, "RockerLauncher200_ProjectileWeaponEffectsDefinition.partialdef", f"{STEM}_ProjectileWeaponEffectsDefinition.partialdef", "WeaponFx"),
    (LAUNCHER, "RockerLauncher200_ProjectileWeaponAudioDefinition.partialdef", f"{STEM}_ProjectileWeaponAudioDefinition.partialdef", "Audio"),
    (LAUNCHER, "RockerLauncher200_Weapons(Hitscan)_BlockEffectsComponentDefinition.partialdef", f"{STEM}_BlockEffectsComponentDefinition.partialdef", "BlockFx"),
    (LIGHT, "InteriorLight50_PointLightDefinition.partialdef", f"{STEM}_PointLightDefinition.partialdef", "PointLight"),
    (LIGHT, "InteriorLight50_ColoringMaterialSwapperDefinition.partialdef", f"{STEM}_ColoringMaterialSwapperDefinition.partialdef", "Swapper"),
]
MODELS = {"BaseModel": (f"{STEM}_Base", "base"), "FracturedModel": (f"{STEM}_Fractured", "fractured"),
          "DeformedModel": (f"{STEM}_Deformed", "deformed"), "OrbModel": (f"{STEM}_Orb", "orb")}
# the orb as a part of the block's own, as the game's small gyroscope's sphere is the gyroscope's (its part's dummy, dummy type and
# parts definition), on the gatling's barrel part's root (a hierarchy and a place); the gyroscope's part's key and type
GYRO_DUMMY = (GYRO + "/Gyroscope50_BlockModelDefinition.partialdef", "RotatingSubparts")
GATLING_PART = "Blocks/GatlingCannon/GatlingCannon/200/Subpart"
PART_KEY = "05d0b6a8-785d-4817-9e63-2826c675df5b"
PART_TYPE = "Game2:Keen.Game2.Client.WorldObjects.CubeBlocks.Effects.ConditionalSubPartsComponent"


def mat_of(part):
    m = part.split("-", 1)[1]
    return m[:-len("_Subpart")] if m.endswith("_Subpart") else m


def model_settings(lay: dict, kind: str):
    """A forged model's meta settings: its triangle and level limits unlocked where the forge says a level is over them (it
    keeps all its own levels), its material limits where a level has more than they allow; None: nothing to unlock."""
    settings = material_unlock(lay, kind)
    if kind in lay.get("unlocked", ()):
        settings = copy.deepcopy(settings) if settings else {MODEL_SETTINGS: dict(NO_UNLOCKS)}
        settings[MODEL_SETTINGS].update(UnlockLOD0TriangleLimits=True, UnlockAllLODTriangleLimits=True, UnlockLODCountLimits=True)
    return settings


def inherited(vanilla: Path, doc: dict, key: str):
    """A definition's value for key: its own, or the first of its bases' (Templates, then Blocks)."""
    v = doc["$Value"]
    m = v.get("Manipulator") or v
    if m.get(key) is not None:
        return m[key]
    base = v.get("BaseDefinition")
    if not base:
        return None
    for folder in ("Templates", "Blocks"):
        try:
            return inherited(vanilla, by_guid(vanilla / folder, base), key)
        except Fail:
            continue
    return None


def placed(entity: dict, at, what: str) -> dict:
    """A child entity (the gyroscope's sphere's) at a place in its parent, still turned as its parent, with no children."""
    ok = False
    for ob in entity["ObjectBuilders"]:
        val = ob.get("Value")
        if isinstance(val, dict) and val.get("$Type", "").endswith("ChildTransformComponentObjectBuilder"):
            val["TransformWithEulerHint"]["Transform"].update({"Position": dict(zip("XYZ", at)), "Orientation": {"X": 0, "Y": 0, "Z": 0, "W": 1}})
            val["TransformWithEulerHint"]["EulerHint"] = {"X": 0, "Y": 0, "Z": 0}
            ok = True
        elif isinstance(val, dict) and val.get("$Type", "").endswith("HierarchyComponentObjectBuilder"):
            val["Children"] = []
    if not ok:
        raise Fail(f"{what} has no place of its own (a child transform) any more")
    return entity


def write_orbs(vanilla: Path, assets: Path, lay: dict, model_ids: dict, put_def, docs: dict) -> dict:
    """The orb, a part of the block's own (the game adds it at the block's orb dummy once the block is built, as the small
    gyroscope's sphere): a root (the gatling's barrel part's: a hierarchy and a place) holding the orb in every palette colour
    (the gun's: PALETTE), each the gyroscope's sphere's composite with our model (its glow in that colour), spinning about its
    axle while the block works (the paint gun's canisters' spin, with the variable speed the scripts turn up while it holds:
    the gyroscopes' animation controller on the block); the green in place, the others far out of sight (HIDDEN), for the
    scripts to show the one nearest its light's colour. The broken models' still orbs are hidden while it's there.
    Returns {"dummy": the dummy type, "parts": the orbs' composites in the palette's order}."""
    def manip(name):
        d = docs[name][0]["$Value"]
        return d["Manipulator"] if "Manipulator" in d else d
    gyro = vanilla / GYRO
    ids = {k: S("orb:" + k) for k in ("Dummy", "Spin", "RootComp", "Prefab", "Part")}
    dt = read_json(gyro / "Gyroscope50_SubParts_DummyTypeDefinition.def")
    dt["$Value"]["Guid"] = ids["Dummy"]
    put_def(f"{STEM}_OrbDummy.def", dt, ids["Dummy"])
    spin = read_json(vanilla / PAINT_GUN / "PaintGun_FrontCanister_Client_InfiniteRotationAnimationDefinition.def")
    if not {"RotationAxis", "AngularSpeed", "AngularSpeedup", "AngularSlowdown"} <= set(spin["$Value"]):
        raise Fail("the paint gun's spin isn't as it was (its axis and speeds)")
    spin["$Value"].update({"Guid": ids["Spin"], "RotationAxis": dict(zip("XYZ", lay["orb_axis"])), "AngularSpeed": ORB_SPIN,
                           "AngularSpeedup": ORB_SPINUP, "AngularSlowdown": ORB_SPINDOWN, "VariableAngularInterpolatedSpeed": ORB_SPIN_FAST})
    put_def(f"{STEM}_Orb_SpinDefinition.def", spin, ids["Spin"])
    mc0 = read_json(gyro / "Subparts" / "S3_ModelComponentDefinition.def")
    comp0 = read_json(gyro / "Subparts" / "Gyroscope50_S3.def")
    kinds0 = {c["Value"]["Type"].rsplit(".", 1)[-1] for c in comp0["$Value"]["Components"]}
    if not {"ModelComponent", "ModelRenderComponent", "ParentRenderAdapterComponent", "InfiniteRotationAnimationComponent"} <= kinds0:
        raise Fail("the gyroscope's sphere isn't as it was (its model, render and spin: Gyroscope50_S3.def)")
    child0 = child_of(read_json(gyro / "Subparts" / "Gyroscope50_Subparts.def"), comp0["$Value"]["Guid"])
    if child0 is None:
        raise Fail("the gyroscope's subparts aren't as they were (its sphere's child entity: Gyroscope50_Subparts.def)")
    green = read_json(assets / f"{STEM}_Orb.model")
    glow = [m for m in green["$Value"]["MaterialAssignments"] if m["MaterialName"] == "GravityGlow"]
    if len(glow) != 1:
        raise Fail(f"{STEM}_Orb.model has no glow slot of its own (GravityGlow)")
    children, parts = [], []
    for k, (name, _) in enumerate(PALETTE):
        stem = f"{STEM}_Orb" + ("" if k == 0 else f"_{name}")
        model_id = model_ids["OrbModel"]
        if k > 0:   # (its model: the green one's, its glow in this colour)
            model_id = S(f"orb:{name}:Model")
            doc = copy.deepcopy(green)
            next(m for m in doc["$Value"]["MaterialAssignments"] if m["MaterialName"] == "GravityGlow")["MaterialReference"] = glow_material(name)
            f = assets / (stem + ".model")
            if not f.exists() or read_json(f) != doc:
                put(f, to_json(doc))
            meta(f, model_id, model_settings(lay, "orb"))
        mc_id, comp_id = S(f"orb:{name}:ModelComponent"), S(f"orb:{name}:Composite")
        mc = copy.deepcopy(mc0)
        mc["$Value"].update({"Guid": mc_id, "Model": "{G}" + model_id, "Dummies": []})
        put_def(f"{stem}_ModelComponentDefinition.def", mc, mc_id)
        comp = copy.deepcopy(comp0)
        v = comp["$Value"]
        v["Guid"] = comp_id
        kinds = {c["Value"]["Type"].rsplit(".", 1)[-1]: c["Value"] for c in v["Components"]}
        kinds["ModelComponent"]["Definition"] = mc_id
        kinds["InfiniteRotationAnimationComponent"]["Definition"] = ids["Spin"]
        put_def(f"{stem}_Composite.def", comp, comp_id)
        child = copy.deepcopy(child0)
        child.update({"$ObjectId": k, "Definition": comp_id, "DebugName": f"ShipGunOrb{name}"})
        placed(child, (0.0, 0.0, 0.0) if k == 0 else HIDDEN, "the gyroscope's sphere")
        children.append({"Key": S(f"orb:{name}:child"), "Value": child})
        parts.append(comp_id)
    # the part: the gatling's barrel part's root holding them
    root = read_json(vanilla / GATLING_PART / "GatlingGun200_Subpart_Client_Composite.def")
    theirs = root["$Value"]["Guid"]
    if sorted(c["Value"]["Type"].rsplit(".", 1)[-1] for c in root["$Value"]["Components"]) != ["ChildTransformComponent", "HierarchyComponent"]:
        raise Fail("the gatling's barrel part's root isn't as it was (a hierarchy and a place)")
    root["$Value"]["Guid"] = ids["RootComp"]
    put_def(f"{STEM}_Orb_Root.def", root, ids["RootComp"])
    prefab = read_json(vanilla / GATLING_PART / "GatlingGun200_Subpart_Client.def")
    ent = prefab["$Value"]["_entity"]
    held = [ob["Value"] for ob in ent["ObjectBuilders"] if isinstance(ob.get("Value"), dict)
            and ob["Value"].get("$Type", "").endswith("HierarchyComponentObjectBuilder")]
    if ent["Definition"] != theirs or len(held) != 1:
        raise Fail("the gatling's barrel part isn't as it was (its root, its hierarchy)")
    held[0]["Children"] = children
    ent.update({"Definition": ids["RootComp"], "DebugName": "ShipGunOrbs"})
    prefab["$Value"]["Guid"] = ids["Prefab"]
    put_def(f"{STEM}_Orb_Prefab.def", prefab, ids["Prefab"])
    hide = sorted({x for k in ("fractured", "deformed") for x in lay["parts"][k] if x.endswith("_Subpart")})
    if not hide:
        raise Fail("the broken models have no still orb to hide (the forge's still copies)")
    part = read_json(gyro / "Gyroscope50_ConditionalSubPartsDefinition.def")
    if not {"SubParts", "MeshPartsToHideWhenActive"} <= set(part["$Value"]):
        raise Fail("the gyroscope's parts definition isn't as it was")
    part["$Value"].update({"Guid": ids["Part"], "SubParts": {ids["Dummy"]: ids["Prefab"]},
                           "MeshPartsToHideWhenActive": [{"Key": S("orb:hide:" + x), "Value": x} for x in hide]})
    put_def(f"{STEM}_ConditionalSubPartsDefinition.def", part, ids["Part"])
    # the block: the part on its client; the gyroscopes' animation controller on both (it spins the orbs while the block works);
    # an object builder (none: null) for each in its prefabs
    for comp_name, prefab_name, keys in ((f"{STEM}_ClientComposition.partialdef", f"{STEM}_Client.partialdef", (PART_KEY, ANIMATION_KEY)),
                                         (f"{STEM}_ServerComposition.partialdef", f"{STEM}_Server.partialdef", (ANIMATION_KEY,))):
        c = manip(comp_name)
        if PART_KEY in keys:
            keyed_insert(c["Components"], PART_KEY, {"Definition": ids["Part"], "Type": PART_TYPE})
            tag_slots(c, [("ConditionalSubPartsComponent", PART_KEY)])
        keyed_insert(c["Components"], ANIMATION_KEY, {"Definition": None, "Type": ANIMATION_TYPE})
        tag_slots(c, [("FunctionalBlockAnimationControllerComponent", ANIMATION_KEY)])
        e = manip(prefab_name)["_entity"]
        if not (e.get("ObjectBuilders") or {}).get("Keys"):   # (none of its own: its base's, then ours)
            e["ObjectBuilders"] = {"$DeltaEncoded": True, "Keys": object_builder_keys(vanilla, docs[prefab_name][0]), "Changed": [], "Removed": []}
        for key in keys:
            keyed_insert(e["ObjectBuilders"], key, None)
    return {"dummy": ids["Dummy"], "parts": parts, "hidden": hide}


def write_ids(ID: dict, lay: dict, parts: list):
    """Its ids and numbers for the mod's scripts (Scripts/Simulation/ShipGunIds.g.cs)."""
    row = projectile(ROW)
    lines = [
        "// Generated by tools/shipgun/make_ship_gravity_gun.py: what the mod's scripts know the Ship Gravity Wave Gun by. Don't edit.",
        "using System;",
        "",
        "namespace GravityWaves;",
        "",
        "/// <summary>The Ship Gravity Wave Gun's ids and numbers (its content's).</summary>",
        "public static class ShipGunIds   // (public: the players' side's scripts are another assembly)",
        "{",
        f"    public static readonly Guid Block = new(\"{ID['Powerable']}\");   // its block definition",
        f"    public static readonly Guid ServerComposition = new(\"{ID['ServerComp']}\");   // its block entity's composition, server's scene",
        f"    public static readonly Guid ClientComposition = new(\"{ID['ClientComp']}\");   // and a player's",
        f"    public const float Lens = {lay['muzzle']}f;   // m ahead of the block's middle: where the beam leaves (the orb's front axle's tip)",
        f"    public const float Shot = {lay['barrel'][1]}f;   // m ahead of the block's middle: its round's barrel (just out of its collision)",
        f"    public const float Range = {float(row['rangeM'])}f;   // m: how far it takes a grid",
        f"    public const float MaxMass = {float(row['maxMassKg'])}f;   // kg: the heaviest it takes",
        f"    public const float BeamWidth = {float(row['beamWidth'])}f;   // its beam's width, times the gun's",
        "",
        "    // its orb in each palette colour (GravityIds.PaletteNames' order), the parts' compositions: green in place, the rest at",
        "    // GravityIds.Hidden*, each at its parent's origin when shown",
        "    public static readonly Guid[] OrbParts = { " + ", ".join('new("' + g + '")' for g in parts) + " };",
        "}",
        "",
    ]
    text = "\n".join(lines)
    if float(row["pullSpeedMps"]) != float(projectile("tractor_beam")["pullSpeedMps"]) or \
            float(row["pullResponse"]) != float(projectile("tractor_beam")["pullResponse"]):
        raise Fail(f"the sheet's {ROW} pulls as the turret's (its script uses TractorIds.PullSpeed and PullResponse): make them the same")
    if not IDS_CS.exists() or IDS_CS.read_text(encoding="utf-8") != text:
        IDS_CS.write_text(text, encoding="utf-8", newline="\n")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    vanilla = sdk / "GameData" / "Vanilla" / "Assets"
    rl = vanilla / LAUNCHER
    for key, file in (("Binding", "RockerLauncher200.partialdef"), ("BlockModel", "RockerLauncher200_BlockModelDefinition.partialdef"),
                      ("Weapon", "RockerLauncher200_RocketTurret_ProjectileWeaponDefinition.partialdef"),
                      ("Powerable", "RockerLauncher200_RocketLauncherPowerableBlockDefinition.partialdef")):
        if not (rl / file).exists() or read_json(rl / file)["$Value"]["Manipulator"]["Guid"] != V[key]:
            raise Fail(f"the game's 2 m Rocket Launcher isn't as it was ({file})")
    assets = PROJECT / "Assets" / STEM
    layout_file = ROOT / "tools" / "shipgun" / "layout.json"
    if not (assets / f"{STEM}_Base.fbx").exists() or not layout_file.exists():
        raise Fail("forge it first: blender --background --factory-startup --python tools/shipgun/forge_ship_gravity_gun.py -- " + str(assets))
    lay = read_json(layout_file)
    if lay.get("stem") != STEM:
        raise Fail(f"{layout_file.name} isn't the Ship Gravity Wave Gun's layout")
    if not GLOW_FILE.exists() or read_json(GLOW_FILE)["$Value"]["Guid"] != GLOW_MATERIAL:
        raise Fail("the Gravity Wave Gun's green glow (GravityGlow) isn't made: run python tools/gravity/make_gravity_gun.py first")
    if not AMMO_FILE.exists() or read_json(AMMO_FILE)["$Value"]["Guid"] != TRACTOR_AMMO:
        raise Fail("the Tractor Beam Ammo isn't made: run python tools/gravity/make_gravity_gun.py first")
    ID = {k: S(k) for k in V}
    ID.update(Density=S("Density"), Group=S("BlockGroup"), Kind=S("BlockKind"), Folder=S("Folder"), Recipe=S("Recipe"))
    meta(assets, ID["Folder"])

    def put_def(name, doc, guid):
        put(assets / name, to_json(doc))
        meta(assets / name, guid)

    # ---- the models: the forged files' metas and the .model files (the game's materials on our slots)
    files = {}
    for f in sorted(assets.iterdir()):
        if f.suffix.lower() in (".fbx", ".gltf", ".png"):
            files[f.name] = S(f.name)
            meta(f, files[f.name])
    ids = {}
    for src in MATERIAL_SOURCES + [LAUNCHER + "/Models/NonFractured/RocketLauncher200.model"]:
        for m in read_json(vanilla / src)["$Value"]["MaterialAssignments"]:
            ids.setdefault(m["MaterialName"], m["MaterialReference"])
    for n, ref in MORE_MATERIALS.items():
        ids.setdefault(n, ref)
    ids.setdefault("PaintedMetalGrey", read_json(vanilla / "BlockMaterials" / "PaintedMetalGrey.def")["$Value"]["Guid"])
    ids["GravityGlow"] = GLOW_MATERIAL
    zero = vec(0, 0, 0)
    model_ids = {}
    for key, (stem, kind) in MODELS.items():
        used = lay["materials"][kind]
        assigns = []
        for n in sorted(set(m for lod in used.values() for m in lod)):
            base = n[:-len("_Subpart")] if n.endswith("_Subpart") else n
            ref = ids.get(n) or ids.get(base)
            if not ref and (vanilla / "BlockMaterials" / f"{base}.def").exists():
                ref = ids[base] = read_json(vanilla / "BlockMaterials" / f"{base}.def")["$Value"]["Guid"]
            if not ref:
                raise Fail(f"no game material for slot {n}")
            assigns.append({"MaterialName": n, "MaterialReference": ref})
        part = kind == "orb"   # (a part of its own: about its middle, no collision, no precise collider: as the gyroscope's sphere)
        collision = None if part else files.get(stem + "_collision.gltf")
        model = {
            "$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "2.3.0.2610"},
            "$Type": "VRage:Keen.VRage.ContentPipeline.Models.ModelAssetData",
            "$Value": {
                "MaterialAssignments": assigns,
                "MaterialStateOverrides": [],
                "GeometryAssets": [
                    {"AssetReference": "{G}" + files[stem + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"],
                     "UsedMaterials": used[str(lod)],
                     "Transformations": {"Translation": vec(0.125, 0.125, 0.125) if lod == 0 and not part else zero, "Rotation": zero, "Scale": 1}}
                    for lod in range(len(used))],
                "SnapToGrid": False,
                "SuggestedModelSize": None,
                "CollisionShapesAsset": {"AssetReference": "{G}" + collision if collision else None, "GroupsByFracture": [],
                                         "GeneratePreciseCollider": not part},
            },
        }
        f = assets / (stem + ".model")
        if not f.exists() or read_json(f) != model:
            put(f, to_json(model))
        model_ids[key] = S(key)
        meta(f, model_ids[key], model_settings(lay, kind))

    # ---- the definitions: the launcher's and the light's, ids swapped
    icon = files[f"{STEM}_200.png"]
    mapping = {V[k]: ID[k] for k in V if k not in MODELS and k != "Icon"}
    mapping[V["Icon"]] = icon
    for key in MODELS:
        if key in V:   # (the orb's is ours alone)
            mapping[V[key]] = model_ids[key]
    docs = {dst: (json.loads(swap(read_text(vanilla / folder / src), mapping)), key) for folder, src, dst, key in COPIES}

    def manip(name):
        d = docs[name][0]["$Value"]
        return d["Manipulator"] if "Manipulator" in d else d

    # the block: its name, icon, recipe, density, menu entry, power
    manip(f"{STEM}_PowerableBlockDefinition.partialdef").update(
        {"UIData": {"Name": NAME, "Icon": "{G}" + icon}, "Recipe": ID["Recipe"], "Density": ID["Density"], "BlockKind": ID["Kind"],
         "ConsumedResource": {"Amount": POWER}})

    # its model: whole, damaged, broken; its dummies: the launcher's, moved (its inventory over its back, its port underneath
    # where the launcher's is, its round's barrel just ahead of the block), the orb's part's (at the orb's middle), the light's
    # (the Interior Light's, in the front coil); its build stages
    bm = manip(f"{STEM}_BlockModelDefinition.partialdef")
    bm["Model"] = "{G}" + model_ids["BaseModel"]
    bm["FractureModel"] = "{G}" + model_ids["FracturedModel"]
    bm["DamagedModel"] = "{G}" + model_ids["DeformedModel"]
    launcher = read_json(rl / "RockerLauncher200_BlockModelDefinition.partialdef")["$Value"]["Manipulator"]
    theirs = {c["Value"]["Name"]: c["Value"] for c in launcher["Dummies"]["Changed"]}
    for n in ("Barrel1", "Inventory", "ConveyorBottom", "ParticleEffects"):
        if n not in theirs:
            raise Fail(f"the game's 2 m Rocket Launcher has no {n} dummy any more")
    if (theirs["ConveyorBottom"].get("HighlightSection") or {}).get("Id") != "ConveyorBottom01":
        raise Fail("the game's 2 m Rocket Launcher's port isn't as it was (its highlight section, the forge's port meshes')")
    light_dummies = {c["Value"]["Name"]: c["Value"] for c in read_json(vanilla / LIGHT / "InteriorLight50_BlockModelDefinition.partialdef")["$Value"]["Manipulator"]["Dummies"]["Changed"]}
    gyro_dummy = next((c["Value"] for c in read_json(vanilla / GYRO_DUMMY[0])["$Value"]["Manipulator"]["Dummies"]["Changed"]
                       if c["Value"].get("Name") == GYRO_DUMMY[1]), None)
    if gyro_dummy is None or "Type" not in gyro_dummy:
        raise Fail(f"the game's gyroscope has no {GYRO_DUMMY[1]} dummy any more ({GYRO_DUMMY[0]})")

    def moved(d, pos=None, fracture=None, section=None, scale=None):
        d = json.loads(json.dumps(d))
        if pos is not None:
            d["Transform"]["Transform"]["Position"] = block_space(pos)
        if fracture is not None:
            d["SupportingFracture"] = {"Id": fracture} if fracture else None
        if section is not None:
            d["HighlightSection"] = {"Id": section} if section else None
        if scale is not None:
            d["Scale"] = vec(*scale)
        return d
    orbs = write_orbs(vanilla, assets, lay, model_ids, put_def, docs)
    inv = lay["inventory"]
    sx, sy, sz = inv["size"]
    dummies = [
        moved(theirs["Inventory"], tuple(inv["at"]), fracture=inv["piece"], section="InventoryAccess", scale=(sx, sz, sy)),
        moved(theirs["ConveyorBottom"], fracture=lay["port_piece"]),
        moved(theirs["Barrel1"], tuple(lay["barrel"])),
        moved(theirs["ParticleEffects"]),
        dict(moved(gyro_dummy, tuple(lay["orb"]), fracture=False), Name="Orb", Type=orbs["dummy"]),
        moved(light_dummies["Light"], tuple(lay["light"]), fracture=lay["light_piece"], scale=(0.2, 0.2, 0.2)),
        moved(light_dummies["Flare"], tuple(lay["light"]), fracture=lay["light_piece"], scale=(0.2, 0.2, 0.2)),
    ]
    bm["Dummies"] = {"$DeltaEncoded": True, "Keys": [S("dummy:" + d["Name"]) for d in dummies],
                     "Changed": [{"Kind": "Insert", "Index": i, "Value": d} for i, d in enumerate(dummies)], "Removed": []}
    stage_mats = {}
    for kv in launcher["BuildProgressModels"]:
        for ch in kv["Value"]["PartChanges"]["_data"]:
            m = ch["Value"]["SetMaterial"]
            if m:
                stage_mats[m[:8]] = m
    need = ("2a8225c1", "4050183d", "d5d7f641", "9f97552e", "857c023a", "0c3be477", "f49fee87", "851d4d6e")
    missing = [k for k in need if k not in stage_mats]
    if missing:
        raise Fail(f"the game's 2 m Rocket Launcher's build stages aren't as they were (no stage materials {missing})")
    parts = lay["parts"]["fractured"]
    painted = [x for x in parts if mat_of(x) in PAINTED]
    metal = [x for x in parts if mat_of(x) in METAL]
    late = [x for x in parts if mat_of(x) in LATE]

    def change(part, show=None, material=None):
        return {"Key": S(f"stage-change:{part}:{show}:{material}"),
                "Value": {"MeshPart": part, "ShowPart": show, "SetMaterial": material, "ResetToSkinMaterial": False, "ApplyOnlyWhenDamaged": False}}
    stages = [
        (0.0, "{G}" + model_ids["FracturedModel"], [change(x, material=stage_mats["2a8225c1"]) for x in painted] +
                                                   [change(x, material=stage_mats["4050183d"]) for x in metal] +
                                                   [change(x, show=False) for x in late]),
        (0.1, None, [change(x, material=stage_mats["d5d7f641"]) for x in painted]),
        (0.2, None, [change(x, material=stage_mats["9f97552e"]) for x in painted]),
        (0.3, None, [change(x, material=stage_mats["857c023a"]) for x in painted] +
                    [change(x, material=stage_mats["0c3be477"]) for x in metal]),
        (0.5333, None, [change(x, material=stage_mats["f49fee87"]) for x in painted] + [change(x, show=True) for x in late]),
        (0.7667, None, [change(x, material=stage_mats["851d4d6e"]) for x in painted]),
        (1.0, "{G}" + model_ids["BaseModel"], []),
    ]
    bm["BuildProgressModels"] = [{"Key": S(f"stage:{r}"), "Value": {"BuildRatioLowerBound": r, "Model": model, "PartChanges": {"_data": ch}}}
                                 for r, model, ch in stages]
    for k in ("DamagedReplacementModels", "FractureReplacementModels"):
        bm.pop(k, None)

    # breaking: losing its back, its sleeve, its coils or its head wrecks it
    manip(f"{STEM}_BreakableBlockDefinition.partialdef")["CriticalFractures"] = {
        "$DeltaEncoded": True, "Removed": [], "Added": [{"Id": x} for x in lay["critical"]]}

    # its weapon: Tractor Beam Ammo where the launcher took rockets (the gun's round, harmless and unseen), one shot a clip; its
    # inventory takes that ammo alone; it comes with that round (creative mode never reloads)
    base_weapon = read_json(vanilla / "Templates" / "Blocks" / "BaseDefinitions" / "RocketTurret_ProjectileWeaponDefinition.def")
    if docs[f"{STEM}_ProjectileWeaponDefinition.partialdef"][0]["$Value"]["BaseDefinition"] != base_weapon["$Value"]["Guid"]:
        raise Fail("the game's 2 m Rocket Launcher's weapon isn't the rocket turrets' any more (its ammo slots)")
    keys = [e["Key"] for e in base_weapon["$Value"]["AmmoTypes"]]
    if [e["Value"] for e in base_weapon["$Value"]["AmmoTypes"]] != [ROCKET]:
        raise Fail("the game's rocket weapons don't fire rockets alone any more: look at make_ship_gravity_gun.py")
    manip(f"{STEM}_ProjectileWeaponDefinition.partialdef").update(
        {"MaxCapacity": 1, "AmmoTypes": {"$DeltaEncoded": True, "Keys": keys, "Changed": [{"Kind": "Update", "Index": 0, "Value": TRACTOR_AMMO}], "Removed": []}})
    inventory = read_json(vanilla / "Templates" / "Blocks" / "BaseDefinitions" / "Rocket_InventoryDefinition.def")["$Value"]
    if inventory.get("WhitelistedItems") != [ROCKET] or docs[f"{STEM}_InventoryDefinition.partialdef"][0]["$Value"]["BaseDefinition"] != inventory["Guid"]:
        raise Fail("the game's rocket launchers' inventory isn't as it was (Rocket_InventoryDefinition: rockets only)")
    manip(f"{STEM}_InventoryDefinition.partialdef")["WhitelistedItems"] = {"$DeltaEncoded": True, "Removed": [ROCKET], "Added": [TRACTOR_AMMO]}
    # its shot: the gun's quiet one, not a rocket's launch; no muzzle flash (its reload and dry click kept)
    manip(f"{STEM}_ProjectileWeaponAudioDefinition.partialdef")["OnFireAudio"] = SHOT_SOUND
    manip(f"{STEM}_ProjectileWeaponEffectsDefinition.partialdef")["OnFireParticle"] = {"ParticleEffect": None}

    # ---- the light: the Interior Light's point light (its menu, its light) and lit-material swap, with its brightness range,
    # start and glow (the Tractor Beam Turret's)
    light_top, light_start, light_glow = light_range(vanilla)
    manip(f"{STEM}_PointLightDefinition.partialdef")["MaxLightBrightness"] = light_top
    sw = manip(f"{STEM}_ColoringMaterialSwapperDefinition.partialdef")
    sw["WorkingReplacementModels"]["Added"] = ["{G}" + model_ids[k] for k in ("BaseModel", "FracturedModel", "DeformedModel")]
    lit = sw["WorkingReplacementsMeshParts"]["ModifiedKeys"][0]["$Value"]
    glowing = ["EmissiveColorable"] + sorted({x for k in ("base", "fractured") for x in lay["parts"][k] if mat_of(x) == "EmissiveColorable"})
    sw["WorkingReplacementsMeshParts"]["ModifiedKeys"] = [{"$Key": x, "$Value": lit} for x in glowing]
    sw["BrightnessMultiplier"] = light_glow
    sc = manip(f"{STEM}_ServerComposition.partialdef")
    keyed_insert(sc["Components"], LIGHT_KEY, {"Definition": ID["PointLight"], "Type": POINT_LIGHT_TYPE})
    keyed_insert(sc["Components"], TOGGLE_KEY, {"Definition": None, "Type": TOGGLE_TYPE})
    tag_slots(sc, [("LightComponent", LIGHT_KEY), ("ToggleWithLightsServerComponent", TOGGLE_KEY)])
    cc = manip(f"{STEM}_ClientComposition.partialdef")
    keyed_insert(cc["Components"], LIGHT_KEY, {"Definition": ID["PointLight"], "Type": POINT_LIGHT_TYPE})
    keyed_insert(cc["Components"], RENDER_KEY, {"Definition": POINT_LIGHT_RENDER, "Type": RENDER_TYPE})
    keyed_insert(cc["Components"], SWAPPER_KEY, {"Definition": ID["Swapper"], "Type": SWAPPER_TYPE})
    tag_slots(cc, [("LightComponent", LIGHT_KEY), ("LightRenderComponent", RENDER_KEY)])
    light_ob = {"$Type": "Game2:Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights.LightObjectBuilder",
                "LightBrightness": LIGHT_START, "LightColor": {"X": LIGHT_COLOUR[0], "Y": LIGHT_COLOUR[1], "Z": LIGHT_COLOUR[2], "W": 1}}
    toggle_ob = {"$Type": "Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.Lights.ToggleWithLightsServerComponentObjectBuilder", "CockpitControl": False}
    for name, extra in ((f"{STEM}_Server.partialdef", [(LIGHT_KEY, light_ob), (TOGGLE_KEY, toggle_ob)]),
                        (f"{STEM}_Client.partialdef", [(LIGHT_KEY, light_ob), (RENDER_KEY, None), (SWAPPER_KEY, None)])):
        doc = docs[name][0]
        ent = manip(name)["_entity"]
        ob = ent.get("ObjectBuilders")
        if not (ob or {}).get("Keys"):   # (none of its own: its base's keys, and ours after them)
            ob = ent["ObjectBuilders"] = {"$DeltaEncoded": True, "Keys": object_builder_keys(vanilla, doc), "Changed": [], "Removed": []}
        for k, v in extra:
            keyed_insert(ob, k, v)
        if name == f"{STEM}_Server.partialdef":
            key, weapon = weapon_object_builder(vanilla, doc)
            if weapon.get("Projectile") != ROCKET_ROUND:
                raise Fail("the game's 2 m Rocket Launcher's weapon doesn't come with a rocket any more: look at make_ship_gravity_gun.py")
            ob["Changed"].append({"Kind": "Update", "Index": ob["Keys"].index(key), "Value": dict(weapon, Projectile=GRAVITY_ROUND)})

    for dst, (doc, key) in docs.items():
        doc["$Bundles"].setdefault("Game2", doc["$Bundles"]["VRage"])   # (the light's object builders are the game's types)
        put_def(dst, doc, ID[key])

    # ---- cost and weight: TIMES the 2 m Rocket Launcher's (its recipe mix and build time, and the hand gun's gravity; its mass
    # from its density's curve and its collision's cells, as the game counts them)
    their_block = docs[f"{STEM}_PowerableBlockDefinition.partialdef"][0]
    recipe_id = inherited(vanilla, read_json(rl / "RockerLauncher200_RocketLauncherPowerableBlockDefinition.partialdef"), "Recipe")
    density_id = inherited(vanilla, read_json(rl / "RockerLauncher200_RocketLauncherPowerableBlockDefinition.partialdef"), "Density")
    if not recipe_id or not density_id or their_block is None:
        raise Fail("the game's 2 m Rocket Launcher has no recipe or density in its definitions' chain any more")
    curve = by_guid(vanilla / "Blocks" / "Shared" / "Density", density_id)["$Value"]["MassCurveModifier"]
    their_cells = collision_cells(rl / "Models" / "NonFractured" / "RocketLauncher200_collision.gltf")
    their_mass = mass_of(their_cells, curve)
    mix = by_guid(vanilla / "Blocks", recipe_id)["$Value"]
    mix = mix.get("Manipulator") or mix

    def times(items, kind):
        return [{"Key": S(f"recipe:{kind}:{i}"), "Value": {"Item": it["Value"]["Item"], "Amount": it["Value"]["Amount"] * TIMES}}
                for i, it in enumerate(items or [])] or None
    recipe = {"$Bundles": {"Game2": "2.0.1.3813", "System.Runtime": "1.0.0.0", "VRage": "2.0.1.3813"},
              "$Type": "Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockRecipeDefinitionObjectBuilder",
              "$Value": {"Guid": ID["Recipe"], "CriticalItems": (times(mix.get("CriticalItems"), "critical") or [])
                                                               + extra_inputs(vanilla, S, "recipe:critical", EXTRA),
                         "OptionalItems": times(mix.get("OptionalItems"), "optional"), "BuildTimePerItem": mix.get("BuildTimePerItem")}}
    put_def(f"{STEM}_RecipeDefinition.def", recipe, ID["Recipe"])
    n = collision_cells(assets / f"{STEM}_Base_collision.gltf")
    if n < 2:
        raise Fail(f"its collision has {n} cells")
    k = (TIMES * their_mass - MIN_BLOCK_MASS) / (math.sqrt(n) * math.log10(n))
    put_def(f"{STEM}_Density.def", {
        "$Bundles": {"Game2": "2.0.1.1811", "System.Runtime": "1.0.0.0", "VRage": "2.0.1.1811"},
        "$Type": "Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockDensityDefinitionObjectBuilder",
        "$Value": {"Guid": ID["Density"], "MassCurveModifier": round(k, 4)}}, ID["Density"])

    # ---- build menu: Tools, Construction (with the game's ship welders and grinders), its own group
    row = projectile(ROW)
    put_def(f"{STEM}BlockGroupDefinition.def", {
        "$Bundles": {"Game2": "2.3.0.826", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.826"},
        "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockGroupDefinitionObjectBuilder",
        "$Value": {"Guid": ID["Group"], "Name": NAME, "Order": 10,
                   "Subcategories": [{"Key": S("group:subcategory"), "Value": SUBCATEGORY}], "BlockKinds": []}}, ID["Group"])
    put_def(f"{STEM}BlockKindDefinition.def", {
        "$Bundles": {"Game2": "2.3.0.826", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.826"},
        "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockKindDefinitionObjectBuilder",
        "$Value": {"Guid": ID["Kind"], "Name": NAME,
                   "Description": f"Lifts up to {row['maxMassKg'] / 1000:,.0f} t within {row['rangeM']:,} m. Fire to grab the loose grid "
                                  "ahead, fire again to let go; the ship tows what it holds. Not stations, piloted grids or grids "
                                  "another beam holds.",
                   "OrderingPriority": 0, "BlockGroups": [{"Key": S("kind:group"), "Value": ID["Group"]}]}}, ID["Kind"])

    write_ids(ID, lay, orbs["parts"])
    print(f"{NAME} written: {assets} (block {ID['Powerable']}): {n} cells -> density {k:.3f}, {mass_of(n, k):.0f} kg "
          f"({TIMES} x the game's 2 m Rocket Launcher's {their_mass:.0f}, {their_cells} cells); {len(orbs['parts'])} orb colours, "
          f"{len(orbs['hidden'])} still orb parts hidden while it's built; its light up to {light_top}, from {light_start}, glow x{light_glow}; "
          f"reach {row['rangeM']} m, up to {row['maxMassKg'] / 1000:,.0f} t")


if __name__ == "__main__":
    run_main(main)
