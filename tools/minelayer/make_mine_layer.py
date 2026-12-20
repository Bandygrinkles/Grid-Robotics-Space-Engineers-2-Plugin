#!/usr/bin/env python3
"""Writes the Mine Layer's Mod SDK content (sdkmod/GridRobotics/Assets/MineLayer) next to its forged model.

It is the game's fixed Rocket Launcher (Blocks/RocketLauncher/500) copied with its own ids: a pilot-fired fixed weapon with
a conveyor-fed inventory, the launcher's cost, sounds and launch flash; its own 2.5 m model
(tools/minelayer/forge_mine_layer.py), name, icon and build menu entry (Weapons, Static).

It takes the game's frag grenades (one a shot, 12 a minute) and fires mine-layer:Round, a harmless rocket at 6 m/s (the
frag ammo's round swapped for it); the plugin turns each shot into a cluster of mines. The frag item's ammo is the
Grenade Launcher Turret's (grenade-launcher:FragAmmo, mapped for the whole game in its folder).

Usage:  python tools/grenadelauncher/make_grenade_launcher.py   (first: the frag ammo)
        blender --background --factory-startup --python tools/minelayer/forge_mine_layer.py -- sdkmod/GridRobotics/Assets/MineLayer
        python tools/minelayer/make_mine_layer.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
"""
import argparse
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "grenadelauncher"))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_json, read_text, run_main, stable_id, swap, to_json  # noqa: E402
from rmblock import block_space, vec  # noqa: E402
from make_grenade_launcher import FRAG, ROCKET_AMMO_KEY, ROCKET_ITEM, stand_in_round  # noqa: E402

S = lambda name: stable_id("mine-layer:" + name)   # noqa: E731
G = lambda name: stable_id("grenade-launcher:" + name)   # noqa: E731
NAME = "Mine Layer"
STEM = "MineLayer"
LAUNCHER = "Blocks/RocketLauncher/500"
STATIC_SUBCATEGORY = "930ce8dc-efb9-478a-bcc5-25359d9cb6f6"   # build menu: Weapons, Static

ROUNDS_PER_MINUTE = 12
LOAD = 1                     # grenades a load
RELOAD = 0.5                 # s
ROOM = 60                    # grenades its inventory holds
ROUND_SPEED, ROUND_RANGE, ROUND_MASS = 6, 400, 0.4

V = dict(
    Binding="f655e7ec-0a1a-4921-8eb0-1ad9709ff56f", ServerPrefab="2ea3922f-f6a9-4538-9d43-1fdfb577e73a",
    ServerComp="14390e89-26e5-40aa-bca2-6d92127e1bd8", ClientPrefab="44aa7ecf-f88c-456d-9406-06b05439d644",
    ClientComp="6e87b3bf-9b7b-493b-9f4c-eac41bb5aeb5", Powerable="7ba8c315-0add-426c-974a-fb9cd7f63b19",
    BlockModel="5df13d7c-e490-4caf-9989-a9c6d9083db6", Breakable="5cb450e4-b498-43fd-adab-bc6c4c09bfd8",
    Weapon="4bcbf558-ad89-4e5c-b914-1989195fd302", Inventory="df82587f-0cae-42cd-b3bc-20dd8dbaad7d",
    Effects="a4649097-63f4-4e1d-a053-d6fa7605ac4c",
)
MODELS = {"base": ("MineLayer", "50293214-4131-4e60-8f9e-1541cee3669d"),
          "fractured": ("MineLayer_Fractured", "035933e7-df2a-494a-accf-8c0487e92135"),
          "deformed": ("MineLayer_Deformed", "e10f1664-8d40-4ef2-a6cb-50064b908fd2")}
ICON = "4770db5f-b5c7-4bb3-9e71-1977b232716b"
COPIES = [
    ("RockerLauncher500.partialdef", "MineLayer.partialdef", "Binding"),
    ("RockerLauncher500_Server.partialdef", "MineLayer_Server.partialdef", "ServerPrefab"),
    ("RockerLauncher500_ServerComposition.partialdef", "MineLayer_ServerComposition.partialdef", "ServerComp"),
    ("RockerLauncher500_Client.partialdef", "MineLayer_Client.partialdef", "ClientPrefab"),
    ("RockerLauncher500_ClientComposition.partialdef", "MineLayer_ClientComposition.partialdef", "ClientComp"),
    ("RockerLauncher500_RocketLauncherPowerableBlockDefinition.partialdef", "MineLayer_PowerableBlockDefinition.partialdef", "Powerable"),
    ("RockerLauncher500_BlockModelDefinition.partialdef", "MineLayer_BlockModelDefinition.partialdef", "BlockModel"),
    ("RockerLauncher500_BreakableBlockDefinition.partialdef", "MineLayer_BreakableBlockDefinition.partialdef", "Breakable"),
    ("RockerLauncher500_RocketTurret_ProjectileWeaponDefinition.partialdef", "MineLayer_ProjectileWeaponDefinition.partialdef", "Weapon"),
    ("RockerLauncher500_Rocket_InventoryDefinition.partialdef", "MineLayer_InventoryDefinition.partialdef", "Inventory"),
    ("RockerLauncher500_ProjectileWeaponEffectsDefinition.partialdef", "MineLayer_ProjectileWeaponEffectsDefinition.partialdef", "Effects"),
]
# the game's models whose materials ours use (slot names -> material ids)
MATERIAL_SOURCES = ["Blocks/RocketTurret/250/Models/NonFractured/S2/RocketTurret250_S2.model",
                    "Blocks/RocketLauncher/500/Models/NonFractured/RocketLauncher500.model"]
PAINTED = ("PaintedMetalColorable", "PaintedMetalDarker")
METAL = ("Chrome",)
LATE = ("ConveyorsAtlas", "CameraLens", "AtlasDecal_Parts02", "AtlasDecal_Stickers02", "AtlasDecal_Trims03")


def manip(doc):
    v = doc["$Value"]
    return v["Manipulator"] if "Manipulator" in v else v


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    vanilla = sdk / "GameData" / "Vanilla" / "Assets"
    rl = vanilla / LAUNCHER
    if not (rl / "RockerLauncher500.partialdef").exists():
        raise Fail(f"Mod SDK game data not found under {sdk}")
    assets = ROOT / "sdkmod" / "GridRobotics" / "Assets" / STEM
    layout_file = ROOT / "tools" / "minelayer" / "layout.json"
    forge = f"blender --background --factory-startup --python tools/minelayer/forge_mine_layer.py -- {assets}"
    if not (assets / f"{STEM}.fbx").exists() or not layout_file.exists():
        raise Fail(f"forge it first: {forge}")
    frag_ammo = ROOT / "sdkmod" / "GridRobotics" / "Assets" / "GrenadeLauncher" / "GrenadeLauncher_FragAmmo.def"
    if not frag_ammo.exists() or read_json(frag_ammo)["$Value"]["Guid"] != G("FragAmmo"):
        raise Fail("the frag grenade's ammo (the Grenade Launcher Turret's) isn't written: run tools/grenadelauncher/make_grenade_launcher.py first")
    lay = read_json(layout_file)
    for src, _, key in COPIES:
        if V[key] not in read_text(rl / src):
            raise Fail(f"{src}: the game's fixed Rocket Launcher changed (its {key} id isn't {V[key]}); look at it again")
    ID = {k: S(k) for k in V}
    ID.update(Folder=S("Folder"), Icon=S("Icon"), Round=S("Round"), Group=S("BlockGroup"), Kind=S("BlockKind"))
    written = set()

    def put_doc(name, doc, guid):
        put(assets / name, to_json(doc))
        meta(assets / name, guid)
        written.update((name, name + ".meta"))

    meta(assets, ID["Folder"])

    # ---- the models: the forged files' metas; each slot its game material of the same name
    files = {}
    for f in sorted(assets.iterdir()):
        if f.suffix.lower() in (".fbx", ".gltf", ".png"):
            files[f.name] = ID["Icon"] if f.name == f"{STEM}_200.png" else S("file:" + f.name)
            meta(f, files[f.name])
            written.update((f.name, f.name + ".meta"))
    if f"{STEM}_200.png" not in files:
        raise Fail(f"{STEM}_200.png missing: {forge}")
    slots, first = {}, read_json(vanilla / MATERIAL_SOURCES[0])
    for src in MATERIAL_SOURCES:
        for m in read_json(vanilla / src)["$Value"]["MaterialAssignments"]:
            slots.setdefault(m["MaterialName"], m["MaterialReference"])
    zero = vec(0, 0, 0)
    model_ids = {}
    for kind, (stem, _) in MODELS.items():
        used = lay["materials"][kind]
        names = sorted({n for lod in used.values() for n in lod})
        if set(names) - set(slots):
            raise Fail(f"no game material for the {kind} model's slots {sorted(set(names) - set(slots))}")
        levels = []
        for lod in range(len(used)):
            fbx = stem + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"
            if fbx not in files:
                raise Fail(f"{fbx} missing: {forge}")
            if not used[str(lod)]:
                raise Fail(f"{fbx}: an empty level")
            levels.append({"AssetReference": "{G}" + files[fbx], "UsedMaterials": used[str(lod)],
                           "Transformations": {"Translation": vec(0.125, 0.125, 0.125) if lod == 0 else zero, "Rotation": zero, "Scale": 1}})
        model = {"$Bundles": first["$Bundles"], "$Type": first["$Type"],
                 "$Value": {"MaterialAssignments": [{"MaterialName": n, "MaterialReference": slots[n]} for n in names],
                            "MaterialStateOverrides": [], "GeometryAssets": levels, "SnapToGrid": False, "SuggestedModelSize": None,
                            "CollisionShapesAsset": {"AssetReference": "{G}" + files[f"{stem}_collision.gltf"], "GroupsByFracture": [],
                                                     "GeneratePreciseCollider": True}}}
        f = assets / f"{stem}.model"
        if not f.exists() or read_json(f) != model:
            put(f, to_json(model))
        model_ids[kind] = S(f"{stem}.model")
        meta(f, model_ids[kind])
        written.update((f.name, f.name + ".meta"))

    # ---- the launcher's definitions, ids swapped (its models and icon ours)
    mapping = {V[k]: ID[k] for k in V} | {game: model_ids[kind] for kind, (_, game) in MODELS.items()} | {ICON: ID["Icon"]}
    docs = {dst: (json.loads(swap(read_text(rl / src), mapping)), key) for src, dst, key in COPIES}
    m = {key: manip(doc) for doc, key in docs.values()}

    p = m["Powerable"]
    p["UIData"] = {"Name": NAME, "Icon": "{G}" + ID["Icon"]}
    p["BlockKind"] = ID["Kind"]   # (its cost stays the fixed Rocket Launcher's)

    # its dummies: muzzles at the pods' mouths, the hatch's inventory access, the bottom port, the effects' middle
    bm = m["BlockModel"]
    game = {c["Value"]["Name"]: c["Value"] for c in bm["Dummies"]["Changed"]}
    if not {"Barrel1", "InventoryAccess", "ConveyorBottom", "ParticleEffects"} <= set(game):
        raise Fail("the fixed Rocket Launcher's dummies aren't as they were")

    def dummy(name, like, pos, scale=None, orientation=None, euler=None, fracture=None, section=None):
        d = json.loads(json.dumps(game[like]))
        d["Name"] = name
        d["Transform"]["Transform"]["Position"] = block_space(pos)
        if orientation is not None:
            d["Transform"]["Transform"]["Orientation"] = orientation
            d["Transform"]["EulerHint"] = euler
        if scale is not None:
            d["Scale"] = vec(*scale)
        d["SupportingFracture"] = {"Id": fracture} if fracture else None
        d["HighlightSection"] = {"Id": section} if section else None
        return d
    hw, hh = lay["hatch_size"]
    dummies = [dummy(f"Barrel{i + 1}", "Barrel1", p_) for i, p_ in enumerate(lay["muzzles"])]
    dummies += [dummy("InventoryAccess", "InventoryAccess", lay["hatch"], scale=(hw, hh, 0.05),
                      orientation={"X": 0, "Y": 1, "Z": 0, "W": 0}, euler=vec(0, 180, 0), fracture="Fracture_01", section="InventoryAccess"),
                dummy("ConveyorBottom", "ConveyorBottom", lay["port"], fracture="Fracture_01", section="ConveyorBottom01"),
                dummy("ParticleEffects", "ParticleEffects", (0, 0, 0))]
    bm["Dummies"] = {"$DeltaEncoded": True, "Keys": [S(f"dummy:{d['Name']}") for d in dummies],
                     "Changed": [{"Kind": "Insert", "Index": i, "Value": d} for i, d in enumerate(dummies)], "Removed": []}
    # build stages: the broken model in frame colours, then paint, then the whole (as the game's turrets go up)
    stage_mats = {}
    for kv in read_json(vanilla / "Blocks/RocketTurret/600/RocketTurret600_BlockModelDefinition.partialdef")["$Value"]["Manipulator"]["BuildProgressModels"]:
        for ch in kv["Value"]["PartChanges"]["_data"]:
            if ch["Value"]["SetMaterial"]:
                stage_mats[ch["Value"]["SetMaterial"][:8]] = ch["Value"]["SetMaterial"]
    parts = lay["parts"]["fractured"]
    mat_of = lambda part: part.split("-", 1)[1]   # noqa: E731
    painted = [x for x in parts if mat_of(x) in PAINTED]
    metal = [x for x in parts if mat_of(x) in METAL]
    late = [x for x in parts if mat_of(x) in LATE]
    stray = [x for x in parts if x not in painted + metal + late]
    if stray:
        raise Fail(f"parts without a build stage: {stray}")

    def change(part, show=None, material=None):
        return {"Key": S(f"stage-change:{part}:{show}:{material}"),
                "Value": {"MeshPart": part, "ShowPart": show, "SetMaterial": material, "ResetToSkinMaterial": False, "ApplyOnlyWhenDamaged": False}}
    stages = [
        (0.0, "{G}" + model_ids["fractured"], [change(x, material=stage_mats["2a8225c1"]) for x in painted] +
                                              [change(x, material=stage_mats["4050183d"]) for x in metal] + [change(x, show=False) for x in late]),
        (0.3, None, [change(x, material=stage_mats["857c023a"]) for x in painted] + [change(x, material=stage_mats["0c3be477"]) for x in metal]),
        (0.5333, None, [change(x, material=stage_mats["f49fee87"]) for x in painted] + [change(x, show=True) for x in late]),
        (1.0, "{G}" + model_ids["base"], []),
    ]
    bm["BuildProgressModels"] = [{"Key": S(f"stage:{r}"), "Value": {"BuildRatioLowerBound": r, "Model": mdl, "PartChanges": {"_data": ch}}}
                                 for r, mdl, ch in stages]
    for k in ("DamagedReplacementModels", "FractureReplacementModels"):
        bm.pop(k, None)
    m["Breakable"]["CriticalFractures"] = {"$DeltaEncoded": True, "Removed": [], "Added": [{"Id": x} for x in lay["critical"]]}

    w = m["Weapon"]
    w.update({"RoundsPerMinute": ROUNDS_PER_MINUTE, "MaxCapacity": LOAD, "ReloadTime": int(RELOAD * 10_000_000),
              "AmmoTypes": {"$DeltaEncoded": True, "Keys": [S("ammo-types:frag")],
                            "Changed": [{"Kind": "Insert", "Index": 0, "Value": FRAG}], "Removed": [ROCKET_AMMO_KEY]},
              "AmmoProjectileOverrides": {"$DeltaEncoded": True, "RemovedKeys": [],
                                          "ModifiedKeys": [{"$Key": G("FragAmmo"), "$Value": ID["Round"]}]}})
    inv = m["Inventory"]
    frag_mass = read_json(vanilla / "CharacterTools" / "Grenades" / "Frag" / "Item" / "FragGrenade_ItemDefinition.def")["$Value"]["MassPerUnit"]
    inv["MaxMass"] = round(ROOM * frag_mass, 3)
    inv["WhitelistedItems"] = {"$DeltaEncoded": True, "Removed": [ROCKET_ITEM], "Added": [FRAG]}
    m["Effects"]["BarrelOffset"] = {"Z": round(lay["muzzles"][0][1] - lay["pods_back"], 3)}   # (the launch flash at the pods' back)
    for dst, (doc, key) in docs.items():
        put_doc(dst, doc, ID[key])
    text = "".join(read_text(assets / dst) for _, dst, _ in COPIES)
    for k, v in list(V.items()) + [(kind, g) for kind, (_, g) in MODELS.items()] + [("icon", ICON)]:
        if v in text:
            raise Fail(f"the fixed Rocket Launcher's own {k} ({v}) is still in the copies")

    # ---- its round: the stand-in rocket, slow (mines drop out)
    put_doc(f"{STEM}_Round.def", stand_in_round(vanilla, ID["Round"], ROUND_SPEED, ROUND_RANGE, ROUND_MASS), ID["Round"])

    # ---- build menu: Weapons, Static
    ui = {"Game2": "2.3.0.826", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.826"}
    group = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockGroupDefinitionObjectBuilder",
             "$Value": {"Guid": ID["Group"], "Name": NAME, "Order": 1,
                        "Subcategories": [{"Key": S("group:subcategory"), "Value": STATIC_SUBCATEGORY}], "BlockKinds": []}}
    kind = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockKindDefinitionObjectBuilder",
            "$Value": {"Guid": ID["Kind"], "Name": NAME,
                       "Description": "A fixed weapon that drops clusters of frag grenades as mines, fired like the ship's other "
                                      "guns. Loads frag grenades through its conveyor port. Needs Grid Robotics to lay them.",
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
    print(f"  weapon {ID['Weapon']}, inventory {ID['Inventory']}, round {ID['Round']} (for frag ammo {G('FragAmmo')})")
    print(f"  muzzles (Blender) {lay['muzzles']}; LODs {lay['triangles']['base']}")


if __name__ == "__main__":
    run_main(main)
