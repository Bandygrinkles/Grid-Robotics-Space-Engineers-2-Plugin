#!/usr/bin/env python3
"""Writes the orbital beacon's Mod SDK content (sdkmod/GridRobotics/Assets/Beacon) next to its forged model.

The beacon is Space Engineers 2's own Interior Light block (small grid, Blocks/Lights/Interior/50) with its model
swapped for the forged 0.5 m cube with a small light on each face (tools/beacon/forge_beacon.py), and its light as
bright and far-reaching as the game's small Spotlight's (SPOTLIGHT: its brightness range, up to 400, and its falloff
range, 8 x the Interior Light's; still a point light, shining all round, since the cube lands on any face), its glowing
faces GLOW times that brightness. Everything else is the game's: the point
light, its on/off emissive swap, power, damage (with TOUGHNESS times the light's health against shots and explosions;
landing can't break it: the plugin gives its grid the game's impact safe speed, BeaconBlock.MakeSafe). It is never in the build menu (no block-variant group lists it); the
plugin spawns it as a one-block dynamic grid thrown from the engineer's hand, so it falls, bounces and rolls on the
game's physics like anything else dropped or thrown.

Usage:  blender --background --factory-startup --python tools/beacon/forge_beacon.py -- sdkmod/GridRobotics/Assets/Beacon
        python tools/beacon/make_beacon_mod.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
Then build with tools/robot/build_robot_mod.py (the whole sdkmod/GridRobotics project).
"""
import argparse
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_json, read_text, run_main, swap, to_json  # noqa: E402

# the mod's own ids (fixed: the plugin spawns ServerPrefab)
ID = dict(
    Folder="56ca24e8-0aa8-4c59-91bf-e9930212f510",
    Fbx="bdde3d5c-3af4-43a7-bc6e-2ca4f3f591f0",
    FbxLod1="109d3102-3ac7-477a-b3d7-d3db977ae034",
    FbxLod2="e0f4a7c2-9b13-4d55-a8e6-2c71d93f5b08",
    Collision="0c8f8e87-7dd9-43f3-a215-024174f79782",
    Model="37cceb92-46ac-403e-81d6-16a1af370a4c",
    Binding="601a8e55-dd04-4206-b853-37d2c328759f",
    ServerPrefab="27fd8df8-860d-4a17-b1e1-d9e38bba86b6",   # what Orbitals throws (BeaconBlock.Prefab)
    ServerComp="d59adf2e-717d-4fb1-8f26-a42e3519484e",
    ClientPrefab="78912647-ba85-45b8-be49-2d67476b1f7a",
    ClientComp="a5c025ce-82b2-4792-9791-022f01be9801",
    BlockModel="4c9baf04-05dd-4710-bae2-66f73b25baba",
    Swapper="55d12629-f321-45d6-8c45-f479dbf6d3bc",
    Powerable="50424dd2-3bf0-44f4-a5f8-585cf244ccc9",     # the light's power definition, needing no power
    Fragility="53d8c664-d9be-4041-b125-cbd01a3672c5",     # how tough it is (the game's Functional, with more health)
    PointLight="5b0e3f6a-9d27-4c51-8e2b-7f43a1c6d980",    # its light: the light's point light with the small Spotlight's range
)
TOUGHNESS = 3   # the beacon's health against the game's light's (it didn't keep a landing from breaking it: the plugin's safe speed does)
SPOTLIGHT = "Blocks/Lights/SpotLight/50/Spotlight50_SpotLightDefinition.partialdef"   # the small Spotlight's light
GLOW = 1.5      # the glowing faces' brightness for each unit of the light's (the Interior Light's 2 is for its 0-100;
                # at the Spotlight's 400 that glared)
# the Interior Light's ids the copies start from
V = dict(
    Binding="ae376708-2630-45c3-b65d-9ee1fd408921",
    ServerPrefab="227454bb-268b-4326-b7f1-1dd127b72b83",
    ServerComp="4df599f7-dea6-4f5b-b517-91e0d4aacb95",
    ClientPrefab="cf9f3f01-a3ed-41e5-9214-7cf1af215a42",
    ClientComp="f3fa7214-4c64-4f33-8b02-456f1b1f4eea",
    BlockModel="bbd37eed-757c-4dc6-8dc9-737384a5f0dd",
    Swapper="624382bd-d060-4294-ae0c-977f48e3d797",
    Powerable="a600b8a2-f57f-48e1-99e1-e4676da8cfd8",
    PointLight="43dbdec4-ab9c-49ff-847d-e228680f85f3",   # the Interior Light's point light (brightness up to 100)
    WindowGlass="646cbd24-5fd8-4b80-9c45-4e3ddee5a79d",    # the game's window glass (translucent)
    Emissive="d2648963-ef2b-442d-af7b-ee3d79dad677",       # EmissiveColorable: lit in the light's colour when on
)


CENTRE = {"X": 0.125, "Y": 0.125, "Z": 0.125}   # the cube's centre in block space (see the model)


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    assets = ROOT / "sdkmod" / "GridRobotics" / "Assets" / "Beacon"
    light = sdk / "GameData" / "Vanilla" / "Assets" / "Blocks" / "Lights" / "Interior" / "50"
    if not (light / "InteriorLight50.partialdef").exists():
        raise Fail(f"Mod SDK game data not found under {sdk}")
    for f in ("Beacon.fbx", "Beacon_LOD1.fbx", "Beacon_collision.gltf"):
        if not (assets / f).exists():
            raise Fail(f"forge the beacon first: blender --background --factory-startup --python tools/beacon/forge_beacon.py -- {assets}")

    meta(assets, ID["Folder"])
    meta(assets / "Beacon.fbx", ID["Fbx"])
    meta(assets / "Beacon_LOD1.fbx", ID["FbxLod1"])
    meta(assets / "Beacon_collision.gltf", ID["Collision"])

    # model: the cube (the Interior Light model's own materials: its dark painted metal, chrome and the lit emissive),
    # two boxes of collision. The material state overrides are the Interior Light model's (block render states).
    # Written in the builder's own layout, so its processing leaves the file as it is (a changed file no longer matches
    # the hash in its meta).
    vanilla_model = read_json(light / "Models" / "NonFractured" / "InteriorLight.model")
    refs = {a["MaterialName"]: a["MaterialReference"] for a in vanilla_model["$Value"]["MaterialAssignments"]}
    cube = ["Chrome", "EmissiveColorable", "PaintedMetalDarker"]
    for n in cube:
        if n not in refs:
            raise Fail(f"the Interior Light model has no {n} material any more")
    zero = {"X": 0, "Y": 0, "Z": 0}
    model = {
        "$Bundles": {"Game2": "4.0.0.3169", "System.Runtime": "1.0.0.0", "VRage": "4.0.0.3169"},
        "$Type": "VRage:Keen.VRage.ContentPipeline.Models.ModelAssetData",
        "$Value": {
            "MaterialAssignments": [{"MaterialName": n, "MaterialReference": refs[n]} for n in cube],
            "MaterialStateOverrides": vanilla_model["$Value"]["MaterialStateOverrides"],
            # LOD0's translation places the cube on the block grid: a 2 x 2 x 2 cell block whose first cell is centred
            # on the block's origin, so the cube's centre is CENTRE in block space (the builder's own grid snap writes
            # exactly this). LOD1 (the far one) is the plain cube, all lit emissive: a lit beacon still shows from afar.
            "GeometryAssets": [
                {"AssetReference": "{G}" + g, "UsedMaterials": used,
                 "Transformations": {"Translation": t, "Rotation": zero, "Scale": 1}}
                for g, used, t in ((ID["Fbx"], cube, CENTRE),
                                   (ID["FbxLod1"], ["EmissiveColorable"], zero))],
            "SnapToGrid": False,
            "SuggestedModelSize": None,
            "CollisionShapesAsset": {"AssetReference": "{G}" + ID["Collision"], "GroupsByFracture": [], "GeneratePreciseCollider": False},
        },
    }
    f = assets / "Beacon.model"
    text = to_json(model)
    if not f.exists() or read_json(f) != model:   # keep the builder's own copy when nothing changed
        put(f, text)
    meta(f, ID["Model"])

    # definitions: the Interior Light's, ids swapped. Its breakable-block component stays the light's own (critical
    # fractures Fracture_01 and Fracture_02): the bulb is made of the same two fracture pieces (forge_beacon.py), and a
    # breakable block needs them (without them the game can't tell how the block holds together and fails to build it).
    mapping = {V["Binding"]: ID["Binding"], V["ServerPrefab"]: ID["ServerPrefab"], V["ServerComp"]: ID["ServerComp"],
               V["ClientPrefab"]: ID["ClientPrefab"], V["ClientComp"]: ID["ClientComp"], V["BlockModel"]: ID["BlockModel"],
               V["Swapper"]: ID["Swapper"], V["Powerable"]: ID["Powerable"], V["PointLight"]: ID["PointLight"]}
    for src, (dst, i) in {
        "InteriorLight50.partialdef": ("BeaconLight.partialdef", ID["Binding"]),
        "InteriorLight50_Server.partialdef": ("BeaconLight_Server.partialdef", ID["ServerPrefab"]),
        "InteriorLight50_ServerComposition.partialdef": ("BeaconLight_ServerComposition.partialdef", ID["ServerComp"]),
        "InteriorLight50_Client.partialdef": ("BeaconLight_Client.partialdef", ID["ClientPrefab"]),
        "InteriorLight50_ClientComposition.partialdef": ("BeaconLight_ClientComposition.partialdef", ID["ClientComp"]),
    }.items():
        put(assets / dst, swap(read_text(light / src), mapping))
        meta(assets / dst, i)
    for old in ("BeaconLight_BreakableBlockDefinition.partialdef", "BeaconLight_BreakableBlockDefinition.partialdef.meta"):
        (assets / old).unlink(missing_ok=True)

    # its light: the light's point light, as bright and far-reaching as the small Spotlight's (its brightness range and
    # its falloff range); it starts at the Spotlight's top (the plugin lights it there too: BeaconBlock.Brightness)
    spot = read_json(sdk / "GameData" / "Vanilla" / "Assets" / SPOTLIGHT)["$Value"]["Manipulator"]
    pl = read_json(light / "InteriorLight50_PointLightDefinition.partialdef")
    if pl["$Value"]["Manipulator"]["Guid"] != V["PointLight"]:
        raise Fail("the Interior Light's point light isn't where it was")
    pl["$Value"]["Manipulator"].update({"Guid": ID["PointLight"], "MaxLightBrightness": spot["MaxLightBrightness"],
                                        "FalloffRangeMultiplier": spot["FalloffRangeMultiplier"]})
    f = assets / "BeaconLight_PointLightDefinition.partialdef"
    put(f, to_json(pl)); meta(f, ID["PointLight"])
    for name in ("BeaconLight_Server.partialdef", "BeaconLight_Client.partialdef"):
        doc = read_json(assets / name)
        if set_brightness(doc, spot["MaxLightBrightness"]) == 0:
            raise Fail(f"{name}: no LightBrightness to set")
        put(assets / name, to_json(doc))

    # block model: the cube for every state (whole, damaged, fractured), its light and flare at the cube's centre, no
    # build-stage models (it is only ever spawned complete)
    bm = read_json(light / "InteriorLight50_BlockModelDefinition.partialdef")
    m = bm["$Value"]["Manipulator"]
    m["Guid"] = ID["BlockModel"]
    m["Model"] = m["FractureModel"] = m["DamagedModel"] = "{G}" + ID["Model"]
    for p in ("BuildProgressModels", "DamagedReplacementModels", "FractureReplacementModels"):
        m.pop(p, None)
    for c in m["Dummies"]["Changed"]:
        c["Value"]["Transform"]["Transform"]["Position"] = dict(CENTRE)
        c["Value"]["Scale"] = {"X": 0.1, "Y": 0.1, "Z": 0.1}
        c["Value"]["SupportingFracture"] = None
    f = assets / "BeaconLight_BlockModelDefinition.partialdef"
    put(f, to_json(bm)); meta(f, ID["BlockModel"])

    # power: the light's power definition lists a consumption (of 0), and any listed consumption makes the block wait
    # for a power network to supply it (PowerableBlockComponent: supplied only when it consumes nothing at all, or a
    # network feeds it). The bulb is alone on its grid, with no battery, so its copy consumes nothing: it is always
    # supplied, so it is working, so its light shines and its bulb takes the lit emissive.
    pw = read_json(light / "InteriorLight50_PointLightPowerableBlockDefinition.partialdef")
    pw["$Value"]["Manipulator"]["Guid"] = ID["Powerable"]
    pw["$Value"]["Manipulator"]["ConsumedResource"] = None
    pw["$Value"]["Manipulator"]["Fragility"] = ID["Fragility"]
    f = assets / "BeaconLight_PowerableBlockDefinition.partialdef"
    put(f, to_json(pw)); meta(f, ID["Powerable"])

    # toughness: a block's health is its mass times its fragility's multiplier. The beacon's is the light's (the game's
    # Functional blocks') with TOUGHNESS times the health, against shots and explosions (they hurt it as they hurt the
    # light, so they still break it). Landing is the plugin's: its grid has the game's impact safe speed
    functional = read_json(sdk / "GameData" / "Vanilla" / "Assets" / "Blocks" / "Shared" / "Fragility" / "Functional.def")
    functional["$Value"]["Guid"] = ID["Fragility"]
    functional["$Value"]["MaxHPMassMultiplier"] = round(functional["$Value"]["MaxHPMassMultiplier"] * TOUGHNESS, 4)
    f = assets / "BeaconLight_FragilityDefinition.def"
    put(f, to_json(functional)); meta(f, ID["Fragility"])

    # lit material swap: the light's own, on the cube model. Its face lights are named like the light's parts
    # (Fracture_01-EmissiveColorable, Fracture_02-EmissiveColorable: fracture group + material), so the light's swap
    # list (lit emissive for those parts) applies as it is.
    sw = read_json(light / "InteriorLight50_ColoringMaterialSwapperDefinition.partialdef")
    m = sw["$Value"]["Manipulator"]
    m["Guid"] = ID["Swapper"]
    m["WorkingReplacementModels"]["Added"] = ["{G}" + ID["Model"]]
    m["BrightnessMultiplier"] = GLOW
    f = assets / "BeaconLight_ColoringMaterialSwapperDefinition.partialdef"
    put(f, to_json(sw)); meta(f, ID["Swapper"])

    print(f"Beacon content written: {assets} (server prefab {ID['ServerPrefab']}; its light up to "
          f"{spot['MaxLightBrightness']}, falloff x{spot['FalloffRangeMultiplier']}: the small Spotlight's; glow {GLOW} x)")


def set_brightness(o, value) -> int:
    """Sets every LightBrightness in a definition to the value; how many it set."""
    n = 0
    if isinstance(o, dict):
        for k in list(o):
            if k == "LightBrightness":
                o[k] = value
                n += 1
            else:
                n += set_brightness(o[k], value)
    elif isinstance(o, list):
        for x in o:
            n += set_brightness(x, value)
    return n


if __name__ == "__main__":
    run_main(main)
