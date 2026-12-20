#!/usr/bin/env python3
"""Writes the Remote Control block's Mod SDK content (sdkmod/GridRobotics/Assets/RemoteControl).

The Grid Remote (tools/commandpad/make_command_pad.py, Game/GridRemote.cs) pilots a grid of the player's with one of
these, an antenna and a cockpit or seat, from anywhere their relays reach. It is the Grid Warper's block made again
with ids of its own (the same forged model, copied as RemoteControl*.fbx; the game's small Interior Light
underneath, as the warper: Blocks/Lights/Interior/50, its definitions copied, ids swapped). Build menu: Automation,
a Remote Control section of its own. Its cost: the game's Timer Block's and two superconductors.

Usage:  python tools/remotecontrol/make_remote_control.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
Then build with build.py (the whole sdkmod/GridRobotics project).
"""
import argparse
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "teleporter"))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_json, read_text, run_main, stable_id, swap, to_json  # noqa: E402
from rmblock import block_space, vec  # noqa: E402
from make_teleporter_mod import V, set_all  # noqa: E402  (the Interior Light's ids, as the Teleporter copies them)

S = lambda name: stable_id("remote-control:" + name)   # noqa: E731  (its ids; the plugin knows Powerable: GridRemote.Block)
NAME = "Remote Control"
AUTOMATION = "300a06f0-7d80-469c-bd3e-b19152cb6b7b"   # build menu: Automation (the Timer's Inputs section's category)
TIMER_RECIPE = "Blocks/Timer/50/Timer50RecipeDefinition.def"
PARTS = {"396fb13b-d437-41dc-92ad-2578656e1f6b": 2}   # two superconductors
COPIES = [
    ("InteriorLight50.partialdef", "RemoteControl.partialdef", "Binding"),
    ("InteriorLight50_Server.partialdef", "RemoteControl_Server.partialdef", "ServerPrefab"),
    ("InteriorLight50_ServerComposition.partialdef", "RemoteControl_ServerComposition.partialdef", "ServerComp"),
    ("InteriorLight50_Client.partialdef", "RemoteControl_Client.partialdef", "ClientPrefab"),
    ("InteriorLight50_ClientComposition.partialdef", "RemoteControl_ClientComposition.partialdef", "ClientComp"),
    ("InteriorLight50_BlockModelDefinition.partialdef", "RemoteControl_BlockModelDefinition.partialdef", "BlockModel"),
    ("InteriorLight50_BreakableBlockDefinition.partialdef", "RemoteControl_BreakableBlockDefinition.partialdef", "Breakable"),
    ("InteriorLight50_ColoringMaterialSwapperDefinition.partialdef", "RemoteControl_ColoringMaterialSwapperDefinition.partialdef", "Swapper"),
    ("InteriorLight50_PointLightPowerableBlockDefinition.partialdef", "RemoteControl_PowerableBlockDefinition.partialdef", "Powerable"),
    ("InteriorLight50_PointLightDefinition.partialdef", "RemoteControl_PointLightDefinition.partialdef", "PointLight"),
]
MODELS = {"base": ("RemoteControl", "NonFractured/InteriorLight.model"), "fractured": ("RemoteControl_Fractured", "Fractured/InteriorLight_Fractured.model"),
          "deformed": ("RemoteControl_Deformed", "Deformed/InteriorLight_Deformed.model")}
PAINTED = ("PaintedMetalColorable", "PaintedMetalDarker")
METAL = ("Chrome",)
LIGHTS = ("EmissiveColorable", "WindowGlass")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    vanilla = sdk / "GameData" / "Vanilla" / "Assets"
    light = vanilla / "Blocks" / "Lights" / "Interior" / "50"
    if not (light / "InteriorLight50.partialdef").exists():
        raise Fail(f"Mod SDK game data not found under {sdk}")
    assets = ROOT / "sdkmod" / "GridRobotics" / "Assets" / "RemoteControl"
    layout_file = ROOT / "tools" / "remotecontrol" / "layout.json"
    if not (assets / "RemoteControl.fbx").exists() or not layout_file.exists():
        raise Fail(f"its model is the Grid Warper's: copy its forged files (Assets/ShipWarper: the .fbx, _collision.gltf and _200.png) to {assets} named RemoteControl*")
    lay = read_json(layout_file)
    ID = {k: S(k) for k in V}
    ID.update(Recipe=S("Recipe"), Subcategory=S("Subcategory"), Group=S("BlockGroup"), Kind=S("BlockKind"))
    meta(assets, S("Folder"))

    # the models: the forged files' metas; each slot the Interior Light's material of the same name
    files = {}
    for f in sorted(assets.iterdir()):
        if f.suffix.lower() in (".fbx", ".gltf", ".png"):
            files[f.name] = S(f.name)
            meta(f, files[f.name])
    zero = vec(0, 0, 0)
    model_ids = {}
    for kind, (stem, light_model) in MODELS.items():
        lm = read_json(light / "Models" / light_model)["$Value"]
        ids = {m["MaterialName"]: m["MaterialReference"] for m in lm["MaterialAssignments"]}
        used = lay["materials"][kind]
        assigns = []
        for n in sorted({m for lod in used.values() for m in lod}):
            if n not in ids:
                raise Fail(f"no game material for slot {n} ({kind})")
            assigns.append({"MaterialName": n, "MaterialReference": ids[n]})
        model = {
            "$Bundles": {"Game2": "4.0.0.3169", "System.Runtime": "1.0.0.0", "VRage": "4.0.0.3169"},
            "$Type": "VRage:Keen.VRage.ContentPipeline.Models.ModelAssetData",
            "$Value": {
                "MaterialAssignments": assigns,
                "MaterialStateOverrides": lm["MaterialStateOverrides"],
                "GeometryAssets": [
                    {"AssetReference": "{G}" + files[stem + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"],
                     "UsedMaterials": used[str(lod)],
                     "Transformations": {"Translation": vec(0.125, 0.125, 0.125) if lod == 0 else zero, "Rotation": zero, "Scale": 1}}
                    for lod in range(len(used))],
                "SnapToGrid": False,
                "SuggestedModelSize": None,
                "CollisionShapesAsset": {"AssetReference": "{G}" + files[stem + "_collision.gltf"], "GroupsByFracture": [],
                                         "GeneratePreciseCollider": True},
            },
        }
        f = assets / (stem + ".model")
        if not f.exists() or read_json(f) != model:
            put(f, to_json(model))
        model_ids[kind] = S(stem + ".model")
        meta(f, model_ids[kind])

    # the definitions: the Interior Light's, ids swapped
    mapping = {V[k]: ID[k] for k in V}
    docs = {dst: (json.loads(swap(read_text(light / src), mapping)), key) for src, dst, key in COPIES}

    def manip(name):
        d = docs[name][0]["$Value"]
        return d["Manipulator"] if "Manipulator" in d else d

    p = manip("RemoteControl_PowerableBlockDefinition.partialdef")
    p["UIData"] = {"Name": NAME, "Icon": "{G}" + files["RemoteControl_200.png"]}
    p["Recipe"] = ID["Recipe"]
    p["BlockKind"] = ID["Kind"]
    bm = manip("RemoteControl_BlockModelDefinition.partialdef")
    bm["Model"] = "{G}" + model_ids["base"]
    bm["FractureModel"] = "{G}" + model_ids["fractured"]
    bm["DamagedModel"] = "{G}" + model_ids["deformed"]
    where = {"Light": lay["light"], "Flare": lay["flare"], "Particles": [0, 0, 0]}
    for c in bm["Dummies"]["Changed"]:
        v = c["Value"]
        v["Transform"]["Transform"]["Position"] = block_space(where[v["Name"]])
        v["SupportingFracture"] = {"Id": "Fracture_02"} if v["Name"] != "Particles" else None
    stage_mats = {}
    for kv in read_json(vanilla / "Blocks" / "RocketTurret" / "600" / "RocketTurret600_BlockModelDefinition.partialdef")["$Value"]["Manipulator"]["BuildProgressModels"]:
        for ch in kv["Value"]["PartChanges"]["_data"]:
            m = ch["Value"]["SetMaterial"]
            if m:
                stage_mats[m[:8]] = m
    parts = lay["parts"]["fractured"]
    mat_of = lambda part: part.split("-", 1)[1]   # noqa: E731
    painted = [x for x in parts if mat_of(x) in PAINTED]
    metal = [x for x in parts if mat_of(x) in METAL]
    late = [x for x in parts if mat_of(x) in LIGHTS]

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
    bm["BuildProgressModels"] = [{"Key": S(f"stage:{r}"), "Value": {"BuildRatioLowerBound": r, "Model": model, "PartChanges": {"_data": ch}}}
                                 for r, model, ch in stages]
    for k in ("DamagedReplacementModels", "FractureReplacementModels"):
        bm.pop(k, None)
    manip("RemoteControl_BreakableBlockDefinition.partialdef")["CriticalFractures"] = {
        "$DeltaEncoded": True, "Removed": [], "Added": [{"Id": x} for x in lay["critical"]]}
    # its light: the small Interior Light's range, start and glow, on the warper's glowing parts
    from rmblock import light_range
    light_top, light_start, light_glow = light_range(vanilla)
    manip("RemoteControl_PointLightDefinition.partialdef")["MaxLightBrightness"] = light_top
    for name in ("RemoteControl_Server.partialdef", "RemoteControl_Client.partialdef"):
        if not set_all(docs[name][0], "LightBrightness", light_start):
            raise Fail(f"{name}: no starting brightness to set")
    sw = manip("RemoteControl_ColoringMaterialSwapperDefinition.partialdef")
    sw["WorkingReplacementModels"]["Added"] = ["{G}" + model_ids[k] for k in MODELS]
    lit = sw["WorkingReplacementsMeshParts"]["ModifiedKeys"][0]["$Value"]
    glowing = ["EmissiveColorable"] + sorted({x for k in ("base", "fractured") for x in lay["parts"][k] if mat_of(x) == "EmissiveColorable"})
    sw["WorkingReplacementsMeshParts"]["ModifiedKeys"] = [{"$Key": x, "$Value": lit} for x in glowing]
    sw["BrightnessMultiplier"] = light_glow
    for dst, (doc, key) in docs.items():
        put(assets / dst, to_json(doc))
        meta(assets / dst, ID[key])

    # cost: the Timer Block's, and the advanced parts
    timer = read_json(vanilla / TIMER_RECIPE)["$Value"]

    def items(entries, kind, extra=()):
        out = [{"Key": S(f"recipe:{kind}:{i}"), "Value": {"Item": e["Value"]["Item"], "Amount": e["Value"]["Amount"]}} for i, e in enumerate(entries or [])]
        out += [{"Key": S(f"recipe:{kind}:part:{item}"), "Value": {"Item": item, "Amount": n}} for item, n in extra]
        return out or None
    recipe = {"$Bundles": {"Game2": "2.0.1.3813", "System.Runtime": "1.0.0.0", "VRage": "2.0.1.3813"},
              "$Type": "Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockRecipeDefinitionObjectBuilder",
              "$Value": {"Guid": ID["Recipe"], "CriticalItems": items(timer["CriticalItems"], "critical", PARTS.items()),
                         "OptionalItems": items(timer.get("OptionalItems"), "optional"), "BuildTimePerItem": timer["BuildTimePerItem"]}}
    put(assets / "RemoteControl_RecipeDefinition.def", to_json(recipe)); meta(assets / "RemoteControl_RecipeDefinition.def", ID["Recipe"])

    # build menu: Automation, a Ship Warp section, the Ship Warper group and kind in it
    ui = {"Game2": "2.3.0.826", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.826"}
    sub = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.SubcategoryDefinitionObjectBuilder",
           "$Value": {"Guid": ID["Subcategory"], "Name": "Remote Control", "Tooltip": "Remote Control", "Order": 1,
                      "Categories": [{"Key": S("subcategory:category"), "Value": AUTOMATION}]}}
    group = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockGroupDefinitionObjectBuilder",
             "$Value": {"Guid": ID["Group"], "Name": NAME, "Order": 0,
                        "Subcategories": [{"Key": S("group:subcategory"), "Value": ID["Subcategory"]}], "BlockKinds": []}}
    kind = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockKindDefinitionObjectBuilder",
            "$Value": {"Guid": ID["Kind"], "Name": NAME,
                       "Description": "Lets the Grid Remote pilot this grid from anywhere your Orbital Relays reach. The grid needs "
                                      "an antenna and a cockpit or seat too. With the remote in hand, right click picks the grid, "
                                      "left click takes its controls (W/S/A/D, Space, C, Q, E, X; it turns to face where you look), "
                                      "and left click again lets go.",
                       "OrderingPriority": 0, "BlockGroups": [{"Key": S("kind:group"), "Value": ID["Group"]}]}}
    for name, doc, guid in (("RemoteControlSubcategoryDefinition.def", sub, ID["Subcategory"]), ("RemoteControlBlockGroupDefinition.def", group, ID["Group"]),
                            ("RemoteControlBlockKindDefinition.def", kind, ID["Kind"])):
        put(assets / name, to_json(doc)); meta(assets / name, guid)
    print(f"{NAME} written: {assets} (block {ID['Powerable']}); costs the Timer Block's and two superconductors")


if __name__ == "__main__":
    run_main(main)
