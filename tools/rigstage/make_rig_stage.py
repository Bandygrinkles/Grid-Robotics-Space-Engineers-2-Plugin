#!/usr/bin/env python3
"""Writes the rig editor's backdrop (sdkmod/GridRobotics/Assets/RigStage): a plain dark shell round its stage.

The editor's stage hangs in open space (src/GridRobotics/Game/RigStage.cs); the sun and the stars would show behind its
picture, so it has walls of its own: a shell 2,500 m out, seen from inside (200 m: the view is capped inside it, and
couldn't back off from a ship). That one is a plain near-black, so the shell is black and takes no light: no colour, all
metal (a metal with no colour reflects nothing; a non-metal would still shine a little under the sun), rough, no glow.

Usage:  python tools/rigstage/make_rig_stage.py
        blender --background --factory-startup --python tools/rigstage/forge_rig_stage.py -- sdkmod/GridRobotics/Assets/RigStage
Then build with build.py (the whole sdkmod/GridRobotics project).
"""
import struct
import sys
import zlib
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import ROOT, Fail, meta, put, read_json, run_main, stable_id, to_json  # noqa: E402

ASSETS = ROOT / "sdkmod" / "GridRobotics" / "Assets" / "RigStage"
PLUGIN = ROOT / "src" / "GridRobotics" / "Game" / "RigStage.cs"
S = lambda name: stable_id("rig-stage:" + name)   # noqa: E731
BUNDLES = {"Game2": "4.1.1.53", "System.Runtime": "1.0.0.0", "VRage": "4.1.1.53"}
STATE = "28b46a4e-18ee-459f-a3b1-f268e7a20801"          # a PBR material's default state (as the game's flashbang's)
CM_PRESET = "{G}b8c12ad6-a10b-4fdb-bbc0-8f2d655380f0"     # colour (red, green, blue) + metal
NR_PRESET = "{G}91156de7-286c-4574-8b47-7ef12981f5a6"     # normal (x, y, z) + roughness
ADD_PRESET = "{G}aa524acf-9017-43ff-a5d8-48fcbc48cade"    # ambient occlusion, glow
SOURCE = "VRage:Keen.VRage.ContentPipeline.Textures.Composite.CompositeTexturePresetModel+SourceTexture"
UNLOCK = {"VRage:Keen.VRage.ContentPipeline.Models.ModelAssetSettings": {
    "UnlockLOD0TriangleLimits": True, "UnlockAllLODTriangleLimits": True, "UnlockHigherLODMaterialLimits": True,
    "UnlockMaterialLimits": True, "UnlockMeshPartLimits": True, "UnlockColliderLimits": True,
    "UnlockFracturesLimits": True, "UnlockLODCountLimits": True}}


def png(path: Path, w: int, h: int, rows):
    """An RGB picture (8 bits a channel); rows: each a bytes of w * 3."""
    raw = b"".join(b"\x00" + bytes(r) for r in rows)

    def chunk(t, c):
        return struct.pack(">I", len(c)) + t + c + struct.pack(">I", zlib.crc32(t + c) & 0xffffffff)
    data = (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw, 6)) + chunk(b"IEND", b""))
    if not path.exists() or path.read_bytes() != data:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)


def comptex(preset, sources):
    return {"$Bundles": BUNDLES, "$Type": "VRage:Keen.VRage.ContentPipeline.Textures.Composite.CompositeTextureModel",
            "$Value": {"PresetReference": preset, "Rotation": "None", "Flip": "None",
                       "PresetModel": {"TextureSourceModels": [{"$Type": SOURCE, "Texture": ("{G}" + s) if s else None} for s in sources]}}}


def write(name, doc, guid, settings=None):
    f = ASSETS / name
    if not f.exists() or read_json(f) != doc:
        put(f, to_json(doc))
    meta(f, guid, settings)


def main():
    ASSETS.mkdir(parents=True, exist_ok=True)
    meta(ASSETS, S("Folder"))
    # what the globe left behind (its six pictures and their materials)
    for f in list(ASSETS.iterdir()):
        if any(f.name.startswith(f"RigStage_{face}") for face in ("front", "back", "left", "right", "top", "bottom")):
            f.unlink()

    plain = {"RigStage_black.png": (0, 0, 0), "RigStage_white.png": (255, 255, 255), "RigStage_flat.png": (128, 128, 255)}
    ids = {}
    for name, rgb in plain.items():
        png(ASSETS / name, 8, 8, [bytes(rgb) * 8] * 8)
        ids[name] = S(name)
        meta(ASSETS / name, ids[name])
    black, white, flat = ids["RigStage_black.png"], ids["RigStage_white.png"], ids["RigStage_flat.png"]

    # the material: no colour, all metal; flat and rough; no shade, no glow
    write("RigStage_plain_cm.comptex", comptex(CM_PRESET, [black] * 3 + [white, None]), S("cm:plain"))
    write("RigStage_nr.comptex", comptex(NR_PRESET, [flat] * 3 + [white]), S("nr"))
    write("RigStage_add.comptex", comptex(ADD_PRESET, [white, black, None, None]), S("add"))
    material = S("material:plain")
    write("RigStage_plain_Material.def", {
        "$Bundles": BUNDLES, "$Type": "VRage:Keen.VRage.Core.Render.Materials.Templates.PBRMaterialDefinitionObjectBuilder",
        "$Value": {"Guid": material, "DefaultState": STATE, "PinTextures": False, "CustomTexelDensity": None,
                   "ColorMetalTexture": "{G}" + S("cm:plain"), "NormalRoughnessTexture": "{G}" + S("nr"),
                   "ExtensionsTexture": "{G}" + S("add"), "EmissivityMultiplier": 1}}, material)   # (a material is known by its file's id: the two must be one)
    materials = [{"MaterialName": "RigStage_plain", "MaterialReference": material}]

    # the model: the shell (forge_rig_stage.py), no collision
    fbx = ASSETS / "RigStage.fbx"
    if not fbx.exists():
        print(f"next: blender --background --factory-startup --python tools/rigstage/forge_rig_stage.py -- {ASSETS}")
        raise Fail("the shell isn't forged yet (RigStage.fbx)")
    meta(fbx, S("RigStage.fbx"))
    zero = {"X": 0, "Y": 0, "Z": 0}
    model_id = S("RigStage.model")
    write("RigStage.model", {
        "$Bundles": {"Game2": "4.1.1.51", "System.Runtime": "1.0.0.0", "VRage": "4.1.1.51"},
        "$Type": "VRage:Keen.VRage.ContentPipeline.Models.ModelAssetData",
        "$Value": {
            "MaterialAssignments": materials, "MaterialStateOverrides": [],
            "GeometryAssets": [{"AssetReference": "{G}" + S("RigStage.fbx"), "UsedMaterials": [m["MaterialName"] for m in materials],
                                "Transformations": {"Translation": zero, "Rotation": zero, "Scale": 1}}],
            "SnapToGrid": False, "SuggestedModelSize": None,
            "CollisionShapesAsset": {"AssetReference": None, "GroupsByFracture": [], "GeneratePreciseCollider": False}}},
        model_id, UNLOCK)
    plugin = PLUGIN.read_text(encoding="utf-8") if PLUGIN.exists() else ""
    if model_id not in plugin:
        raise Fail(f"{PLUGIN.name} doesn't know the backdrop's model id {model_id}")
    print(f"written: {ASSETS} (the model {model_id})")
    return 0


if __name__ == "__main__":
    run_main(main)
