#!/usr/bin/env python3
"""Writes the Energy Blades' Mod SDK content (sdkmod/GridRobotics/Assets/EnergyBlade and EnergyBladeSmall) next to their
forged models.


Each block is one of the game's Spotlights copied with its own ids (the large one the 2.5 m Blocks/Lights/SpotLight/250, the
small one the 0.5 m .../50): switched on and off as a light is (its light dark: it only colours the emitter's
glowing parts), drawing POWER while on; its own model (tools/energyblade/forge_energy_blade.py), icon, cost and name. Both
sizes are one block in Weapons > Static (one block kind, as the game's sizes of a block are). The blade is EnergyBlade_Fx
(both use it): one jet of ion-blue energy, which the plugin (Game/EnergyBlade.cs) draws from the
emitter's mouth while the block works, and cuts along.

Usage:  blender --background --factory-startup --python tools/energyblade/forge_energy_blade.py -- sdkmod/GridRobotics/Assets/EnergyBlade
        blender --background --factory-startup --python tools/energyblade/forge_energy_blade.py -- sdkmod/GridRobotics/Assets/EnergyBladeSmall --small
        python tools/energyblade/make_energy_blade.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
"""
import argparse
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_json, read_text, run_main, stable_id, swap, to_json  # noqa: E402
from rmblock import block_space, vec  # noqa: E402

NAME = "Energy Blade"
STATIC_SUBCATEGORY = "930ce8dc-efb9-478a-bcc5-25359d9cb6f6"   # build menu: Weapons, Static
LIGHT_COLOUR = {"X": 0.12, "Y": 0.42, "Z": 1.0, "W": 1}   # its light: the blade's blue (linear)
PLUGIN = ROOT / "src" / "GridRobotics" / "Game" / "EnergyBlade.cs"
FX = lambda name: stable_id("energy-blade:fx:" + name)   # noqa: E731  (the blade's effect: both sizes')

BLADES = {
    # the 5 m one (its ids as they were: saves keep it)
    "large": dict(
        stem="EnergyBlade", ns="energy-blade:", spot="Blocks/Lights/SpotLight/250", game="Spotlight250", layout="layout.json",
        recipe="68540399-5720-4e64-a62a-7b6803812667",   # (the 5 m Rocket Launcher's cost)
        power=2000, blade=10.0, light_dummy=(0.6, 0.6, 0.1), cone=(0.75, 0.3),
        V=dict(Binding="f91d290a-58fd-4a43-86c3-6d396d3ece4f", ServerPrefab="b0f3d403-87d4-4202-9c2a-a47539f7fd02",
               ServerComp="226c09aa-6297-4a98-b15b-e855c43907b5", ClientPrefab="40441de8-6946-4ef4-b212-b4f13c086ebe",
               ClientComp="4b841b79-02f2-471c-a5ad-547102c59758", BlockModel="ed630a56-a885-4ed2-a3b9-fb4ab343f4a5",
               Breakable="f50e8cfe-6fb7-42e5-94cf-6890399205ae", Powerable="1b1d9538-8eed-4ab4-83d1-25a45df75e0c",
               Light="3aa6e6e4-d2e1-4f76-813d-47faec3dce73", Render="0a437e6c-8801-4778-9d43-4ec37212159c",
               Swapper="8277fd88-5239-4029-a188-528d63961ea3", Effects="2b246133-8751-4455-8418-3ff316a86931"),
        models={"base": "721c29ee-829b-4df6-88bc-93e02fbcf6fc", "fractured": "fa367c6d-5838-4b73-b348-94121c2500d8",
                "deformed": "9829a918-7876-4081-8cec-bae257e58833"},
        icon="d7dcb843-5034-438e-bc00-2a87ece07cf6"),
    # the small one (the small fixed guns' body, a blade as long as the small Plasma Railgun's barrel)
    "small": dict(
        stem="EnergyBladeSmall", ns="energy-blade-small:", spot="Blocks/Lights/SpotLight/50", game="Spotlight50", layout="layout_small.json",
        recipe="1baa5bea-f34e-4fd1-bd9a-f497b14c72a1",   # (the Gatling Cannon's cost)
        power=500, blade=2.2, light_dummy=(0.2, 0.2, 0.05), cone=(0.75, 0.1),
        V=dict(Binding="0e103134-1fd8-4978-9eb3-7f7c6c508605", ServerPrefab="320d7ec4-1e5b-422f-a9a9-0b727de62b96",
               ServerComp="73255441-d1d8-44b1-b530-7c5ade7e89c1", ClientPrefab="c169f289-e6f7-488c-bfeb-4a7f09bf167c",
               ClientComp="ecb0c5a4-c64a-421d-9384-6c257ab2f2dd", BlockModel="6ff126b6-cd44-474a-a47c-d52e4d5e2013",
               Breakable="596dbb42-fbb2-49a1-a487-baab1e8be9d9", Powerable="a6166959-62e9-4862-9086-8ff53798ff34",
               Light="8aa20800-66c2-429b-863e-bd0c8aee639c", Render="5ab3497e-2a2d-462b-b046-355a58c49fc6",
               Swapper="2337882c-280d-41fe-83c0-6a3018116651", Effects="6cb0f079-cab2-408e-a524-e569cbe34aaf"),
        models={"base": "46091c84-ef85-4ead-b70e-559318ebcdb1", "fractured": "5e81771e-0d97-420d-ba62-1db21cbf0f4f",
                "deformed": "5a0c6785-1707-483e-bf97-780fddbf0c00"},
        icon="bf7ed0cc-6e7f-4d8e-82f5-449349e1f275"),
}
SUFFIXES = {"Binding": "", "ServerPrefab": "_Server", "ServerComp": "_ServerComposition", "ClientPrefab": "_Client",
            "ClientComp": "_ClientComposition", "BlockModel": "_BlockModelDefinition", "Breakable": "_BreakableBlockDefinition",
            "Powerable": "_SpotLightPowerableBlockDefinition", "Light": "_SpotLightDefinition", "Render": "_SpotLightRenderDefinition",
            "Swapper": "_ColoringMaterialSwapperDefinition", "Effects": "_BlockEffectsComponentDefinition"}
OURS = dict(SUFFIXES, Powerable="_PowerableBlockDefinition")
STEM_MODELS = {"base": "", "fractured": "_Fractured", "deformed": "_Deformed"}
# the game's models whose materials ours use (slot names -> material ids; the first that has a name gives it)
MATERIAL_SOURCES = ["Blocks/Lights/SpotLight/250/Models/Final/NonFractured/SpotLightLarge.model",
                    "Blocks/GravityGenerator/GravityGenerator/500/Models/Base/Fractured/LargeGravityGenerator_Fractured.model",
                    "Blocks/Welder/350/Models/NonFractured/Welder350.model",   # (the 5 m stand: the welder's body)
                    "Blocks/GatlingCannon/GatlingCannon/200/Models/NonFractured/GatlingCannon.model",   # (the small body)
                    "Blocks/RocketTurret/250/Models/NonFractured/Base/RocketTurret250_Base.model",   # (its decals)
                    "Blocks/GatlingTurret/600/Models/NonFractured/Base/GatlingTurret600_Base.model"]
PAINTED = ("PaintedMetalColorable", "PaintedMetalDarker")
METAL = ("Chrome", "BrushedMetal")
UNLOCKED = {"VRage:Keen.VRage.ContentPipeline.Models.ModelAssetSettings": {
    "UnlockLOD0TriangleLimits": True, "UnlockAllLODTriangleLimits": True, "UnlockHigherLODMaterialLimits": False,
    "UnlockMaterialLimits": True, "UnlockMeshPartLimits": False, "UnlockColliderLimits": False,
    "UnlockFracturesLimits": False, "UnlockLODCountLimits": True}}   # (the 5 m one's far levels: Future Tech's 5 m guns' way)

# ---- the blade: ONE jet of ion-blue energy (before it was a line of small quads, which read as a row of beads). One
# emitter at the mouth, its particles still and in its own space, each an axis billboard from the mouth along the effect's
# -Z (the blade's way) as long as the plugin's aspect ratio says (radius 0.5: the aspect is the length in m at scale 1),
# drawn with the jet's own picture (EnergyBlade_Jet.png: full from the mouth, a bright middle across, a point at the tip). A
# few at a time, overlapping, each fading in and out: one steady jet with a slight shimmer. The game's ion thruster flame is
# soft round dots (Dot_D, Dot_F) streaming out; this is its colour and brightness in one piece.
ION = ("System", "Particles", "Blocks", "Thrusters", "IonThruster")
TEXTURE_TEMPLATE = ("System", "Particles", "Textures", "Monochrome", "Dot_C_Variant_A.comptex")
JET_PNG = "EnergyBlade_Jet.png"
JET_FULL = 0.88              # of the picture's length: full strength this far, its point after (EnergyBlade.cs JetFull)
JET = dict(pps=36, life=0.12, life_var=0.04, width=[(0, 0.56), (0.5, 0.64), (1, 0.56)],
           colour=(1.0, 1.0, 1.0), alpha=[(0, 0), (0.25, 1), (0.75, 1), (1, 0)], emissivity=[(0, 7), (1, 7)])   # (white: tinted by its block's light colour, EnergyBlade.cs)
BLADE_LIGHT = dict(colour=(0.25, 0.6, 1.0), range=[(0, 0.5), (1, 3.0)], intensity=[(0, 0.0), (1, 12.0)])


def manip(doc):
    v = doc["$Value"]
    return v["Manipulator"] if "Manipulator" in v else v


def jet_png(w=64, h=512) -> bytes:
    """The jet's picture, grey (monochrome: its brightness): across (u) a soft glow round a bright core; along (v, 0 at the
    mouth) full from the mouth, narrowing to a point past JET_FULL."""
    import math, struct, zlib
    rows = []
    for y in range(h):
        v = (y + 0.5) / h
        ramp = min(1.0, v / 0.02)
        t = max(0.0, (v - JET_FULL) / (1 - JET_FULL))
        width = 1.0 - 0.85 * t ** 1.2
        fade = 1.0 - t * t * (3 - 2 * t)
        row = bytearray([0])
        for x in range(w):
            u = ((x + 0.5) / w - 0.5) / (0.5 * width)
            glow = math.exp(-3.0 * (u / 0.62) ** 2)
            core = math.exp(-3.0 * (u / 0.2) ** 2)
            g = int(round(255 * max(0.0, min(1.0, (0.55 * glow + 0.6 * core) * ramp * fade))))
            row += bytes((g, g, g, g))
        rows.append(bytes(row))
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(b"".join(rows), 9)) + chunk(b"IEND", b""))


def write_blade(vanilla: Path, put_doc, put_file):
    """The blade's effect: one emitter (the jet), its picture, its light at the blade's middle."""
    F = FX
    ion = vanilla.joinpath(*ION)
    if not (ion / "Thruster_ParticleEffectFlame.def").exists():
        raise Fail(f"the ion thruster flame isn't at {ion}")
    flame = read_json(ion / "Thruster_ParticleEffectFlame.def")

    def v4(*c):
        return dict(zip("XYZW", c))

    n = 0

    def frame(prefix, at, value):
        nonlocal n
        n += 1
        return {"Key": F(f"{prefix}:{n}"), "Value": {"Value": value, "Key": at}}

    def one(tl, p, t, value):
        tl[t] = {"KeyFrames": {"_data": [frame(p, 0, value)]}}

    def life(tl, p, t, points):
        tl[t] = {"KeyFrames": {"_data": [frame(p, 0, {"KeyFrames": {"_data": [frame(p, at, x) for at, x in points]}})]}}

    # its picture
    png_id = stable_id("energy-blade:file:" + JET_PNG)
    put_file(JET_PNG, jet_png(), png_id)
    tex = read_json(vanilla.joinpath(*TEXTURE_TEMPLATE))
    sources = tex["$Value"]["PresetModel"]["TextureSourceModels"]
    if not sources or not str(sources[0].get("Texture", "")).startswith("{G}"):
        raise Fail("the game's soft dot texture isn't as it was (its comptex)")
    sources[0]["Texture"] = "{G}" + png_id
    put_doc("EnergyBlade_Jet.comptex", tex, F("JetTexture"))

    # the jet (the ion flame's own emitter, every field there, set as one still axis billboard)
    doc = read_json(ion / "ParticleEmitter_Placeholder_ThrusterFlame_A.def")
    v = doc["$Value"]
    v["Guid"] = F("Jet")
    tl, p, e = v["TimeLines"], "jet", JET
    if not {"ParticlesPerSecond", "ParticleLifeSpan", "EmitterSize", "Color", "Emissivity", "ParticleSize", "ParticleThickness"} <= set(tl):
        raise Fail("the ion flame's emitter isn't as it was")
    one(tl, p, "ParticlesPerSecond", e["pps"])
    one(tl, p, "ParticleLifeSpan", e["life"])
    one(tl, p, "EmitterSize", v4(0, 0, 0))
    one(tl, p, "EmitterShellThickness", 1)
    one(tl, p, "ConeAngle", 0)
    one(tl, p, "ConeInnerAngle", 0)
    one(tl, p, "LinearVelocity", 0)
    one(tl, p, "LinearVelocityVariance", 0)
    one(tl, p, "Offset", v4(0, 0, 0))
    life(tl, p, "AccelerationFactor", [(0, 0), (1, 0)])
    if "ScatteringIntensity" in tl:
        life(tl, p, "ScatteringIntensity", [(0, 0), (1, 0)])
    life(tl, p, "Color", [(at, v4(*e["colour"], a)) for at, a in e["alpha"]])
    life(tl, p, "Emissivity", e["emissivity"])
    life(tl, p, "ParticleSize", [(0, 0.5), (1, 0.5)])
    life(tl, p, "ParticleThickness", e["width"])
    v["EmitterFlags"] = {k: k in ("EnableAxisOrientedBillboard", "EnableLocalSpaceSimulation") for k in v["EmitterFlags"]}
    v["EmissionParameters"].update({"IsParameterDriven": False, "ParticleBurst": 0, "ParticleLifeSpanVariance": e["life_var"],
                                    "Direction": v4(0, 0, -1), "AngularVelocity": 0, "AngularVelocityVariance": 0,
                                    "RotationAngle": v4(0, 0, 0), "RotationAngleVariance": v4(0, 0, 0)})
    v["SimulationParameters"].update({"Bounciness": 0, "AngularVelocityCollisionMultiplier": 0, "CollisionCountToKill": 0,
                                      "EmitterMotionInheritance": 1})
    # (soft where it meets a surface, a little; what of it is within a quarter metre of the camera fades)
    v["RenderingParameters"].update({"SoftParticleDistanceScale": 0.15, "StreakMultiplier": 0, "CameraBias": 0, "CameraSoftRadius": 0.25,
                                     "ParticleSizeVariance": 0, "DistanceScalingFactor": 0, "MaxDistanceScale": 1})
    anim = v["AnimationParameters"]
    anim.update({"NumFramesInAtlas": {"X": 1, "Y": 1}, "FirstFrameIndex": 0, "NumFramesInAnimation": 1,
                 "AtlasTexture": "{G}" + F("JetTexture"), "TextureIsMonochromatic": True, "TextureIsAdditive": True})
    put_doc("EnergyBlade_Fx_Jet.def", doc, v["Guid"])

    # its light, faint (a glow round the blade, not a lamp)
    light = read_json(ion / "ParticleLightDefinition.def")
    lv = light["$Value"]
    lv["Guid"] = F("Light")
    lv["TimeLines"]["Position"] = {"KeyFrames": {"_data": [frame("light:position", 0, v4(0, 0, 0))]}}
    lv["TimeLines"]["Color"] = {"KeyFrames": {"_data": [frame("light:color", 0, v4(*BLADE_LIGHT["colour"], 1))]}}
    lv["TimeLines"]["Range"] = {"KeyFrames": {"_data": [frame("light:range", at, x) for at, x in BLADE_LIGHT["range"]]}}
    lv["TimeLines"]["Intensity"] = {"KeyFrames": {"_data": [frame("light:intensity", at, x) for at, x in BLADE_LIGHT["intensity"]]}}
    lv["FlareDefinition"] = None
    put_doc("EnergyBlade_Fx_Light.def", light, lv["Guid"])
    fv = flame["$Value"]
    # (not parameter-driven: the effect and its emitter must agree, or the game's load check stops every world loading)
    fv.update({"Guid": F("Effect"), "IsLooping": True, "IsParameterDriven": False, "EffectMaxDistance": 600,
               "ParticleLight": [{"Key": F("effect:light"), "Value": lv["Guid"]}]})
    params = dict(fv["ParticleEmitters"][0]["Value"]["Parameters"])
    fv["ParticleEmitters"] = [{"Key": F("effect:jet"), "Value": {"Definition": v["Guid"], "Parameters": dict(params, GlobalScaleFactor=1)}}]
    sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "assembly"))
    from make_assembly_fx import validate_effect   # noqa: E402  (the game's own load checks)
    validate_effect(fv, [lv], {v["Guid"]: v})
    put_doc("EnergyBlade_Fx.def", flame, fv["Guid"])
    return fv["Guid"]


def make(sdk: Path, size: str, plugin: str, slots: dict, model_head: dict, kind_id: str):
    """One size's block: its models, the spotlight's definitions with its ids and models, its build stages, its light;
    the large one also the blade's effect and the build menu's group and kind."""
    b = BLADES[size]
    S = lambda name: stable_id(b["ns"] + name)   # noqa: E731
    stem, V = b["stem"], b["V"]
    vanilla = sdk / "GameData" / "Vanilla" / "Assets"
    spot = vanilla / b["spot"]
    copies = [(b["game"] + SUFFIXES[k] + ".partialdef", stem + OURS[k] + ".partialdef", k) for k in V]
    if not (spot / copies[0][0]).exists():
        raise Fail(f"Mod SDK game data not found under {sdk}")
    assets = ROOT / "sdkmod" / "GridRobotics" / "Assets" / stem
    layout_file = ROOT / "tools" / "energyblade" / b["layout"]
    forge = (f"blender --background --factory-startup --python tools/energyblade/forge_energy_blade.py -- {assets}"
             + (" --small" if size == "small" else ""))
    if not (assets / f"{stem}.fbx").exists() or not layout_file.exists():
        raise Fail(f"forge it first: {forge}")
    lay = read_json(layout_file)
    if lay.get("stem") != stem:
        raise Fail(f"{layout_file.name} isn't the {stem}'s (an older forge): {forge}")
    for src, _, key in copies:
        if V[key] not in read_text(spot / src):
            raise Fail(f"{src}: the game's {b['game']} changed (its {key} id isn't {V[key]}); look at it again")
    ID = {k: S(k) for k in V}
    ID.update(Folder=S("Folder"), Icon=S("Icon"))
    if f'new("{ID["Powerable"]}")' not in plugin:
        raise Fail(f"{PLUGIN.name} doesn't know the {stem}'s block id {ID['Powerable']}")
    written = set()

    def put_doc(name, doc, guid):
        put(assets / name, to_json(doc))
        meta(assets / name, guid)
        written.update((name, name + ".meta"))

    meta(assets, ID["Folder"])

    def put_file(name, data, guid):
        f = assets / name
        if not f.exists() or f.read_bytes() != data:
            f.write_bytes(data)
        meta(f, guid)
        written.update((name, name + ".meta"))

    # ---- the models: the forged files' metas; each slot its game material of the same name
    files = {}
    for f in sorted(assets.iterdir()):
        if f.suffix.lower() in (".fbx", ".gltf", ".png") and f.name != JET_PNG:
            files[f.name] = ID["Icon"] if f.name == f"{stem}_200.png" else S("file:" + f.name)
            meta(f, files[f.name])
            written.update((f.name, f.name + ".meta"))
    if f"{stem}_200.png" not in files:
        raise Fail(f"{stem}_200.png missing: {forge}")
    zero = vec(0, 0, 0)
    model_ids = {}
    for kind, suffix in STEM_MODELS.items():
        mstem = stem + suffix
        used = lay["materials"][kind]
        names = sorted({n for lod in used.values() for n in lod})
        if set(names) - set(slots):
            raise Fail(f"no game material for the {kind} model's slots {sorted(set(names) - set(slots))}")
        levels = []
        for lod in range(len(used)):
            fbx = mstem + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"
            if fbx not in files:
                raise Fail(f"{fbx} missing: {forge}")
            if not used[str(lod)]:
                raise Fail(f"{fbx}: an empty level")
            levels.append({"AssetReference": "{G}" + files[fbx], "UsedMaterials": used[str(lod)],
                           "Transformations": {"Translation": vec(0.125, 0.125, 0.125) if lod == 0 else zero, "Rotation": zero, "Scale": 1}})
        model = {"$Bundles": model_head["$Bundles"], "$Type": model_head["$Type"],
                 "$Value": {"MaterialAssignments": [{"MaterialName": n, "MaterialReference": slots[n]} for n in names],
                            "MaterialStateOverrides": [], "GeometryAssets": levels, "SnapToGrid": False, "SuggestedModelSize": None,
                            "CollisionShapesAsset": {"AssetReference": "{G}" + files[f"{mstem}_collision.gltf"], "GroupsByFracture": [],
                                                     "GeneratePreciseCollider": True}}}
        f = assets / f"{mstem}.model"
        if not f.exists() or read_json(f) != model:
            put(f, to_json(model))
        model_ids[kind] = S(f"{mstem}.model")
        meta(f, model_ids[kind], UNLOCKED if kind in lay.get("unlocked", ()) else None)
        written.update((f.name, f.name + ".meta"))

    # ---- the spotlight's definitions, ids swapped (its models and icon ours)
    mapping = {V[k]: ID[k] for k in V} | {b["models"][k]: model_ids[k] for k in STEM_MODELS} | {b["icon"]: ID["Icon"]}
    docs = {dst: (json.loads(swap(read_text(spot / src), mapping)), key) for src, dst, key in copies}
    m = {key: manip(doc) for doc, key in docs.values()}

    p = m["Powerable"]
    p["UIData"] = {"Name": NAME, "Icon": "{G}" + ID["Icon"]}
    p["BlockKind"] = kind_id
    p["Recipe"] = b["recipe"]
    p["ConsumedResource"] = {"Amount": b["power"]}

    # its dummies: the light and its flare at the lens (shining along the blade), the effects' middle
    bm = m["BlockModel"]
    game = {c["Value"]["Name"]: c["Value"] for c in bm["Dummies"]["Changed"]}
    if not {"Light", "Flare", "Particles"} <= set(game):
        raise Fail(f"the {b['game']}'s dummies aren't as they were")

    def dummy(name, pos, scale):
        d = json.loads(json.dumps(game[name]))
        d["Transform"]["Transform"]["Position"] = block_space(pos)
        d["Scale"] = vec(*scale)
        d["SupportingFracture"] = None
        return d
    dummies = [dummy("Light", lay["light"], b["light_dummy"]), dummy("Flare", lay["light"], b["light_dummy"]),
               dummy("Particles", lay["particles"], (1, 1, 1))]
    bm["Dummies"] = {"$DeltaEncoded": True, "Keys": [S(f"dummy:{d['Name']}") for d in dummies],
                     "Changed": [{"Kind": "Insert", "Index": i, "Value": d} for i, d in enumerate(dummies)], "Removed": []}
    # build stages: the broken model in frame colours, then paint, then the whole (as the game's turrets go up); what isn't
    # paint or bare metal (glow, decals) put in late
    stage_mats = {}
    for kv in read_json(vanilla / "Blocks/RocketTurret/600/RocketTurret600_BlockModelDefinition.partialdef")["$Value"]["Manipulator"]["BuildProgressModels"]:
        for ch in kv["Value"]["PartChanges"]["_data"]:
            if ch["Value"]["SetMaterial"]:
                stage_mats[ch["Value"]["SetMaterial"][:8]] = ch["Value"]["SetMaterial"]
    parts = lay["parts"]["fractured"]
    mat_of = lambda part: part.split("-", 1)[1]   # noqa: E731
    painted = [x for x in parts if mat_of(x) in PAINTED]
    metal = [x for x in parts if mat_of(x) in METAL]
    late = [x for x in parts if x not in painted + metal]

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
    m["Breakable"]["CriticalFractures"] = {"$DeltaEncoded": True, "Removed": [], "Added": [{"Id": x} for x in lay["critical"]]}

    # its light: blue, a narrower cone from its lens; the spotlight's own cookie (the copies' base has none, and a light
    # without one trips the game's "Texture file is not initialized" assertion), no lens flare
    lt = m["Light"]
    # (no light on the world. Its brightness 0 and at most 0.01, its reach a fraction, no ambient light; the plugin also
    # sets placed ones' brightness to 0. The light stays: its on and off are the blade's)
    lt.update({"OuterAngle": b["cone"][0], "OuterConeStartRadius": b["cone"][1], "AmbientLightIntensityMultiplier": 0,
               "IncludeAmbientPointLight": False, "MaxLightBrightness": 0.01, "FalloffRangeMultiplier": 0.05})
    if not str(m["Render"].get("CookieTexture") or "").startswith("{G}"):
        raise Fail(f"the {b['game']}'s light has no cookie texture any more")
    m["Render"]["LensFlare"] = None
    for doc, key in docs.values():
        if key in ("ServerPrefab", "ClientPrefab"):
            for ch in manip(doc)["_entity"]["ObjectBuilders"]["Changed"]:
                ob = ch.get("Value") or {}
                if str(ob.get("$Type", "")).endswith("LightObjectBuilder"):
                    ob["LightBrightness"] = 0
                    ob["LightColor"] = LIGHT_COLOUR
    # its glowing parts lit with the light's colour while it works (the spotlight's swap, on our parts)
    glow = lay["glow"]
    sw = m["Swapper"]
    sw["WorkingReplacementsMeshParts"] = {"$DeltaEncoded": True, "RemovedKeys": [],
                                         "ModifiedKeys": [{"$Key": part, "$Value": "f83342c2-f76c-418a-9fe9-97e2119fb004"}
                                                          for part in sorted({x for k in ("base", "fractured") for x in lay["parts"][k] if mat_of(x) == glow})]}
    if json.dumps(sw).count("f83342c2") < 2:
        raise Fail("no glowing parts to light")
    for dst, (doc, key) in docs.items():
        put_doc(dst, doc, ID[key])
    text = "".join(read_text(assets / dst) for _, dst, _ in copies)
    for k, v in list(V.items()) + [(kind, g) for kind, g in b["models"].items()] + [("icon", b["icon"])]:
        if v in text:
            raise Fail(f"the {b['game']}'s own {k} ({v}) is still in the copies")

    if size == "large":
        fx = write_blade(vanilla, put_doc, put_file)
        # ---- build menu: Weapons, Static (both sizes: one block kind)
        ui = {"Game2": "2.3.0.826", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.826"}
        group_id = S("BlockGroup")
        group = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockGroupDefinitionObjectBuilder",
                 "$Value": {"Guid": group_id, "Name": NAME, "Order": 2,
                            "Subcategories": [{"Key": S("group:subcategory"), "Value": STATIC_SUBCATEGORY}], "BlockKinds": []}}
        small = BLADES["small"]
        kind = {"$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockKindDefinitionObjectBuilder",
                "$Value": {"Guid": kind_id, "Name": NAME,
                           "Description": f"A {b['blade']:.0f} m blade of ion fire (small: {small['blade']:.1f} m) out of its emitter while "
                                          f"it is switched on, drawing {b['power']} power (small: {small['power']}) from its grid. Swing it "
                                          "(on a rotor, a hinge or a mech's arm) and it cuts through the blocks of other grids it passes "
                                          "through; never its own ship. Switch it like a light. Needs Grid Robotics.",
                           "OrderingPriority": 0, "BlockGroups": [{"Key": S("kind:group"), "Value": group_id}]}}
        put_doc(f"{stem}BlockGroupDefinition.def", group, group_id)
        put_doc(f"{stem}BlockKindDefinition.def", kind, kind_id)
        if f'new("{fx}")' not in plugin:
            raise Fail(f"{PLUGIN.name} doesn't know the blade effect's id {fx}")

    for f in sorted(assets.iterdir()):
        if f.is_file() and f.name not in written:
            f.unlink()
            print(f"  removed {f.name} (no longer written)")
    mouth = block_space(lay["mouth"])
    print(f"{NAME} ({size}) written: {assets}")
    print(f"  block (PowerableBlockDefinition) {ID['Powerable']}, binding {ID['Binding']}, power {b['power']}, blade {b['blade']} m")
    print(f"  mouth in block space {mouth} (the plugin's EnergyBlade Mouth); LODs {lay['triangles']['base']}, cells {lay['cells']}, "
          f"unlocked {lay.get('unlocked')}")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    vanilla = sdk / "GameData" / "Vanilla" / "Assets"
    slots = {}
    for src in MATERIAL_SOURCES:
        for mm in read_json(vanilla / src)["$Value"]["MaterialAssignments"]:
            slots.setdefault(mm["MaterialName"], mm["MaterialReference"])
    head = read_json(vanilla / MATERIAL_SOURCES[0])
    plugin = PLUGIN.read_text(encoding="utf-8-sig") if PLUGIN.exists() else ""
    kind_id = stable_id(BLADES["large"]["ns"] + "BlockKind")
    for size in BLADES:
        make(sdk, size, plugin, slots, head, kind_id)


if __name__ == "__main__":
    run_main(main)
