#!/usr/bin/env python3
"""Writes the Mech Command Pad's, the Grid Warp Remote's and the Grid Remote's Mod SDK content (sdkmod/GridRobotics/Assets/CommandPad, WarpRemote, GridRemote).

Each is the game's pistol (CharacterTools/Pistol) copied: every definition the pistol has of its own (its binding,
prefabs, compositions, gun, model in the hand, tile, item, its dropped look, its recipe) with ids of the tool's own, its
hands, equip and pose as the pistol's, a model of its own (tools/commandpad/forge_command_pad.py: a small tablet on the
pistol's grip; --warp the remote's).
- The pad: the plugin turns its clicks into orders for the player's mechs (src/GridRobotics/Game/CommandPad.cs: right
  click picks the order, left click gives it), so it never fires: it is loaded with one round of its own, harmless and
  unseen, of an ammo nobody can make (the pistol's magazine copied), so with no plugin it does nothing either.
- The Grid Warp Remote: it fires, one Grid Warp Charge a shot (made at the Gearforge for what a Grid Warp Beacon cost: the
  assault rifle magazine's recipe), the round harmless, unseen and silent; the plugin warps the grid picked where the
  holder looks when one goes (src/GridRobotics/Game/WarpRemote.cs). It comes empty: a reload loads a charge.

Both are made at the Gearforge, in a tab of their own ("Grid Robotics"), for what the pistol costs. The game's tables get
them by Overrides: which item a tool is and which gun is which item (ToolsConfiguration), which ammo its round is
(AmmoDefinitionsConfiguration), what it looks like dropped (FloatingObjectPrefabsConfiguration).

Usage:  blender --background --factory-startup --python tools/commandpad/forge_command_pad.py -- sdkmod/GridRobotics/Assets/CommandPad
        blender --background --factory-startup --python tools/commandpad/forge_command_pad.py -- sdkmod/GridRobotics/Assets/WarpRemote --warp
        python tools/commandpad/make_command_pad.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
"""
import argparse
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_json, read_text, run_main, stable_id, swap, to_json  # noqa: E402

GEARFORGE_TAB = "Grid Robotics"
HERE = ROOT / "tools" / "commandpad"
GAME = ROOT / "src" / "GridRobotics" / "Game"

TOOLS = {
    "pad": dict(
        key="command-pad:", name="Mech Command Pad", description="Orders for your mechs",
        tile=("Hold Alt: the cursor, for its screen's menu (the orders). Left click: pick the mech you look at (or all yours "
              "within 100 m), left click again: give it the order. Right click: the next order."),
        ammo_name="Command Pad Cell", ammo_description="The Mech Command Pad's own (made with it)", ammo_stem="CommandPadCell",
        stem="CommandPad", layout=HERE / "layout.json", plugin=GAME / "CommandPad.cs", plugin_ids=("ClientComp", "ServerComp"),
        clip=2, capacity=2, rpm=120, glow=("EmissiveGreen", "EmissiveGreen.def"), charge_icon=None, silent=True),
    "warp": dict(
        key="warp-remote:", name="Grid Warp Remote", description="Warps your grids in where you look",
        tile=("Hold Alt: the cursor, for its screen's menu (your grids with a Grid Warper). Left click: mark where it comes, "
              "left click again: warp it there (one Grid Warp Charge: two shots). Right click: the next grid. R: list them."),
        ammo_name="Grid Warp Charge", ammo_description="One warp by the Grid Warp Remote", ammo_stem="WarpCharge",
        stem="WarpRemote", layout=HERE / "layout_warp.json", plugin=GAME / "WarpRemote.cs", plugin_ids=("ClientComp", "ServerComp"),
        clip=0, capacity=2, rpm=120, glow=("EmissiveRed", "EmissiveRed.def"), charge_icon="WarpCharge_200.png", silent=True),
    "remote": dict(
        key="grid-remote:", name="Grid Remote", description="Pilots your grids from afar",
        tile=("Hold Alt: the cursor, for its screen's menu (your grids with a Remote Control, an antenna and a seat). Left "
              "click: pick the grid, left click again: take its controls (F lets go). Right click: the next grid. R: list them."),
        ammo_name="Grid Remote Cell", ammo_description="The Grid Remote's own (made with it)", ammo_stem="GridRemoteCell",
        stem="GridRemote", layout=HERE / "layout_remote.json", plugin=GAME / "GridRemote.cs", plugin_ids=("ClientComp", "ServerComp"),
        clip=2, capacity=2, rpm=120, glow=("EmissiveWhite", "EmissiveWhite.def"), charge_icon=None, silent=True),
    "teleport": dict(
        key="teleport-pad:", name="Teleport Pad", description="Teleports you to a Teleporter of yours",
        tile=("Hold Alt: the cursor, for its screen's menu (your Teleporters in the relay network, by their names). Left "
              "click: pick the Teleporter, left click again: teleport there (stand still). Right click: the next one. R: list them."),
        ammo_name="Teleport Pad Cell", ammo_description="The Teleport Pad's own (made with it)", ammo_stem="TeleportPadCell",
        stem="TeleportPad", layout=HERE / "layout_teleport.json", plugin=GAME / "TeleportPad.cs", plugin_ids=("ClientComp", "ServerComp"),
        clip=2, capacity=2, rpm=120, glow=("EmissiveGreen", "EmissiveGreen.def"), charge_icon=None, silent=True),
}

GEARFORGE_CONVERTER = "eef494a8-77e2-4bd9-874d-f61089a6a7a5"
GEARFORGE_OUT = "e5ae1e13-4966-4d98-a0bb-4bf891c6dc86"
GEARFORGE_WEAPONS = "4003f627-1b40-41b6-a3c0-a312d18fa167"
TOOLS_CONFIG = "e4de8d3f-b37e-4427-8fff-0e13a28ff3b7"
AMMO_CONFIG = "07ee91a5-d57d-420e-a5e2-7c912cc26120"
FLOATING_CONFIG = "f26ed8fd-6e7c-48ee-84ed-1d978040ae54"
RIFLE_RECIPE = "3b7fe44f-bcb5-444d-8b1c-9da6985e1a3d"   # the assault rifle magazine's recipe (a Grid Warp Beacon's cost)
# other Grid Robotics recipe lists in its tab (a tab's lists are replaced whole, so they are listed here): the Guided
# Rocket Launcher's (tools/guidedrocket/make_guided_rocket.py)
OTHER_TAB_LISTS = [stable_id("guided-rocket:Recipes")]

# the pistol's own ids (each of its definitions'), each tool's copies get their own
P = dict(
    Binding="48ddc6be-8974-421f-9d13-b02550374b50", ClientPrefab="ddb9539f-d8aa-4cf3-9ae1-46c363cb8055",
    ClientComp="8139484b-aba8-4525-8497-441baed7ddec", ServerPrefab="a063048b-bdc9-4f7c-a5d1-0f77eef376c6",
    ServerComp="edf8bb6d-8710-42bb-ac8d-5f15cbe52a86", Effects="dd2fee47-ac7b-44a5-b2cd-251675228901",
    Controllable="ebb1e098-78cd-470f-9b81-1d098bb43b1b", GunTool="cb059bf6-ee9f-4711-8945-226386ba9f91",
    HandModel="6aabaafa-901f-4b7f-b173-8d84acde8880", Audio="2e1bd08c-128b-4fca-a361-185e0a7bd1da",
    ToolComp="ed13b9f3-863b-44d5-8926-ae51a5260ea5", Tile="6db9ec29-a72c-4070-92e3-0c392276c416",
    ItemBinding="cf847988-c36a-469d-a4d5-cacc148aa3fe", ItemClientPrefab="481ba474-71a1-41cb-96da-a80dff93a320",
    ItemClientComp="d5b297a1-0b55-47d7-8ca4-81db37283fb3", ItemServerPrefab="d6eefd60-32ab-4731-bb93-8b4f304ccaa8",
    ItemServerComp="f0a6a194-1420-4ecb-9a74-fe67c7ccff21", ItemModelComp="aedbb7bb-90ae-48c4-a681-02e9e5ab352b",
    Item="054a0637-0129-4009-a223-8fa95a74ddb0", Recipe="05754496-b140-4739-8de9-33cc193d46a1",
    AmmoItem="00bbce06-a2f3-4ab4-96ed-cb29e76f94ba", Ammo="d3bb4ae0-ee27-4aca-8923-139e5806f445",
    Projectile="5aff4bea-667c-478f-81ab-e72bbb38c97b",
)
PISTOL_MODEL = "121748bb-cc81-41cc-8340-04bbe8c7d8c1"
PISTOL_ICON = "4ffd3f3d-1d49-418c-ad0f-ca1bae4801b1"

# the pistol's files: (where, its file, the pad's: a tool's own with its stem for CommandPad)
FILES = [("", "Pistol.partialdef", "CommandPad.partialdef"),
         ("", "Pistol_Client.partialdef", "CommandPad_Client.partialdef"),
         ("", "Pistol_ClientComposition.partialdef", "CommandPad_ClientComposition.partialdef"),
         ("", "Pistol_ClientGunToolEffectsDefinition.partialdef", "CommandPad_EffectsDefinition.partialdef"),
         ("", "Pistol_Client_GunToolControllableDefinition.def", "CommandPad_GunToolControllableDefinition.def"),
         ("", "Pistol_GunToolDefinition.partialdef", "CommandPad_GunToolDefinition.partialdef"),
         ("", "Pistol_HandToolModelComponentDefinition.partialdef", "CommandPad_HandToolModelComponentDefinition.partialdef"),
         ("", "Pistol_ProjectileWeaponAudioDefinition.partialdef", "CommandPad_ProjectileWeaponAudioDefinition.partialdef"),
         ("", "Pistol_Server.partialdef", "CommandPad_Server.partialdef"),
         ("", "Pistol_ServerComposition.partialdef", "CommandPad_ServerComposition.partialdef"),
         ("", "Pistol_ToolComponentDefinition.partialdef", "CommandPad_ToolComponentDefinition.partialdef"),
         ("", "Pistol_ToolTileDefinition.def", "CommandPad_ToolTileDefinition.def"),
         ("Item", "PistolItem.partialdef", "CommandPadItem.partialdef"),
         ("Item", "PistolItem Base_Client.partialdef", "CommandPadItem_Client.partialdef"),
         ("Item", "PistolItem Base_ClientComposition.partialdef", "CommandPadItem_ClientComposition.partialdef"),
         ("Item", "PistolItem Base_Server.partialdef", "CommandPadItem_Server.partialdef"),
         ("Item", "PistolItem Base_ServerComposition.partialdef", "CommandPadItem_ServerComposition.partialdef"),
         ("Item", "Pistolltem_FloatingObjectModelComponent.partialdef", "CommandPadItem_ModelComponent.partialdef"),
         ("Item", "Pistol_ItemDefinition.def", "CommandPad_Item.def"),
         ("Item", "PistoltemRecipeDefinition.def", "CommandPad_ItemRecipeDefinition.def")]


def override(target, definition_type, manipulator, bundles):
    return {"$Bundles": bundles, "$Type": "VRage:Keen.VRage.ContentPipeline.Definitions.PartialDefinitionDiff",
            "$Value": {"BaseDefinition": target, "PartialDefinitionKind": "Override", "Manipulator": manipulator,
                       "DefinitionType": definition_type, "PriorityOverride": False}}


def added(entries):
    return {"$DeltaEncoded": True, "RemovedKeys": [], "ModifiedKeys": [{"$Key": k, "$Value": v} for k, v in entries]}


def type_of(doc):
    t = doc["$Type"]
    return t[:-len("ObjectBuilder")] if t.endswith("ObjectBuilder") else t


def own(doc):
    v = doc["$Value"]
    return v["Manipulator"]["Guid"] if "Manipulator" in v else v["Guid"]


def ids_of(t):
    """A tool's ids: stable_id(its key + the name), as they always were for the pad."""
    S = lambda name: stable_id(t["key"] + name)   # noqa: E731
    ids = {k: S(k) for k in P} | {"Model": S("Model"), "Icon": S("Icon"), "Folder": S("Folder"), "Recipes": S("Recipes"), "Tab": S("Tab")}
    if t["charge_icon"]:
        ids |= {"AmmoIcon": S("AmmoIcon"), "AmmoRecipe": S("AmmoRecipe")}
    return S, ids


def make_tool(t, vanilla, pistol, tab_lists):
    """Writes one tool's folder; the pad's also the Gearforge's "Grid Robotics" tab, listing tab_lists (each tool's recipes)."""
    stem = t["stem"]
    assets = ROOT / "sdkmod" / "GridRobotics" / "Assets" / stem
    S, ID = ids_of(t)
    forge_cmd = (f"blender --background --factory-startup --python tools/commandpad/forge_command_pad.py -- {assets}"
                 + (" --warp" if t["key"] == "warp-remote:" else " --remote" if t["key"] == "grid-remote:"
                    else " --teleport" if t["key"] == "teleport-pad:" else ""))
    if not t["layout"].exists() or not (assets / f"{stem}.fbx").exists() or not (assets / f"{stem}_800.png").exists():
        raise Fail(f"forge the {t['name']} first: {forge_cmd}")
    if t["charge_icon"] and not (assets / t["charge_icon"]).exists():
        raise Fail(f"{t['charge_icon']} missing: {forge_cmd}")
    plugin = read_text(t["plugin"]) if t["plugin"].exists() else ""
    for k in t["plugin_ids"]:
        if f'new("{ID[k]}")' not in plugin:
            raise Fail(f"{t['plugin'].name} doesn't know the {t['name']}'s {k} ({ID[k]}): set it there")
    lay = read_json(t["layout"])
    written = set()

    def put_doc(name, doc, guid):
        put(assets / name, to_json(doc))
        meta(assets / name, guid)
        written.update((name, name + ".meta"))

    meta(assets, ID["Folder"])
    meta(assets / f"{stem}_800.png", ID["Icon"])
    written.update((f"{stem}_800.png", f"{stem}_800.png.meta"))
    if t["charge_icon"]:
        meta(assets / t["charge_icon"], ID["AmmoIcon"])
        written.update((t["charge_icon"], t["charge_icon"] + ".meta"))

    # ---- its model: the forged levels, the game's materials on their slots
    files = {}
    for f in sorted(assets.iterdir()):
        if f.name.startswith(stem) and f.suffix.lower() in (".fbx", ".gltf"):
            files[f.name] = S("file:" + f.name)
            meta(f, files[f.name])
            written.update((f.name, f.name + ".meta"))
    slots = {"Pistol": next(m["MaterialReference"] for m in read_json(pistol / "Models" / "Pistol.model")["$Value"]["MaterialAssignments"]
                            if m["MaterialName"] == "Pistol")}
    for name, rel in (("PaintedMetalDarker", "PaintedMetalDarker.def"), t["glow"], ("BlackScreen", "BlackScreen/BlackScreen.def")):
        slots[name] = read_json(vanilla / "BlockMaterials" / rel)["$Value"]["Guid"]
    zero = {"X": 0, "Y": 0, "Z": 0}
    levels, used_all = [], set()
    for lod in range(len(lay["materials"])):
        fbx = stem + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"
        if fbx not in files:
            raise Fail(f"{fbx} missing: {forge_cmd}")
        used = lay["materials"][str(lod)]
        used_all.update(used)
        levels.append({"AssetReference": "{G}" + files[fbx], "UsedMaterials": used,
                       "Transformations": {"Translation": zero, "Rotation": zero, "Scale": 1}})
    missing = used_all - set(slots)
    if missing:
        raise Fail(f"no game material for the forge's slots {sorted(missing)}")
    model = {"$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "2.3.0.2610"},
             "$Type": "VRage:Keen.VRage.ContentPipeline.Models.ModelAssetData",
             "$Value": {"MaterialAssignments": [{"MaterialName": n, "MaterialReference": slots[n]} for n in sorted(used_all)],
                        "MaterialStateOverrides": [], "GeometryAssets": levels, "SnapToGrid": False, "SuggestedModelSize": None,
                        "CollisionShapesAsset": {"AssetReference": "{G}" + files[f"{stem}_collision.gltf"], "GroupsByFracture": [],
                                                 "GeneratePreciseCollider": True}}}
    mf = assets / f"{stem}.model"
    if not mf.exists() or read_json(mf) != model:
        put(mf, to_json(model))
    meta(mf, ID["Model"])
    written.update((mf.name, mf.name + ".meta"))

    # ---- the pistol's definitions, ids swapped (its model and icon the tool's)
    mapping = {P[k]: ID[k] for k in P} | {PISTOL_MODEL: ID["Model"], PISTOL_ICON: ID["Icon"]}
    for where, src, dst in FILES:
        dst = dst.replace("CommandPad", stem, 1)
        f = pistol / where / src if where else pistol / src
        if not f.exists():
            raise Fail(f"the game's pistol isn't as it was ({f} missing)")
        doc = json.loads(swap(read_text(f), mapping))
        v = doc["$Value"]
        m = v.get("Manipulator", v)
        if own(doc) not in ID.values():
            raise Fail(f"{src}: its own id isn't one the {t['name']} knows (the pistol changed?)")
        if src == "Pistol_Server.partialdef":   # (loaded with its rounds: the pad one of its own, harmless; the remote none)
            found = False
            for c in m["_entity"]["ObjectBuilders"]["Changed"]:
                val = c.get("Value")
                if isinstance(val, dict) and "LoadedAmmoItem" in val:
                    val.update({"Ammo": t["clip"], "Projectile": ID["Projectile"], "LoadedAmmoType": ID["Ammo"], "LoadedAmmoItem": ID["AmmoItem"]})
                    found = True
            if not found:
                raise Fail("the pistol's server prefab has no loaded ammo any more")
        elif src == "Pistol_GunToolDefinition.partialdef":
            if m.get("Projectile") != ID["Projectile"] or ID["AmmoItem"] not in json.dumps(m["AmmoTypes"]):
                raise Fail("the pistol's gun definition isn't as it was (its round or ammo)")
            m["RoundsPerMinute"] = t["rpm"]
        elif src == "Pistol_ToolComponentDefinition.partialdef":
            m["DisplayName"] = t["name"]   # (its Name, HandPistol, stays: the pistol's hands and poses)
        elif src == "Pistol_ClientGunToolEffectsDefinition.partialdef":
            m["OnFireParticle"] = {"ParticleEffect": None}
        elif src == "Pistol_ProjectileWeaponAudioDefinition.partialdef" and t["silent"]:
            if "OnFireAudio" not in m:
                raise Fail("the pistol's audio has no OnFireAudio any more")
            m["OnFireAudio"] = None   # (no gunshot: the plugin plays the warp's own sound)
        elif src == "Pistol_ToolTileDefinition.def":
            m.update({"Name": t["name"], "Description": t["tile"]})
            m["Subcategories"] = [{"Key": S(f"tile:sub:{i}"), "Value": e["Value"]} for i, e in enumerate(m["Subcategories"])]
        elif src == "Pistol_ItemDefinition.def":
            m.update({"DisplayName": t["name"], "Description": t["description"]})
        elif src == "PistoltemRecipeDefinition.def":
            m["Inputs"] = [{"Key": S(f"recipe:input:{i}"), "Value": dict(e["Value"])} for i, e in enumerate(m["Inputs"])]
            m["Outputs"] = [{"Key": S("recipe:output"), "Value": {"Item": ID["Item"], "Amount": 1}}]
        put_doc(dst, doc, own(doc))
    text = "".join(read_text(assets / dst.replace("CommandPad", stem, 1)) for _, _, dst in FILES)
    for k in P:
        if P[k] in text:
            raise Fail(f"the pistol's own {k} ({P[k]}) is still in the {t['name']}'s definitions")

    # ---- its ammo: the pistol's magazine, ammo and round copied, one round an item; the round harmless and unseen
    a = t["ammo_stem"]
    mag = vanilla / "Items" / "Ammo" / "PistolAmmo" / "PistolMagazineItem.def"
    item = read_json(mag)
    if item["$Value"]["Guid"] != P["AmmoItem"]:
        raise Fail("the pistol's magazine isn't where it was")
    item["$Value"].update({"Guid": ID["AmmoItem"], "DisplayName": t["ammo_name"], "Description": t["ammo_description"], "ExplosiveRisk": 0})
    if t["charge_icon"]:
        item["$Value"]["Icon"] = "{G}" + ID["AmmoIcon"]
    put_doc(f"{a}.def", item, ID["AmmoItem"])
    projectiles = vanilla / "Templates" / "BaseDefinitions" / "Projecticles"
    ammo = read_json(projectiles / "AmmoPistol.def")
    if ammo["$Value"]["Guid"] != P["Ammo"]:
        raise Fail("the pistol's ammo definition isn't where it was")
    ammo["$Value"].update({"Guid": ID["Ammo"], "ProjectileDefinition": ID["Projectile"], "Capacity": t["capacity"]})
    put_doc(f"{a}_AmmoDefinition.def", ammo, ID["Ammo"])
    rnd = read_json(projectiles / "ProjectilePistol.def")
    if rnd["$Value"]["Guid"] != P["Projectile"]:
        raise Fail("the pistol's round isn't where it was")
    rnd["$Value"].update({"Guid": ID["Projectile"], "Range": 0.05, "DamageTypeToDamage": {}, "Impulse": 0, "DeformationCoefficient": 0,
                          "MaximumVoxelHardnessAffected": 0, "AreaEffectsRadius": 0, "DefaultDecal": None, "Visuals": None,
                          "GunshotStimulusIntensityMultiplier": 0, "GunshotStimulusRadiusMultiplier": 0,
                          "ImpactStimulusIntensityMultiplier": 0, "ImpactStimulusRadiusMultiplier": 0})
    put_doc(f"{a}_ProjectileDefinition.def", rnd, ID["Projectile"])
    recipes = [(S("recipes:pad" if t["key"] == "command-pad:" else "recipes:remote"), ID["Recipe"])]   # (the Grid Remote's key: grid-remote:recipes:remote)
    if t["charge_icon"]:   # (made at the Gearforge: a Grid Warp Beacon's cost, the assault rifle magazine's recipe)
        rifle = read_json(vanilla / "Items" / "Ammo" / "RifleMagazine" / "RifleMagazineItemRecipeDefinition.def")
        if rifle["$Value"]["Guid"] != RIFLE_RECIPE:
            raise Fail("the game's assault rifle magazine recipe isn't where it was (Items/Ammo/RifleMagazine)")
        rv = rifle["$Value"]
        rv["Guid"] = ID["AmmoRecipe"]
        rv["Inputs"] = [{"Key": S(f"charge:input:{i}"), "Value": dict(e["Value"])} for i, e in enumerate(rv["Inputs"])]
        rv["Outputs"] = [{"Key": S("charge:output"), "Value": {"Item": ID["AmmoItem"], "Amount": 1}}]
        put_doc(f"{a}_ItemRecipeDefinition.def", rifle, ID["AmmoRecipe"])
        recipes.append((S("recipes:charge"), ID["AmmoRecipe"]))

    # ---- the game's tables
    configs = vanilla / "System" / "Configurations"
    tools = read_json(configs / "ToolsConfiguration.def")
    ammo_cfg = read_json(configs / "AmmoDefinitionsConfiguration.def")
    floating = read_json(configs / "FloatingObjectPrefabsConfiguration.def")
    if (tools["$Value"]["Guid"], ammo_cfg["$Value"]["Guid"], floating["$Value"]["Guid"]) != (TOOLS_CONFIG, AMMO_CONFIG, FLOATING_CONFIG):
        raise Fail("the game's tools, ammo or dropped-item tables aren't where they were")
    if tools["$Value"]["ItemPrefabs"].get(P["ServerPrefab"]) != P["Item"] or tools["$Value"]["GunItems"].get(P["GunTool"]) != P["Item"]:
        raise Fail("the game's tools table isn't as it was (the pistol's entries)")
    put_doc(f"{stem}_Tools_Override.partialdef",
            override(TOOLS_CONFIG, type_of(tools), {"ItemPrefabs": added([(ID["ServerPrefab"], ID["Item"])]),
                                                    "GunItems": added([(ID["GunTool"], ID["Item"])])}, tools["$Bundles"]),
            S("override:tools"))
    put_doc(f"{stem}_AmmoTypes_Override.partialdef",
            override(AMMO_CONFIG, type_of(ammo_cfg), {"AmmoTypes": added([(ID["AmmoItem"], ID["Ammo"])])}, ammo_cfg["$Bundles"]),
            S("override:ammo-types"))
    looks = floating["$Value"]["ItemPrefabs"]
    if looks.get(P["Item"]) != P["ItemServerPrefab"] or P["AmmoItem"] not in looks:
        raise Fail("the dropped pistol's (or its magazine's) look isn't as it was (FloatingObjectPrefabsConfiguration)")
    put_doc(f"{stem}_DroppedLook_Override.partialdef",
            override(FLOATING_CONFIG, type_of(floating), {"ItemPrefabs": added([(ID["Item"], ID["ItemServerPrefab"]),
                                                                                (ID["AmmoItem"], looks[P["AmmoItem"]])])},
                     floating["$Bundles"]),
            S("override:dropped-look"))

    # ---- the Gearforge: its recipes (the tool's, the remote's charge's), in the "Grid Robotics" tab; its output takes them
    forge = vanilla / "Blocks" / "Gearforge" / "250"
    lists = [read_json(f) for f in forge.glob("*.def") if "ItemRecipesDefinition" in read_text(f)]
    weapons = next((d for d in lists if any(e["Value"] == P["Recipe"] for e in d["$Value"]["Recipes"])), None)
    if weapons is None:
        raise Fail("the Gearforge's recipe list with the pistol's wasn't found")
    put_doc(f"{stem}_ItemRecipes.def",
            {"$Bundles": weapons["$Bundles"], "$Type": weapons["$Type"],
             "$Value": {"Guid": ID["Recipes"], "Recipes": [{"Key": k, "Value": r} for k, r in recipes]}}, ID["Recipes"])
    converter = read_json(forge / "Gearforge250_ItemConverterDefinition.partialdef")
    cv = converter["$Value"]
    if cv["Manipulator"]["Guid"] != GEARFORGE_CONVERTER:
        raise Fail("the Gearforge's recipes aren't where they were")
    if tab_lists:   # (the pad's folder holds the tab: one key, every tool's list in it; a tab's lists are replaced whole)
        category = read_json(vanilla / "System" / "ItemConverters" / "Weapons.def")
        if category["$Value"]["Guid"] != GEARFORGE_WEAPONS or not category["$Type"].endswith("ItemConverterRecipeCategoryDefinitionObjectBuilder"):
            raise Fail("the Gearforge's Weapons tab isn't where it was (System/ItemConverters/Weapons.def)")
        put_doc(f"{stem}_GearforgeTab.def",
                {"$Bundles": category["$Bundles"], "$Type": category["$Type"], "$Value": {"Guid": ID["Tab"], "DisplayName": GEARFORGE_TAB}},
                ID["Tab"])
        put_doc(f"{stem}_GearforgeRecipes_Override.partialdef",
                override(GEARFORGE_CONVERTER, cv["DefinitionType"], {"RecipeDefinitions": added([(ID["Tab"], tab_lists)])},
                         converter["$Bundles"]),
                S("override:gearforge-recipes"))
    out = read_json(forge / "Gearforge250_InventoryOutDefinition.partialdef")
    if out["$Value"]["Manipulator"]["Guid"] != GEARFORGE_OUT:
        raise Fail("the Gearforge's output inventory isn't where it was")
    outputs = [ID["Item"]] + ([ID["AmmoItem"]] if t["charge_icon"] else [])
    put_doc(f"{stem}_GearforgeOutput_Override.partialdef",
            override(GEARFORGE_OUT, out["$Value"]["DefinitionType"],
                     {"WhitelistedItems": {"$DeltaEncoded": True, "Removed": [], "Added": outputs}}, out["$Bundles"]),
            S("override:gearforge-output"))

    for f in sorted(assets.iterdir()):
        if f.is_file() and f.name not in written:
            f.unlink()
            print(f"  removed {f.name} (no longer written)")
    print(f"{t['name']} written: {assets} (item {ID['Item']}, its client composition {ID['ClientComp']}, server {ID['ServerComp']}; "
          f"triangles {lay['triangles']}; made at the Gearforge in the '{GEARFORGE_TAB}' tab"
          + (f"; its ammo {t['ammo_name']} {ID['AmmoItem']}" if t["charge_icon"] else "") + ")")


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    vanilla = sdk / "GameData" / "Vanilla" / "Assets"
    pistol = vanilla / "CharacterTools" / "Pistol"
    if not (pistol / "Pistol.partialdef").exists():
        raise Fail(f"Mod SDK game data not found under {sdk}")
    lists = [ids_of(t)[1]["Recipes"] for t in TOOLS.values()] + OTHER_TAB_LISTS
    make_tool(TOOLS["pad"], vanilla, pistol, lists)
    make_tool(TOOLS["warp"], vanilla, pistol, None)
    make_tool(TOOLS["remote"], vanilla, pistol, None)
    make_tool(TOOLS["teleport"], vanilla, pistol, None)


if __name__ == "__main__":
    run_main(main)
