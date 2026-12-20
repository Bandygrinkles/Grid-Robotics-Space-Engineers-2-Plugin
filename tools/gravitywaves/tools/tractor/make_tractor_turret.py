#!/usr/bin/env python3
"""Writes the Tractor Beam Turret's Mod SDK content (sdkmod/GravityWaves/Assets/TractorTurret) next to its forged model.

- A copy of the game's 2.5 m Rocket Turret with its own ids, models, name and icon (TIMES its cost and mass).
- The mod's scripts make it a tractor beam (Scripts/Simulation/TractorTurret.cs, Client/TractorTurretClient.cs); this
  writes their ids and numbers (TractorIds.g.cs, from the projectiles sheet's tractor_beam row).
- It fires Tractor Beam Ammo (a harmless round, one a clip); its own targeting reaches a metre, so it never aims itself.
- It has the small Interior Light's components (light menu; its glow follows the light colour), and its head's glow comes
  in every palette colour as child parts (the script shows the nearest).
- Its orb spins like the small gyroscope's sphere (the gyroscope's animation controller replaces the fixed-weapon one).
- Its turntable, yoke and head take the block's paint, as its base does (drawn by painted still children).

Usage: run tools/gravity/make_gravity_gun.py first (shared glow materials and ammo), then
        python tools/tractor/make_tractor_turret.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
"""
import argparse
import base64
import copy
import json
import math
import struct
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from gwtools import Fail, find_sdk, meta, projectile, put, read_json, read_text, ROOT, run_main, stable_id, straight, swap, to_json  # noqa: E402
from gwblockdefs import (CAMERA_SYSTEM, MIN_BLOCK_MASS, MORE_MATERIALS, TURRET_SUBCATEGORY, added, material_unlock,  # noqa: E402
                                           block_space, by_guid, collision_cells, mass_of, override, type_of, vec)
from gravity.make_gravity_gun import HIDDEN, PALETTE, SHOT_SOUND  # noqa: E402  (the gun's palette, its hidden place, its shot)

S = lambda name: stable_id("tractor-turret:" + name)   # noqa: E731  (the turret's ids)
NAME = "Tractor Beam Turret"
TIMES = 2            # it costs and weighs this many times the game's 2.5 m Rocket Turret
POWER = 50           # what it draws (the turret's 25)
# its light to start with (set on its control panel): sky blue (sRGB 110, 160, 255, the palette's Sky) at brightness 20
# (it was the gravity wave beam's green, 0.62, 1.0, 0.12, at the Interior Light's 60)
LIGHT_COLOUR = (0.156, 0.352, 1.0)
LIGHT_START = 20
VIEW = (0.40, 0.10)  # the turret view: over the head, this high over its elevation axis and this far ahead
PORT_DEPTH = 0.056   # m: how far the game's conveyor port goes up into the plinth (the forge's: its top over the underside)
ROCKET = "248b2687-a9c6-4806-8c55-d0fe4ba65784"   # the game's rocket item (what the turret's inventory would take)
# its own Tractor Beam Ammo (make_gravity_gun.py writes it: the gun's ammo with the rocket ammo's icon; it loaded the
# gun's before)
TRACTOR_AMMO = stable_id("gravity-gun:TractorAmmoItem")
GRAVITY_ROUND = stable_id("gravity-gun:Projectile")   # its round (harmless, unseen): what the turret's weapon starts with
ROCKET_ROUND = "e080664d-8ad4-4c2a-ace0-6ce53dc503c1"   # the game's rocket (the turret's weapon's round as it comes)
AMMO_FILE = ROOT / "sdkmod" / "GravityWaves" / "Assets" / "GravityWaveGun" / "TractorBeamAmmo.def"
GYRO = "Blocks/Gyroscopes/Gyroscopes/50"   # the game's small gyroscope: its sphere (Subparts/Gyroscope50_S3*) is the orb's
PAINT_GUN = "CharacterTools/PaintGun"      # its canisters' spin definition (with the variable speed the orbs use)
ORB_SPIN, ORB_SPIN_FAST = 90, 540          # the orb's spin, degrees a second: working, and while the beam holds (the gun's)
ORB_SPINUP, ORB_SPINDOWN = 360, 180        # how fast it speeds up and slows down (degrees a second, a second)
IDLE_SLOW = 10_000_000   # its idle wander's speed divided by this (the game's turrets: 4): so slow its head stays put
GLOW_MATERIAL = stable_id("gravity-gun:glow:Material")   # the Gravity Wave Gun's green glow (make_gravity_gun.py)
PROJECT = ROOT / "sdkmod" / "GravityWaves"   # the mod's SDK project
GLOW_FILE = PROJECT / "Assets" / "GravityWaveGun" / "GravityGlow.def"
IDS_CS = PROJECT / "Scripts" / "Simulation" / "TractorIds.g.cs"   # what the mod's scripts know the turret by
# the gyroscopes' animation controller (its key and type as their compositions have it), and the turret's fixed-weapon
# animator it replaces (its key in the turret's template, Templates/Blocks/Breakable/RocketTurret_ClientComposition)
ANIMATION_KEY = "bac92e12-5b47-43d9-9280-ee26b3e40bbc"
ANIMATION_TYPE = "Game2:Keen.Game2.Simulation.GameSystems.RigidAnimations.FunctionalBlockAnimationControllerComponent"
FIXED_ANIMATOR = ("fcfdac74-3e73-4a46-96cd-055e9eac00b2", "FixedProjectileWeaponAnimatorComponent")

# the 2.5 m Rocket Turret's definitions the copies start from (and their own ids), and the Interior Light's light parts
V = dict(
    Binding="87875344-91c3-4897-9c09-407fbfbb5106", BlockModel="1a489087-6eff-4251-b65c-df0d252c981d",
    Breakable="47bccf67-2f96-4b8f-af4b-66279d313f0b", ClientPrefab="75639aea-4a96-4976-9f8d-94069eec2186",
    ClientComp="32fb591d-e39c-4151-b571-31304f243739", Conditional="b4560a6d-358c-4b1d-9505-aab6ae7936d4",
    DirectControl="b95e9c96-cff9-40f7-a407-2032daf9f619", Powerable="2702abbf-7ab4-41cf-a33d-f5fd21ab2aa9",
    AutoTargeting="1ef1d220-c832-4965-961e-12dcdfd90404", Weapon="d0825e62-5a94-4c41-aa2f-d1da79d4764c",
    Inventory="3384a246-44b3-4903-9918-5087697dc106", ServerPrefab="2ba30adf-86c2-47ac-b51f-31cc019c6ac8",
    ServerComp="6d0982c3-008c-4c07-af1f-24d89525c805", S1ModelComp="a5c2c3c6-58d2-4890-ad61-13230d517efa",
    S1Prefab="4e8198e9-6ff6-443b-8fb6-8da16bd2b28d", S2ModelComp="c4d06104-46fa-4461-a07a-d5b7a4f52739",
    S1Comp="3193eb8f-69d2-4b1f-841f-dc58300e3a7d", S2Comp="984eb6f2-a1e7-40dc-b7f2-61d42088bebb",
    BaseModel="c42c660f-fadd-4b8d-a459-04aa4b595fd1", FracturedModel="75feb3cf-e2a6-4904-a148-a0144897c8fb",
    DeformedModel="e000c295-86f5-4eee-a299-aac7727b5bb0", S1Model="c0daef10-ed78-4f5e-8dd7-4a8313ccaeaf",
    S2Model="29f4df34-367c-4d56-bd70-3a33848fdbe7", Icon="dbc16305-173f-4e2c-8330-d1fa520381ea",
    PointLight="43dbdec4-ab9c-49ff-847d-e228680f85f3", Swapper="624382bd-d060-4294-ae0c-977f48e3d797",
    # its shot's sound and its muzzle flash (the 6 m turret's audio, which the 2.5 m one uses: a rocket's launch; the
    # 2.5 m turret's barrel effects: its launch flash): copies, quiet (the gun's shot) and without the flash
    Audio="712586fa-ea11-4dec-a5f2-c99e2a36ee95", Effects="04ea5c4a-510c-4592-a486-1ab2ba626daf",
)
TURRET = "Blocks/RocketTurret/250"
LIGHT = "Blocks/Lights/Interior/50"
COPIES = [   # (vanilla file, our file, its own id's key)
    (TURRET, "RocketTurret250.partialdef", "TractorTurret.partialdef", "Binding"),
    (TURRET, "RocketTurret250_Server.partialdef", "TractorTurret_Server.partialdef", "ServerPrefab"),
    (TURRET, "RocketTurret250_ServerComposition.partialdef", "TractorTurret_ServerComposition.partialdef", "ServerComp"),
    (TURRET, "RocketTurret250_Client.partialdef", "TractorTurret_Client.partialdef", "ClientPrefab"),
    (TURRET, "RocketTurret250_ClientComposition.partialdef", "TractorTurret_ClientComposition.partialdef", "ClientComp"),
    (TURRET, "RocketTurret250_RocketTurretPowerableBlockDefinition.partialdef", "TractorTurret_PowerableBlockDefinition.partialdef", "Powerable"),
    (TURRET, "RocketTurret250_BlockModelDefinition.partialdef", "TractorTurret_BlockModelDefinition.partialdef", "BlockModel"),
    (TURRET, "RocketTurret250_BreakableBlockDefinition.partialdef", "TractorTurret_BreakableBlockDefinition.partialdef", "Breakable"),
    (TURRET, "RocketTurret250_ConditionalSubPartsDefinition.partialdef", "TractorTurret_ConditionalSubPartsDefinition.partialdef", "Conditional"),
    (TURRET, "Subpart/RocketTurret250Subpart.partialdef", "TractorTurretSubpart.partialdef", "S1Prefab"),
    (TURRET, "Subpart/RocketTurret250Subpart_Composite.partialdef", "TractorTurretSubpart_Composite.partialdef", "S1Comp"),
    (TURRET, "Subpart/RocketTurret250S1Subpart_ModelComponentDefinition.partialdef", "TractorTurretS1_ModelComponentDefinition.partialdef", "S1ModelComp"),
    (TURRET, "Subpart/RocketTurret250SubpartS2_ModelComponentDefinition.partialdef", "TractorTurretS2_ModelComponentDefinition.partialdef", "S2ModelComp"),
    (TURRET, "Subpart/S2_CompositeDefinition.def", "TractorTurretS2_CompositeDefinition.def", "S2Comp"),
    (TURRET, "RocketTurret250_RocketTurret_AutoTargetingDefinition.partialdef", "TractorTurret_AutoTargetingDefinition.partialdef", "AutoTargeting"),
    (TURRET, "RocketTurret250_RocketTurret_ProjectileWeaponDefinition.partialdef", "TractorTurret_ProjectileWeaponDefinition.partialdef", "Weapon"),
    (TURRET, "RocketTurret250_Rocket_InventoryDefinition.partialdef", "TractorTurret_InventoryDefinition.partialdef", "Inventory"),
    (TURRET, "RocketTurret250_DirectControlConvergeTargetingDefinition.def", "TractorTurret_DirectControlConvergeTargetingDefinition.def", "DirectControl"),
    (LIGHT, "InteriorLight50_PointLightDefinition.partialdef", "TractorTurret_PointLightDefinition.partialdef", "PointLight"),
    (LIGHT, "InteriorLight50_ColoringMaterialSwapperDefinition.partialdef", "TractorTurret_ColoringMaterialSwapperDefinition.partialdef", "Swapper"),
    ("Blocks/RocketTurret/600", "RocketTurret600_Client_ProjectileWeaponAudioDefinition.partialdef", "TractorTurret_ProjectileWeaponAudioDefinition.partialdef", "Audio"),
    (TURRET, "Subpart/RocketTurret200Subpart_ProjectileWeaponEffectsDefinition.partialdef", "TractorTurret_ProjectileWeaponEffectsDefinition.partialdef", "Effects"),
]
MODELS = {   # our models: (file stem, the vanilla .model whose material ids to take, under the turret's folder)
    "BaseModel": ("TractorTurret_Base", "base"),
    "S1Model": ("TractorTurret_S1", "s1"),
    "S2Model": ("TractorTurret_S2", "s2"),
    "OrbModel": ("TractorTurret_Orb", "orb"),
    "FracturedModel": ("TractorTurret_Fractured", "fractured"),
    "DeformedModel": ("TractorTurret_Deformed", "deformed"),
    "S2GlowModel": ("TractorTurret_S2Glow", "s2glow"),   # (the gimbal's glowing ring: apart from S2)
}
# the turning parts' glow in each palette colour (the gun's): (part, its green model's key, the forge's kind)
PALETTE_PARTS = (("orb", "OrbModel", "orb"), ("s2glow", "S2GlowModel", "s2glow"))   # (the yoke's too until its lights went)
MODEL_SETTINGS = "VRage:Keen.VRage.ContentPipeline.Models.ModelAssetSettings"
COLLIDER_POINT_LIMIT = 48   # the Mod SDK's collision points for the base's size (1.5 x 1.53 x 1.5: ModelLimitsChecker)
PRECISELESS_KINDS = ("orb", "s2glow")   # the head's children: no precise collider (see the models' CollisionShapesAsset)
NO_UNLOCKS = {"UnlockLOD0TriangleLimits": False, "UnlockAllLODTriangleLimits": False, "UnlockHigherLODMaterialLimits": False,
              "UnlockMaterialLimits": False, "UnlockMeshPartLimits": False, "UnlockColliderLimits": False,
              "UnlockFracturesLimits": False, "UnlockLODCountLimits": False}
# the game's models whose materials ours use (their slot names -> the game's material ids)
MATERIAL_SOURCES = [
    "Blocks/RocketTurret/250/Models/NonFractured/Base/RocketTurret250_Base.model",
    "Blocks/RocketTurret/250/Models/NonFractured/S2/RocketTurret250_S2.model",
    "Blocks/RocketTurret/600/Models/NonFractured/Base/RocketTurret600_Base.model",
    "Blocks/RocketTurret/600/Models/NonFractured/S2/RocketTurret600_S2.model",
    "Blocks/Lights/Interior/50/Models/NonFractured/InteriorLight.model",
    "Blocks/CablesSet/Straight/250/Models/NonFractured/CablesStraight250.model",
    "Blocks/Gyroscopes/Gyroscopes/50/Models/NonFractured/S3 - Sphere/Gyroscope50_S3_Sphere.model",
]
PAINTED = ("PaintedMetalColorable", "PaintedMetalDarker", "PaintedMetalGrey")
METAL = ("Chrome", "Copper")
LATE = ("Terminal", "WindowGlass", "EmissiveColorable", "EmissiveWhite", "GravityGlow", "AtlasDecal_Parts01", "CameraLens", "CameraGlass")   # (put in late as
#                                                                          the block goes up)
# the light components the turret gains (their keys and types as the game's point lights have them: Templates/Blocks/
# Breakable/Lights(Point)_ServerComposition and _ClientComposition)
LIGHT_KEY, TOGGLE_KEY, RENDER_KEY, SWAPPER_KEY = ("569ce990-cb2b-47a0-abdd-19c462773bae", "00daada0-495a-46d5-8e4a-8156e4d63db6",
                                                  "a2aac52e-4be7-4158-80ae-6a36c3ad546e", "1bb0bc9a-352f-434f-85bb-8f141bb14bf0")
POINT_LIGHT_TYPE = "Game2:Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights.Point.PointLightComponent"
TOGGLE_TYPE = "Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.Lights.ToggleWithLightsServerComponent"
RENDER_TYPE = "Game2:Keen.Game2.Client.WorldObjects.Shared.Render.Lights.PointLightRenderComponent"
SWAPPER_TYPE = "Game2:Keen.Game2.Client.WorldObjects.CubeBlocks.Render.ColoringMaterialSwapperComponent"
POINT_LIGHT_RENDER = "13368fb5-87b5-4441-9c11-ffb99e0834d9"   # the game's point light render definition


def light_range(vanilla: Path) -> tuple:
    """The mod's turrets' and teleporters' lights: the game's small (0.5 m) Interior Light's (before, the small Spotlight's
    200 up to 400, glow x2.25, and the 2.5 m Spotlight's 300 up to 700 on the Teleporter). Returns its (top, start,
    glow): its brightness slider's top (its point light's MaxLightBrightness, 100), the brightness it starts at (its
    prefab's LightBrightness, 60) and its glowing parts' brightness for each unit of the light's (its lit-material
    swap's BrightnessMultiplier, 2)."""
    top = read_json(vanilla / LIGHT / "InteriorLight50_PointLightDefinition.partialdef")["$Value"]["Manipulator"].get("MaxLightBrightness")
    start = found(read_json(vanilla / LIGHT / "InteriorLight50_Server.partialdef"), "LightBrightness")
    glow = read_json(vanilla / LIGHT / "InteriorLight50_ColoringMaterialSwapperDefinition.partialdef")["$Value"]["Manipulator"].get("BrightnessMultiplier")
    if not top or start is None or not glow:
        raise Fail(f"the game's small Interior Light ({LIGHT}) has no brightness range or glow any more: look at light_range()")
    return top, start, glow


def found(o, key):
    """The first value of key anywhere in a document."""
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


def keyed_insert(delta, key, value):
    """A keyed list's delta with one more entry, inserted at its end."""
    if key in delta["Keys"]:
        raise Fail(f"{key} is already in the list")
    delta["Keys"].append(key)
    delta["Changed"].append({"Kind": "Insert", "Index": len(delta["Keys"]) - 1, "Value": value})


def tag_slots(m, slots):
    """A composition's tag slots (a dictionary's delta), with these added."""
    ts = m.setdefault("TagSlots", {"$DeltaEncoded": True, "RemovedKeys": [], "ModifiedKeys": []})
    ts["ModifiedKeys"] += [{"$Key": k, "$Value": v} for k, v in slots]


def remove_inherited(delta, key):
    """A keyed list's delta without one of its base's entries: its key out of the list and named in Removed (the changes
    after it move down one), as the game's own copies drop what they don't want."""
    if key not in delta["Keys"]:
        raise Fail(f"{key} isn't in the list")
    i = delta["Keys"].index(key)
    if any(c["Index"] == i for c in delta["Changed"]):
        raise Fail(f"{key} is changed here, not only its base's")
    delta["Keys"].pop(i)
    delta["Changed"] = [dict(c, Index=c["Index"] - (c["Index"] > i)) for c in delta["Changed"]]
    delta.setdefault("Removed", []).append(key)


def child_of(o, definition):
    """The child entity (in a prefab's hierarchy, at any depth) made from a composite."""
    if isinstance(o, dict):
        if o.get("Definition") == definition and "ObjectBuilders" in o:
            return o
        o = list(o.values())
    if isinstance(o, list):
        for x in o:
            c = child_of(x, definition)
            if c is not None:
                return c
    return None


def write_orb(vanilla: Path, assets: Path, lay: dict, model: str, ids: dict, stem: str = "TractorTurretOrb", name: str = "Orb",
              place: str = "orb", keys: tuple = ("OrbModelComp", "OrbSpin", "OrbComp"),
              spin: tuple = (ORB_SPIN, ORB_SPIN_FAST, ORB_SPINUP, ORB_SPINDOWN)) -> dict:
    """The orb as a part of the head's own, as the game's small gyroscope's sphere is the gyroscope's (Subparts/
    Gyroscope50_S3: a composite of its hierarchy, its place, its render, its model and the game's infinite rotation): its
    model component (ours), its spin (about its axle, the beam's line; at its variable speed's far end while the beam
    holds: the paint gun's canisters' spin definition, as the gun's orb, which has that speed), its composite. Returns
    the child entity for the head's hierarchy (the gyroscope's sphere's, ours: at the head's elevation axis). Any
    turret's spinning part the same way (the Ion Cannon's oculus): stem its files', name its entity's, place the layout's
    key for where it sits in the head's space (and place + "_axis" for its axle), keys its ids' keys in ids (model
    component, spin, composite), spin its speeds (degrees a second: working, fast; speeding up, slowing)."""
    gyro = vanilla / GYRO / "Subparts"
    k_model, k_spin, k_comp = keys
    turn, fast, up, down = spin

    def put_def(name, doc, guid):
        put(assets / name, to_json(doc))
        meta(assets / name, guid)
    mc = read_json(gyro / "S3_ModelComponentDefinition.def")
    mc["$Value"].update({"Guid": ids[k_model], "Model": "{G}" + model, "Dummies": []})
    put_def(f"{stem}_ModelComponentDefinition.def", mc, ids[k_model])
    rotation = read_json(vanilla / PAINT_GUN / "PaintGun_FrontCanister_Client_InfiniteRotationAnimationDefinition.def")
    rotation["$Value"].update({"Guid": ids[k_spin], "RotationAxis": dict(zip("XYZ", lay[place + "_axis"])), "AngularSpeed": turn,
                               "AngularSpeedup": up, "AngularSlowdown": down, "VariableAngularInterpolatedSpeed": fast})
    put_def(f"{stem}_SpinDefinition.def", rotation, ids[k_spin])
    comp = read_json(gyro / "Gyroscope50_S3.def")
    v = comp["$Value"]
    sphere = v["Guid"]
    kinds = {c["Value"]["Type"].rsplit(".", 1)[-1]: c["Value"] for c in v["Components"]}
    if not {"ModelComponent", "ModelRenderComponent", "ParentRenderAdapterComponent", "InfiniteRotationAnimationComponent"} <= set(kinds):
        raise Fail("the gyroscope's sphere isn't as it was (its model, render and spin: Gyroscope50_S3.def)")
    kinds["ModelComponent"]["Definition"] = ids[k_model]
    kinds["InfiniteRotationAnimationComponent"]["Definition"] = ids[k_spin]
    v["Guid"] = ids[k_comp]
    put_def(f"{stem}_Composite.def", comp, ids[k_comp])
    child = child_of(read_json(gyro / "Gyroscope50_Subparts.def"), sphere)
    if child is None:
        raise Fail("the gyroscope's subparts aren't as they were (its sphere's child entity: Gyroscope50_Subparts.def)")
    child = json.loads(json.dumps(child))
    child.update({"$ObjectId": 1, "Definition": ids[k_comp], "DebugName": name})   # (the head is 0)
    placed = False
    for ob in child["ObjectBuilders"]:
        val = ob.get("Value")
        if isinstance(val, dict) and val.get("$Type", "").endswith("ChildTransformComponentObjectBuilder"):
            val["TransformWithEulerHint"]["Transform"].update({"Position": dict(zip("XYZ", lay[place])), "Orientation": {"X": 0, "Y": 0, "Z": 0, "W": 1}})
            val["TransformWithEulerHint"]["EulerHint"] = {"X": 0, "Y": 0, "Z": 0}
            placed = True
        elif isinstance(val, dict) and val.get("$Type", "").endswith("HierarchyComponentObjectBuilder"):
            val["Children"] = []
    if not placed:
        raise Fail("the gyroscope's sphere has no place of its own (a child transform) any more")
    return child


def model_settings(lay: dict, kind: str):
    """A forged model's meta settings: the SDK's material limits unlocked where a level is over them (material_unlock),
    and its first level's triangle limit where the forge says it is over it (the yoke's glow: 48 triangles, where so flat
    and small a model is allowed 32). None: nothing to unlock."""
    settings = material_unlock(lay, kind)
    if lay.get("plans", {}).get(kind, {}).get("unlock_lod0"):
        settings = copy.deepcopy(settings) if settings else {MODEL_SETTINGS: dict(NO_UNLOCKS)}
        settings[MODEL_SETTINGS]["UnlockLOD0TriangleLimits"] = True
    # the base's collision: its plinth, column and turret (16 points each, the SDK's limit for its size, 48) and the
    # access terminal's box (8 more), so the terminal is picked across its middle (the forge's collision)
    if kind == "base" and lay.get("collider_points", 0) > COLLIDER_POINT_LIMIT:
        settings = copy.deepcopy(settings) if settings else {MODEL_SETTINGS: dict(NO_UNLOCKS)}
        settings[MODEL_SETTINGS]["UnlockColliderLimits"] = True
    return settings


def glow_material(name: str) -> str:
    """The gun's glow material in a palette colour (make_gravity_gun.py write_glows: its green the gun's own)."""
    return GLOW_MATERIAL if name == PALETTE[0][0] else stable_id(f"gravity-gun:glow:{name}:Material")


def put_def(assets: Path, name: str, doc: dict, guid: str):
    put(assets / name, to_json(doc))
    meta(assets / name, guid)


def write_palette(vanilla: Path, assets: Path, lay: dict, model_ids: dict, ID: dict) -> tuple:
    """The turning parts' glow in every palette colour (the gun's: PALETTE), as child parts, the gyroscope's sphere's
    way (Subparts/Gyroscope50_S3: its hierarchy, place, render, model; the orbs its spin too, the glows without):
    - the orb (13 more besides write_orb's green one: same spin), children of the head;
    - the gimbal's ring (the forge's S2Glow), children of the head, at its origin;
    - the yoke's strips (S1Glow), children of the turntable, at its origin;
    each colour's model the green one's with its glow in that colour (the gun's materials); the green in place, the others
    far out of sight (HIDDEN), for the mod's script to show the one nearest the turret's light colour (moving a child
    moves its model; the orb's spin turns only its orientation). Returns the head's children and the turntable's
    ((key, entity) each) and the parts' composites' ids by part, in the palette's order."""
    gyro = vanilla / GYRO / "Subparts"
    mc0 = read_json(gyro / "S3_ModelComponentDefinition.def")
    comp0 = read_json(gyro / "Gyroscope50_S3.def")
    kinds0 = {c["Value"]["Type"].rsplit(".", 1)[-1]: c for c in comp0["$Value"]["Components"]}
    if "InfiniteRotationAnimationComponent" not in kinds0 or "ModelComponent" not in kinds0:
        raise Fail("the gyroscope's sphere isn't as it was (its model and spin: Gyroscope50_S3.def)")
    spin_key = kinds0["InfiniteRotationAnimationComponent"]["Key"]
    child0 = child_of(read_json(gyro / "Gyroscope50_Subparts.def"), comp0["$Value"]["Guid"])
    if child0 is None:
        raise Fail("the gyroscope's subparts aren't as they were (its sphere's child entity: Gyroscope50_Subparts.def)")
    head, turntable, ids = [], [], {"orb": [ID["OrbComp"]], "s2glow": [], "s1glow": []}
    object_id = 2   # (the head is 0, its green orb 1)
    for part, model_key, kind in PALETTE_PARTS:
        stem0 = MODELS[model_key][0]
        for k, (name, _) in enumerate(PALETTE):
            if part == "orb" and k == 0:
                continue   # (the green orb: write_orb's, as it always was)
            stem = stem0 + ("" if k == 0 else f"_{name}")
            model_id = model_ids[model_key]
            if k > 0:   # (its model: the green one's, its glow in this colour)
                model_id = S(f"{part}:{name}:Model")
                doc = read_json(assets / (stem0 + ".model"))
                glow = [m for m in doc["$Value"]["MaterialAssignments"] if m["MaterialName"] == "GravityGlow"]
                if len(glow) != 1:
                    raise Fail(f"{stem0}.model has no glow slot of its own (GravityGlow)")
                glow[0]["MaterialReference"] = glow_material(name)
                f = assets / (stem + ".model")
                if not f.exists() or read_json(f) != doc:
                    put(f, to_json(doc))
                meta(f, model_id, model_settings(lay, kind))
            mc_id, comp_id = S(f"{part}:{name}:ModelComponent"), S(f"{part}:{name}:Composite")
            mc = copy.deepcopy(mc0)
            mc["$Value"].update({"Guid": mc_id, "Model": "{G}" + model_id, "Dummies": []})
            put_def(assets, f"{stem}_ModelComponentDefinition.def", mc, mc_id)
            comp = copy.deepcopy(comp0)
            v = comp["$Value"]
            v["Guid"] = comp_id
            if part != "orb":   # (the glows stay still)
                v["Components"] = [c for c in v["Components"] if c["Key"] != spin_key]
                v["TagSlots"] = [s for s in v["TagSlots"] if s["$Value"] != spin_key]
            kinds = {c["Value"]["Type"].rsplit(".", 1)[-1]: c["Value"] for c in v["Components"]}
            kinds["ModelComponent"]["Definition"] = mc_id
            if part == "orb":
                kinds["InfiniteRotationAnimationComponent"]["Definition"] = ID["OrbSpin"]
            put_def(assets, f"{stem}_Composite.def", comp, comp_id)
            child = copy.deepcopy(child0)
            if part != "orb":
                child["ObjectBuilders"] = [ob for ob in child["ObjectBuilders"] if ob["Key"] != spin_key]
            home = list(lay["orb"]) if part == "orb" else [0.0, 0.0, 0.0]
            at = home if k == 0 else [h + d for h, d in zip(home, HIDDEN)]
            child.update({"$ObjectId": object_id, "Definition": comp_id, "DebugName": f"Tractor{part.title()}{name}"})
            object_id += 1
            placed = False
            for ob in child["ObjectBuilders"]:
                val = ob.get("Value")
                if isinstance(val, dict) and val.get("$Type", "").endswith("ChildTransformComponentObjectBuilder"):
                    val["TransformWithEulerHint"]["Transform"].update({"Position": dict(zip("XYZ", at)), "Orientation": {"X": 0, "Y": 0, "Z": 0, "W": 1}})
                    val["TransformWithEulerHint"]["EulerHint"] = {"X": 0, "Y": 0, "Z": 0}
                    placed = True
                elif isinstance(val, dict) and val.get("$Type", "").endswith("HierarchyComponentObjectBuilder"):
                    val["Children"] = []
            if not placed:
                raise Fail("the gyroscope's sphere has no place of its own (a child transform) any more")
            (turntable if part == "s1glow" else head).append((S(f"{part}:{name}:child"), child))
            ids[part].append(comp_id)
    return head, turntable, ids


# ---- the turning parts in the block's paint: a turret head drawn as the Rocket Turret's (ModelRenderComponent) ignores
# the block's paint; a block's moving part drawn as the pistons' (BlockModelComponent, BlockSubpartRenderComponent) takes
# it. So S1 and S2 keep their models (the turret view's dummy, the precise collider: what's hit and picked) but don't draw
# them, and a still child of each draws the same model in the block's paint
PISTON_PART = "Blocks/Pistons/150/Piston150_S1_BlockModelComponentDefinition.def"   # (a block's moving part's model)
BLOCK_MODEL = "Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models.BlockModelComponent"
SUBPART_RENDER = "Game2:Keen.Game2.Client.WorldObjects.CubeBlocks.Render.BlockSubpartRenderComponent"
PART_COLLIDER = "TractorTurretPartCollider_collision.gltf"   # (the painted parts' collision: a 2 cm box)


def write_part_collider(assets: Path, half: float = 0.01):
    """The painted parts' collision model (glTF, one convex mesh): a small box about the origin. The game refuses a
    block part whose model has no collision shape ("BlockModel is missing any collider"); a turning part's physics come
    from its precise collider only, so this box is never solid."""
    corners = [(x, y, z) for x in (-half, half) for y in (-half, half) for z in (-half, half)]
    faces = [(0, 1, 3), (0, 3, 2), (4, 6, 7), (4, 7, 5), (0, 4, 5), (0, 5, 1), (2, 3, 7), (2, 7, 6), (0, 2, 6), (0, 6, 4), (1, 5, 7), (1, 7, 3)]
    points = b"".join(struct.pack("<3f", *c) for c in corners)
    index = b"".join(struct.pack("<3H", *f) for f in faces)
    doc = {
        "asset": {"generator": "Gravity Waves tools/tractor/make_tractor_turret.py", "version": "2.0"},
        "extensionsUsed": ["MSFT_collision_primitives", "MSFT_rigid_bodies"],
        "extensions": {"MSFT_collision_primitives": {"colliders": [{"collisionSystems": ["System_0"], "collideWithSystems": ["System_0"],
                                                                     "convex": {"mesh": 0}}]},
                       "MSFT_rigid_bodies": {"physicsMaterials": [{"staticFriction": 0.5, "dynamicFriction": 0.5, "restitution": 0}]}},
        "scene": 0,
        "scenes": [{"name": "Scene", "nodes": [0]}],
        "nodes": [{"extensions": {"MSFT_rigid_bodies": {"rigidBody": {"inverseMass": 1}, "collider": 0, "physicsMaterial": 0}},
                   "mesh": 0, "name": "Collision"}],
        "meshes": [{"name": "Collision", "primitives": [{"attributes": {"POSITION": 0}, "indices": 1}]}],
        "accessors": [{"bufferView": 0, "componentType": 5126, "count": len(corners), "type": "VEC3", "min": [-half] * 3, "max": [half] * 3},
                      {"bufferView": 1, "componentType": 5123, "count": 3 * len(faces), "type": "SCALAR"}],
        "bufferViews": [{"buffer": 0, "byteLength": len(points), "byteOffset": 0, "target": 34962},
                        {"buffer": 0, "byteLength": len(index), "byteOffset": len(points), "target": 34963}],
        "buffers": [{"byteLength": len(points) + len(index),
                     "uri": "data:application/octet-stream;base64," + base64.b64encode(points + index).decode("ascii")}],
    }
    f = assets / PART_COLLIDER
    if not f.exists() or read_json(f) != doc:
        put(f, to_json(doc))


def undrawn(vanilla: Path, composite_doc: dict, prefab_obs) -> str:
    """A turning part (S1 or S2) that keeps its model but doesn't draw it: its model render out of its composite
    (composite_doc: a whole one, or a delta on the game's) and out of its prefab's object builders (prefab_obs: a list,
    or a delta). Returns the render's key."""
    v = composite_doc["$Value"]
    m = v.get("Manipulator") or v
    comps = m["Components"]
    if isinstance(comps, list):
        keys = [c["Key"] for c in comps if c["Value"].get("Type", "").endswith(".ModelRenderComponent")]
        if len(keys) != 1:
            raise Fail(f"a turning part's composite ({v.get('Guid')}) has no one model render")
        key = keys[0]
        m["Components"] = [c for c in comps if c["Key"] != key]
        m["TagSlots"] = [s for s in m.get("TagSlots", []) if s.get("$Value") != key]
    else:
        base = by_guid(vanilla / "Templates", v["BaseDefinition"])["$Value"]
        keys = [c["Key"] for c in base.get("Components", []) if c["Value"].get("Type", "").endswith(".ModelRenderComponent")
                and c["Key"] in comps["Keys"]]
        if len(keys) != 1:
            raise Fail(f"a turning part's composite: no one model render in its base ({v.get('BaseDefinition')})")
        key = keys[0]
        remove_inherited(comps, key)
        ts = m.setdefault("TagSlots", {"$DeltaEncoded": True, "RemovedKeys": [], "ModifiedKeys": []})
        ts["ModifiedKeys"] = [x for x in ts.get("ModifiedKeys", []) if x.get("$Value") != key]
        ts.setdefault("RemovedKeys", []).extend(s["$Key"] for s in base.get("TagSlots", []) if s.get("$Value") == key)
    if isinstance(prefab_obs, list):
        prefab_obs[:] = [o for o in prefab_obs if o.get("Key") != key]
    elif key in prefab_obs.get("Keys", []):
        remove_inherited(prefab_obs, key)
    return key


def painted_child(vanilla: Path, assets: Path, lay: dict, stem: str, model_file: Path, collider: str, ids: tuple,
                  object_id: int, kind: str) -> dict:
    """The still child drawing a turning part (undrawn) in the block's paint: its .model copied ({stem}.model: the same
    detail levels and materials, the parts' collision box and no precise collider: the part keeps its own), on the game's
    small gyroscope's sphere's composite without its spin, drawn as the pistons' moving parts. ids: (the copy's model, its
    model component, its composite). Returns the child entity."""
    model_id, mc_id, comp_id = ids
    doc = read_json(model_file)
    doc["$Value"]["CollisionShapesAsset"] = {"AssetReference": "{G}" + collider, "GroupsByFracture": [], "GeneratePreciseCollider": False}
    f = assets / f"{stem}.model"
    if not f.exists() or read_json(f) != doc:
        put(f, to_json(doc))
    meta(f, model_id, model_settings(lay, kind))
    # its model as a block's moving part has it (the piston's): no build stages, its broken model its own
    mc = read_json(vanilla / PISTON_PART)
    v = mc["$Value"]
    if not {"Guid", "Model", "Dummies", "SubpartColliderOffset", "FractureModel", "DamagedModel", "BuildProgressModels"} <= set(v):
        raise Fail(f"the game's piston parts aren't as they were ({PISTON_PART})")
    v.update({"Guid": mc_id, "Model": "{G}" + model_id, "Dummies": [], "SubpartColliderOffset": vec(0, 0, 0),
              "FractureModel": "{G}" + model_id, "DamagedModel": None, "BuildProgressModels": []})
    for k in ("DamagedReplacementModels", "FractureReplacementModels"):
        if k in v:
            v[k] = []
    put_def(assets, f"{stem}_ModelComponentDefinition.def", mc, mc_id)
    # its composite: the sphere's without its spin; its model and render the pistons' moving parts' (the prefab's object
    # builders for them are null, so they keep their keys)
    gyro = vanilla / GYRO / "Subparts"
    comp = read_json(gyro / "Gyroscope50_S3.def")
    v = comp["$Value"]
    sphere = v["Guid"]
    kinds = {c["Value"]["Type"].rsplit(".", 1)[-1]: c for c in v["Components"]}
    if not {"ModelComponent", "ModelRenderComponent", "InfiniteRotationAnimationComponent"} <= set(kinds):
        raise Fail("the gyroscope's sphere isn't as it was (its model, render and spin: Gyroscope50_S3.def)")
    spin_key = kinds["InfiniteRotationAnimationComponent"]["Key"]
    v["Components"] = [c for c in v["Components"] if c["Key"] != spin_key]
    v["TagSlots"] = [s for s in v["TagSlots"] if s["$Value"] != spin_key]
    kinds["ModelComponent"]["Value"].update({"Type": BLOCK_MODEL, "Definition": mc_id})
    kinds["ModelRenderComponent"]["Value"].update({"Type": SUBPART_RENDER, "Definition": None})
    for s in v["TagSlots"]:
        if s["$Key"] == "ModelRenderBaseComponent":
            s["$Key"] = "BlockSubpartRenderComponent"
    v["Guid"] = comp_id
    comp["$Bundles"].setdefault("Game2", "2.3.0.942")
    put_def(assets, f"{stem}_Composite.def", comp, comp_id)
    # its entity: the sphere's, still, where its parent is
    child = child_of(read_json(gyro / "Gyroscope50_Subparts.def"), sphere)
    if child is None:
        raise Fail("the gyroscope's subparts aren't as they were (its sphere's child entity: Gyroscope50_Subparts.def)")
    child = copy.deepcopy(child)
    child["ObjectBuilders"] = [ob for ob in child["ObjectBuilders"] if ob["Key"] != spin_key]
    child.update({"$ObjectId": object_id, "Definition": comp_id, "DebugName": stem})
    placed = False
    for ob in child["ObjectBuilders"]:
        val = ob.get("Value")
        if isinstance(val, dict) and val.get("$Type", "").endswith("ChildTransformComponentObjectBuilder"):
            val["TransformWithEulerHint"]["Transform"].update({"Position": vec(0, 0, 0), "Orientation": {"X": 0, "Y": 0, "Z": 0, "W": 1}})
            val["TransformWithEulerHint"]["EulerHint"] = vec(0, 0, 0)
            placed = True
        elif isinstance(val, dict) and val.get("$Type", "").endswith("HierarchyComponentObjectBuilder"):
            val["Children"] = []
    if not placed:
        raise Fail("the gyroscope's sphere has no place of its own (a child transform) any more")
    return child


def object_ids(o):
    """Every entity's $ObjectId in a prefab (at any depth)."""
    if isinstance(o, dict):
        if "$ObjectId" in o:
            yield o["$ObjectId"]
        for x in o.values():
            yield from object_ids(x)
    elif isinstance(o, list):
        for x in o:
            yield from object_ids(x)


def spin_while_working(vanilla: Path, docs: dict, stem: str):
    """A turret copied from the game's 2.5 m Rocket Turret whose turning parts' own parts spin while it works (on and
    powered), as a gyroscope's sphere does (the Ion Cannon's oculus, the Tractor Beam Turret's orb does the same in
    main()): the gyroscopes' animation controller in both its compositions (as theirs) in place of the turret's
    fixed-weapon animator, which lets the turret's parts move only while it fires; its prefabs likewise (the
    animator's object builder gone, the controller's added). docs: {our file: (its document, its id's key)}: its
    copies, read and ids swapped, not yet written (any light grafted first: rmlight.graft_light)."""
    def manip(name):
        d = docs[name][0]["$Value"]
        return d["Manipulator"] if "Manipulator" in d else d
    sc = manip(f"{stem}_ServerComposition.partialdef")
    cc = manip(f"{stem}_ClientComposition.partialdef")
    remove_inherited(cc["Components"], FIXED_ANIMATOR[0])
    ts = cc.setdefault("TagSlots", {"$DeltaEncoded": True, "RemovedKeys": [], "ModifiedKeys": []})
    ts["ModifiedKeys"] = [x for x in ts.get("ModifiedKeys", []) if x["$Key"] != FIXED_ANIMATOR[1]]
    ts.setdefault("RemovedKeys", []).append(FIXED_ANIMATOR[1])
    for comp in (sc, cc):
        keyed_insert(comp["Components"], ANIMATION_KEY, {"Definition": None, "Type": ANIMATION_TYPE})
        tag_slots(comp, [("FunctionalBlockAnimationControllerComponent", ANIMATION_KEY)])
    for name in (f"{stem}_Server.partialdef", f"{stem}_Client.partialdef"):
        doc = docs[name][0]
        ent = manip(name)["_entity"]
        ob = ent.get("ObjectBuilders")
        if ob is None:   # (none of its own: its base's keys, and ours after them)
            ob = ent["ObjectBuilders"] = {"$DeltaEncoded": True, "Keys": object_builder_keys(vanilla, doc), "Changed": [], "Removed": []}
        if FIXED_ANIMATOR[0] in ob["Keys"]:   # (the fixed-weapon animator's, gone with it)
            remove_inherited(ob, FIXED_ANIMATOR[0])
        keyed_insert(ob, ANIMATION_KEY, None)


def weapon_object_builder(vanilla: Path, prefab_doc: dict) -> tuple:
    """The weapon's object builder in a turret's server prefab's chain (the first that sets it): its key and value."""
    v = prefab_doc["$Value"]
    ob = (v.get("Manipulator") or v).get("_entity", {}).get("ObjectBuilders")
    for c in (ob or {}).get("Changed", []):
        val = c.get("Value")
        if isinstance(val, dict) and val.get("$Type", "").endswith("ProjectileWeaponObjectBuilder"):
            return ob["Keys"][c["Index"]], val
    base = v.get("BaseDefinition")
    if base:
        for folder in ("Templates", "Blocks"):
            try:
                return weapon_object_builder(vanilla, by_guid(vanilla / folder, base))
            except Fail:
                continue
    raise Fail("no weapon object builder in the turret's server prefab's chain")


def object_builder_keys(vanilla: Path, prefab_doc: dict) -> list:
    """A prefab's component object builders' keys, in order: its own delta's, or (none of its own) its base's."""
    v = prefab_doc["$Value"]
    ob = (v.get("Manipulator") or v).get("_entity", {}).get("ObjectBuilders")
    if ob and ob.get("Keys"):
        return list(ob["Keys"])
    base = v.get("BaseDefinition")
    if not base:
        raise Fail("a prefab with no object builders in its chain")
    for folder in ("Templates", "Blocks"):
        try:
            return object_builder_keys(vanilla, by_guid(vanilla / folder, base))
        except Fail:
            continue
    raise Fail(f"prefab {base} not found")


def write_ids(ID: dict, lay: dict, parts: dict):
    """The turret's ids and numbers for the mod's scripts (Scripts/Simulation/TractorIds.g.cs): its block (the block
    definition its CubeBlockComponent has), where its beam leaves (the orb's front axle's tip, ahead of the head's
    elevation axis: the forge's MUZZLE; the weapon's Barrel1 dummy is there too), its turret view's camera over the head
    (VIEW), and its gravity wave's numbers (the projectiles sheet's tractor_beam row)."""
    row = projectile("tractor_beam")
    up, ahead = VIEW
    lines = [
        "// Generated by tools/tractor/make_tractor_turret.py: what the mod's scripts know the Tractor Beam Turret by. Don't edit.",
        "using System;",
        "",
        "namespace GravityWaves;",
        "",
        "/// <summary>The Tractor Beam Turret's ids and numbers (its content's).</summary>",
        "public static class TractorIds   // (public: the players' side's scripts are another assembly)",
        "{",
        f"    public static readonly Guid Block = new(\"{ID['Powerable']}\");   // its block definition (scripts can't read a block's: by its compositions)",
        f"    public static readonly Guid ServerComposition = new(\"{ID['ServerComp']}\");   // its block entity's composition, server's scene",
        f"    public static readonly Guid ClientComposition = new(\"{ID['ClientComp']}\");   // and a player's",
        f"    public const float Lens = {lay['muzzle']}f;   // m ahead of the head's elevation axis: where the beam leaves (the orb's front axle's tip)",
        f"    public const float ViewUp = {up}f, ViewAhead = {ahead}f;   // the turret view's camera: over the head's axis, ahead of it",
        f"    public const float Range = {float(row['rangeM'])}f;   // m: how far it takes a grid",
        f"    public const float MaxMass = {float(row['maxMassKg'])}f;   // kg: the heaviest it takes",
        f"    public const float PullSpeed = {float(row['pullSpeedMps'])}f;   // m/s: at most this much faster than its own grid",
        f"    public const float PullResponse = {float(row['pullResponse'])}f;   // 1/s: how fast it is steered to its place",
        f"    public const float BeamWidth = {float(row['beamWidth'])}f;   // its beam's width, times the gun's",
        "",
        "    // its turning parts' glow in each palette colour (GravityIds.PaletteNames' order), their parts' compositions: the",
        "    // orb and the gimbal's ring (the head's children); green in place, the rest at GravityIds.Hidden*, each at its",
        "    // parent's origin when shown",
        *["    public static readonly Guid[] " + name + " = { " + ", ".join('new("' + g + '")' for g in parts[part]) + " };"
          for name, part in (("OrbParts", "orb"), ("RingParts", "s2glow"))],
        "}",
        "",
    ]
    text = "\n".join(lines)
    if not IDS_CS.exists() or IDS_CS.read_text(encoding="utf-8") != text:
        IDS_CS.write_text(text, encoding="utf-8", newline="\n")


# the game's own parts some of the mod's recipes take as well, read from the game's recipes that make them (each one's
# output: the item's id), so a moved one fails loudly
PART_RECIPES = {"GravityCore": "Components/Complex/GravityCore/GravityCoreAssembler_ItemRecipeDefinition.def",
                "PlatinumElectrode": "Components/Refined/PlatinumElectrode/PlatinumElectrodeRefinery_ItemRecipeDefinition.def",
                "GoldThread": "Components/Simple/GoldThread/GoldThreadSmelter_ItemRecipeDefinition.def"}


def game_part(vanilla, name):
    """A game part's item id (what its recipe makes)."""
    f = vanilla / PART_RECIPES[name]
    if not f.exists():
        raise Fail(f"the game's {name} recipe isn't where it was ({f})")
    outs = read_json(f)["$Value"]["Outputs"]
    if len(outs) != 1:
        raise Fail(f"the game's {name} recipe makes {len(outs)} things, not one")
    return outs[0]["Value"]["Item"]


def extra_inputs(vanilla, S, kind, parts):
    """Recipe inputs for game parts (name, amount), keyed for kind."""
    return [{"Key": S(f"{kind}:extra:{name}"), "Value": {"Item": game_part(vanilla, name), "Amount": n}} for name, n in parts]

# what it takes besides its Rocket Turret mix, among its critical parts: the gun's gravity doubled
TURRET_EXTRA = [("GravityCore", 2), ("PlatinumElectrode", 4)]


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
    assets = PROJECT / "Assets" / "TractorTurret"
    layout_file = ROOT / "tools" / "tractor" / "layout.json"
    if not (assets / "TractorTurret_Base.fbx").exists() or not layout_file.exists():
        raise Fail("forge the turret first: blender --background --factory-startup --python tools/tractor/forge_tractor_turret.py -- "
                   + str(assets))
    lay = read_json(layout_file)
    ID = {k: S(k) for k in V}
    ID.update(Density=S("Density"), Group=S("BlockGroup"), Kind=S("BlockKind"), Folder=S("Folder"), Recipe=S("Recipe"),
              OrbModelComp=S("orb:ModelComponent"), OrbSpin=S("orb:Spin"), OrbComp=S("orb:Composite"))
    meta(assets, ID["Folder"])

    # ---- the models: the forged files' metas and the six .model files (the game's materials on our slots)
    write_part_collider(assets)   # (the painted parts' collision: given its meta with the forged files')
    files = {}
    for f in sorted(assets.iterdir()):
        if f.suffix.lower() in (".fbx", ".gltf", ".png"):
            files[f.name] = S(f.name)
            meta(f, files[f.name])
    ids = {}
    for src in MATERIAL_SOURCES:
        for m in read_json(vanilla / src)["$Value"]["MaterialAssignments"]:
            ids.setdefault(m["MaterialName"], m["MaterialReference"])
    for n, ref in MORE_MATERIALS.items():
        ids.setdefault(n, ref)
    ids.setdefault("PaintedMetalGrey", read_json(vanilla / "BlockMaterials" / "PaintedMetalGrey.def")["$Value"]["Guid"])
    if not GLOW_FILE.exists() or read_json(GLOW_FILE)["$Value"]["Guid"] != GLOW_MATERIAL:
        raise Fail("the Gravity Wave Gun's green glow (GravityGlow) isn't made: run python tools/gravity/make_gravity_gun.py first")
    ids["GravityGlow"] = GLOW_MATERIAL
    zero = vec(0, 0, 0)
    model_ids = {}
    for key, (stem, kind) in MODELS.items():
        used = lay["materials"][kind]
        assigns = []
        for n in sorted(set(m for lod in used.values() for m in lod)):
            base = n[:-len("_Subpart")] if n.endswith("_Subpart") else n
            ref = ids.get(n) or ids.get(base)
            if not ref:
                raise Fail(f"no game material for slot {n}")
            assigns.append({"MaterialName": n, "MaterialReference": ref})
        collision = files.get(stem + "_collision.gltf")
        model = {
            "$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "2.3.0.2610"},
            "$Type": "VRage:Keen.VRage.ContentPipeline.Models.ModelAssetData",
            "$Value": {
                "MaterialAssignments": assigns,
                "MaterialStateOverrides": [],
                "GeometryAssets": [
                    {"AssetReference": "{G}" + files[stem + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"],
                     "UsedMaterials": used[str(lod)],
                     "Transformations": {"Translation": vec(0.125, 0.125, 0.125) if lod == 0 and kind in ("base", "fractured", "deformed") else zero,
                                         "Rotation": zero, "Scale": 1}}
                    for lod in range(len(used))],
                "SnapToGrid": False,
                "SuggestedModelSize": None,
                # (no precise collider for the orb and the ring's glow, in every colour: the game bakes the turning parts'
                # precise colliders into the block's for picking and shots (ConditionalSubPartsDefinition.CollectSubparts),
                # placing a child of a child, these, without the head's own place (TryGetChildRelativeTransform composes
                # the root's transform, not the head's), so they sat at the block's foot, round its conveyor port: aimed at
                # its middle, they were hit first, more than 5 cm before the block's collision, and the port wasn't picked
                # (the probe's log)
                "CollisionShapesAsset": {"AssetReference": "{G}" + collision if collision else None, "GroupsByFracture": [],
                                         "GeneratePreciseCollider": kind not in PRECISELESS_KINDS},
            },
        }
        f = assets / (stem + ".model")
        if not f.exists() or read_json(f) != model:   # (keep the builder's own copy when nothing changed)
            put(f, to_json(model))
        model_ids[key] = S(key)
        meta(f, model_ids[key], model_settings(lay, kind))   # (over the SDK's limits: unlocked, as the game's own metas do)

    # ---- the definitions: the turret's and the light's, ids swapped
    icon = files["TractorTurret_200.png"]
    mapping = {V[k]: ID[k] for k in V if k not in MODELS and k != "Icon"}
    mapping[V["Icon"]] = icon
    for key in MODELS:
        if key in V:   # (the orb's is ours alone)
            mapping[V[key]] = model_ids[key]
    docs = {dst: (json.loads(swap(read_text(vanilla / folder / src), mapping)), key) for folder, src, dst, key in COPIES}

    def manip(name):
        d = docs[name][0]["$Value"]
        return d["Manipulator"] if "Manipulator" in d else d

    # the block: its name (the game adds its size: "Tractor Beam Turret 2.5 m"), icon, recipe, density, menu entry, power
    p = manip("TractorTurret_PowerableBlockDefinition.partialdef")
    p["UIData"] = {"Name": NAME, "Icon": "{G}" + icon}
    p["Recipe"] = ID["Recipe"]
    p["Density"] = ID["Density"]
    p["BlockKind"] = ID["Kind"]
    p["DisplaySizeOverride"] = 2.5
    p["ConsumedResource"] = {"Amount": POWER}

    # its model: whole, damaged, broken; its dummies (the turret's, placed on ours; the control panel's, as the large
    # turret's; the light's and its flare, as the Interior Light's, in the middle of the glowing tube); its build stages
    bm = manip("TractorTurret_BlockModelDefinition.partialdef")
    bm["Model"] = "{G}" + model_ids["BaseModel"]
    bm["FractureModel"] = "{G}" + model_ids["FracturedModel"]
    bm["DamagedModel"] = "{G}" + model_ids["DeformedModel"]
    turret_dummies = {c["Value"]["Name"]: c["Value"] for c in read_json(rt / "RocketTurret250_BlockModelDefinition.partialdef")["$Value"]["Manipulator"]["Dummies"]["Changed"]}
    light_dummies = {c["Value"]["Name"]: c["Value"] for c in read_json(vanilla / LIGHT / "InteriorLight50_BlockModelDefinition.partialdef")["$Value"]["Manipulator"]["Dummies"]["Changed"]}
    big = {c["Value"]["Name"]: c["Value"] for c in read_json(vanilla / "Blocks/RocketTurret/600/RocketTurret600_BlockModelDefinition.partialdef")["$Value"]["Manipulator"]["Dummies"]["Changed"]}
    pivot, light_at, tx, ty, tz = lay["pivot"], lay["light"], *lay["terminal"]
    tw, th = lay["terminal_size"]   # (the game's small access terminal's size)

    def moved(d, pos, fracture=None, section=None, scale=None):
        d = json.loads(json.dumps(d))
        d["Transform"]["Transform"]["Position"] = block_space(pos)
        if fracture is not None:
            d["SupportingFracture"] = {"Id": fracture} if fracture else None
        if section is not None:
            d["HighlightSection"] = {"Id": section} if section else None
        if scale is not None:
            d["Scale"] = vec(*scale)
        return d
    dummies = [
        moved(turret_dummies["Subpart"], (0, 0, 0)),
        moved(turret_dummies["ParticleEffects"], light_at),
        moved(turret_dummies["Barrel1"], (0, lay["muzzle"], pivot), scale=(0.1, 0.1, 0.5)),
        # (its box the port's whole depth: the game's 5 cm box, over the underside, held only the port's rim; its inner
        # face sits up to 5.6 cm in, so aimed at the middle nothing was picked)
        moved(turret_dummies["Conveyor"], (0, 0, PORT_DEPTH / 2), fracture=lay["port_piece"], section="ConveyorBottom01",
              scale=(0.5, 0.5, PORT_DEPTH + 0.044)),
        moved(turret_dummies["ConstructionStageParticles"], (0, 0, 1.0)),
        moved(turret_dummies["TurretAzimuthOrigin"], (0, 0, lay["azimuth"])),
        moved(turret_dummies["TurretElevationOrigin"], (0, 0, pivot)),
        straight(moved(big["TerminalFront"], (tx, ty, tz), fracture=lay["terminal_piece"], section="TerminalFront",
                       scale=(tw, th, 0.05))),   # (on the game's small access terminal, its size, straight: as the game's own)
        moved(light_dummies["Light"], light_at, fracture="Fracture_03", scale=(0.2, 0.2, 0.2)),
        moved(light_dummies["Flare"], light_at, fracture="Fracture_03", scale=(0.2, 0.2, 0.2)),
    ]
    bm["Dummies"] = {"$DeltaEncoded": True, "Keys": [S("dummy:" + d["Name"]) for d in dummies],
                     "Changed": [{"Kind": "Insert", "Index": i, "Value": d} for i, d in enumerate(dummies)], "Removed": []}
    stage_mats = {}
    for kv in read_json(vanilla / "Blocks/RocketTurret/600/RocketTurret600_BlockModelDefinition.partialdef")["$Value"]["Manipulator"]["BuildProgressModels"]:
        for ch in kv["Value"]["PartChanges"]["_data"]:
            m = ch["Value"]["SetMaterial"]
            if m:
                stage_mats[m[:8]] = m
    parts = lay["parts"]["fractured"]

    def mat_of(part):
        m = part.split("-", 1)[1]
        return m[:-len("_Subpart")] if m.endswith("_Subpart") else m
    painted = [x for x in parts if mat_of(x) in PAINTED]
    metal = [x for x in parts if mat_of(x) in METAL]
    late = [x for x in parts if mat_of(x) in LATE]

    def change(part, show=None, material=None):
        return {"Key": S(f"stage-change:{part}:{show}:{material}"),
                "Value": {"MeshPart": part, "ShowPart": show, "SetMaterial": material, "ResetToSkinMaterial": False, "ApplyOnlyWhenDamaged": False}}
    # as the game's turrets go up: the pieces in raw construction metal (scaffold chrome, no screen, glass or glow yet),
    # finished more at each stage, then the whole model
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

    # breaking: losing its plinth or its turret wrecks it
    manip("TractorTurret_BreakableBlockDefinition.partialdef")["CriticalFractures"] = {
        "$DeltaEncoded": True, "Removed": [], "Added": [{"Id": x} for x in lay["critical"]]}
    # the turret's own pieces in the damaged and broken models are hidden while its turning parts are there
    cs = manip("TractorTurret_ConditionalSubPartsDefinition.partialdef")
    hide = sorted({x for k in ("fractured", "deformed") for x in lay["parts"][k] if x.endswith("_Subpart")})
    cs["MeshPartsToHideWhenActive"] = {"$DeltaEncoded": True, "Keys": [S("hide:" + x) for x in hide],
                                       "Changed": [{"Kind": "Insert", "Index": i, "Value": x} for i, x in enumerate(hide)], "Removed": []}

    # the turning parts: the head's elevation axis this far up; their models; the head's "Barrel" dummy, where a
    # player at its controls sees from (the turret camera and the direct-control aiming read it): over the head,
    # looking out of its front, with nothing more added to it (the 2.5 m turret's camera sits a metre over its barrel)
    s1 = manip("TractorTurretSubpart.partialdef")
    child = s1["_entity"]["ObjectBuilders"]["Changed"][0]["Value"]["Children"]["Changed"][0]["Value"]
    for ob in child["ObjectBuilders"]:
        v = ob.get("Value")
        if v and "ChildTransformComponent" in v.get("$Type", ""):
            v["TransformWithEulerHint"]["Transform"]["Position"] = vec(0, pivot, 0)
    # the orb: a child of the head's (its hierarchy empty in the game's turret), spinning
    orb = write_orb(vanilla, assets, lay, model_ids["OrbModel"], ID)
    head = [ob["Value"] for ob in child["ObjectBuilders"] if isinstance(ob.get("Value"), dict)
            and ob["Value"].get("$Type", "").endswith("HierarchyComponentObjectBuilder")]
    if len(head) != 1 or head[0].get("Children"):
        raise Fail("the 2.5 m Rocket Turret's tipping part isn't as it was (its hierarchy, empty, where the orb goes)")
    # and its glow in every palette colour (the orb, the gimbal's ring: the head's; the yoke's strips: the turntable's)
    head_parts, turntable_parts, part_ids = write_palette(vanilla, assets, lay, model_ids, ID)
    head[0]["Children"] = [{"Key": S("orb:child"), "Value": orb}] + [{"Key": k, "Value": c} for k, c in head_parts]
    s1_children = s1["_entity"]["ObjectBuilders"]["Changed"][0]["Value"]["Children"]
    for k, c in turntable_parts:
        keyed_insert(s1_children, k, c)
    manip("TractorTurretS1_ModelComponentDefinition.partialdef")["Model"] = "{G}" + model_ids["S1Model"]
    s2 = manip("TractorTurretS2_ModelComponentDefinition.partialdef")
    s2["Model"] = "{G}" + model_ids["S2Model"]
    up, ahead = VIEW
    s2["Dummies"]["Changed"][0]["Value"]["Transform"]["Transform"]["Position"] = vec(0, up, -ahead)
    manip("TractorTurret_DirectControlConvergeTargetingDefinition.def")["CameraAdditionalOffset"] = vec(0, 0, 0)
    # the turntable and yoke (S1) and the head (S2) in the block's paint, as the base: each drawn by a still child of its
    # own (painted_child), so their grey panels take the paint gun's colour; the darker greys, chrome, glow and the orb
    # (a part of its own, in every palette colour) stay as they are
    undrawn(vanilla, docs["TractorTurretSubpart_Composite.partialdef"][0], s1["_entity"]["ObjectBuilders"])
    undrawn(vanilla, docs["TractorTurretS2_CompositeDefinition.def"][0], child["ObjectBuilders"])
    first = 1 + max(object_ids(s1))
    for k, part in enumerate(("s2", "s1")):
        look = painted_child(vanilla, assets, lay, f"TractorTurret_{part.upper()}Look", assets / f"TractorTurret_{part.upper()}.model",
                             files[PART_COLLIDER], (S(f"{part}look:Model"), S(f"{part}look:ModelComponent"), S(f"{part}look:Composite")),
                             first + k, part)
        if part == "s2":
            head[0]["Children"].append({"Key": S("s2-look:child"), "Value": look})
        else:
            keyed_insert(s1_children, S("s1-look:child"), look)

    # how far it aims down and up (as far as the head tips without cutting into its yoke's plate); its own targeting
    # reaches a metre (it never aims at anything by itself: the player aims it)
    at = manip("TractorTurret_AutoTargetingDefinition.partialdef")
    at["MinElevation"], at["MaxElevation"] = lay["min_elevation"], lay["max_elevation"]
    at["MaxEngagementRange"] = 1
    # with no one at its controls, its head stays where it was left (the game's turrets wander to a new angle every 10
    # seconds when idle, at a quarter of their speed; this one so slowly it never moves), so a grid its beam keeps holding
    # stays where it was put, the beam still running from the head to it (Game/TractorTurret.cs)
    at["IdleSpeedReduction"] = IDLE_SLOW
    # nothing to fire: its inventory takes nothing (the turret's took rockets), so its rocket weapon never loads
    inv_base = by_guid(vanilla / "Templates", read_json(rt / "RocketTurret250_Rocket_InventoryDefinition.partialdef")["$Value"]["BaseDefinition"])
    whitelist = (inv_base["$Value"].get("Manipulator") or inv_base["$Value"]).get("WhitelistedItems") or []
    if ROCKET not in whitelist:
        raise Fail("the game's turret inventory doesn't take rockets any more: look at make_tractor_turret.py")
    # it fires its Tractor Beam Ammo instead (the gun's round, harmless and unseen), one shot a clip: its inventory takes
    # that ammo alone, its weapon loads it (the game's ammo table gives the item its round and clip: make_gravity_gun.py)
    if not AMMO_FILE.exists() or read_json(AMMO_FILE)["$Value"]["Guid"] != TRACTOR_AMMO:
        raise Fail("the Tractor Beam Ammo isn't made: run python tools/gravity/make_gravity_gun.py first")
    manip("TractorTurret_InventoryDefinition.partialdef")["WhitelistedItems"] = {"$DeltaEncoded": True, "Removed": list(whitelist), "Added": [TRACTOR_AMMO]}
    weapon_base = by_guid(vanilla / "Templates", read_json(rt / "RocketTurret250_RocketTurret_ProjectileWeaponDefinition.partialdef")["$Value"]["BaseDefinition"])
    ammo_types = (weapon_base["$Value"].get("Manipulator") or weapon_base["$Value"]).get("AmmoTypes") or []
    if [a["Value"] for a in ammo_types] != [ROCKET]:
        raise Fail("the game's rocket turret doesn't fire rockets alone any more: look at make_tractor_turret.py")
    w = manip("TractorTurret_ProjectileWeaponDefinition.partialdef")
    w["AmmoTypes"] = {"$DeltaEncoded": True, "Keys": [S("ammo-type:tractor-beam")],
                      "Changed": [{"Kind": "Insert", "Index": 0, "Value": TRACTOR_AMMO}], "Removed": [a["Key"] for a in ammo_types]}
    w["MaxCapacity"] = 1
    # its shot: the gun's quiet one, not a rocket's launch; no muzzle flash (its reload and its dry click kept)
    manip("TractorTurret_ProjectileWeaponAudioDefinition.partialdef")["OnFireAudio"] = SHOT_SOUND
    manip("TractorTurret_ProjectileWeaponEffectsDefinition.partialdef")["OnFireParticle"] = {"ParticleEffect": None}

    # ---- the light: the Interior Light's point light (its menu, its light) and lit-material swap, on the turret, with
    # its brightness range, start and glow (light_range)
    light_top, light_start, light_glow = light_range(vanilla)
    manip("TractorTurret_PointLightDefinition.partialdef")["MaxLightBrightness"] = light_top
    sw = manip("TractorTurret_ColoringMaterialSwapperDefinition.partialdef")
    sw["WorkingReplacementModels"]["Added"] = ["{G}" + model_ids[k] for k in ("BaseModel", "FracturedModel", "DeformedModel")]
    lit = sw["WorkingReplacementsMeshParts"]["ModifiedKeys"][0]["$Value"]
    glowing = ["EmissiveColorable"] + sorted({x for k in ("base", "fractured") for x in lay["parts"][k] if mat_of(x) == "EmissiveColorable"})
    sw["WorkingReplacementsMeshParts"]["ModifiedKeys"] = [{"$Key": x, "$Value": lit} for x in glowing]
    sw["BrightnessMultiplier"] = light_glow
    # the turret's compositions gain the light's components (server: the light, its toggle with the grid's lights;
    # client: the light, its render, the swap; the turret has its render adapter already), under the tags the game's
    # point lights give them
    sc = manip("TractorTurret_ServerComposition.partialdef")
    keyed_insert(sc["Components"], LIGHT_KEY, {"Definition": ID["PointLight"], "Type": POINT_LIGHT_TYPE})
    keyed_insert(sc["Components"], TOGGLE_KEY, {"Definition": None, "Type": TOGGLE_TYPE})
    tag_slots(sc, [("LightComponent", LIGHT_KEY), ("ToggleWithLightsServerComponent", TOGGLE_KEY)])
    cc = manip("TractorTurret_ClientComposition.partialdef")
    keyed_insert(cc["Components"], LIGHT_KEY, {"Definition": ID["PointLight"], "Type": POINT_LIGHT_TYPE})
    keyed_insert(cc["Components"], RENDER_KEY, {"Definition": POINT_LIGHT_RENDER, "Type": RENDER_TYPE})
    keyed_insert(cc["Components"], SWAPPER_KEY, {"Definition": ID["Swapper"], "Type": SWAPPER_TYPE})
    tag_slots(cc, [("LightComponent", LIGHT_KEY), ("LightRenderComponent", RENDER_KEY)])
    # the orb spins while the turret works (on and powered), as a gyroscope's sphere: the gyroscopes' animation
    # controller (in both compositions, as theirs) in place of the turret's fixed-weapon animator, which lets the turret's
    # parts move only while it fires (and it never fires)
    remove_inherited(cc["Components"], FIXED_ANIMATOR[0])
    ts = cc.setdefault("TagSlots", {"$DeltaEncoded": True, "RemovedKeys": [], "ModifiedKeys": []})
    ts["ModifiedKeys"] = [x for x in ts.get("ModifiedKeys", []) if x["$Key"] != FIXED_ANIMATOR[1]]
    ts.setdefault("RemovedKeys", []).append(FIXED_ANIMATOR[1])
    for comp in (sc, cc):
        keyed_insert(comp["Components"], ANIMATION_KEY, {"Definition": None, "Type": ANIMATION_TYPE})
        tag_slots(comp, [("FunctionalBlockAnimationControllerComponent", ANIMATION_KEY)])
    # and its prefabs, the light's starting colour and brightness (the Interior Light's)
    light_ob = {"$Type": "Game2:Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights.LightObjectBuilder",
                "LightBrightness": LIGHT_START, "LightColor": {"X": LIGHT_COLOUR[0], "Y": LIGHT_COLOUR[1], "Z": LIGHT_COLOUR[2], "W": 1}}
    toggle_ob = {"$Type": "Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.Lights.ToggleWithLightsServerComponentObjectBuilder", "CockpitControl": False}
    for name, extra in (("TractorTurret_Server.partialdef", [(LIGHT_KEY, light_ob), (TOGGLE_KEY, toggle_ob), (ANIMATION_KEY, None)]),
                        ("TractorTurret_Client.partialdef", [(LIGHT_KEY, light_ob), (RENDER_KEY, None), (SWAPPER_KEY, None), (ANIMATION_KEY, None)])):
        doc = docs[name][0]
        ent = manip(name)["_entity"]
        ob = ent.get("ObjectBuilders")
        if ob is None:   # (none of its own: its base's keys, and ours after them)
            ob = ent["ObjectBuilders"] = {"$DeltaEncoded": True, "Keys": object_builder_keys(vanilla, doc), "Changed": [], "Removed": []}
        if FIXED_ANIMATOR[0] in ob["Keys"]:   # (the fixed-weapon animator's, gone with it)
            remove_inherited(ob, FIXED_ANIMATOR[0])
        for k, v in extra:
            keyed_insert(ob, k, v)
        if name == "TractorTurret_Server.partialdef":
            # its weapon comes with the gun's round as its own (a rocket's, as the game's turret comes): creative mode never
            # reloads (its ammo unlimited), so it fires the round it comes with (the 05:17 test, rockets)
            key, weapon = weapon_object_builder(vanilla, doc)
            if weapon.get("Projectile") != ROCKET_ROUND:
                raise Fail("the game's rocket turret's weapon doesn't come with a rocket any more: look at make_tractor_turret.py")
            ob["Changed"].append({"Kind": "Update", "Index": ob["Keys"].index(key), "Value": dict(weapon, Projectile=GRAVITY_ROUND)})

    for dst, (doc, key) in docs.items():
        doc["$Bundles"].setdefault("Game2", doc["$Bundles"]["VRage"])   # (the light's object builders are the game's types)
        put(assets / dst, to_json(doc))
        meta(assets / dst, ID[key])

    # ---- the turret view: the game's camera table gives the turret's head the 2.5 m turret's camera
    cams = read_json(vanilla / "System" / "Controller" / "CameraSystem.def")
    if cams["$Value"]["Guid"] != CAMERA_SYSTEM:
        raise Fail("the game's camera system isn't where it was (System/Controller/CameraSystem.def)")
    prefabs = cams["$Value"]["CompositionToCameraPrefabs"].get(V["S2Comp"])
    if not prefabs:
        raise Fail("the game's camera system has no camera for the 2.5 m Rocket Turret's turning part any more")
    name = "TractorTurret_CameraSystem_Override.partialdef"
    put(assets / name, to_json(override(CAMERA_SYSTEM, type_of(cams), {"CompositionToCameraPrefabs": added([(ID["S2Comp"], list(prefabs))])})))
    meta(assets / name, S("override:camera-system"))

    # ---- cost and weight: TIMES the 2.5 m Rocket Turret's (its recipe mix and build time; its mass from its density's
    # curve and its collision's cells, as the game counts them)
    template = read_json(vanilla / "Templates" / "Blocks" / "BaseDefinitions" / "RocketTurretPowerableBlockDefinition.partialdef")["$Value"]["Manipulator"]
    curve = by_guid(vanilla / "Blocks" / "Shared" / "Density", template["Density"])["$Value"]["MassCurveModifier"]
    turret_cells = collision_cells(rt / "Models" / "NonFractured" / "Base" / "RocketTurret250_Base_collision.gltf")
    turret_mass = mass_of(turret_cells, curve)
    mix = by_guid(vanilla / "Blocks" / "RocketTurret", template["Recipe"])["$Value"]
    mix = mix.get("Manipulator") or mix

    def times(items, kind):
        return [{"Key": S(f"recipe:{kind}:{i}"), "Value": {"Item": it["Value"]["Item"], "Amount": it["Value"]["Amount"] * TIMES}}
                for i, it in enumerate(items or [])] or None
    recipe = {"$Bundles": {"Game2": "2.0.1.3813", "System.Runtime": "1.0.0.0", "VRage": "2.0.1.3813"},
              "$Type": "Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockRecipeDefinitionObjectBuilder",
              "$Value": {"Guid": ID["Recipe"], "CriticalItems": (times(mix.get("CriticalItems"), "critical") or [])
                                                               + extra_inputs(vanilla, S, "recipe:critical", TURRET_EXTRA),
                         "OptionalItems": times(mix.get("OptionalItems"), "optional"), "BuildTimePerItem": mix.get("BuildTimePerItem")}}
    put(assets / "TractorTurret_RecipeDefinition.def", to_json(recipe)); meta(assets / "TractorTurret_RecipeDefinition.def", ID["Recipe"])
    n = lay["cells"]
    k = (TIMES * turret_mass - MIN_BLOCK_MASS) / (math.sqrt(n) * math.log10(n))
    density = {"$Bundles": {"Game2": "2.0.1.1811", "System.Runtime": "1.0.0.0", "VRage": "2.0.1.1811"},
               "$Type": "Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.CubeBlockDensityDefinitionObjectBuilder",
               "$Value": {"Guid": ID["Density"], "MassCurveModifier": round(k, 4)}}
    put(assets / "TractorTurret_Density.def", to_json(density)); meta(assets / "TractorTurret_Density.def", ID["Density"])

    # ---- build menu: Weapons, Turrets, its own group
    group = {"$Bundles": {"Game2": "2.3.0.826", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.826"},
             "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockGroupDefinitionObjectBuilder",
             "$Value": {"Guid": ID["Group"], "Name": NAME, "Order": 3,
                        "Subcategories": [{"Key": S("group:subcategory"), "Value": TURRET_SUBCATEGORY}], "BlockKinds": []}}
    put(assets / "TractorTurretBlockGroupDefinition.def", to_json(group)); meta(assets / "TractorTurretBlockGroupDefinition.def", ID["Group"])
    kind = {"$Bundles": {"Game2": "2.3.0.826", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.826"},
            "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockKindDefinitionObjectBuilder",
            "$Value": {"Guid": ID["Kind"], "Name": NAME,
                       # (only how much it lifts and what it picks up; the rules are its script's,
                       # Scripts/Simulation/TractorTurret.cs Take)
                       "Description": f"Lifts up to {projectile('tractor_beam')['maxMassKg'] / 1000:,.0f} t within "
                                      f"{projectile('tractor_beam')['rangeM']:,} m. Grabs loose grids only: not stations or grids "
                                      "joined to one, not piloted grids, not grids another beam holds.",
                       "OrderingPriority": 0, "BlockGroups": [{"Key": S("kind:group"), "Value": ID["Group"]}]}}
    put(assets / "TractorTurretBlockKindDefinition.def", to_json(kind)); meta(assets / "TractorTurretBlockKindDefinition.def", ID["Kind"])

    write_ids(ID, lay, part_ids)

    names = {"292eba9e": "steel plate", "b4216d5c": "steel tube", "13fe6b89": "motor", "828c2c1e": "motherboard"}
    r = recipe["$Value"]
    mix_text = ", ".join(f"{it['Value']['Amount']} {names.get(it['Value']['Item'][:8], it['Value']['Item'])}"
                         for it in (r["CriticalItems"] or []) + (r["OptionalItems"] or []))
    print(f"{NAME} written: {assets} (block {ID['Powerable']}): {n} cells -> density {k:.3f}, {mass_of(n, k):.0f} kg "
          f"({TIMES} x the game's 2.5 m Rocket Turret's {turret_mass:.0f}, {turret_cells} cells); recipe mix {mix_text}; "
          f"aims {lay['min_elevation']} to {lay['max_elevation']} degrees; its light up to {light_top} (the small Interior Light's), from {light_start}, its glow x{light_glow}; "
          f"its orb spins {ORB_SPIN} degrees a second while it works, {ORB_SPIN_FAST} while the beam holds")


if __name__ == "__main__":
    run_main(main)
