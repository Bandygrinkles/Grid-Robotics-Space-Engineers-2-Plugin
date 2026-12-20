#!/usr/bin/env python3
"""Writes the Gravity Wave Gun's Mod SDK content (sdkmod/GravityWaves/Assets/GravityWaveGun): the gun, its ammo, the
Tractor Beam Ammo, the spark round where the beam holds (sparks.py), and the ids the mod's scripts need
(sdkmod/GravityWaves/Scripts/Simulation/GravityIds.g.cs). Its ids are the mod's own (gwtools.stable_id's "GravityWaves:"
namespace); what the gun does is the mod's scripts' (Scripts/Simulation/GravityGun.cs, Scripts/Client/...).

The Gravity Wave Gun is the game's assault rifle (CharacterTools/Rifle): its definitions copied, ids swapped, its
hands, recoil and reload as they are, but a model of its own (tools/gravity/forge_gravity_gun.py): the rifle in a
futuristic housing with glowing lights, the small gyroscope's orb for its barrel, held in a glowing gimbal ring. The orb
is a part of its own on the gun (as the paint gun's canisters are: a child entity with the game's own rotation
animation, InfiniteRotationAnimationComponent), so it spins about its axle, faster while the beam holds a grid (the
scripts set its speed). The beam leaves from the orb (the model's Barrel dummy moved there). Dropped, the gun shows its
own model too (the orb in place, still).

Its lights and orb come in every colour of PALETTE, as child parts of the gun: the scripts show the one nearest the
wielder's suit colour (a mod's scripts can't recolour a model). Each colour's glow is a material of the mod's own (the
game's green glow, EmissiveGreen, in that colour).

What it fires: its own ammo, Gravity Wave Ammo (the rifle magazine copied, one round a magazine), whose round is the
rifle's made harmless and unseen (no damage, no push, no dents, no decal, no tracer or impact effects, no noise to
NPCs). Each round fired is a grab (or a let-go); the scripts draw the beam. It fires slower (RATE a minute), its shot
sounds as the game's debug gun's, and it has no muzzle flash. The Tractor Beam Ammo is the same round for the Tractor
Beam Turret, with the rocket ammo's icon and look.

Both are made at the Gearforge, in a tab of their own, "Gravity Waves", with the Tractor Beam Ammo (a list of their
recipes under a new tab, by an Override of the Gearforge's recipes, so no other mod's Weapons tab replaces them; its
output inventory takes them): the gun for what the assault rifle costs plus a Gravity Core and Platinum Electrodes, the
ammo for what its magazine costs plus a Platinum Electrode and Gold Thread. The game's tables get them by Overrides too:
which item each tool is and which gun is which item (ToolsConfiguration), which ammo an item is
(AmmoDefinitionsConfiguration), and what each looks like dropped (FloatingObjectPrefabsConfiguration). Icons: a render
of the gun (the forge's) and the rifle magazine's, tinted (tools/gravity/tint_icons.py).

Usage:  blender --background --factory-startup --python tools/gravity/forge_gravity_gun.py -- sdkmod/GravityWaves/Assets/GravityWaveGun
        python tools/gravity/tint_icons.py
        python tools/gravity/make_gravity_gun.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
Then build it: python tools/build_content.py sdkmod/GravityWaves [--publish <the game's Mods folder>/GravityWaves].
"""
import argparse
import copy
import json
import math
import struct
import sys
import zlib
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
sys.path.insert(0, str(Path(__file__).resolve().parent))
from gwtools import ROOT, Fail, find_sdk, meta, projectile, put, read_json, read_text, run_main, stable_id, to_json  # noqa: E402
from sparks import write_sparks  # noqa: E402

# its names
GUN_NAME, AMMO_NAME = "Gravity Wave Gun", "Gravity Wave Ammo"
# the Tractor Beam Turret's own ammo: the gun's ammo (its round, its one-shot clip, its recipe), its own item, the game's
# rocket ammo's icon and dropped look
TRACTOR_AMMO_NAME = "Tractor Beam Ammo"
ROCKET_AMMO = "Items/Ammo/Missile/RocketLauncherAmmo.def"   # the game's rocket ammo (its item: its icon)
# the ammo's descriptions, short enough for the Gearforge to show whole (about 50 letters; the gun's was cut off)
GUN_AMMO_DESCRIPTION = "One grab a shot, for the Gravity Wave Gun"
TRACTOR_AMMO_DESCRIPTION = "One grab a shot, for the Tractor Beam Turret"
CLIP = 1  # rounds a magazine (a clip): one shot, a grab, then a reload (the rifle's 30)
PROJECT = ROOT / "sdkmod" / "GravityWaves"   # the mod's SDK project
IDS_CS = PROJECT / "Scripts" / "Simulation" / "GravityIds.g.cs"   # the ids the scripts know the gun by
RATE = projectile("gravity_wave_gun")["roundsPerMinute"]   # rounds a minute (the projectiles sheet's; the rifle's 600)
SHOT_SOUND = "event:/SFX/Tool/DebugGunShot"  # the game's debug gun's shot
GEARFORGE_CONVERTER = "eef494a8-77e2-4bd9-874d-f61089a6a7a5"   # what the Gearforge makes (its recipe lists)
GEARFORGE_OUT = "e5ae1e13-4966-4d98-a0bb-4bf891c6dc86"     # its output inventory (what it may hold)
GEARFORGE_WEAPONS = "4003f627-1b40-41b6-a3c0-a312d18fa167"  # its Weapons tab (System/ItemConverters/Weapons.def)
GEARFORGE_TAB = "Gravity Waves"   # the Gearforge tab of its own: the gun, its ammo, the Tractor Beam Ammo
TOOLS_CONFIG = "e4de8d3f-b37e-4427-8fff-0e13a28ff3b7"      # the game's tools table (tool prefab -> item, gun -> item)
AMMO_CONFIG = "07ee91a5-d57d-420e-a5e2-7c912cc26120"       # the game's table of which ammo an item is
FLOATING_CONFIG = "f26ed8fd-6e7c-48ee-84ed-1d978040ae54"   # what an item looks like dropped
# the gun's own model (tools/gravity/forge_gravity_gun.py writes it and tools/gravity/layout.json)
FORGE_LAYOUT = ROOT / "tools" / "gravity" / "layout.json"
MODELS = {"gun": "GravityWaveGun", "glow": "GravityWaveGun_Glow", "orb": "GravityWaveGun_Orb", "item": "GravityWaveGun_Item"}
# (in the hand without its lights, its lights alone, its orb, dropped)
COLLISION = "GravityWaveGun_collision.gltf"
GLOW = "GravityGlow"                 # the glowing parts' material (the forge's slot name)
GLOW_LINE = "GravityGlowLine"        # the thin lights' (the forge's: the same material, their own slot)
GLOW_SRGB = (156, 255, 0)            # its colour: the gravity generator's green (the game's green glow's own, EmissiveGreen)
GLOW_EMISSIVITY = 60                 # how brightly it glows (the game's green glow: 80)
# The lights in the wielder's suit colour (Gravity Waves): a mod's scripts can't recolour a model (the game makes its
# runtime materials in its renderer, VRage.Render, out of their reach), so the gun carries its lights
# (GravityWaveGun_Glow) and its orb in each of these colours, as parts of its own, and the mod's script shows the one
# nearest the wielder's suit colour at full strength, the others kept far out of sight (Scripts/Client/
# GravityGunLights.cs). The first is the gun's own green: in place with no script, and for a black suit. The suit menu's
# colours at full strength are white (its greys), gold, blue, a pale green and red; the rest are for the paint palette's:
# the hue circle's saturated colours and the palest (mint, sky). The script matches by hue and saturation (the suit).
#
# The rest of the wheel: the first 14 as they were (their files and ids kept), then the colours the wheel was missing,
# each at least 0.2 from any colour before it (on the wheel the script matches on: hue the angle, saturation the distance
# from the white middle): the full colours every 15 degrees, then softer rings (0.75 saturation every 30 degrees, 0.5
# every 30, pastels 0.25 every 60). The farthest any colour is from its nearest: 0.26 (it was 0.45: a pastel pink suit
# took white). The Tractor Beam Turret's glow takes the same palette (tools/tractor/make_tractor_turret.py).
PALETTE = (("Green", GLOW_SRGB), ("Emerald", (40, 255, 90)), ("Mint", (150, 255, 170)), ("White", (255, 255, 255)),
           ("Red", (255, 32, 32)), ("Orange", (255, 120, 24)), ("Gold", (255, 196, 48)), ("Yellow", (255, 240, 40)),
           ("Cyan", (0, 230, 255)), ("Sky", (110, 160, 255)), ("Blue", (30, 120, 255)), ("Violet", (120, 80, 255)),
           ("Purple", (190, 60, 255)), ("Pink", (255, 70, 190)),
           # the full colours between those (hue in degrees)
           ("Leaf", (64, 255, 0)), ("TrueGreen", (0, 255, 0)), ("Spring", (0, 255, 128)), ("Seafoam", (0, 255, 191)),   # 105-165
           ("Ultramarine", (0, 0, 255)), ("Indigo", (64, 0, 255)), ("Iris", (128, 0, 255)), ("Amethyst", (191, 0, 255)),   # 240-285
           ("Magenta", (255, 0, 255)), ("Fuchsia", (255, 0, 191)), ("Rose", (255, 0, 128)), ("Crimson", (255, 0, 64)),   # 300-345
           # softer: 0.75 saturation
           ("SoftVermilion", (255, 112, 64)), ("SoftCitron", (207, 255, 64)), ("SoftLeaf", (112, 255, 64)),
           ("SoftSeafoam", (64, 255, 207)), ("SoftCerulean", (64, 207, 255)), ("SoftCrimson", (255, 64, 112)),
           # pale: 0.5
           ("PaleRed", (255, 128, 128)), ("PaleTangerine", (255, 191, 128)), ("PaleYellow", (255, 255, 128)),
           ("PaleChartreuse", (191, 255, 128)), ("PaleAqua", (128, 255, 255)), ("PaleUltramarine", (128, 128, 255)),
           ("PaleIris", (191, 128, 255)), ("PaleMagenta", (255, 128, 255)), ("PaleRose", (255, 128, 191)),
           # pastel: 0.25
           ("PastelTangerine", (255, 223, 191)), ("PastelChartreuse", (223, 255, 191)), ("PastelAzure", (191, 223, 255)),
           ("PastelIris", (223, 191, 255)), ("PastelRose", (255, 191, 223)))
HIDDEN = (0.0, -5000.0, 0.0)   # m, the gun's own axes: where the colours not shown are kept (far below, out of sight)
ORB_SPIN = 90                        # the orb's spin, degrees a second (the gyroscope's: 100)
ORB_SPIN_FAST = 540                  # its spin while the beam holds a grid (the scripts set it: GravityGunClient.cs)
ORB_SPINUP, ORB_SPINDOWN = 360, 180  # how fast it speeds up, slows down (degrees a second, a second)
PAINT_GUN = ("CharacterTools", "PaintGun")   # its canisters spin as the orb does: the orb's definitions are theirs
RIFLE_MODEL = "86637bc5-a80c-49b5-a8bf-ada7917416eb"   # the rifle's model (the dropped rifle's look shows it too)
HIERARCHY = "e58b8f69-45da-40d4-82b0-f1a82564a53a"     # a prefab's hierarchy (its children: Templates/BasePrefab_Client.def)
# the dropped rifle's look (CharacterTools/Rifle/Items: a floating object's binding, prefabs, compositions and model
# component), copied for the gun's own
ITEM_LOOK = dict(Binding="d161a667-25bb-4058-a7cd-391ed659d0f9", ServerPrefab="151ad1c3-e0d8-4346-833c-91234cf09dc5",
                 ServerComp="9c9e2bf4-7d66-40e0-ac09-8fbbeac31c15", ClientPrefab="86a4ef9c-5b6a-443e-aaad-bc4ebf977363",
                 ClientComp="d72fc3a7-ceff-4a0e-843c-0fc25b8ea415", ModelComp="67599566-4430-4008-92b2-b7b5e4fc03c2")
ITEM_FILES = {"RifleItem.partialdef": "GravityWaveGunItem.partialdef",
              "RifleItem Base_Server.partialdef": "GravityWaveGunItem_Server.partialdef",
              "RifleItem Base_ServerComposition.partialdef": "GravityWaveGunItem_ServerComposition.partialdef",
              "RifleItem Base_Client.partialdef": "GravityWaveGunItem_Client.partialdef",
              "RifleItem Base_ClientComposition.partialdef": "GravityWaveGunItem_ClientComposition.partialdef",
              "RifleItem_FloatingObjectModelComponent.partialdef": "GravityWaveGunItem_ModelComponent.partialdef"}
# the game's materials on the models' slots: where their ids are read from
MATERIAL_MODELS = (("CharacterTools", "Rifle", "Models", "RifleIronSight", "RifleIronSight.model"),
                   ("Blocks", "Gyroscopes", "Gyroscopes", "50", "Models", "NonFractured", "S3 - Sphere", "Gyroscope50_S3_Sphere.model"))
MATERIAL_DEFS = ("PaintedMetalDarker", "PaintedMetalGrey", "Chrome")   # (BlockMaterials/<name>.def)
# the glass over the gun's sunk lights (forge_gravity_gun.py v7; its slot is still called "WindowGlass"): the game's clear
# glass (BlockMaterials/ClearGlass.def), what the game's own lights behind glass wear (the Corner Light's cover over its
# glow, the gyroscope's dome over its orb). v10; ClearGlass's Fresnel is tight (0.001), as the game's lights' covers are
MATERIAL_FILES = {"WindowGlass": "ClearGlass"}
UNLOCK_LOD0 = {"VRage:Keen.VRage.ContentPipeline.Models.ModelAssetSettings": {
    "UnlockLOD0TriangleLimits": True, "UnlockAllLODTriangleLimits": False, "UnlockHigherLODMaterialLimits": False,
    "UnlockMaterialLimits": False, "UnlockMeshPartLimits": False, "UnlockColliderLimits": False,
    "UnlockFracturesLimits": False, "UnlockLODCountLimits": False}}   # (the game's own metas carry these)
# the rifle's own ids (the copies start from these)
V = dict(
    Binding="e91e7d11-8181-4ffe-85c5-b890cfb2eb34", ServerPrefab="eb2e3c27-2542-4274-adfc-a1c82dab9b47",
    ServerComp="c74f053c-b013-4e62-82b5-16a17bf6e822", ClientPrefab="5a7b2926-8141-4b3f-9d45-9c9aebc47611",
    ClientComp=None, GunTool="15598221-dc91-4fd4-9a16-9fb00c9bb90b", Controllable="1f2f3f17-4b97-4b34-b70b-097891ea5dab",
    Audio="c5bb0ace-736d-408d-9357-6c5df3daa131", Effects="6159c5f2-cd80-4202-9caa-817647eed978",
    Tile="6cd26304-7e61-4529-a072-e970bda99d55", GunItem="759a8207-9953-4b2d-bd78-8ec3d2e6fe8c",
    GunRecipe="c4c9a667-1e4c-4a80-bf50-0928352631d7",
    AmmoItem="64ceb520-d2f0-433f-88fa-5ddc900b5f60", AmmoRecipe="3b7fe44f-bcb5-444d-8b1c-9da6985e1a3d",
    Ammo="c95b8a8b-4741-4147-99ad-2a8f4b500a05", Projectile="12953d5b-2c87-4f9b-8375-edbe4b25fbdb",
    HandModel="32a9d71e-9385-4b85-b4c0-17cbcd317c3e",
)
S = lambda part: stable_id("gravity-gun:" + part)   # noqa: E731
ID = {k: S(k) for k in V} | {"GunIcon": S("GunIcon"), "AmmoIcon": S("AmmoIcon"), "Recipes": S("Recipes"), "Folder": S("Folder"),
                             "OrbModel": S("orb:Model"), "OrbSpin": S("orb:Spin"), "OrbComposite": S("orb:Composite"),
                             "Glow": S("glow:Material"), "GlowTexture": S("glow:Texture"), "GlowImage": S("glow:Image")}


def override(target: str, definition_type: str, manipulator: dict, bundles: dict) -> dict:
    """An Override partial definition: additions to one of the game's own definitions (its tables)."""
    return {"$Bundles": bundles, "$Type": "VRage:Keen.VRage.ContentPipeline.Definitions.PartialDefinitionDiff",
            "$Value": {"BaseDefinition": target, "PartialDefinitionKind": "Override", "Manipulator": manipulator,
                       "DefinitionType": definition_type, "PriorityOverride": False}}


def added(entries) -> dict:
    """A dictionary's added entries [(key, value)], as a partial definition writes them."""
    return {"$DeltaEncoded": True, "RemovedKeys": [], "ModifiedKeys": [{"$Key": k, "$Value": v} for k, v in entries]}


def type_of(doc):
    t = doc["$Type"]
    return t[:-len("ObjectBuilder")] if t.endswith("ObjectBuilder") else t


def swapped(text: str, mapping: dict) -> str:
    for a, b in mapping.items():
        if a:
            text = text.replace(a, b)
    return text


def solid_png(width, height, rgb) -> bytes:
    """A PNG of one colour (8-bit RGB)."""
    row = b"\x00" + bytes(rgb) * width
    raw = row * height

    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))


def luminance(srgb) -> float:
    """A colour's luminance (its light, 0..1, from its sRGB)."""
    lin = [(c / 255) / 12.92 if c / 255 <= 0.04045 else ((c / 255 + 0.055) / 1.055) ** 2.4 for c in srgb]
    return 0.2126 * lin[0] + 0.7152 * lin[1] + 0.0722 * lin[2]


def lift(srgb) -> float:
    """How much more brightly a colour's lights glow than the green's (at one brightness a red suit's glow was much
    dimmer than the green's and hard to see by day): at least half the green's
    light, at most four times as bright, never dimmer."""
    return min(4.0, max(1.0, 0.5 * luminance(GLOW_SRGB) / max(luminance(srgb), 0.01)))


def write_glows(vanilla: Path, assets: Path, put_doc, written: set) -> dict:
    """The lights' materials, one per colour of the palette: the game's green glow (BlockMaterials/EmissiveGreen: its
    colour texture from a PNG, its emissive mask) in the colour, darker colours brighter (lift). The first colour's
    keeps the files and ids the gun's glow always had (the dropped gun wears it). Returns each colour's material id."""
    green = vanilla / "BlockMaterials"
    mat0 = read_json(green / "EmissiveGreen.def")
    cm0 = read_json(green / "EmissiveGreen" / "EmissiveGreen_cm.comptex")
    picture = next((s["Texture"] for s in cm0["$Value"]["PresetModel"]["TextureSourceModels"] if s.get("Texture")), None)
    if not picture or mat0["$Value"]["ColorMetalTexture"] != "{G}35c041c2-d0bb-4478-9bad-afa35c0c5b10":
        raise Fail("the game's green glow isn't as it was (BlockMaterials/EmissiveGreen)")
    ids = {}
    for k, (name, srgb) in enumerate(PALETTE):
        first = k == 0
        stem = "GravityGlow" if first else f"GravityGlow_{name}"
        image, texture, material = ((ID["GlowImage"], ID["GlowTexture"], ID["Glow"]) if first
                                    else (S(f"glow:{name}:Image"), S(f"glow:{name}:Texture"), S(f"glow:{name}:Material")))
        png = solid_png(64, 64, srgb)
        path = assets / f"{stem}.png"
        if not path.exists() or path.read_bytes() != png:
            path.write_bytes(png)
        meta(path, image)
        written.update((path.name, path.name + ".meta"))
        cm = copy.deepcopy(cm0)
        for s in cm["$Value"]["PresetModel"]["TextureSourceModels"]:
            if s.get("Texture") == picture:
                s["Texture"] = "{G}" + image
        put_doc(f"{stem}_cm.comptex", cm, texture)
        mat = copy.deepcopy(mat0)
        mat["$Value"].update({"Guid": material, "ColorMetalTexture": "{G}" + texture,
                              "EmissivityMultiplier": round(GLOW_EMISSIVITY * lift(srgb), 1)})
        put_doc(f"{stem}.def", mat, material)
        ids[name] = material
    return ids


def write_models(vanilla: Path, assets: Path, lay: dict, glows: dict, written: set) -> dict:
    """The forged models' files (their metas) and the .model files: the game's materials on their slots, the gun's (and
    the dropped gun's) first level unlocked where it is over the SDK's limit (the rifle's own detail, as the rifle's
    is); the lights' and the orb's one per colour of the palette (their glowing slots in that colour's material: one
    forged model each, shared). Returns the models' ids (the lights' and the orb's by colour name)."""
    files = {}
    for f in sorted(assets.iterdir()):
        if f.name.startswith("GravityWaveGun") and f.suffix.lower() in (".fbx", ".gltf"):
            files[f.name] = S("model:" + f.name)
            meta(f, files[f.name])
            written.update((f.name, f.name + ".meta"))
    materials = {GLOW: glows[PALETTE[0][0]], GLOW_LINE: glows[PALETTE[0][0]]}
    for parts in MATERIAL_MODELS:
        for m in read_json(vanilla.joinpath(*parts))["$Value"]["MaterialAssignments"]:
            materials.setdefault(m["MaterialName"], m["MaterialReference"])
    for name in MATERIAL_DEFS:
        materials[name] = read_json(vanilla / "BlockMaterials" / f"{name}.def")["$Value"]["Guid"]
    for name, file in MATERIAL_FILES.items():
        materials[name] = read_json(vanilla / "BlockMaterials" / f"{file}.def")["$Value"]["Guid"]
    zero = {"X": 0, "Y": 0, "Z": 0}
    ids = {}
    for key, stem in MODELS.items():
        used = lay["materials"][key]
        levels = []
        for lod in range(len(used)):
            fbx = stem + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"
            if fbx not in files:
                raise Fail(f"{fbx} missing: forge the gun again (tools/gravity/forge_gravity_gun.py)")
            levels.append({"AssetReference": "{G}" + files[fbx], "UsedMaterials": used[str(lod)],
                           "Transformations": {"Translation": zero, "Rotation": zero, "Scale": 1}})
        collision = files.get(COLLISION) if key in ("gun", "item") else None
        over = lay["triangles"][key][0] > lay["plans"][key]["limits"][0]
        for k, name in enumerate([n for n, _ in PALETTE] if key in ("glow", "orb") else [None]):
            slots = dict(materials)
            if name is not None:
                slots[GLOW] = slots[GLOW_LINE] = glows[name]
            assigns = []
            for n in sorted({m for lod in used.values() for m in lod}):
                if n not in slots:
                    raise Fail(f"no game material for the slot {n} (the forge's {stem})")
                assigns.append({"MaterialName": n, "MaterialReference": slots[n]})
            model = {
                "$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "2.3.0.2610"},
                "$Type": "VRage:Keen.VRage.ContentPipeline.Models.ModelAssetData",
                "$Value": {"MaterialAssignments": assigns, "MaterialStateOverrides": [], "GeometryAssets": levels,
                           "SnapToGrid": False, "SuggestedModelSize": None,
                           "CollisionShapesAsset": {"AssetReference": "{G}" + collision if collision else None, "GroupsByFracture": [],
                                                    "GeneratePreciseCollider": True}},
            }
            first = k == 0
            f = assets / ((stem if first else f"{stem}_{name}") + ".model")
            if not f.exists() or read_json(f) != model:   # (keep the builder's own copy when nothing changed)
                put(f, to_json(model))
            mid = S("model:" + key) if first else S(f"model:{key}:{name}")
            meta(f, mid, UNLOCK_LOD0 if over else None)
            written.update((f.name, f.name + ".meta"))
            if name is None:
                ids[key] = mid
            else:
                ids.setdefault(key, {})[name] = mid
    return ids


def write_parts(vanilla: Path, lay: dict, models: dict, put_doc) -> tuple:
    """The gun's parts of its own, each a child entity of its client prefab, as the paint gun's canisters are
    (PaintGun_FrontCanister: a composite of a model, its render, a child transform and the game's rotation animation):
    - its orb: the canister's composite, its spin about its axle (at the variable speed's end while the beam holds);
    - its lights (GravityWaveGun_Glow): the canister's composite without the spin, and not the tool's shadow (the gun's
      own model casts that);
    each in every colour of the palette: the first colour's (the gun's own green) in place, the others far out of sight
    (HIDDEN), for the mod's script to show the one nearest the wielder's suit colour (moving a child moves its model:
    the game's render follows its relative transform; the spin turns only its orientation). Returns the children (key,
    entry) for the gun's client prefab and the parts' composites' ids ({"orb": [...], "glow": [...]}, the palette's
    order)."""
    pg = vanilla.joinpath(*PAINT_GUN)
    mc0 = read_json(pg / "PaintGun_FrontCanister_Client_ModelComponentDefinition.def")
    spin = read_json(pg / "PaintGun_FrontCanister_Client_InfiniteRotationAnimationDefinition.def")
    spin["$Value"].update({"Guid": ID["OrbSpin"], "RotationAxis": dict(zip("XYZ", lay["orb_axis"])), "AngularSpeed": ORB_SPIN,
                           "AngularSpeedup": ORB_SPINUP, "AngularSlowdown": ORB_SPINDOWN,
                           "VariableAngularInterpolatedSpeed": ORB_SPIN_FAST})
    put_doc("GravityWaveGun_Orb_SpinDefinition.def", spin, ID["OrbSpin"])
    comp0 = read_json(pg / "PaintGun_FrontCanister.def")
    canister = comp0["$Value"]["Guid"]
    kinds0 = {c["Value"]["Type"].rsplit(".", 1)[-1]: c for c in comp0["$Value"]["Components"]}
    if "ModelComponent" not in kinds0 or "InfiniteRotationAnimationComponent" not in kinds0:
        raise Fail("the paint gun's front canister isn't as it was (its model and its spin)")
    unlit = {kinds0[k]["Key"] for k in ("InfiniteRotationAnimationComponent", "ModelComponentToConfigurableModelRenderConfiguratorComponent")
             if k in kinds0}   # (the lights' parts go without these)
    client = read_json(pg / "PaintGun_Client.partialdef")
    child0 = None
    for c in client["$Value"]["Manipulator"]["_entity"]["ObjectBuilders"]["Changed"]:
        val = c.get("Value")
        if isinstance(val, dict) and val.get("$Type", "").endswith("HierarchyComponentObjectBuilder"):
            child0 = next((copy.deepcopy(k["Value"]) for k in val["Children"]["Changed"] if k["Value"].get("Definition") == canister), None)
    if child0 is None:
        raise Fail("the paint gun's client prefab isn't as it was (its front canister)")
    children, ids = [], {"orb": [], "glow": []}
    for part in ("orb", "glow"):
        for k, (name, _) in enumerate(PALETTE):
            first = k == 0
            if part == "orb":
                mc_id = ID["OrbModel"] if first else S(f"orb:{name}:Model")
                comp_id = ID["OrbComposite"] if first else S(f"orb:{name}:Composite")
                stem = "GravityWaveGun_Orb" if first else f"GravityWaveGun_Orb_{name}"
                key = S("orb:child") if first else S(f"orb:{name}:child")
                home = lay["orb"]
            else:
                mc_id, comp_id = S(f"glow:{name}:ModelComponent"), S(f"glow:{name}:Composite")
                stem = f"GravityWaveGun_Glow_{name}"
                key = S(f"glow:{name}:child")
                home = [0.0, 0.0, 0.0]
            mc = copy.deepcopy(mc0)
            mc["$Value"].update({"Guid": mc_id, "Model": "{G}" + models[part][name], "Dummies": []})
            put_doc(f"{stem}_ModelComponentDefinition.def", mc, mc_id)
            comp = copy.deepcopy(comp0)
            v = comp["$Value"]
            if part == "glow":
                v["Components"] = [c for c in v["Components"] if c["Key"] not in unlit]
                v["TagSlots"] = [s for s in v["TagSlots"] if s["$Value"] not in unlit]
            kinds = {c["Value"]["Type"].rsplit(".", 1)[-1]: c["Value"] for c in v["Components"]}
            kinds["ModelComponent"]["Definition"] = mc_id
            if part == "orb":
                kinds["InfiniteRotationAnimationComponent"]["Definition"] = ID["OrbSpin"]
            v["Guid"] = comp_id
            put_doc(f"{stem}_Composite.def", comp, comp_id)
            child = copy.deepcopy(child0)
            if part == "glow":
                child["ObjectBuilders"] = [ob for ob in child["ObjectBuilders"] if ob["Key"] not in unlit]
            at = list(home) if first else [h + d for h, d in zip(home, HIDDEN)]
            child.update({"$ObjectId": len(children), "Definition": comp_id, "DebugName": f"Gravity{part.title()}{name}"})
            placed = False
            for ob in child["ObjectBuilders"]:
                val = ob["Value"]
                if isinstance(val, dict) and val.get("$Type", "").endswith("ChildTransformComponentObjectBuilder"):
                    val["TransformWithEulerHint"]["Transform"].update({"Position": dict(zip("XYZ", at)),
                                                                       "Orientation": {"X": 0, "Y": 0, "Z": 0, "W": 1}})
                    placed = True
            if not placed:
                raise Fail("the paint gun's front canister has no place of its own (a child transform) any more")
            children.append((key, child))
            ids[part].append(comp_id)
    return children, ids


def write_ids(sparks: dict, parts: dict):
    """The ids the mod's scripts know the gun by (Scripts/Simulation/GravityIds.g.cs): its compositions (the server's
    and the client's entity of the gun in hand: Entity.GetComposition().Guid), its items, its round, the spark round;
    the palette its lights and orb come in, their parts' compositions, the orb's place, where the hidden ones are kept."""
    lines = [
        "// Written by tools/gravity/make_gravity_gun.py: the ids of the Gravity Wave Gun's content. Don't edit.",
        "using System;",
        "",
        "namespace GravityWaves;",
        "",
        "/// <summary>The Gravity Wave Gun's content's ids (tools/gravity/make_gravity_gun.py).</summary>",
        "public static class GravityIds",
        "{",
    ]
    for name, value, what in (("GunServerComposition", ID["ServerComp"], "the gun in hand, in the server's scene"),
                              ("GunClientComposition", ID["ClientComp"], "the gun in hand, in a client's scene"),
                              ("GunItem", ID["GunItem"], "the gun as an item"),
                              ("AmmoItem", ID["AmmoItem"], "its ammo"),
                              ("Round", ID["Projectile"], "its own round (harmless, unseen)"),
                              ("SparkRound", sparks["Round"], "the spark round fired into the grip (sparks.py)")):
        lines += [f"    /// <summary>{what}</summary>", f'    public static readonly Guid {name} = new("{value}");', ""]
    bx, by, bz = read_json(FORGE_LAYOUT)["barrel"]   # (the model's Barrel dummy: the orb's front, where the beam leaves)
    lines += ["    /// <summary>where the beam leaves the gun, in its model's axes (the orb's front: the forge's barrel)</summary>",
              f"    public const float BarrelX = {bx}f, BarrelY = {by}f, BarrelZ = {bz}f;", ""]
    ox, oy, oz = read_json(FORGE_LAYOUT)["orb"]
    hx, hy, hz = HIDDEN
    lines += ["    /// <summary>the colours the gun's lights and orb come in (sRGB as 0xRRGGBB; the first its own green, in place",
              "    /// with no suit colour to take)</summary>",
              "    public static readonly int[] Palette = { " + ", ".join(f"0x{r:02X}{g:02X}{b:02X}" for _, (r, g, b) in PALETTE) + " };",
              "",
              "    /// <summary>the palette's names (the log's)</summary>",
              "    public static readonly string[] PaletteNames = { " + ", ".join(f'"{n}"' for n, _ in PALETTE) + " };",
              "",
              "    /// <summary>the gun's lights in each colour: its parts' compositions (children of the gun in a client's scene)</summary>",
              "    public static readonly Guid[] GlowParts = { " + ", ".join(f'new("{g}")' for g in parts["glow"]) + " };",
              "",
              "    /// <summary>its orb in each colour (its parts' compositions)</summary>",
              "    public static readonly Guid[] OrbParts = { " + ", ".join(f'new("{g}")' for g in parts["orb"]) + " };",
              "",
              "    /// <summary>where the orb sits on the gun, in its model's axes</summary>",
              f"    public const float OrbX = {ox}f, OrbY = {oy}f, OrbZ = {oz}f;",
              "",
              "    /// <summary>where the colours not shown are kept (m, in the gun's axes: far out of sight)</summary>",
              f"    public const float HiddenX = {hx}f, HiddenY = {hy}f, HiddenZ = {hz}f;", "}"]
    put(IDS_CS, "\n".join(lines) + "\n")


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

# its description at the Gearforge and in the inventory; and what its recipe and its ammo's take besides the rifle's and
# the rifle magazine's (the game's gold wire is its Gold Thread)
GUN_DESCRIPTION = "Clang Be With You"
GUN_EXTRA = [("GravityCore", 1), ("PlatinumElectrode", 2)]
AMMO_EXTRA = [("PlatinumElectrode", 1), ("GoldThread", 2)]


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    vanilla = sdk / "GameData" / "Vanilla" / "Assets"
    rifle = vanilla / "CharacterTools" / "Rifle"
    if not (rifle / "Rifle.partialdef").exists():
        raise Fail(f"Mod SDK game data not found under {sdk}")
    assets = PROJECT / "Assets" / "GravityWaveGun"
    if not FORGE_LAYOUT.exists() or not (assets / "GravityWaveGun.fbx").exists() or not (assets / "GravityWaveGun_800.png").exists():
        raise Fail("forge the gun first: blender --background --factory-startup --python tools/gravity/forge_gravity_gun.py -- "
                   + str(assets))
    if not (assets / "GravityWaveAmmo_200.png").exists():
        raise Fail("GravityWaveAmmo_200.png missing: run python tools/gravity/tint_icons.py first")
    lay = read_json(FORGE_LAYOUT)
    meta(assets, ID["Folder"])
    meta(assets / "GravityWaveGun_800.png", ID["GunIcon"])
    meta(assets / "GravityWaveAmmo_200.png", ID["AmmoIcon"])

    written = set()

    def put_doc(name, doc, guid):
        put(assets / name, to_json(doc))
        meta(assets / name, guid)
        written.update((name, name + ".meta"))

    def own(doc):
        v = doc["$Value"]
        return v["Manipulator"]["Guid"] if "Manipulator" in v else v["Guid"]

    # the rifle's client composition: its id, found through its client prefab
    client = read_json(rifle / "Rifle_Client.partialdef")
    V["ClientComp"] = client["$Value"]["Manipulator"]["_entity"]["Definition"]
    if read_json(rifle / "Rifle.partialdef")["$Value"]["Manipulator"]["Guid"] != V["Binding"]:
        raise Fail("the game's rifle isn't where it was (CharacterTools/Rifle)")
    mapping = {V[k]: ID[k] for k in V}

    # ---- its own model: the glowing material, the forged models, the orb as a spinning part of its own
    glows = write_glows(vanilla, assets, put_doc, written)
    models = write_models(vanilla, assets, lay, glows, written)
    parts, part_ids = write_parts(vanilla, lay, models, put_doc)
    hand = read_json(rifle / "Rifle_HandToolModelComponentDefinition.partialdef")
    hm = hand["$Value"]["Manipulator"]
    if hm["Guid"] != V["HandModel"] or hm["Model"] != "{G}" + RIFLE_MODEL:
        raise Fail("the rifle's model in the hand isn't as it was (Rifle_HandToolModelComponentDefinition)")
    hm.update({"Guid": ID["HandModel"], "Model": "{G}" + models["gun"]})
    barrel = [c["Value"] for c in hm["Dummies"]["Changed"] if isinstance(c.get("Value"), dict) and c["Value"].get("Name") == "Barrel"]
    if len(barrel) != 1:
        raise Fail("the rifle's model in the hand has no Barrel dummy as it had")
    barrel[0]["Transform"]["Transform"]["Position"] = dict(zip("XYZ", lay["barrel"]))   # (the beam leaves from the orb)
    put_doc("GravityWaveGun_HandToolModelComponentDefinition.partialdef", hand, ID["HandModel"])

    # ---- the gun: the rifle's binding, prefabs and compositions, ids swapped (its shared parts stay the rifle's; its
    # model in the hand is its own)
    for src, dst in (("Rifle.partialdef", "GravityWaveGun.partialdef"),
                     ("Rifle_Server.partialdef", "GravityWaveGun_Server.partialdef"),
                     ("Rifle_ServerComposition.partialdef", "GravityWaveGun_ServerComposition.partialdef"),
                     ("Rifle_Client.partialdef", "GravityWaveGun_Client.partialdef"),
                     ("Rifle_ClientComposition.partialdef", "GravityWaveGun_ClientComposition.partialdef")):
        doc = json.loads(swapped(read_text(rifle / src), mapping))
        if dst == "GravityWaveGun_Server.partialdef":   # (it comes loaded with a magazine of its own ammo)
            for c in doc["$Value"]["Manipulator"]["_entity"]["ObjectBuilders"]["Changed"]:
                if isinstance(c.get("Value"), dict) and "LoadedAmmoItem" in c["Value"]:
                    c["Value"].update({"Projectile": ID["Projectile"], "LoadedAmmoType": ID["Ammo"], "LoadedAmmoItem": ID["AmmoItem"],
                                       "Ammo": CLIP})
        if dst == "GravityWaveGun_Client.partialdef":   # (its orb and its lights: child entities, as the paint gun's canisters are)
            obs = doc["$Value"]["Manipulator"]["_entity"]["ObjectBuilders"]
            if obs["Keys"][1] != HIERARCHY or any(c["Index"] == 1 for c in obs["Changed"]):
                raise Fail("the rifle's client prefab isn't as it was (its hierarchy, where the orb goes)")
            obs["Changed"].append({"Kind": "Update", "Index": 1, "Value": {
                "$Type": "VRage:Keen.VRage.Core.Game.Components.HierarchyComponentObjectBuilder",
                "Children": {"$DeltaEncoded": True, "Keys": [key for key, _ in parts],
                             "Changed": [{"Kind": "Insert", "Index": i, "Value": child} for i, (_, child) in enumerate(parts)],
                             "Removed": []}}})
            obs["Changed"].sort(key=lambda c: c["Index"])
        put_doc(dst, doc, own(doc))

    # its gun definition: its own ammo and round, slower
    gun = json.loads(swapped(read_text(rifle / "Rifle_GunToolDefinition.partialdef"), mapping))
    gm = gun["$Value"]["Manipulator"]
    gm["RoundsPerMinute"] = RATE
    if ID["AmmoItem"] not in json.dumps(gm["AmmoTypes"]) or gm["Projectile"] != ID["Projectile"]:
        raise Fail("the rifle's gun definition isn't as it was (its ammo or round)")
    put_doc("GravityWaveGun_GunToolDefinition.partialdef", gun, ID["GunTool"])
    # its controllable, audio and effects
    ctrl = read_json(rifle / "Rifle_Client_GunToolControllableDefinition.def")
    ctrl["$Value"]["Guid"] = ID["Controllable"]
    put_doc("GravityWaveGun_GunToolControllableDefinition.def", ctrl, ID["Controllable"])
    audio = read_json(rifle / "Rifle_ProjectileWeaponAudioDefinition.partialdef")
    audio["$Value"]["Manipulator"].update({"Guid": ID["Audio"], "OnFireAudio": SHOT_SOUND})
    put_doc("GravityWaveGun_ProjectileWeaponAudioDefinition.partialdef", audio, ID["Audio"])
    fx = read_json(rifle / "Rifle_ClientGunToolEffectsDefinition.partialdef")
    fx["$Value"]["Manipulator"].update({"Guid": ID["Effects"], "OnFireParticle": {"ParticleEffect": None}})
    put_doc("GravityWaveGun_EffectsDefinition.partialdef", fx, ID["Effects"])
    # its hotbar tile (the toolbar screen's weapons, beside the rifle)
    tile = read_json(rifle / "Rifle_ToolTileDefinition.def")
    tv = tile["$Value"]
    tv.update({"Guid": ID["Tile"], "Name": GUN_NAME, "ToolPrefab": ID["ServerPrefab"], "Icon": "{G}" + ID["GunIcon"],
               "Description": "Left click: a gravity beam to the loose grid in your sights, 40 m away at most, with "
                              "whatever is jointed to it (up to 70 t in 1 g, 2200 t in space; not stations, not piloted "
                              "grids); it holds them as you aim. Click again to let go. Hold right click and W/S push or "
                              "pull it, A/D turn it, Q/E roll it, Shift + W/S tip it."})
    tv["Subcategories"] = [{"Key": S(f"tile:sub:{i}"), "Value": e["Value"]} for i, e in enumerate(tv["Subcategories"])]
    put_doc("GravityWaveGun_ToolTileDefinition.def", tile, ID["Tile"])
    # the gun as an item, and its recipe (the rifle's)
    item = read_json(rifle / "Items" / "Rifle_ItemDefinition.def")
    item["$Value"].update({"Guid": ID["GunItem"], "DisplayName": GUN_NAME, "Icon": "{G}" + ID["GunIcon"],
                           "Description": GUN_DESCRIPTION})
    put_doc("GravityWaveGun_Item.def", item, ID["GunItem"])
    recipe = read_json(rifle / "Items" / "RifleItemRecipeDefinition.def")
    if recipe["$Value"]["Guid"] != V["GunRecipe"]:
        raise Fail("the rifle's recipe isn't where it was")
    recipe["$Value"]["Guid"] = ID["GunRecipe"]
    recipe["$Value"]["Inputs"] = [{"Key": S(f"gun:input:{i}"), "Value": dict(e["Value"])} for i, e in enumerate(recipe["$Value"]["Inputs"])]
    recipe["$Value"]["Inputs"] += extra_inputs(vanilla, S, "gun:input", GUN_EXTRA)   # (and its gravity: GUN_EXTRA)
    recipe["$Value"]["Outputs"] = [{"Key": S("gun:output"), "Value": {"Item": ID["GunItem"], "Amount": 1}}]
    put_doc("GravityWaveGun_ItemRecipeDefinition.def", recipe, ID["GunRecipe"])

    # ---- its ammo: the rifle magazine copied, firing a harmless, unseen round
    mag = vanilla / "Items" / "Ammo" / "RifleMagazine"
    ammo_item = read_json(mag / "RifleMagazineItem.def")
    if ammo_item["$Value"]["Guid"] != V["AmmoItem"]:
        raise Fail("the rifle magazine isn't where it was")
    ammo_item["$Value"].update({"Guid": ID["AmmoItem"], "DisplayName": AMMO_NAME, "Icon": "{G}" + ID["AmmoIcon"],
                                "Description": GUN_AMMO_DESCRIPTION, "ExplosiveRisk": 0})
    put_doc("GravityWaveAmmo.def", ammo_item, ID["AmmoItem"])
    ammo_recipe = read_json(mag / "RifleMagazineItemRecipeDefinition.def")
    ammo_recipe["$Value"]["Guid"] = ID["AmmoRecipe"]
    ammo_recipe["$Value"]["Inputs"] = [{"Key": S(f"ammo:input:{i}"), "Value": dict(e["Value"])} for i, e in enumerate(ammo_recipe["$Value"]["Inputs"])]
    ammo_recipe["$Value"]["Inputs"] += extra_inputs(vanilla, S, "ammo:input", AMMO_EXTRA)   # (AMMO_EXTRA)
    ammo_recipe["$Value"]["Outputs"] = [{"Key": S("ammo:output"), "Value": {"Item": ID["AmmoItem"], "Amount": 1}}]
    put_doc("GravityWaveAmmo_ItemRecipeDefinition.def", ammo_recipe, ID["AmmoRecipe"])
    projectiles = vanilla / "Templates" / "BaseDefinitions" / "Projecticles"
    ammo = read_json(projectiles / "AmmoRifle.def")
    if ammo["$Value"]["Guid"] != V["Ammo"]:
        raise Fail("the rifle's ammo definition isn't where it was")
    ammo["$Value"].update({"Guid": ID["Ammo"], "ProjectileDefinition": ID["Projectile"], "ExplosiveRisk": 0, "Capacity": CLIP})
    put_doc("GravityWaveAmmo_AmmoDefinition.def", ammo, ID["Ammo"])
    # the Tractor Beam Turret's ammo: the gun's (item, recipe with its cost, one-shot clip and harmless round), its own
    # ids, the game's rocket ammo's icon
    rocket_ammo = read_json(vanilla / ROCKET_AMMO)["$Value"]
    if not rocket_ammo.get("Icon"):
        raise Fail(f"the game's rocket ammo has no icon any more ({ROCKET_AMMO})")
    t_item = copy.deepcopy(ammo_item)
    t_item["$Value"].update({"Guid": S("TractorAmmoItem"), "DisplayName": TRACTOR_AMMO_NAME, "Icon": rocket_ammo["Icon"],
                             "Description": TRACTOR_AMMO_DESCRIPTION})
    put_doc("TractorBeamAmmo.def", t_item, S("TractorAmmoItem"))
    t_recipe = copy.deepcopy(ammo_recipe)
    t_recipe["$Value"]["Guid"] = S("TractorAmmoRecipe")
    t_recipe["$Value"]["Inputs"] = [{"Key": S(f"tractor-ammo:input:{i}"), "Value": dict(e["Value"])} for i, e in enumerate(ammo_recipe["$Value"]["Inputs"])]
    t_recipe["$Value"]["Outputs"] = [{"Key": S("tractor-ammo:output"), "Value": {"Item": S("TractorAmmoItem"), "Amount": 1}}]
    put_doc("TractorBeamAmmo_ItemRecipeDefinition.def", t_recipe, S("TractorAmmoRecipe"))
    t_ammo = copy.deepcopy(ammo)
    t_ammo["$Value"]["Guid"] = S("TractorAmmo")
    put_doc("TractorBeamAmmo_AmmoDefinition.def", t_ammo, S("TractorAmmo"))
    rnd = read_json(projectiles / "ProjectileRifle.def")
    if rnd["$Value"]["Guid"] != V["Projectile"]:
        raise Fail("the rifle's round isn't where it was")
    # (its reach 5 cm. The scripts find what the beam takes with their own sweeps, not with it: it only has to be fired, a
    # round spent)
    rnd["$Value"].update({"Guid": ID["Projectile"], "Range": 0.05, "DamageTypeToDamage": {}, "Impulse": 0, "DeformationCoefficient": 0,
                          "MaximumVoxelHardnessAffected": 0, "AreaEffectsRadius": 0, "DefaultDecal": None, "Visuals": None,
                          "GunshotStimulusIntensityMultiplier": 0, "GunshotStimulusRadiusMultiplier": 0,
                          "ImpactStimulusIntensityMultiplier": 0, "ImpactStimulusRadiusMultiplier": 0})
    put_doc("GravityWaveAmmo_ProjectileDefinition.def", rnd, ID["Projectile"])

    # ---- the game's tables (Overrides: additions)
    configs = vanilla / "System" / "Configurations"
    tools = read_json(configs / "ToolsConfiguration.def")
    ammo_cfg = read_json(configs / "AmmoDefinitionsConfiguration.def")
    floating = read_json(configs / "FloatingObjectPrefabsConfiguration.def")
    if (tools["$Value"]["Guid"], ammo_cfg["$Value"]["Guid"], floating["$Value"]["Guid"]) != (TOOLS_CONFIG, AMMO_CONFIG, FLOATING_CONFIG):
        raise Fail("the game's tools, ammo or dropped-item tables aren't where they were (System/Configurations)")
    if tools["$Value"]["ItemPrefabs"].get(V["ServerPrefab"]) != V["GunItem"] or tools["$Value"]["GunItems"].get(V["GunTool"]) != V["GunItem"]:
        raise Fail("the game's tools table isn't as it was (the rifle's entries)")
    put_doc("GravityWave_Tools_Override.partialdef",
            override(TOOLS_CONFIG, type_of(tools), {"ItemPrefabs": added([(ID["ServerPrefab"], ID["GunItem"])]),
                                                    "GunItems": added([(ID["GunTool"], ID["GunItem"])])}, tools["$Bundles"]),
            S("override:tools"))
    put_doc("GravityWave_AmmoTypes_Override.partialdef",
            override(AMMO_CONFIG, type_of(ammo_cfg), {"AmmoTypes": added([(ID["AmmoItem"], ID["Ammo"]),
                                                                          (S("TractorAmmoItem"), S("TractorAmmo"))])}, ammo_cfg["$Bundles"]),
            S("override:ammo-types"))
    looks = floating["$Value"]["ItemPrefabs"]
    if looks.get(V["GunItem"]) != ITEM_LOOK["ServerPrefab"]:
        raise Fail("the dropped rifle's look isn't as it was (FloatingObjectPrefabsConfiguration)")
    if rocket_ammo["Guid"] not in looks:
        raise Fail("the dropped rocket ammo's look isn't in the game's table (FloatingObjectPrefabsConfiguration)")
    item_map = {ITEM_LOOK[k]: S("item:" + k) for k in ITEM_LOOK} | {RIFLE_MODEL: models["item"]}
    for src, dst in ITEM_FILES.items():   # (the dropped gun: the dropped rifle's look, its own model)
        doc = json.loads(swapped(read_text(rifle / "Items" / src), item_map))
        put_doc(dst, doc, own(doc))
    put_doc("GravityWave_DroppedLook_Override.partialdef",
            override(FLOATING_CONFIG, type_of(floating), {"ItemPrefabs": added([(ID["GunItem"], S("item:ServerPrefab")),
                                                                                (ID["AmmoItem"], looks[V["AmmoItem"]]),
                                                                                (S("TractorAmmoItem"), looks[rocket_ammo["Guid"]])])},
                     floating["$Bundles"]),
            S("override:dropped-look"))

    # the Gearforge: a tab of its own ("Gravity Waves") with a list of the gun's and both ammo's recipes. Not in the
    # game's Weapons tab any more: a tab's recipe lists are one value, and an override replaces it whole, so of two mods
    # adding to the same tab the one loaded last wins. A tab of its own is no other mod's to replace (the game makes a tab
    # of each of the Gearforge's categories: ProductionLibraryViewModel)
    forge = vanilla / "Blocks" / "Gearforge" / "250"
    lists = [read_json(f) for f in forge.glob("*.def") if "ItemRecipesDefinition" in read_text(f)]
    weapons = next((d for d in lists if any(e["Value"] == V["GunRecipe"] for e in d["$Value"]["Recipes"])), None)
    if weapons is None:
        raise Fail("the Gearforge's weapon recipes (the list with the rifle's) weren't found")
    put_doc("GravityWave_ItemRecipes.def",
            {"$Bundles": weapons["$Bundles"], "$Type": weapons["$Type"],
             "$Value": {"Guid": ID["Recipes"], "Recipes": [{"Key": S("recipes:gun"), "Value": ID["GunRecipe"]},
                                                           {"Key": S("recipes:ammo"), "Value": ID["AmmoRecipe"]},
                                                           {"Key": S("recipes:tractor-ammo"), "Value": S("TractorAmmoRecipe")}]}},
            ID["Recipes"])
    converter = read_json(forge / "Gearforge250_ItemConverterDefinition.partialdef")
    cv = converter["$Value"]
    if cv["Manipulator"]["Guid"] != GEARFORGE_CONVERTER:
        raise Fail("the Gearforge's recipes aren't where they were")
    tabs = {e["$Key"]: e["$Value"] for e in cv["Manipulator"]["RecipeDefinitions"]["ModifiedKeys"]}
    if weapons["$Value"]["Guid"] not in tabs.get(GEARFORGE_WEAPONS, []):
        raise Fail("the Gearforge's tabs aren't as they were (its Weapons tab, with the rifle's recipes)")
    category = read_json(vanilla / "System" / "ItemConverters" / "Weapons.def")   # (a tab: its name, the Weapons tab's kind)
    if category["$Value"]["Guid"] != GEARFORGE_WEAPONS or not category["$Type"].endswith("ItemConverterRecipeCategoryDefinitionObjectBuilder"):
        raise Fail("the Gearforge's Weapons tab isn't where it was (System/ItemConverters/Weapons.def)")
    put_doc("GravityWave_GearforgeTab.def",
            {"$Bundles": category["$Bundles"], "$Type": category["$Type"], "$Value": {"Guid": S("gearforge:tab"), "DisplayName": GEARFORGE_TAB}},
            S("gearforge:tab"))
    put_doc("GravityWave_GearforgeRecipes_Override.partialdef",
            override(GEARFORGE_CONVERTER, cv["DefinitionType"],
                     {"RecipeDefinitions": added([(S("gearforge:tab"), [ID["Recipes"]])])}, converter["$Bundles"]),
            S("override:gearforge-recipes"))
    out = read_json(forge / "Gearforge250_InventoryOutDefinition.partialdef")
    if out["$Value"]["Manipulator"]["Guid"] != GEARFORGE_OUT:
        raise Fail("the Gearforge's output inventory isn't where it was")
    put_doc("GravityWave_GearforgeOutput_Override.partialdef",
            override(GEARFORGE_OUT, out["$Value"]["DefinitionType"],
                     {"WhitelistedItems": {"$DeltaEncoded": True, "Removed": [], "Added": [ID["GunItem"], ID["AmmoItem"], S("TractorAmmoItem")]}},
                     out["$Bundles"]),
            S("override:gearforge-output"))

    # ---- the sparks where the beam holds: a harmless round the scripts fire into the grip (sparks.py)
    sparks = write_sparks(vanilla, put_doc, S)
    write_ids(sparks, part_ids)

    written.update(("GravityWaveGun_800.png", "GravityWaveGun_800.png.meta", "GravityWaveAmmo_200.png", "GravityWaveAmmo_200.png.meta"))
    for f in sorted(assets.iterdir()):
        if f.is_file() and f.name not in written:
            f.unlink()
            print(f"  removed {f.name} (no longer written)")
    print(f"Gravity Wave Gun written: {assets} (gun {ID['GunItem']}, its controllable {ID['Controllable']}, ammo {ID['AmmoItem']}; "
          f"{RATE} rounds a minute; made at the Gearforge in its own '{GEARFORGE_TAB}' tab; "
          f"its spark round {sparks['Round']} (the welder's sparks, one-shot, {sparks['Effect']}); "
          f"its models {models['gun']} (in the hand), {models['orb']} (its orb, spinning: {ORB_SPIN} to {ORB_SPIN_FAST} degrees a second), "
          f"{models['item']} (dropped))")


if __name__ == "__main__":
    run_main(main)
