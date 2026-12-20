#!/usr/bin/env python3
"""Writes the Teleporter block's Mod SDK content (sdkmod/GridRobotics/Assets/Teleporter) next to its forged model.

The Teleporter is a 2.5 m block (build menu: Tools, Teleporters) of the mod's own design (tools/teleporter/
forge_teleporter.py): a cube clad as the game's light armor with a window in its top, over a chamber where a light stands
in a cabled housing. Underneath it is the game's own light block (Blocks/Lights/Interior/50: its definitions copied, ids
swapped, with the teleporter's models, dummies, pieces, build stages, name and icon): it has the light's control panel menu
(its colour, brightness, radius and the rest) and point light, shining from the light's glowing tube in the chamber, whose
glow takes the light's colour (the light's own lit-material swap, on the teleporter's glowing parts). Its brightness range,
starting brightness and glow are the small Interior Light's own (up to 100, from 60, its glowing parts twice the light's
brightness: tools/rmblock.light_range, as the mod's turrets. Before, the 2.5 m Spotlight's 300 up to 700, its glow x1.5).
It uses the game's 2.5 m lights' block effects instead of the 0.5 m light's.

It costs what the game's large Reactor (Blocks/Reactor/Reactor/750) costs: its recipe mix, and the mass that makes the
game scale that mix to the reactor's own amounts. In Space Engineers 2 a block's materials follow from its mass (the
game multiplies the recipe mix by the whole number nearest its mass over the mix's own mass), so the teleporter weighs
what those materials weigh, and its health is that mass times its fragility's multiplier (the light's: the game's
Functional blocks', 0.8). The reactor's own mass comes from its collision, which the Mod SDK holds only in Havok's binary
form: REACTOR_CELLS is its cell count as the game counts it (the plugin logs the game's own numbers for both blocks; the
reactor's scale is the same for any count between about 15,700 and the whole 7.5 m cube's 27,000).

It also writes the failed teleport's explosion (the Teleport Call: the player moved while it triangulated), set off on
the player at once (write_backlash): the game's own meteor explosion (its particles and sound) with its fire neon blue,
BACKLASH_RADIUS m across. An explosion's look and sound come from its material: the game's explosion effects
table pairs the explosion's material group with the surface it goes off on. So it has a material of its own, in a group of
its own, which an Override of that table pairs with every surface the meteor's group is paired with, to the blue effect.

Usage:  blender --background --factory-startup --python tools/teleporter/forge_teleporter.py -- sdkmod/GridRobotics/Assets/Teleporter
        python tools/teleporter/make_teleporter_mod.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
Then build with build.py (the whole sdkmod/GridRobotics project).
"""
import argparse
import colorsys
import json
import math
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_json, read_text, run_main, stable_id, swap, to_json  # noqa: E402
from rmblock import (MIN_BLOCK_MASS, added, block_space, collision_cells, mass_of, neon, override,  # noqa: E402
                     type_of, vec)

S = lambda name: stable_id("teleporter:" + name)   # noqa: E731  (the teleporter's ids)
BACKLASH_HUE = 205 / 360   # the failed teleport's explosion: the meteor explosion's fire, neon blue
BACKLASH_RADIUS = 3        # m (the meteor's own is 10); its effect is drawn at its radius
METEOR_BLAST = "1982c6d4-161e-4926-be5a-df05b1c766ae"        # the game's meteor explosion (System/Explosions)
METEOR_MATERIAL = "40e7b7bf-47d9-4524-b286-53b85f072ead"     # its material (what its look and sound go by)
METEOR_GROUP = "efecf560-669a-40fc-b33f-11a45806ea33"        # that material's effects group
METEOR_EFFECT = "c585e67d-d419-4440-a8a3-49aa6bfb89e9"       # what the game plays for it: its particles and sound

TOOLS_CATEGORY = "b544c2c1-2a3b-41fb-85eb-ac95b38df8a2"   # build menu: Tools
LIGHTS250_EFFECTS = "cc068813-5fa3-4248-b551-a5aba79146a8"  # the game's 2.5 m lights' block effects
LIGHTS50_EFFECTS = "b28975c7-0e1e-49c1-8a6c-1c838bde6441"   # the 0.5 m Interior Light's
LIGHT_ARMOR = "16310c9c-ca62-4375-bc14-0c6030ded750"         # the Light Armor Block's material (LightArmor_Standard_V1)
REACTOR_CELLS = 25260   # the large reactor's cells, as the game counts them (the plugin's log: 13,999 kg; see above)

# the Interior Light's definitions the copies start from (and their own ids)
V = dict(
    Binding="ae376708-2630-45c3-b65d-9ee1fd408921", ServerPrefab="227454bb-268b-4326-b7f1-1dd127b72b83",
    ServerComp="4df599f7-dea6-4f5b-b517-91e0d4aacb95", ClientPrefab="cf9f3f01-a3ed-41e5-9214-7cf1af215a42",
    ClientComp="f3fa7214-4c64-4f33-8b02-456f1b1f4eea", BlockModel="bbd37eed-757c-4dc6-8dc9-737384a5f0dd",
    Breakable="57697cc4-d30e-41c4-890d-7f57d7b7a9f8", Swapper="624382bd-d060-4294-ae0c-977f48e3d797",
    Powerable="a600b8a2-f57f-48e1-99e1-e4676da8cfd8", PointLight="43dbdec4-ab9c-49ff-847d-e228680f85f3",
)
COPIES = [   # (the light's file, ours, its id key)
    ("InteriorLight50.partialdef", "Teleporter.partialdef", "Binding"),
    ("InteriorLight50_Server.partialdef", "Teleporter_Server.partialdef", "ServerPrefab"),
    ("InteriorLight50_ServerComposition.partialdef", "Teleporter_ServerComposition.partialdef", "ServerComp"),
    ("InteriorLight50_Client.partialdef", "Teleporter_Client.partialdef", "ClientPrefab"),
    ("InteriorLight50_ClientComposition.partialdef", "Teleporter_ClientComposition.partialdef", "ClientComp"),
    ("InteriorLight50_BlockModelDefinition.partialdef", "Teleporter_BlockModelDefinition.partialdef", "BlockModel"),
    ("InteriorLight50_BreakableBlockDefinition.partialdef", "Teleporter_BreakableBlockDefinition.partialdef", "Breakable"),
    ("InteriorLight50_ColoringMaterialSwapperDefinition.partialdef", "Teleporter_ColoringMaterialSwapperDefinition.partialdef", "Swapper"),
    ("InteriorLight50_PointLightPowerableBlockDefinition.partialdef", "Teleporter_PowerableBlockDefinition.partialdef", "Powerable"),
    ("InteriorLight50_PointLightDefinition.partialdef", "Teleporter_PointLightDefinition.partialdef", "PointLight"),
]
# our models: (file stem, the Interior Light's model and the cables' model of the same kind, for their material ids)
MODELS = {
    "base": ("Teleporter", "NonFractured/InteriorLight.model", "NonFractured/CablesStraight250.model"),
    "fractured": ("Teleporter_Fractured", "Fractured/InteriorLight_Fractured.model", "Fractured/CablesStraight250_Fractured.model"),
    "deformed": ("Teleporter_Deformed", "Deformed/InteriorLight_Deformed.model", "Deformed/CablesStraight250_Deformed.model"),
}
PAINTED = ("LightArmor", "PaintedMetalColorable", "PaintedMetalDarker")
METAL = ("Chrome", "Copper", "BraidedSteel")
LIGHTS = ("EmissiveColorable", "WindowGlass", "Rubber")   # (put in late, as the game's turrets' screens and lights)


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    vanilla = sdk / "GameData" / "Vanilla" / "Assets"
    light = vanilla / "Blocks" / "Lights" / "Interior" / "50"
    cables = vanilla / "Blocks" / "CablesSet" / "Straight" / "250" / "Models"
    if not (light / "InteriorLight50.partialdef").exists():
        raise Fail(f"Mod SDK game data not found under {sdk}")
    assets = ROOT / "sdkmod" / "GridRobotics" / "Assets" / "Teleporter"
    layout_file = ROOT / "tools" / "teleporter" / "layout.json"
    if not (assets / "Teleporter.fbx").exists() or not layout_file.exists():
        raise Fail(f"forge the teleporter first: blender --background --factory-startup --python tools/teleporter/forge_teleporter.py -- {assets}")
    lay = read_json(layout_file)
    ID = {k: S(k) for k in V}
    ID.update(Recipe=S("Recipe"), Density=S("Density"), Subcategory=S("Subcategory"), Group=S("BlockGroup"), Kind=S("BlockKind"))
    meta(assets, S("Folder"))

    # the forged files' metas, and the three .model files: each slot the game's material of the same kind of model (the
    # Interior Light's, the cables', the light armor's)
    files = {}
    for f in sorted(assets.iterdir()):
        if f.suffix.lower() in (".fbx", ".gltf", ".png"):
            files[f.name] = S(f.name)
            meta(f, files[f.name])
    zero = vec(0, 0, 0)
    model_ids = {}
    for kind, (stem, light_model, cable_model) in MODELS.items():
        lm = read_json(light / "Models" / light_model)["$Value"]
        ids = {m["MaterialName"]: m["MaterialReference"] for m in lm["MaterialAssignments"]}
        for m in read_json(cables / cable_model)["$Value"]["MaterialAssignments"]:
            ids.setdefault(m["MaterialName"], m["MaterialReference"])
        ids["LightArmor"] = LIGHT_ARMOR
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
                "MaterialStateOverrides": lm["MaterialStateOverrides"],   # (the light's block render states)
                # LOD0's translation places the cube on the block grid (10 x 10 x 10 cells, the first centred on the
                # block's origin: the builder's own grid snap writes exactly this)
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
        if not f.exists() or read_json(f) != model:   # keep the builder's own copy when nothing changed
            put(f, to_json(model))
        model_ids[kind] = S(stem + ".model")
        meta(f, model_ids[kind])

    # the definitions: the Interior Light's, ids swapped (its light's render definition stays the light's own)
    mapping = {V[k]: ID[k] for k in V}
    mapping[LIGHTS50_EFFECTS] = LIGHTS250_EFFECTS
    docs = {dst: (json.loads(swap(read_text(light / src), mapping)), key) for src, dst, key in COPIES}

    def manip(name):
        d = docs[name][0]["$Value"]
        return d["Manipulator"] if "Manipulator" in d else d

    # the block: its name ("Teleporter", the game adds its size), icon, recipe, density, build menu entry
    p = manip("Teleporter_PowerableBlockDefinition.partialdef")
    p["UIData"] = {"Name": "Teleporter", "Icon": "{G}" + files["Teleporter_200.png"]}
    p["Recipe"] = ID["Recipe"]
    p["Density"] = ID["Density"]
    p["BlockKind"] = ID["Kind"]
    p["DisplaySizeOverride"] = 2.5

    # its model: whole, damaged, broken; its light, flare and particles in the chamber; its build stages
    bm = manip("Teleporter_BlockModelDefinition.partialdef")
    bm["Model"] = "{G}" + model_ids["base"]
    bm["FractureModel"] = "{G}" + model_ids["fractured"]
    bm["DamagedModel"] = "{G}" + model_ids["deformed"]
    where = {"Light": lay["light"], "Flare": lay["flare"], "Particles": [0, 0, 0]}
    for c in bm["Dummies"]["Changed"]:
        v = c["Value"]
        v["Transform"]["Transform"]["Position"] = block_space(where[v["Name"]])
        v["SupportingFracture"] = {"Id": "Fracture_06"} if v["Name"] != "Particles" else None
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

    # as the game's blocks go up: the pieces in raw construction metal (scaffold chrome, no light, glass or cables yet),
    # finished more at each stage, then the whole model
    stages = [
        (0.0, "{G}" + model_ids["fractured"], [change(x, material=stage_mats["2a8225c1"]) for x in painted] +
                                              [change(x, material=stage_mats["4050183d"]) for x in metal] +
                                              [change(x, show=False) for x in late]),
        (0.1, None, [change(x, material=stage_mats["d5d7f641"]) for x in painted]),
        (0.2, None, [change(x, material=stage_mats["9f97552e"]) for x in painted]),
        (0.3, None, [change(x, material=stage_mats["857c023a"]) for x in painted] +
                    [change(x, material=stage_mats["0c3be477"]) for x in metal]),
        (0.5333, None, [change(x, material=stage_mats["f49fee87"]) for x in painted] + [change(x, show=True) for x in late]),
        (0.7667, None, [change(x, material=stage_mats["851d4d6e"]) for x in painted]),
        (1.0, "{G}" + model_ids["base"], []),
    ]
    bm["BuildProgressModels"] = [{"Key": S(f"stage:{r}"), "Value": {"BuildRatioLowerBound": r, "Model": model, "PartChanges": {"_data": ch}}}
                                 for r, model, ch in stages]
    for k in ("DamagedReplacementModels", "FractureReplacementModels"):
        bm.pop(k, None)

    # breaking: losing its base or the light in its housing wrecks it (its walls can go and it still works)
    manip("Teleporter_BreakableBlockDefinition.partialdef")["CriticalFractures"] = {
        "$DeltaEncoded": True, "Removed": [], "Added": [{"Id": x} for x in lay["critical"]]}

    # its light: the small Interior Light's brightness range, start and glow (light_range: a point light, lighting the
    # chamber and, through the window, round the block)
    from rmblock import light_range   # (the turrets' and teleporters' shared reader)
    light_top, light_start, light_glow = light_range(vanilla)
    manip("Teleporter_PointLightDefinition.partialdef")["MaxLightBrightness"] = light_top
    for name in ("Teleporter_Server.partialdef", "Teleporter_Client.partialdef"):
        if not set_all(docs[name][0], "LightBrightness", light_start):
            raise Fail(f"{name}: no starting brightness to set")

    # lit: the light's own swap to its lit, light-coloured emissive, on the teleporter's glowing parts, light_glow bright
    sw = manip("Teleporter_ColoringMaterialSwapperDefinition.partialdef")
    sw["WorkingReplacementModels"]["Added"] = ["{G}" + model_ids[k] for k in MODELS]
    lit = sw["WorkingReplacementsMeshParts"]["ModifiedKeys"][0]["$Value"]
    glowing = ["EmissiveColorable"] + sorted({x for k in ("base", "fractured") for x in lay["parts"][k] if mat_of(x) == "EmissiveColorable"})
    sw["WorkingReplacementsMeshParts"]["ModifiedKeys"] = [{"$Key": x, "$Value": lit} for x in glowing]
    sw["BrightnessMultiplier"] = light_glow

    for dst, (doc, key) in docs.items():
        put(assets / dst, to_json(doc))
        meta(assets / dst, ID[key])

    # cost: the large reactor's. Its recipe mix (critical items, all needed before it works; optional ones finish it) and
    # build time, at the mass that has the game scale that mix as it scales the reactor's
    reactor = read_json(vanilla / "Blocks" / "Reactor" / "Recipe" / "Reactor750_RecipeDefinition.partialdef")["$Value"]["Manipulator"]
    mix = [(e["Value"]["Item"], e["Value"]["Amount"]) for e in reactor["CriticalItems"] + reactor.get("OptionalItems", [])]
    unit = {}
    for item, _ in mix:
        for f in (vanilla / "Components").rglob("*.partialdef"):
            text = read_text(f)
            if f'"Guid": "{item}"' in text and '"MassPerUnit"' in text:
                unit[item] = read_json(f)["$Value"]["Manipulator"]["MassPerUnit"]
                break
        else:
            raise Fail(f"the mass of item {item} wasn't found")
    mix_mass = sum(n * unit[i] for i, n in mix)
    reactor_def = read_json(vanilla / "Templates" / "Blocks" / "BaseDefinitions" / "ReactorsPowerableBlockDefinition.partialdef")["$Value"]["Manipulator"]
    curve = next(read_json(f)["$Value"]["MassCurveModifier"] for f in (vanilla / "Blocks" / "Shared" / "Density").glob("*.def")
                 if read_json(f)["$Value"]["Guid"] == reactor_def["Density"])
    reactor_mass = mass_of(REACTOR_CELLS, curve)
    scale = max(1, round(reactor_mass / mix_mass))
    target = scale * mix_mass   # (the middle of the masses the game scales by that much)

    def items(entries, kind):
        return [{"Key": S(f"recipe:{kind}:{i}"), "Value": {"Item": e["Value"]["Item"], "Amount": e["Value"]["Amount"]}}
                for i, e in enumerate(entries or [])] or None
    recipe = {"$Bundles": {"Game2": "2.0.1.3813", "System.Runtime": "1.0.0.0", "VRage": "2.0.1.3813"},
              "$Type": "Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockRecipeDefinitionObjectBuilder",
              "$Value": {"Guid": ID["Recipe"], "CriticalItems": items(reactor["CriticalItems"], "critical"),
                         "OptionalItems": items(reactor.get("OptionalItems"), "optional"), "BuildTimePerItem": reactor["BuildTimePerItem"]}}
    put(assets / "Teleporter_RecipeDefinition.def", to_json(recipe)); meta(assets / "Teleporter_RecipeDefinition.def", ID["Recipe"])
    n = collision_cells(assets / "Teleporter_collision.gltf")
    k = (target - MIN_BLOCK_MASS) / (math.sqrt(n) * math.log10(n))
    density = {"$Bundles": {"Game2": "2.0.1.1811", "System.Runtime": "1.0.0.0", "VRage": "2.0.1.1811"},
               "$Type": "Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockDensityDefinitionObjectBuilder",
               "$Value": {"Guid": ID["Density"], "MassCurveModifier": round(k, 4)}}
    put(assets / "Teleporter_Density.def", to_json(density)); meta(assets / "Teleporter_Density.def", ID["Density"])

    # build menu: Tools, a Teleporters section of its own, the Teleporter group and kind in it
    ui = {"Game2": "2.3.0.826", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.826"}
    sub = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.SubcategoryDefinitionObjectBuilder",
           "$Value": {"Guid": ID["Subcategory"], "Name": "Teleporters", "Tooltip": "Teleporter blocks", "Order": 0,
                      "Categories": [{"Key": S("subcategory:category"), "Value": TOOLS_CATEGORY}]}}
    group = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockGroupDefinitionObjectBuilder",
             "$Value": {"Guid": ID["Group"], "Name": "Teleporter", "Order": 0,
                        "Subcategories": [{"Key": S("group:subcategory"), "Value": ID["Subcategory"]}], "BlockKinds": []}}
    kind = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockKindDefinitionObjectBuilder",
            "$Value": {"Guid": ID["Kind"], "Name": "Teleporter",
                       "Description": "A 2.5 m light armor block with a window in its top over a light in a cabled housing. "
                                      "Its control panel sets the light's colour and brightness (as bright as a spotlight).",
                       "OrderingPriority": 0, "BlockGroups": [{"Key": S("kind:group"), "Value": ID["Group"]}]}}
    for name, doc, guid in (("TeleportersSubcategoryDefinition.def", sub, ID["Subcategory"]),
                            ("TeleporterBlockGroupDefinition.def", group, ID["Group"]),
                            ("TeleporterBlockKindDefinition.def", kind, ID["Kind"])):
        put(assets / name, to_json(doc)); meta(assets / name, guid)

    for old in assets.glob("TeleportSurge_*"):   # (the bolt that dived in before: gone, the explosion goes off on the player)
        old.unlink()
    blast = write_backlash(vanilla, assets)
    swirl = write_swirl(vanilla, assets)
    print(f"  the triangulation's swirl: {swirl} (the game's ion thruster flame at a person's size, driven by the triangulation)")

    mass = mass_of(n, k)
    names = {"62bca1f8": "ultra-resistant plate", "34ccd0d7": "reactor core", "4fce2b3e": "silver rod", "f40fb282": "radiation shielding"}
    cost = ", ".join(f"{amt * scale} {names.get(i[:8], i)}" for i, amt in mix)
    print(f"Teleporter written: {assets} (block {ID['Powerable']}): {n} cells -> density {k:.3f}, {mass:.0f} kg, "
          f"{0.8 * mass:.0f} health (the light's fragility); costs the large reactor's {cost} (its mix of {mix_mass:.0f} kg "
          f"x {scale}: the game's scale for any mass from {(scale - 0.5) * mix_mass:.0f} to {(scale + 0.5) * mix_mass:.0f} kg; "
          f"the reactor, {REACTOR_CELLS} cells, about {reactor_mass:.0f} kg)")
    print(f"  the failed teleport's explosion: {blast} (the game's meteor explosion in blue, {BACKLASH_RADIUS} m)")
    print(f"  its light: brightness up to {light_top} (the small Interior Light's), starting at {light_start}; its glow {light_glow} x that")


def found(o, key):
    """The first value under the key anywhere in a JSON document (None if none)."""
    if isinstance(o, dict):
        if key in o:
            return o[key]
        o = list(o.values())
    if isinstance(o, list):
        for x in o:
            v = found(x, key)
            if v is not None:
                return v
    return None


def set_all(o, key, value) -> int:
    """Sets every value under the key anywhere in a JSON document; returns how many."""
    n = 0
    if isinstance(o, dict):
        for k in o:
            if k == key:
                o[k] = value
                n += 1
            else:
                n += set_all(o[k], key, value)
    elif isinstance(o, list):
        for x in o:
            n += set_all(x, key, value)
    return n


def tint_textured(doc, hue):
    """An additive emitter whose colour is its texture's own (its colour keyframes white or grey: the meteor explosion's
    fire, an orange fire atlas) takes the texture as brightness only (TextureIsMonochromatic) and the hue from its
    keyframes, a bright tint at each one's own brightness. Others are left as they are."""
    p = doc.get("$Value", {}).get("AnimationParameters")
    if not (isinstance(p, dict) and p.get("TextureIsAdditive") and p.get("TextureIsMonochromatic") is False):
        return
    p["TextureIsMonochromatic"] = True

    def walk(o, colour=False):
        if isinstance(o, dict):
            if colour and all(isinstance(o.get(k), (int, float)) for k in "XYZ"):
                v = max(o["X"], o["Y"], o["Z"])
                o["X"], o["Y"], o["Z"] = (round(c, 6) for c in colorsys.hsv_to_rgb(hue, 0.75, v))
                return
            for k, x in o.items():
                walk(x, colour or k == "Color")
        elif isinstance(o, list):
            for x in o:
                walk(x, colour)
    walk(doc["$Value"].get("TimeLines", {}))


def write_backlash(vanilla: Path, assets: Path) -> str:
    """The failed teleport's explosion: the game's meteor explosion, its fire neon blue, BACKLASH_RADIUS m across. Copies, ids swapped,
    of the meteor explosion's particle effect, its emitters and its light (recoloured), and of the audio-visual effect that
    plays it with its sound; a material and material group of its own; the game's explosion effects table told to play the
    blue effect for that group on every surface it plays the meteor's on; and the explosion. Returns the explosion's id."""
    particles = vanilla / "System" / "Particles"
    effects = vanilla / "System" / "Configurations" / "Effects"
    explosions = vanilla / "System" / "Explosions"

    def put_def(name, doc, guid):
        put(assets / name, to_json(doc))
        meta(assets / name, guid)

    def find(folder, guid):
        for f in folder.rglob("*.def"):
            if f'"Guid": "{guid}"' in read_text(f):
                return f
        raise Fail(f"definition {guid} not found under {folder}")

    av = read_json(find(effects / "AudioVisualEffects", METEOR_EFFECT))
    effect_file = find(particles, av["$Value"]["ParticleEffectDefinition"])
    effect = read_json(effect_file)["$Value"]
    parts = {e["Value"]["Definition"] for e in effect.get("ParticleEmitters", [])} | {e["Value"] for e in effect.get("ParticleLight") or []}
    found = {}
    for f in particles.rglob("*.def"):
        text = read_text(f)
        for g in parts - set(found):
            if f'"Guid": "{g}"' in text:
                found[g] = f
    if len(found) != len(parts):
        raise Fail(f"the meteor explosion's emitters and lights weren't all found ({len(found)} of {len(parts)})")
    files = [effect_file] + sorted(found.values())
    docs = [(f, read_json(f)) for f in files]
    mapping = {d["$Value"]["Guid"]: S("backlash-look:" + d["$Value"]["Guid"]) for _, d in docs}
    for f, d in docs:
        new = json.loads(swap(json.dumps(d), mapping))
        neon(new, BACKLASH_HUE)       # (its coloured fire blue; its white, grey and black as they are)
        tint_textured(new, BACKLASH_HUE)   # (and the fire whose colour is its texture's own)
        put_def("TeleportBacklash_" + f.name, new, new["$Value"]["Guid"])
    # what the game plays for it (the meteor explosion's sound, the blue particles), and the material and group it goes by
    av["$Value"].update({"Guid": S("backlash:Effect"), "ParticleEffectDefinition": mapping[effect["Guid"]]})
    put_def("TeleportBacklash_AudioVisualEffectDefinition.def", av, S("backlash:Effect"))
    material = read_json(explosions / "MeteorProjectileMaterial.def")
    if material["$Value"]["Guid"] != METEOR_MATERIAL:
        raise Fail("the meteor explosion's material isn't where it was (System/Explosions/MeteorProjectileMaterial.def)")
    material["$Value"]["Guid"] = S("backlash:Material")
    put_def("TeleportBacklash_PhysicsMaterial.def", material, S("backlash:Material"))
    group = read_json(effects / "MaterialGroups" / "MeteorMaterialGroup.def")
    group["$Value"].update({"Guid": S("backlash:Group"), "Name": "TeleportBacklashMaterialGroup",
                            "PhysicsMaterials": [{"Key": S("backlash:group:material"), "Value": S("backlash:Material")}]})
    put_def("TeleportBacklash_MaterialGroup.def", group, S("backlash:Group"))
    table = read_json(effects / "ExplosionEffectsConfiguration.def")
    pairs = [(dict(e["$Key"], MaterialA=S("backlash:Group")), S("backlash:Effect"))
             for e in table["$Value"]["MaterialEffectList"] if e["$Key"]["MaterialA"] == METEOR_GROUP]
    if not pairs:
        raise Fail("the game's explosion effects table has no meteor entries")
    # the explosion set off on the player is told its own material as what it hit (ExplosionsServerSessionComponent: the
    # explosion's material and the material hit make the pair the client looks up; without this pair, the client played
    # its fallback, a plain explosion)
    pairs.append(({"MaterialA": S("backlash:Group"), "MaterialB": S("backlash:Group")}, S("backlash:Effect")))
    put_def("TeleportBacklash_ExplosionEffects_Override.partialdef",
            override(table["$Value"]["Guid"], type_of(table), {"MaterialEffectList": added(pairs)}), S("override:explosion-effects"))
    # the explosion: the meteor's (its damage), smaller, going by its own material
    blast = read_json(explosions / "MetorExplosion.def")
    if blast["$Value"]["Guid"] != METEOR_BLAST:
        raise Fail("the game's meteor explosion isn't where it was (System/Explosions/MetorExplosion.def)")
    blast["$Value"].update({"Guid": S("backlash:Explosion"), "ExplosionRadius": BACKLASH_RADIUS, "CollisionMaterial": S("backlash:Material")})
    put_def("TeleportBacklash_ExplosionDefinition.def", blast, S("backlash:Explosion"))
    return S("backlash:Explosion")


# ---- the triangulation's swirl (Game/Teleporter.cs: TeleportSwirl orbits SWIRL_JETS of it round the player, the
# triangulation's progress its parameter, 0 to 1)
ION = ("System", "Particles", "Blocks", "Thrusters", "IonThruster")   # the game's ion thruster flame
SWIRL_JETS = 4   # (how many the plugin orbits; written here for the record: Teleporter.cs's Jets)
# Each jet: the ion flame's two glowing emitters at a person's size, pointing back along its orbit, so what it leaves
# behind (its particles stay where they're born) is a glowing trail round the player. Parameter-driven as the ion flame
# is: its parameter is the triangulation's progress, so the jets thicken, brighten and stream faster as it goes on
# (as a thruster's flame does with its thrust). (param, value) for the emitter's numbers; (param, [(life, value)]) for
# those over each particle's life. Sizes are radii in metres (the effect's scale 1).
SWIRL_EMITTERS = {
    # the core: small bright dots (the ion flame's dense stream, ThrusterFlame_B)
    "SwirlCore": dict(template="ParticleEmitter_Placeholder_ThrusterFlame_B.def",
                      pps=[(0, 70), (1, 220)], life=[(0, 0.45), (1, 0.7)], cone=25,
                      speed=[(0, 0.15), (1, 0.6)], speed_var=0.1,
                      color=[(0, [(0, (0.15, 0.55, 1, 0.9)), (0.3, (0.05, 0.45, 1, 0.6)), (1, (0, 0.35, 1, 0))]),
                             (1, [(0, (0.5, 0.8, 1, 1)), (0.3, (0.1, 0.55, 1, 0.75)), (1, (0, 0.4, 1, 0))])],
                      emissivity=[(0, [(0, 4), (1, 1)]), (1, [(0, 12), (1, 3)])],
                      radius=[(0, [(0, 0.06), (0.5, 0.045), (1, 0.02)]), (1, [(0, 0.09), (0.5, 0.06), (1, 0.025)])]),
    # its glow: soft and wide (the ion flame's glow, ThrusterFlame_A), growing as it fades
    "SwirlGlow": dict(template="ParticleEmitter_Placeholder_ThrusterFlame_A.def",
                      pps=[(0, 25), (1, 60)], life=[(0, 0.5), (1, 0.8)], cone=40,
                      speed=[(0, 0.05), (1, 0.25)], speed_var=0.05,
                      color=[(0, [(0, (0.1, 0.45, 1, 0)), (0.2, (0.05, 0.4, 1, 0.35)), (1, (0, 0.35, 1, 0))]),
                             (1, [(0, (0.2, 0.6, 1, 0)), (0.2, (0.1, 0.5, 1, 0.5)), (1, (0, 0.45, 1, 0))])],
                      emissivity=[(0, [(0, 3), (1, 1)]), (1, [(0, 6), (1, 2)])],
                      radius=[(0, [(0, 0.18), (1, 0.3)]), (1, [(0, 0.25), (1, 0.4)])]),
}
SWIRL_LIGHT = dict(range=[(0, 1.2), (1, 2.0)], intensity=[(0, 1.0), (1, 8.0)])   # (each jet's flickering blue light)


def write_swirl(vanilla: Path, assets: Path) -> str:
    """The triangulation's swirl: one jet of the game's ion thruster flame (its emitters and its flickering light copied,
    ids swapped, at a person's size, its light without the flare), parameter-driven as the ion flame is. Returns the
    effect's id (Teleporter.cs: TeleportSwirl)."""
    ion = vanilla.joinpath(*ION)
    flame = read_json(ion / "Thruster_ParticleEffectFlame.def")
    if not flame["$Value"].get("IsParameterDriven"):
        raise Fail("the game's ion thruster flame isn't parameter-driven any more: look at write_swirl")

    def put_def(name, doc, guid):
        put(assets / name, to_json(doc))
        meta(assets / name, guid)

    def vec(*c):
        return dict(zip("XYZW", c))

    def frames(prefix, points, inner=None):
        """A timeline: points [(key, value)], or, with inner, [(key, [(life, value)])]."""
        out = []
        for i, (k, v) in enumerate(points):
            if inner:
                v = {"KeyFrames": {"_data": [{"Key": S(f"{prefix}:{i}:{j}"), "Value": {"Value": inner(x), "Key": at}}
                                             for j, (at, x) in enumerate(v)]}}
            out.append({"Key": S(f"{prefix}:{i}"), "Value": {"Value": v, "Key": k}})
        return {"KeyFrames": {"_data": out}}

    emitters = []
    for name, e in SWIRL_EMITTERS.items():
        doc = read_json(ion / e["template"])
        v = doc["$Value"]
        if not v.get("EmissionParameters", {}).get("IsParameterDriven"):
            raise Fail(f"the game's ion flame emitter {e['template']} isn't parameter-driven any more")
        v["Guid"] = S(f"swirl:{name}")
        tl = v["TimeLines"]
        p = f"swirl:{name}"
        same = lambda x: x   # noqa: E731
        tl["ParticlesPerSecond"] = frames(p + ":pps", e["pps"])
        tl["ParticleLifeSpan"] = frames(p + ":life", e["life"])
        tl["EmitterSize"] = frames(p + ":size", [(0, vec(0, 0, 0))])
        tl["ConeAngle"] = frames(p + ":cone", [(0, e["cone"])])
        tl["LinearVelocity"] = frames(p + ":speed", e["speed"])
        tl["LinearVelocityVariance"] = frames(p + ":speedvar", [(0, e["speed_var"])])
        tl["Offset"] = frames(p + ":offset", [(0, vec(0, 0, 0))])
        tl["Color"] = frames(p + ":color", e["color"], inner=lambda c: vec(*c))
        tl["Emissivity"] = frames(p + ":emissivity", e["emissivity"], inner=same)
        tl["ParticleSize"] = frames(p + ":radius", e["radius"], inner=same)
        tl["ParticleThickness"] = frames(p + ":thickness", [(0, [(0, 1), (1, 1)])], inner=same)
        # not lit by the scene (it glows), not anisotropic (round dots); not AlwaysVisibleInFirstPersonView either: in first
        # person that squashes the particles' depth to just in front of the camera (a hand tool's own effects), so the swirl
        # drew over whatever stood between it and the player; its particles don't take the jet's speed along (they stay
        # where they're born: the trail)
        v["EmitterFlags"] = {k: False for k in v["EmitterFlags"]}
        v["EmissionParameters"].update({"ParticleLifeSpanVariance": 0.1, "Direction": vec(0, 0, 1)})
        v["SimulationParameters"]["EmitterMotionInheritance"] = 0
        v["RenderingParameters"].update({"SoftParticleDistanceScale": 0.5, "CameraBias": 0, "StreakMultiplier": 0})
        put_def(f"TeleportSwirl_{name}.def", doc, v["Guid"])
        emitters.append(v["Guid"])

    light = read_json(ion / "ParticleLightDefinition.def")
    lv = light["$Value"]
    lv["Guid"] = S("swirl:Light")
    lv["TimeLines"]["Position"] = frames("swirl:light:position", [(0, vec(0, 0, 0))])
    lv["TimeLines"]["Range"] = frames("swirl:light:range", SWIRL_LIGHT["range"])
    lv["TimeLines"]["Intensity"] = frames("swirl:light:intensity", SWIRL_LIGHT["intensity"])
    lv["FlareDefinition"] = None   # (no lens flare: it's next to the player's eyes)
    put_def("TeleportSwirl_Light.def", light, lv["Guid"])

    fv = flame["$Value"]
    fv.update({"Guid": S("swirl:Effect"), "IsLooping": True, "IsParameterDriven": True, "EffectMaxDistance": 100,
               "ParticleLight": [{"Key": S("swirl:effect:light"), "Value": lv["Guid"]}]})
    params = dict(fv["ParticleEmitters"][0]["Value"]["Parameters"])
    fv["ParticleEmitters"] = [{"Key": S(f"swirl:effect:{i}"), "Value": {"Definition": g, "Parameters": dict(params, GlobalScaleFactor=1)}}
                              for i, g in enumerate(emitters)]
    put_def("TeleportSwirl_Effect.def", flame, fv["Guid"])
    return fv["Guid"]


if __name__ == "__main__":
    run_main(main)
