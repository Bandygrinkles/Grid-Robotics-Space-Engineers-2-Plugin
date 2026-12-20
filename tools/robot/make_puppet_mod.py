#!/usr/bin/env python3
"""Writes the "puppet" NPC's Mod SDK content (sdkmod/GridRobotics/Assets/Puppet): Robot1 with an invisible body.

A puppet is the brain of an NPC whose body is a grid the player built (Game/GridNpc.cs): the game's own NPC (AI,
navigation, weapon, health, faction, hit area) with nothing of its own to see, and the player's blocks drawn on it.
It is Robot1's whole NPC chain (make_robot_mod.py) copied with new ids: render model, render strategy, skin, skin
component, client and server composites, binding, client and server prefabs, pointed at the invisible model
(tools/robot/forge_puppet.py: the Mod SDK example character's skeleton with a speck for each material) and with
Robot1's red eye light off.

The puppet is self-contained: it has its own copies of everything it takes from Robot1 (materials, their texture
presets, the eye-light definitions), so Grid Robotics doesn't ship Robot1. Robot1 itself is a separate Mod SDK project
("Robo1 Model", outside this repository); this script reads Robot1's content from there only to (re)make the puppet.

Usage:  blender --background --factory-startup --python tools/robot/forge_puppet.py
        python tools/robot/make_puppet_mod.py [--robot1 "<Robot1 project>/Assets/Robot1"]
"""
import argparse
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import ROOT, Fail, meta, put, read_text, run_main, stable_id, swap  # noqa: E402

# Robot1's ids (make_robot_mod.py) -> the puppet's
ROBOT1 = {
    "Fbx": "cc10a75f-517b-47ef-aa48-d729d8133ce6",
    "FbxLod1": "b1f2a6c4-5d8e-4f7a-9c3b-2e1d0a9f8b71",
    "FbxLod2": "c2e3b7d5-6e9f-4a8b-8d4c-3f2e1b0a9c82",
    "ModelAsset": "5da3d222-5594-462d-8457-99f10f674a56",
    "ModelDef": "44cbe1ad-2b0f-4f6b-a03b-bc4b7ba19426",
    "Render": "0aa03d4c-8243-43fd-803f-ebb0f801bada",
    "CompClient": "cb751dab-069c-4abb-b8f6-eb8e0b22417f",
    "ClientPrefab": "9b6a1bb4-6f45-440c-a1cd-f168d7003099",
    "ServerComp": "263324ca-ce76-4116-8aa9-0f5c975400f1",
    "ServerPrefab": "a24e0fdf-4a46-4768-a317-d5b2012fa182",
    "Binding": "2c7a1fc3-4c0d-4e33-8ca8-7f4755007781",
    "Skin": "d91c700e-ecd8-42da-a4f5-06e2d719ae0e",
    "SkinComp": "8f123e42-0ab8-49e5-ab68-7e75c078d135",
}
PUPPET_PREFAB = stable_id("Puppet/ServerPrefab")   # what GridNpc spawns
FILES = {   # Robot1's file -> the puppet's
    "Robot1.model": "Puppet.model",
    "Model_Robot1.partialdef": "Model_Puppet.partialdef",
    "RenderThirdPerson_Robot1.partialdef": "RenderThirdPerson_Puppet.partialdef",
    "Robot1Skin.partialdef": "PuppetSkin.partialdef",
    "Robot1NPCSkinComponent.partialdef": "PuppetNPCSkinComponent.partialdef",
    "Robot1NPCCompositeClient.partialdef": "PuppetNPCCompositeClient.partialdef",
    "Robot1NPCServerComposite.partialdef": "PuppetNPCServerComposite.partialdef",
    "Robot1NPCBinding.partialdef": "PuppetNPCBinding.partialdef",
    "Robot1NPCClient.partialdef": "PuppetNPCClient.partialdef",
    "Robot1NPCPrefab.partialdef": "PuppetNPCPrefab.partialdef",
}
# Robot1's materials, their texture presets and its eye lights: the puppet's own copies (ids from each file's .meta)
EXTRA = {
    "Robot1_Accent.def": "Puppet_Accent.def", "Robot1_Frame.def": "Puppet_Frame.def", "Robot1_Glass.def": "Puppet_Glass.def",
    "Robot1_Glow.def": "Puppet_Glow.def", "Robot1_Joint.def": "Puppet_Joint.def", "Robot1_Plate.def": "Puppet_Plate.def",
    "Robot1_Glow_add.comptex": "Puppet_Glow_add.comptex", "Robot1_Glow_cm.comptex": "Puppet_Glow_cm.comptex",
    "Robot1_Glow_nr.comptex": "Puppet_Glow_nr.comptex",
    "Robot1EyeLights.partialdef": "PuppetEyeLights.partialdef", "Robot1EyeLightBone.partialdef": "PuppetEyeLightBone.partialdef",
}
OWN_ID = {   # each file's own asset/definition id (its .meta)
    "Puppet.model": "ModelAsset", "Model_Puppet.partialdef": "ModelDef", "RenderThirdPerson_Puppet.partialdef": "Render",
    "PuppetSkin.partialdef": "Skin", "PuppetNPCSkinComponent.partialdef": "SkinComp",
    "PuppetNPCCompositeClient.partialdef": "CompClient", "PuppetNPCServerComposite.partialdef": "ServerComp",
    "PuppetNPCBinding.partialdef": "Binding", "PuppetNPCClient.partialdef": "ClientPrefab", "PuppetNPCPrefab.partialdef": "ServerPrefab",
}


def asset_id(f: Path) -> str:
    m = re.search(r'"AssetID"\s*:\s*"([^"]+)"', read_text(Path(str(f) + ".meta")))
    if not m:
        raise Fail(f"no asset id in {f}.meta")
    return m.group(1)


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--robot1", default=str(ROOT / "sdkmod" / "GridRobotics" / "Assets" / "Robot1"),
                    help="Robot1's content folder (its Mod SDK project's Assets/Robot1)")
    src = Path(ap.parse_args().robot1)
    dst = ROOT / "sdkmod" / "GridRobotics" / "Assets" / "Puppet"
    for f in ("Puppet.fbx", "Puppet_LOD1.fbx", "Puppet_LOD2.fbx"):
        if not (dst / f).exists():
            raise Fail(f"forge the invisible body first: blender --background --factory-startup --python tools/robot/forge_puppet.py -- {dst}")
    for f in list(FILES) + list(EXTRA):
        if not (src / f).exists():
            raise Fail(f"Robot1's content is missing ({src / f}); pass --robot1 <its project>/Assets/Robot1")

    new = {k: stable_id("Puppet/" + k) for k in ROBOT1}
    new["ServerPrefab"] = PUPPET_PREFAB
    mapping = {ROBOT1[k]: new[k] for k in ROBOT1}
    extra_ids = {b: stable_id("Puppet/" + b) for b in EXTRA.values()}
    # Robot1's light-armour texture preset builds an 11 MB texture: the puppet (never seen) takes the game's own texture
    # its plate material already uses instead
    plate = re.search(r'"ExtensionsTexture"\s*:\s*"\{G\}([^"]+)"', read_text(src / "Robot1_Plate.def")).group(1)
    mapping[asset_id(src / "Robot1_LightArmor_add.comptex")] = plate
    for old in ("Puppet_LightArmor_add.comptex", "Puppet_LightArmor_add.comptex.meta"):
        (dst / old).unlink(missing_ok=True)
    for a, b in EXTRA.items():
        mapping[asset_id(src / a)] = extra_ids[b]
    for a, b in EXTRA.items():
        put(dst / b, swap(read_text(src / a), mapping))
        meta(dst / b, extra_ids[b])

    meta(dst, stable_id("Assets/Puppet"))
    meta(dst / "Puppet.fbx", new["Fbx"])
    meta(dst / "Puppet_LOD1.fbx", new["FbxLod1"])
    meta(dst / "Puppet_LOD2.fbx", new["FbxLod2"])
    for a, b in FILES.items():
        text = swap(read_text(src / a), mapping)
        if b == "Puppet.model":
            # no collision mesh from the body (it is shrunk to nothing, and a character collides with its own capsule)
            text, n = re.subn(r'("GeneratePreciseCollider"\s*:\s*)true', r"\g<1>false", text)
            if n == 0:
                raise Fail("no collider setting in Robot1's model")
        if b == "PuppetNPCClient.partialdef":
            # Robot1's eye light (brightness 12, red): off, as the puppet has no face of its own
            text, n = re.subn(r'("LightBrightness"\s*:\s*)12\b', r"\g<1>0", text)
            if n == 0:
                raise Fail("no eye light brightness in Robot1's client prefab")
        put(dst / b, text)
        meta(dst / b, new[OWN_ID[b]])
    print(f"Puppet content written: {dst} (server prefab {PUPPET_PREFAB})")


if __name__ == "__main__":
    run_main(main)
