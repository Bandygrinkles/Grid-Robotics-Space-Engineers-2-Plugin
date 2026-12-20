#!/usr/bin/env python3
"""Writes the Grenade Launcher Turret's Mod SDK content (sdkmod/GridRobotics/Assets/GrenadeLauncher) next to its forged head.

It is the game's 2.5 m Rocket Turret (Blocks/RocketTurret/250) copied with its own ids: the game's base, turntable, broken
models, cost and sounds; its own head (tools/grenadelauncher/forge_grenade_launcher.py), name, icon and build menu entry
(Weapons, Turrets).

It loads the game's frag grenades (one a shot, 6 a load, 75 a minute, 3 s reload, 180 m targeting). Each fires
grenade-launcher:Round, a harmless slow rocket; the plugin swaps that shot for a real thrown frag grenade. The frag item
is mapped to this ammo (grenade-launcher:FragAmmo) for the whole game (AmmoDefinitionsConfiguration Override), which the
Mine Layer uses too.

Usage:  blender --background --factory-startup --python tools/grenadelauncher/forge_grenade_launcher.py -- sdkmod/GridRobotics/Assets/GrenadeLauncher
        python tools/grenadelauncher/make_grenade_launcher.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
"""
import argparse
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_json, read_text, run_main, stable_id, swap, to_json  # noqa: E402
from rmblock import added, override, type_of, vec  # noqa: E402

S = lambda name: stable_id("grenade-launcher:" + name)   # noqa: E731
NAME = "Grenade Launcher Turret"
STEM = "GrenadeLauncher"
TURRET = "Blocks/RocketTurret/250"
FRAG = "f6bdfed0-e151-494a-9153-5061fd934ff8"            # the game's frag grenade item
ROCKET_ITEM = "248b2687-a9c6-4806-8c55-d0fe4ba65784"
ROCKET_ROUND = "Templates/BaseDefinitions/Projecticles/ProjectileRocketLauncher.def"   # the turret's round (e080664d)
ROCKET_AMMO = "Templates/BaseDefinitions/Projecticles/AmmoRocketLauncher.def"
ROCKET_AMMO_KEY = "13f649fa-9a55-4d3c-9252-cb5d726c4902"   # the rocket in the turret weapon template's AmmoTypes
AMMO_CONFIG = "07ee91a5-d57d-420e-a5e2-7c912cc26120"
CAMERA_SYSTEM = "08468404-9b25-4c66-809a-16fa3963e178"   # the game's camera table (System/Controller/CameraSystem.def)
TURRET_SUBCATEGORY = "9b709de8-b870-4dce-bf42-a360b125453d"   # build menu: Weapons, Turrets
GATLING_FLASH = "dc475739-4fb9-456f-bd3b-2d0185505976"       # the Gatling Turret's muzzle flash (a gun's, not a rocket's back-blast)

# its numbers
ROUNDS_PER_MINUTE = 75
LOAD = 6                    # grenades a load (MaxCapacity counts items; one grenade a shot)
RELOAD = 3.0                # s
RANGE = 180                 # m, its targeting
ROOM = 30                   # grenades its inventory holds
ROUND_SPEED, ROUND_RANGE, ROUND_MASS = 60, 400, 0.4   # the stand-in round (m/s, m, kg: a frag's mass)

# the 2.5 m Rocket Turret's ids its copies swap for their own
V = dict(
    Binding="87875344-91c3-4897-9c09-407fbfbb5106", ServerPrefab="2ba30adf-86c2-47ac-b51f-31cc019c6ac8",
    ServerComp="6d0982c3-008c-4c07-af1f-24d89525c805", ClientPrefab="75639aea-4a96-4976-9f8d-94069eec2186",
    ClientComp="32fb591d-e39c-4151-b571-31304f243739", Powerable="2702abbf-7ab4-41cf-a33d-f5fd21ab2aa9",
    BlockModel="1a489087-6eff-4251-b65c-df0d252c981d", Breakable="47bccf67-2f96-4b8f-af4b-66279d313f0b",
    Conditional="b4560a6d-358c-4b1d-9505-aab6ae7936d4", S1Prefab="4e8198e9-6ff6-443b-8fb6-8da16bd2b28d",
    S1Comp="3193eb8f-69d2-4b1f-841f-dc58300e3a7d", S1ModelComp="a5c2c3c6-58d2-4890-ad61-13230d517efa",
    S2ModelComp="c4d06104-46fa-4461-a07a-d5b7a4f52739", S2Comp="984eb6f2-a1e7-40dc-b7f2-61d42088bebb",
    AutoTargeting="1ef1d220-c832-4965-961e-12dcdfd90404", Weapon="d0825e62-5a94-4c41-aa2f-d1da79d4764c",
    Inventory="3384a246-44b3-4903-9918-5087697dc106", DirectControl="b95e9c96-cff9-40f7-a407-2032daf9f619",
    Effects="04ea5c4a-510c-4592-a486-1ab2ba626daf",
)
S2_MODEL = "29f4df34-367c-4d56-bd70-3a33848fdbe7"   # the game's head model (ours replaces it)
COPIES = [   # (the game's file under the turret's folder, ours, its id's key)
    ("RocketTurret250.partialdef", "GrenadeLauncher.partialdef", "Binding"),
    ("RocketTurret250_Server.partialdef", "GrenadeLauncher_Server.partialdef", "ServerPrefab"),
    ("RocketTurret250_ServerComposition.partialdef", "GrenadeLauncher_ServerComposition.partialdef", "ServerComp"),
    ("RocketTurret250_Client.partialdef", "GrenadeLauncher_Client.partialdef", "ClientPrefab"),
    ("RocketTurret250_ClientComposition.partialdef", "GrenadeLauncher_ClientComposition.partialdef", "ClientComp"),
    ("RocketTurret250_RocketTurretPowerableBlockDefinition.partialdef", "GrenadeLauncher_PowerableBlockDefinition.partialdef", "Powerable"),
    ("RocketTurret250_BlockModelDefinition.partialdef", "GrenadeLauncher_BlockModelDefinition.partialdef", "BlockModel"),
    ("RocketTurret250_BreakableBlockDefinition.partialdef", "GrenadeLauncher_BreakableBlockDefinition.partialdef", "Breakable"),
    ("RocketTurret250_ConditionalSubPartsDefinition.partialdef", "GrenadeLauncher_ConditionalSubPartsDefinition.partialdef", "Conditional"),
    ("Subpart/RocketTurret250Subpart.partialdef", "GrenadeLauncherSubpart.partialdef", "S1Prefab"),
    ("Subpart/RocketTurret250Subpart_Composite.partialdef", "GrenadeLauncherSubpart_Composite.partialdef", "S1Comp"),
    ("Subpart/RocketTurret250S1Subpart_ModelComponentDefinition.partialdef", "GrenadeLauncherS1_ModelComponentDefinition.partialdef", "S1ModelComp"),
    ("Subpart/RocketTurret250SubpartS2_ModelComponentDefinition.partialdef", "GrenadeLauncherS2_ModelComponentDefinition.partialdef", "S2ModelComp"),
    ("Subpart/S2_CompositeDefinition.def", "GrenadeLauncherS2_CompositeDefinition.def", "S2Comp"),
    ("RocketTurret250_RocketTurret_AutoTargetingDefinition.partialdef", "GrenadeLauncher_AutoTargetingDefinition.partialdef", "AutoTargeting"),
    ("RocketTurret250_RocketTurret_ProjectileWeaponDefinition.partialdef", "GrenadeLauncher_ProjectileWeaponDefinition.partialdef", "Weapon"),
    ("RocketTurret250_Rocket_InventoryDefinition.partialdef", "GrenadeLauncher_InventoryDefinition.partialdef", "Inventory"),
    ("RocketTurret250_DirectControlConvergeTargetingDefinition.def", "GrenadeLauncher_DirectControlConvergeTargetingDefinition.def", "DirectControl"),
    ("Subpart/RocketTurret200Subpart_ProjectileWeaponEffectsDefinition.partialdef", "GrenadeLauncher_ProjectileWeaponEffectsDefinition.partialdef", "Effects"),
]


def ids():
    ID = {k: S(k) for k in V}
    ID.update(Folder=S("Folder"), Icon=S("Icon"), S2Model=S("S2Model"), Round=S("Round"), FragAmmo=S("FragAmmo"),
              Group=S("BlockGroup"), Kind=S("BlockKind"), AmmoOverride=S("override:ammo-types"))
    return ID


def manip(doc):
    v = doc["$Value"]
    return v["Manipulator"] if "Manipulator" in v else v


def dummies_of(m):
    d = m["Dummies"]
    return [c["Value"] for c in d["Changed"]] if isinstance(d, dict) else [x["Value"] if "Value" in x else x for x in d]


def game_pos(p):
    """Blender (x, y, z) to game (x, z, -y)."""
    return vec(round(p[0], 4), round(p[2], 4), round(-p[1], 4))


def stand_in_round(vanilla, guid, speed, rng, mass):
    """The game's rocket round (the Rocket Turret's) as a harmless stand-in: no blast, near no damage, no impact effects.
    The plugin swaps its shot for a frag grenade; without the plugin it is a slow rocket that does nothing."""
    rnd = read_json(vanilla / ROCKET_ROUND)
    rv = rnd["$Value"]
    if rv.get("Guid") != "e080664d-8ad4-4c2a-ace0-6ce53dc503c1" or "DamageTypeToDamage" not in rv:
        raise Fail("the game's rocket round isn't as it was")
    rv.update({"Guid": guid, "Range": rng, "Velocity": speed, "Mass": mass,
               "DamageTypeToDamage": {k: 0.001 for k in rv["DamageTypeToDamage"]}, "MaximumVoxelHardnessAffected": 0,
               "DeformationCoefficient": 0, "AreaEffectsRadius": 0, "Visuals": None, "ExplosionDefinition": None,
               "GunshotStimulusIntensityMultiplier": 0, "GunshotStimulusRadiusMultiplier": 0,
               "ImpactStimulusIntensityMultiplier": 0, "ImpactStimulusRadiusMultiplier": 0})
    return rnd


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    vanilla = sdk / "GameData" / "Vanilla" / "Assets"
    rt = vanilla / TURRET
    if not (rt / "RocketTurret250.partialdef").exists():
        raise Fail(f"Mod SDK game data not found under {sdk}")
    assets = ROOT / "sdkmod" / "GridRobotics" / "Assets" / STEM
    layout_file = ROOT / "tools" / "grenadelauncher" / "layout.json"
    forge = f"blender --background --factory-startup --python tools/grenadelauncher/forge_grenade_launcher.py -- {assets}"
    if not (assets / f"{STEM}_S2.fbx").exists() or not layout_file.exists():
        raise Fail(f"forge its head first: {forge}")
    lay = read_json(layout_file)
    for src, _, key in COPIES:
        if V[key] not in read_text(rt / src):
            raise Fail(f"{src}: the game's Rocket Turret changed (its {key} id isn't {V[key]}); look at it again")
    ID = ids()
    written = set()

    def put_doc(name, doc, guid):
        put(assets / name, to_json(doc))
        meta(assets / name, guid)
        written.update((name, name + ".meta"))

    meta(assets, ID["Folder"])

    # ---- the head's model: the forged levels, the game head's materials on their slots
    files = {}
    for f in sorted(assets.iterdir()):
        if f.suffix.lower() in (".fbx", ".png"):
            files[f.name] = ID["Icon"] if f.name == f"{STEM}_200.png" else S("file:" + f.name)
            meta(f, files[f.name])
            written.update((f.name, f.name + ".meta"))
    if f"{STEM}_200.png" not in files:
        raise Fail(f"{STEM}_200.png missing: {forge}")
    s2 = read_json(rt / "Models" / "NonFractured" / "S2" / "RocketTurret250_S2.model")
    slots = {m["MaterialName"]: m["MaterialReference"] for m in s2["$Value"]["MaterialAssignments"]}
    used_all = sorted({m for lod in lay["materials"].values() for m in lod})
    if set(used_all) - set(slots):
        raise Fail(f"no game material for the head's slots {sorted(set(used_all) - set(slots))}")
    zero = vec(0, 0, 0)
    levels = []
    for lod in range(len(lay["materials"])):
        fbx = f"{STEM}_S2" + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"
        if fbx not in files:
            raise Fail(f"{fbx} missing: {forge}")
        used = lay["materials"][str(lod)]
        if not used:
            raise Fail(f"{fbx}: an empty level")
        levels.append({"AssetReference": "{G}" + files[fbx], "UsedMaterials": used,
                       "Transformations": {"Translation": zero, "Rotation": zero, "Scale": 1}})
    stale = [f for f in files if f.startswith(f"{STEM}_S2_LOD") and int(f[len(f"{STEM}_S2_LOD"):-4]) >= len(levels)]
    for f in stale:   # (levels the forge no longer makes)
        (assets / f).unlink()
        (assets / (f + ".meta")).unlink(missing_ok=True)
        written.difference_update((f, f + ".meta"))
    model = {"$Bundles": s2["$Bundles"], "$Type": s2["$Type"],
             "$Value": {"MaterialAssignments": [{"MaterialName": n, "MaterialReference": slots[n]} for n in used_all],
                        "MaterialStateOverrides": [], "GeometryAssets": levels, "SnapToGrid": False, "SuggestedModelSize": None,
                        "CollisionShapesAsset": {"AssetReference": None, "GroupsByFracture": [], "GeneratePreciseCollider": True}}}
    mf = assets / f"{STEM}_S2.model"
    if not mf.exists() or read_json(mf) != model:
        put(mf, to_json(model))
    meta(mf, ID["S2Model"])
    written.update((mf.name, mf.name + ".meta"))

    # ---- the turret's definitions, ids swapped (the head's model ours)
    mapping = {V[k]: ID[k] for k in V} | {S2_MODEL: ID["S2Model"]}
    docs = {dst: (json.loads(swap(read_text(rt / src), mapping)), key) for src, dst, key in COPIES}
    m = {key: manip(doc) for doc, key in docs.values()}

    p = m["Powerable"]
    p["UIData"] = {"Name": NAME, "Icon": "{G}" + ID["Icon"]}
    p["BlockKind"] = ID["Kind"]   # (its cost, mass and power stay the Rocket Turret's)

    # the muzzle dummies at the top barrel's muzzle: the block's Barrel1/2 (block space: the elevation origin plus the
    # head's own offset), the head's Barrel (the turret view's camera)
    muzzle = game_pos(lay["muzzle"])
    bm_dummies = {d["Name"]: d for d in dummies_of(m["BlockModel"])}
    if not {"Barrel1", "Barrel2", "TurretElevationOrigin"} <= set(bm_dummies):
        raise Fail("the Rocket Turret's block model has no Barrel1/Barrel2/TurretElevationOrigin dummies any more")
    origin = bm_dummies["TurretElevationOrigin"]["Transform"]["Transform"]["Position"]
    for n in ("Barrel1", "Barrel2"):
        bm_dummies[n]["Transform"]["Transform"]["Position"] = vec(*(round(origin[k] + muzzle[k], 4) for k in "XYZ"))
    s2_dummies = dummies_of(m["S2ModelComp"])
    if [d["Name"] for d in s2_dummies] != ["Barrel"]:
        raise Fail(f"the Rocket Turret's head has other dummies than Barrel: {[d['Name'] for d in s2_dummies]}")
    s2_dummies[0]["Transform"]["Transform"]["Position"] = muzzle

    w = m["Weapon"]
    w.update({"RoundsPerMinute": ROUNDS_PER_MINUTE, "ReloadTime": int(RELOAD * 10_000_000), "MaxCapacity": LOAD,
              "AmmoTypes": {"$DeltaEncoded": True, "Keys": [S("ammo-types:frag")],
                            "Changed": [{"Kind": "Insert", "Index": 0, "Value": FRAG}], "Removed": [ROCKET_AMMO_KEY]}})
    t = m["AutoTargeting"]
    t.update({"MaxEngagementRange": RANGE, "MinElevation": max(-45, lay["min_elevation"]), "MaxElevation": min(90, lay["max_elevation"])})
    inv = m["Inventory"]
    removed = inv.get("WhitelistedItems", {}).get("Removed", [])
    inv["WhitelistedItems"] = {"$DeltaEncoded": True, "Removed": sorted(set(removed) | {ROCKET_ITEM}), "Added": [FRAG]}
    frag_mass = read_json(vanilla / "CharacterTools" / "Grenades" / "Frag" / "Item" / "FragGrenade_ItemDefinition.def")["$Value"]["MassPerUnit"]
    inv["MaxMass"] = round(ROOM * frag_mass, 3)
    fx = m["Effects"]   # (a gun's flash at the muzzle: the rocket's back-blast played 1.5 m behind it)
    fx.update({"OnFireParticle": {"ParticleEffect": GATLING_FLASH, "Scale": 1}, "BarrelOffset": {"Z": -0.1},
               "BarrelOrientationOffsetEuler": {"Y": 0}, "BarrelOrientationOffset": {"X": 0, "Y": 0, "Z": 0, "W": 1}})
    for dst, (doc, key) in docs.items():
        put_doc(dst, doc, ID[key])
    text = "".join(read_text(assets / dst) for _, dst, _ in COPIES)
    for k in V:
        if V[k] in text:
            raise Fail(f"the Rocket Turret's own {k} ({V[k]}) is still in the copies")

    # ---- its round: the turret's rocket, slow, harmless and unseen on impact (the plugin fires a frag grenade instead)
    put_doc(f"{STEM}_Round.def", stand_in_round(vanilla, ID["Round"], ROUND_SPEED, ROUND_RANGE, ROUND_MASS), ID["Round"])
    ammo = read_json(vanilla / ROCKET_AMMO)
    if ammo["$Value"].get("Guid") != "158ea0f6-0466-4570-8e4a-8bc1f4e7f6be":
        raise Fail("the game's rocket ammo isn't as it was")
    ammo["$Value"] = {"Guid": ID["FragAmmo"], "Capacity": 1, "ProjectileDefinition": ID["Round"]}
    put_doc(f"{STEM}_FragAmmo.def", ammo, ID["FragAmmo"])
    cfg = read_json(vanilla / "System" / "Configurations" / "AmmoDefinitionsConfiguration.def")
    if cfg["$Value"]["Guid"] != AMMO_CONFIG:
        raise Fail("the game's ammo table isn't where it was")
    if FRAG in cfg["$Value"]["AmmoTypes"]:
        raise Fail("the game's ammo table maps the frag grenade itself now: look again")
    over = override(AMMO_CONFIG, cfg["$Type"][:-len("ObjectBuilder")], {"AmmoTypes": added([(FRAG, ID["FragAmmo"])])})
    over["$Bundles"] = cfg["$Bundles"]
    put_doc(f"{STEM}_AmmoTypes_Override.partialdef", over, ID["AmmoOverride"])

    # ---- the turret view: the game's camera table gives a turret's head (its S2 composition) the turret's own camera;
    # without this entry, taken control of, it left the view on the player's character
    cams = read_json(vanilla / "System" / "Controller" / "CameraSystem.def")
    if cams["$Value"]["Guid"] != CAMERA_SYSTEM:
        raise Fail("the game's camera system isn't where it was (System/Controller/CameraSystem.def)")
    prefabs = cams["$Value"]["CompositionToCameraPrefabs"].get(V["S2Comp"])
    if not prefabs:
        raise Fail("the game's camera system has no camera for the 2.5 m Rocket Turret's head any more")
    put_doc(f"{STEM}_CameraSystem_Override.partialdef",
            override(CAMERA_SYSTEM, type_of(cams), {"CompositionToCameraPrefabs": added([(ID["S2Comp"], list(prefabs))])}),
            S("override:camera-system"))

    # ---- build menu: Weapons, Turrets, beside the game's turrets
    ui = {"Game2": "2.3.0.826", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.826"}
    group = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockGroupDefinitionObjectBuilder",
             "$Value": {"Guid": ID["Group"], "Name": NAME, "Order": 1,
                        "Subcategories": [{"Key": S("group:subcategory"), "Value": TURRET_SUBCATEGORY}], "BlockKinds": []}}
    kind = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockKindDefinitionObjectBuilder",
            "$Value": {"Guid": ID["Kind"], "Name": NAME,
                       "Description": f"A six-barrel rotary launcher that lobs frag grenades at hostiles within {RANGE} m. "
                                      f"Loads frag grenades from its inventory, {LOAD} a load. Needs Grid Robotics to fire them.",
                       "OrderingPriority": 0, "BlockGroups": [{"Key": S("kind:group"), "Value": ID["Group"]}]}}
    put_doc(f"{STEM}BlockGroupDefinition.def", group, ID["Group"])
    put_doc(f"{STEM}BlockKindDefinition.def", kind, ID["Kind"])

    for f in sorted(assets.iterdir()):
        if f.is_file() and f.name not in written:
            f.unlink()
            print(f"  removed {f.name} (no longer written)")
    print(f"{NAME} written: {assets}")
    print(f"  block (PowerableBlockDefinition) {ID['Powerable']}, binding {ID['Binding']}, server composition {ID['ServerComp']}, "
          f"client composition {ID['ClientComp']}")
    print(f"  weapon {ID['Weapon']}, auto-targeting {ID['AutoTargeting']}, inventory {ID['Inventory']}")
    print(f"  round {ID['Round']}, frag ammo {ID['FragAmmo']} (frag item {FRAG})")
    print(f"  muzzle (head space, game) {muzzle}; aims {t['MinElevation']} to {t['MaxElevation']} degrees; head LODs {lay['triangles']}")


if __name__ == "__main__":
    run_main(main)
