#!/usr/bin/env python3
"""Writes the Energy Shield's Mod SDK content (sdkmod/GridRobotics/Assets/EnergyShield) next to its forged model.


It is the game's gravity generator (Blocks/GravityGenerator/GravityGenerator/500) copied with its own ids, at half size
(tools/energyshield/forge_energy_shield.py: its model, its spinning rings, its dummies): it is always a sphere and its Distance
Reach slider (up to MAX_RADIUS) is the bubble's radius. Its gravity strength slider (1 to 10 g: STRENGTH) is the shield's
strength (the plugin labels it Shield Strength and keeps the generator's pull at nothing). Its own name, icon and a section of its own in the build menu's Tools. The bubble (Game/EnergyShield.cs) is drawn
with the game's safe zone sphere (System/SafeZones/SafeZoneSphere, copied) and a copy of its field material, less
see-through: its opacity texture's clear parts raised (the forge's OPACITY_FLOOR) and a little more glow (EMISSIVITY).

Usage:  blender --background --factory-startup --python tools/energyshield/forge_energy_shield.py -- sdkmod/GridRobotics/Assets/EnergyShield
        python tools/energyshield/make_energy_shield.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
"""
import argparse
import json
import shutil
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_json, read_text, run_main, stable_id, swap, to_json  # noqa: E402
from rmblock import block_space, vec  # noqa: E402

S = lambda name: stable_id("energy-shield:" + name)   # noqa: E731
NAME = "Energy Shield"
STEM = "EnergyShield"
GEN = "Blocks/GravityGenerator/GravityGenerator/500"
SAFE = "System/SafeZones"
TOOLS_CATEGORY = "b544c2c1-2a3b-41fb-85eb-ac95b38df8a2"   # build menu: Tools
MAX_RADIUS = 150             # its Distance Reach slider's top (the game's generator: 100)
START_RADIUS = 30            # a new one's radius
STRENGTH = (1, 10)          # its Shield Strength slider: the generator's acceleration range, in g (EnergyShield.MinStrength/MaxStrength)
G = 9.80665
MAX_DRAW = (400 + 20 * MAX_RADIUS) * 25   # its draw at the top radius and strength (the plugin sets it: EnergyShield.DrawOf)
EMISSIVITY = 0.35            # the field's glow (the game's 0.25)
PLUGIN = ROOT / "src" / "GridRobotics" / "Game" / "EnergyShield.cs"

V = dict(
    Binding="37606084-5e87-4a7a-8363-8fbd8a7f4fc9", ServerPrefab="ab50f673-55e2-4888-afc5-84e8e8a63e22",
    ServerComp="6ed8c36c-a9db-49f7-b8db-682d0b702a47", ClientPrefab="e85957ec-ab65-47f7-8be1-990f972173f2",
    ClientComp="5b4610ba-e79b-45f5-bd17-f3c01ab0e76c", BlockModel="4bc7bb3f-35d2-4d54-8d68-be2424c5c847",
    Breakable="cc30519e-ef2d-4a59-abf2-a4a88f719d15", Generator="62ab7bde-9a8a-4c0b-8853-c30f004fc25b",
    Powerable="7e25572d-dd59-41a4-be37-39c0ff481a14", Effects="5cb76906-527b-4a37-95c6-39d533841d5b",
    Lcd="ea790efa-5d32-489f-81cd-75f34974c5be", SubParts="70fcbc04-cfbb-496f-8750-de95bd142728",
    Swapper="b2a0171a-0d7a-4984-8c0b-0db24776db06",
    OutPrefab="2a603972-f311-4e4b-aa2f-4018cc14480a", OutComposite="fcad544d-362c-44bf-86f9-66c885d70519",
    OutSpin="d2f06d90-eba2-4e5c-8e16-edc4a333322b", OutModelComp="b449bb60-759a-4175-8ed1-74b272f7faa8",
    InPrefab="8765df26-11d2-470e-adcb-386d898b4231", InComposite="20b2a9d2-e001-43c4-868a-c08863b00e09",
    InSpin="80e06c14-e8f7-4739-83f0-e6f02d9fed22", InModelComp="bd2a115e-54e4-4d22-a582-43c302677891",
)
COPIES = [
    ("GravityGenerator500.partialdef", "EnergyShield.partialdef", "Binding"),
    ("GravityGenerator500_Server.partialdef", "EnergyShield_Server.partialdef", "ServerPrefab"),
    ("GravityGenerator500_ServerComposition.partialdef", "EnergyShield_ServerComposition.partialdef", "ServerComp"),
    ("GravityGenerator500_Client.partialdef", "EnergyShield_Client.partialdef", "ClientPrefab"),
    ("GravityGenerator500_ClientComposition.partialdef", "EnergyShield_ClientComposition.partialdef", "ClientComp"),
    ("GravityGenerator500_BlockModelDefinition.partialdef", "EnergyShield_BlockModelDefinition.partialdef", "BlockModel"),
    ("GravityGenerator500_BreakableBlockDefinition.partialdef", "EnergyShield_BreakableBlockDefinition.partialdef", "Breakable"),
    ("GravityGenerator500_GravityGeneratorDefinition.partialdef", "EnergyShield_GravityGeneratorDefinition.partialdef", "Generator"),
    ("GravityGenerator500_GravityGeneratorPowerableBlockDefinition.partialdef", "EnergyShield_PowerableBlockDefinition.partialdef", "Powerable"),
    ("GravityGenerator500_BlockEffectsComponentDefinition.partialdef", "EnergyShield_BlockEffectsComponentDefinition.partialdef", "Effects"),
    ("GravityGenerator500_LcdMultiPanelDefinition.partialdef", "EnergyShield_LcdMultiPanelDefinition.partialdef", "Lcd"),
    ("GravityGenerator500_ConditionalSubPartsDefinition.def", "EnergyShield_ConditionalSubPartsDefinition.def", "SubParts"),
    ("GravityGenerator500_BlockMaterialSwapperDefinition.def", "EnergyShield_BlockMaterialSwapperDefinition.def", "Swapper"),
    ("Subparts/GravityGenerator500_SubpartsS1OutRings.def", "EnergyShield_RingsOut.def", "OutPrefab"),
    ("Subparts/GravityGenerator500_SubpartsS1OutRings_Composite.def", "EnergyShield_RingsOut_Composite.def", "OutComposite"),
    ("Subparts/GravityGenerator500_SubpartsS1OutRings_RotationAnimationDefinition.def", "EnergyShield_RingsOut_RotationAnimationDefinition.def", "OutSpin"),
    ("Subparts/S1_OutRings_ModelComponentDefinition.def", "EnergyShield_RingsOut_ModelComponentDefinition.def", "OutModelComp"),
    ("Subparts/GravityGenerator500_SubpartsS2InRings.def", "EnergyShield_RingsIn.def", "InPrefab"),
    ("Subparts/GravityGenerator500_SubpartsS2InRings_Composite.def", "EnergyShield_RingsIn_Composite.def", "InComposite"),
    ("Subparts/GravityGenerator500_SubpartsS2InRings_RotationAnimationDefinition.def", "EnergyShield_RingsIn_RotationAnimationDefinition.def", "InSpin"),
    ("Subparts/S2_InRings_ModelComponentDefinition.def", "EnergyShield_RingsIn_ModelComponentDefinition.def", "InModelComp"),
]
# the game's models (ours stand in for them) and the ones whose material slots ours use
MODELS = {"base": ("EnergyShield", "c05cf514-11b2-4b6d-a9fb-28c7303d80b5"),
          "fractured": ("EnergyShield_Fractured", "17e84514-58ac-4197-abea-4fddd718701a"),
          "deformed": ("EnergyShield_Deformed", "dccaeb28-1473-48fe-8aae-7294a3f84d2f"),
          "RingsOut": ("EnergyShield_RingsOut", "53e15f86-b954-4b6e-935d-ed406b3b4a62"),
          "RingsIn": ("EnergyShield_RingsIn", "48012a5f-436b-48df-8326-17cac77a8e36")}
MATERIAL_SOURCES = [f"{GEN}/Models/Base/NonFractured/LargeGravityGenerator.model", f"{GEN}/Models/Base/Fractured/LargeGravityGenerator_Fractured.model",
                    f"{GEN}/Models/SubpartClockWise/LargeGravityGenerator_RingSubpart_CW.model"]
ICON = "2c798262-2d5f-444a-981f-09578acc4717"
S1_DUMMY, S2_DUMMY = "0e0302d7-0e09-4f5b-aea0-7724715a9cab", "5b58e72c-4d4b-4ee7-96c8-566a3195d9d0"
PARTICLES_DUMMY = "e9f28118-a0cf-4c6c-b6ad-2e0719e6cf5a"
SPHERE_FILES = ["SafeZoneSphere.fbx", "SafeZoneSphere_LOD1.fbx", "SafeZoneSphere_LOD2.fbx", "SafeZoneSphere_LOD3.fbx", "SafeZoneSphere_LOD4.fbx"]
SAFE_MATERIAL = "a57fc048-daca-4dfc-8209-2d64c4f7499a"
UNLOCKED = {"VRage:Keen.VRage.ContentPipeline.Models.ModelAssetSettings": {
    "UnlockLOD0TriangleLimits": False, "UnlockAllLODTriangleLimits": True, "UnlockHigherLODMaterialLimits": False,
    "UnlockMaterialLimits": True, "UnlockMeshPartLimits": True, "UnlockColliderLimits": False,
    "UnlockFracturesLimits": False, "UnlockLODCountLimits": False}}   # (the game's generator's own)
SPHERE_UNLOCKED = {"VRage:Keen.VRage.ContentPipeline.Models.ModelAssetSettings": {k: True for k in UNLOCKED["VRage:Keen.VRage.ContentPipeline.Models.ModelAssetSettings"]}}
PAINTED = ("PaintedMetalColorable", "PaintedMetalDarker", "Plastic")
METAL = ()
LATE = ("AtlasDecal_Parts01", "AtlasDecal_Stickers01", "AtlasDecal_Stickers02", "AtlasDecal_Trims01", "AtlasDecal_Trims02",
        "CustomDisplay01", "CustomDisplay02", "Display01", "EmissiveOff", "WindowGlass", "LargeGravityGenerator_LastLOD")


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
    gen = vanilla / GEN
    if not (gen / "GravityGenerator500.partialdef").exists():
        raise Fail(f"Mod SDK game data not found under {sdk}")
    resolved = sdk / "GameData" / "Vanilla" / "Content" / GEN / "GravityGenerator500_BlockModelDefinition.def"
    assets = ROOT / "sdkmod" / "GridRobotics" / "Assets" / STEM
    layout_file = ROOT / "tools" / "energyshield" / "layout.json"
    forge = f"blender --background --factory-startup --python tools/energyshield/forge_energy_shield.py -- {assets}"
    if not (assets / f"{STEM}.fbx").exists() or not layout_file.exists():
        raise Fail(f"forge it first: {forge}")
    lay = read_json(layout_file)
    for src, _, key in COPIES:
        if V[key] not in read_text(gen / src):
            raise Fail(f"{src}: the game's gravity generator changed (its {key} id isn't {V[key]}); look at it again")
    ID = {k: S(k) for k in V}
    ID.update(Folder=S("Folder"), Icon=S("Icon"), Subcategory=S("Subcategory"), Group=S("BlockGroup"), Kind=S("BlockKind"),
              GravitySet=S("gravity-set"), Sphere=S("sphere:model"), Material=S("sphere:material"), Opacity=S("sphere:opacity"), OpacityPng=S("sphere:opacity-png"))
    plugin = PLUGIN.read_text(encoding="utf-8-sig") if PLUGIN.exists() else ""
    for what, guid in (("block", ID["Powerable"]), ("generator", ID["Generator"]), ("bubble's model", ID["Sphere"]), ("bubble's material", ID["Material"])):
        if f'new("{guid}")' not in plugin:
            raise Fail(f"{PLUGIN.name} doesn't know the Energy Shield's {what} id {guid}")
    written = set()

    def put_doc(name, doc, guid):
        put(assets / name, to_json(doc))
        meta(assets / name, guid)
        written.update((name, name + ".meta"))

    meta(assets, ID["Folder"])

    # ---- the bubble's sphere: the game's safe zone sphere, its five levels copied as they are
    for i, f in enumerate(SPHERE_FILES):
        src, dst = vanilla / SAFE / "SafeZoneSphere" / f, assets / f.replace("SafeZoneSphere", f"{STEM}_Sphere")
        if not dst.exists() or dst.read_bytes() != src.read_bytes():
            shutil.copyfile(src, dst)

    # ---- the files' metas (the models' FBX and collision, the icon, the field's opacity)
    files = {}
    for f in sorted(assets.iterdir()):
        if f.suffix.lower() in (".fbx", ".gltf", ".png"):
            files[f.name] = ID["Icon"] if f.name == f"{STEM}_200.png" else ID["OpacityPng"] if f.name == f"{STEM}_Field_Opacity.png" else S("file:" + f.name)
            meta(f, files[f.name])
            written.update((f.name, f.name + ".meta"))
    for need in (f"{STEM}_200.png", f"{STEM}_Field_Opacity.png"):
        if need not in files:
            raise Fail(f"{need} missing: {forge}")

    slots, first = {}, read_json(vanilla / MATERIAL_SOURCES[0])
    for src in MATERIAL_SOURCES:
        for m in read_json(vanilla / src)["$Value"]["MaterialAssignments"]:
            slots.setdefault(m["MaterialName"], m["MaterialReference"])
    sub = lay["subpart"]
    zero = vec(0, 0, 0)

    def write_model(stem, used, collision, settings):
        names = sorted({n for lod in used.values() for n in lod})
        missing = [n for n in names if n.removesuffix(sub) not in slots]
        if missing:
            raise Fail(f"no game material for {stem}'s slots {missing}")
        levels = []
        for lod in range(len(used)):
            fbx = stem + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"
            if fbx not in files:
                raise Fail(f"{fbx} missing: {forge}")
            levels.append({"AssetReference": "{G}" + files[fbx], "UsedMaterials": used[str(lod)],
                           "Transformations": {"Translation": vec(0.125, 0.125, 0.125) if lod == 0 and collision else zero, "Rotation": zero, "Scale": 1}})
        model = {"$Bundles": first["$Bundles"], "$Type": first["$Type"],
                 "$Value": {"MaterialAssignments": [{"MaterialName": n, "MaterialReference": slots[n.removesuffix(sub)]} for n in names],
                            "MaterialStateOverrides": [], "GeometryAssets": levels, "SnapToGrid": False, "SuggestedModelSize": None,
                            "CollisionShapesAsset": {"AssetReference": "{G}" + files[collision], "GroupsByFracture": [], "GeneratePreciseCollider": True}
                            if collision else {"AssetReference": None, "GroupsByFracture": []}}}
        f = assets / f"{stem}.model"
        if not f.exists() or read_json(f) != model:
            put(f, to_json(model))
        mid = S(f"{stem}.model")
        meta(f, mid, settings)
        written.update((f.name, f.name + ".meta"))
        return mid

    model_ids = {}
    for kind in ("base", "fractured", "deformed"):
        stem = MODELS[kind][0]
        model_ids[kind] = write_model(stem, lay["materials"][kind], f"{stem}_collision.gltf", UNLOCKED)
    for ring in ("RingsOut", "RingsIn"):
        model_ids[ring] = write_model(MODELS[ring][0], lay["rings"]["materials"][ring], None, None)

    # ---- the bubble: the sphere's model with Grid Robotics' copy of the field material, less see-through
    sphere_model = read_json(vanilla / SAFE / "SafeZoneSphere" / "SafeZoneSphere.model")
    sv = sphere_model["$Value"]
    for m in sv["MaterialAssignments"]:
        if m["MaterialReference"] != SAFE_MATERIAL:
            raise Fail("the game's safe zone sphere uses a material other than its field's")
        m["MaterialReference"] = ID["Material"]
    for i, g in enumerate(sv["GeometryAssets"]):
        g["AssetReference"] = "{G}" + files[SPHERE_FILES[i].replace("SafeZoneSphere", f"{STEM}_Sphere")]
    put(assets / f"{STEM}_Sphere.model", to_json(sphere_model))
    meta(assets / f"{STEM}_Sphere.model", ID["Sphere"], SPHERE_UNLOCKED)
    written.update((f"{STEM}_Sphere.model", f"{STEM}_Sphere.model.meta"))
    mat_dir = vanilla / SAFE / "Materials" / "SafeZoneMaterial_Lines"
    opacity = read_json(mat_dir / "SafeZoneMaterial_Lines_Opacity.comptex")
    srcs = opacity["$Value"]["PresetModel"]["TextureSourceModels"]
    if len(srcs) != 1 or "Texture" not in srcs[0]:
        raise Fail("the safe zone field's opacity texture isn't one picture any more")
    srcs[0]["Texture"] = "{G}" + ID["OpacityPng"]
    put_doc(f"{STEM}_Field_Opacity.comptex", opacity, ID["Opacity"])
    material = read_json(mat_dir / "SafeZoneMaterial.def")
    mv = material["$Value"]
    if mv["Guid"] != SAFE_MATERIAL:
        raise Fail("the safe zone field's material isn't where it was")
    mv.update({"Guid": ID["Material"], "OpacityTexture": "{G}" + ID["Opacity"], "EmissivityStrength": EMISSIVITY})
    put_doc(f"{STEM}_FieldMaterial.def", material, ID["Material"])

    # ---- the generator's definitions, ids swapped (its models, rings and icon ours)
    mapping = {V[k]: ID[k] for k in V} | {game: model_ids[k] for k, (_, game) in MODELS.items()} | {ICON: ID["Icon"]}
    docs = {dst: (json.loads(swap(read_text(gen / src), mapping)), key) for src, dst, key in COPIES}
    m = {key: manip(doc) for doc, key in docs.values()}

    p = m["Powerable"]
    p["UIData"] = {"Name": NAME, "Icon": "{G}" + ID["Icon"]}
    p["BlockKind"] = ID["Kind"]
    p["ConsumedResource"] = {"Amount": MAX_DRAW}

    # its field: a sphere, its reach the bubble's radius, its gravity strength the shield's (its pull held at nothing by the plugin)
    g = m["Generator"]
    # (every shape the game's has: its control panel offers them all, and a shape it doesn't list trips the game's assertion;
    # the plugin sets it back to Spherical, EnergyShield.ServerTick)
    g.update({"MaxAffectDistance": MAX_RADIUS, "MaxGravitationalAcceleration": round(STRENGTH[1] * G, 5),
              "MinGravitationalAcceleration": round(STRENGTH[0] * G, 5)})
    g.pop("SupportedGravityShapes", None)
    # (its field generates only a gravity type of its own, which no body in the game is affected by: a generator only pulls
    # a body whose types it shares (GravityGeneratorComponent.CanAffect, as a body enters its field), so its strength pulls
    # nothing, plugin or not. Before: the game's NoGravity type, which bodies do take (the 06:07 log had an NPC in its
    # bubble at 1.75 g); an empty set stops every world loading ("GravityTypes: Collection cannot be empty", 07:13))
    no_type = read_json(vanilla / "System" / "GravityTypes" / "NoGravity.def")
    if set(no_type["$Value"]) != {"Guid"}:
        raise Fail("the game's gravity types aren't as they were (System/GravityTypes/NoGravity.def): look at them again")
    no_type["$Value"] = {"Guid": S("gravity-type:shield")}
    gset = read_json(vanilla / "System" / "ComponentGravityGenerator_GeneratedGravityTypes.def")
    gset["$Value"] = {"Guid": ID["GravitySet"], "GravityTypes": [{"Key": S("gravity-set:shield"), "Value": S("gravity-type:shield")}]}
    g["GeneratedGravityTypes"] = ID["GravitySet"]
    for doc, key in docs.values():
        if key in ("ServerPrefab", "ClientPrefab"):
            found = False
            for ch in manip(doc)["_entity"]["ObjectBuilders"]["Changed"]:
                ob = ch.get("Value") or {}
                if str(ob.get("$Type", "")).endswith("GravityGeneratorObjectBuilder"):
                    ob.update({"AffectDistance": START_RADIUS, "GravitationalAcceleration": round(STRENGTH[0] * G, 5), "GravityShape": "Spherical"})
                    found = True
            if not found:
                raise Fail(f"the gravity generator's {key} has no field to set")

    # its dummies, half size about the block's middle: block space p -> (p - 0.125) / 2 + 0.125, moved with the model (the
    # rings' too: they spin about their dummy, their models round their own axis)
    if lay.get("rings_centred") is not True:
        raise Fail(f"the rings were forged off their axis (an older forge): {forge}")
    k = lay["scale"]
    ox, oy, oz = lay["offset"]
    shift = {"X": ox, "Y": oz, "Z": -oy}   # (Blender to block space)
    rv = read_json(resolved)["$Value"]
    game = [c["Value"] for c in rv["Dummies"]["Changed"]]
    if not {S1_DUMMY, S2_DUMMY} <= {d["Type"] for d in game}:
        raise Fail("the gravity generator's ring dummies aren't as they were")
    dummies = []
    for d in game:
        d = json.loads(json.dumps(d))
        pos = d["Transform"]["Transform"]["Position"]
        d["Transform"]["Transform"]["Position"] = {c: round((pos[c] - 0.125) * k + 0.125 + shift[c], 5) for c in "XYZ"}
        if d["Type"] not in (S1_DUMMY, S2_DUMMY, PARTICLES_DUMMY):   # (the buttons' and screens' boxes; the rings' and effects' keep their scale)
            d["Scale"] = {c: round(d["Scale"][c] * k, 5) for c in "XYZ"}
        if d.get("SupportingFracture"):
            d["SupportingFracture"] = {"Id": "Fracture_01"}   # (its buttons and screens are on the base)
        dummies.append(d)
    bm = m["BlockModel"]
    bm["Dummies"] = {"$DeltaEncoded": True, "Keys": [S(f"dummy:{i}:{d['Name']}") for i, d in enumerate(dummies)],
                     "Changed": [{"Kind": "Insert", "Index": i, "Value": d} for i, d in enumerate(dummies)], "Removed": []}
    for key, kind in (("Model", "base"), ("FractureModel", "fractured"), ("DamagedModel", "deformed")):
        bm[key] = "{G}" + model_ids[kind]
    # build stages: the broken model in frame colours, then paint, then the whole (as the game's turrets go up)
    stage_mats = {}
    for kv in read_json(vanilla / "Blocks/RocketTurret/600/RocketTurret600_BlockModelDefinition.partialdef")["$Value"]["Manipulator"]["BuildProgressModels"]:
        for ch in kv["Value"]["PartChanges"]["_data"]:
            if ch["Value"]["SetMaterial"]:
                stage_mats[ch["Value"]["SetMaterial"][:8]] = ch["Value"]["SetMaterial"]
    parts = lay["parts"]["fractured"]
    mat_of = lambda part: part.split("-", 1)[1].removesuffix(sub)   # noqa: E731
    painted = [x for x in parts if mat_of(x) in PAINTED]
    late = [x for x in parts if mat_of(x) in LATE]
    stray = [x for x in parts if x not in painted + late]
    if stray:
        raise Fail(f"parts without a build stage: {stray}")

    def change(part, show=None, material=None):
        return {"Key": S(f"stage-change:{part}:{show}:{material}"),
                "Value": {"MeshPart": part, "ShowPart": show, "SetMaterial": material, "ResetToSkinMaterial": False, "ApplyOnlyWhenDamaged": False}}
    stages = [
        (0.0, "{G}" + model_ids["fractured"], [change(x, material=stage_mats["2a8225c1"]) for x in painted] + [change(x, show=False) for x in late]),
        (0.3, None, [change(x, material=stage_mats["857c023a"]) for x in painted]),
        (0.5333, None, [change(x, material=stage_mats["f49fee87"]) for x in painted] + [change(x, show=True) for x in late]),
        (1.0, "{G}" + model_ids["base"], []),
    ]
    bm["BuildProgressModels"] = [{"Key": S(f"stage:{r}"), "Value": {"BuildRatioLowerBound": r, "Model": mdl, "PartChanges": {"_data": ch}}}
                                 for r, mdl, ch in stages]
    m["Breakable"]["CriticalFractures"] = {"$DeltaEncoded": True, "Removed": [], "Added": [{"Id": x} for x in lay["critical"]]}

    # its rings: our half-size ones spawn when it is built; the still copy in the broken model hides then
    cs = m["SubParts"]
    cs["SubParts"] = {S1_DUMMY: ID["OutPrefab"], S2_DUMMY: ID["InPrefab"]}
    hide = sorted(x for x in parts if x.endswith(sub))
    if not hide:
        raise Fail("the broken model has no still copy of the rings")
    cs["MeshPartsToHideWhenActive"] = [{"Key": S(f"hide:{x}"), "Value": x} for x in hide]
    # its glowing parts and screens lit while it works (the game's swaps, on our parts)
    sw = m["Swapper"]
    want = {"EmissiveOff": "78f2cbaa-112e-4068-99e7-c146d4da58f2", "LCDScreen_Off": "17f80ef8-9adc-4899-b0fa-d3f525a73d5d"}
    if not all(any(e["$Key"].endswith(k) and e["$Value"] == v for e in sw["WorkingReplacementsMeshParts"]) for k, v in want.items()):
        raise Fail("the gravity generator's working swaps aren't as they were")
    ours = sorted({x for kind in ("base", "fractured") for x in lay["parts"][kind] if x.split("-")[-1] in want})
    sw["WorkingReplacementsMeshParts"] = [{"$Key": x, "$Value": want[x.split("-")[-1]]} for x in ours]
    sw["WorkingReplacementModels"] = ["{G}" + model_ids[kind] for kind in ("base", "deformed", "fractured")]

    for dst, (doc, key) in docs.items():
        put_doc(dst, doc, ID[key])
    text = "".join(read_text(assets / dst) for _, dst, _ in COPIES)
    for key, v in list(V.items()) + [(kind, g) for kind, (_, g) in MODELS.items()] + [("icon", ICON)]:
        if v in text:
            raise Fail(f"the gravity generator's own {key} ({v}) is still in the copies")

    # ---- build menu: Tools, a Shields section, its group and kind in it
    ui = {"Game2": "2.3.0.826", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.826"}
    subcat = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.SubcategoryDefinitionObjectBuilder",
              "$Value": {"Guid": ID["Subcategory"], "Name": "Shields", "Tooltip": "Shields", "Order": 3,
                         "Categories": [{"Key": S("subcategory:category"), "Value": TOOLS_CATEGORY}]}}
    group = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockGroupDefinitionObjectBuilder",
             "$Value": {"Guid": ID["Group"], "Name": NAME, "Order": 0,
                        "Subcategories": [{"Key": S("group:subcategory"), "Value": ID["Subcategory"]}], "BlockKinds": []}}
    kind = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockKindDefinitionObjectBuilder",
            "$Value": {"Guid": ID["Kind"], "Name": NAME,
                       "Description": f"A bubble round its ship while it is switched on: rounds, other grids, loose objects and NPCs "
                                      f"coming in are stopped at it, and it meets the ground. Players pass. Its Distance Reach slider "
                                      f"sets the bubble's radius (up to {MAX_RADIUS} m). Shield Strength ({STRENGTH[0]} to {STRENGTH[1]}) "
                                      "gives it more hit points, at a steeply higher power draw and a longer recharge (up to 15 "
                                      "minutes from empty). What it stops costs hit points; at none it is down until it recharges. "
                                      "It starts empty whenever it is switched on or powered again. Needs Grid Robotics.",
                       "OrderingPriority": 0, "BlockGroups": [{"Key": S("kind:group"), "Value": ID["Group"]}]}}
    put_doc(f"{STEM}_GeneratedGravityTypes.def", gset, ID["GravitySet"])
    put_doc(f"{STEM}_GravityType.def", no_type, S("gravity-type:shield"))
    put_doc(f"{STEM}SubcategoryDefinition.def", subcat, ID["Subcategory"])
    put_doc(f"{STEM}BlockGroupDefinition.def", group, ID["Group"])
    put_doc(f"{STEM}BlockKindDefinition.def", kind, ID["Kind"])

    for f in sorted(assets.iterdir()):
        if f.is_file() and f.name not in written:
            f.unlink()
            print(f"  removed {f.name} (no longer written)")
    middle = block_space(lay["middle"])
    print(f"{NAME} written: {assets}")
    print(f"  block (PowerableBlockDefinition) {ID['Powerable']}, binding {ID['Binding']}, generator {ID['Generator']}")
    print(f"  bubble: model {ID['Sphere']}, material {ID['Material']}; its middle in block space {middle} (the plugin's EnergyShield.Middle)")
    print(f"  LODs {lay['triangles']['base']}, rings {lay['rings']['triangles']}")


if __name__ == "__main__":
    run_main(main)
