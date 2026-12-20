#!/usr/bin/env python3
"""Writes the Elbow Joint's Mod SDK content (sdkmod/GridRobotics/Assets/ElbowJoint) next to its forged models.

One block can't hold two joints (the game takes a block's first pivot for all its joints), so a size is four blocks, the
game's rotor and hinge (their definitions copied, ids swapped) on the forged models (tools/elbow/forge_elbow.py):
  Elbow Joint       the rotor (spin), placed by the player; builds its Rotor Head
  Elbow Rotor Head  the turntable
  Elbow Hinge       the hinge (bend, -90 to 90 degrees) on the turntable; builds its Hinge Head. The plugin (Game/ElbowJoint.cs,
                    feature elbow_joints) adds it to the turntable's grid as the Joint builds the turntable; without the
                    plugin it is placed on the turntable by hand.
  Elbow Hinge Head  the knuckle and the mount plate on top
Each head is a top of its own type (only its own base takes it). Their costs are the game's rotor's and hinge's.
Build menu: Mechanical, an Elbow Joints section: one card (+), its four blocks as variants, each in both sizes.

Usage:  blender --background --factory-startup --python tools/elbow/forge_elbow.py -- sdkmod/GridRobotics/Assets/ElbowJoint
        python tools/elbow/make_elbow.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
Then build with build.py.
"""
import argparse
import base64
import json
import math
import re
import struct
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_json, read_text, run_main, stable_id, swap, to_json  # noqa: E402
from rmblock import CELL, block_space, vec  # noqa: E402

S = lambda name: stable_id("elbow-joint:" + name)   # noqa: E731
SIZES = ("250", "50")
BLOCKS = {   # ours: the game's block it copies (folder, stem), its name, its mount faces, its card's place
    "Joint": ("Rotor", "Rotor{n}", "Elbow Joint", "Down", 1),
    "Hinge": ("Hinge", "Hinge{n}", "Elbow Hinge", "Down", 2),
    "RotorHead": ("Rotor", "RotorHead{n}", "Elbow Rotor Head", "Up", 3),
    "HingeHead": ("Hinge", "HingeHead{n}", "Elbow Hinge Head", "Up", 4),
}
ABOUT = {
    "Joint": " • Rotor - spins; a hinge on top bends\n • Builds its turntable, the Elbow Hinge on it and that hinge's head "
             "(Grid Robotics' plugin adds the hinge; without it, place an Elbow Hinge on the turntable)",
    "Hinge": " • Hinge - bends -90 to 90 degrees\n • Sits on an Elbow Joint's turntable (the Elbow Joint builds it there); builds its head",
    "RotorHead": " • The Elbow Joint's turntable (the Elbow Joint builds it; Attach Top takes one)",
    "HingeHead": " • The Elbow Hinge's head: build on its top plate (the Elbow Hinge builds it; Attach Top takes one)",
}
HEADS = {"RotorHead": "Joint", "HingeHead": "Hinge"}   # each head: its base
# the two with controls, as the Control Panel and HUD name them: one elbow's spin and bend, side by side in the panel's list
# (the plugin lists the hinge in the Joint's grid)
PANEL_NAMES = {"Joint": "Elbow Joint (Spin)", "Hinge": "Elbow Joint (Bend)"}
LIMITS = (-90.0, 90.0)
MECHANICAL = "aaae53c0-fd61-4c1b-bc68-b50b37df36f7"     # build menu: Mechanical (the game's Rotors and Hinges sections' category)
PIVOT = "b80cb7d1-126f-406e-a1c7-6410109f3c1d"           # the joints' pivot dummies' type
PORT = "29d45e5b-2ddf-4ba5-9031-885260550947"            # conveyor ports
EFFECTS = "e9f28118-a0cf-4c6c-b6ad-2e0719e6cf5a"         # effect places
TOP_COMPONENT = "6efd460b-fcaa-4b63-88ea-81c589123e29"   # a head's MechanicalTopComponent (its top definition: its type)
TOPS = {"RotorHead": ("RotorHead_MechanicalTopDefinition.def", "6a37a00e-fd44-4a65-bef5-4f3ac9d8d6cb", "RotorTop.def"),
        "HingeHead": ("HingeHead_MechanicalTopDefinition.def", "c694cfe6-d7a0-4e50-9cfa-b892a97c0e4a", "HingeTop.def")}
H = 0.70710677
UP_FACING = ({"X": H, "Y": 0, "Z": 0, "W": H}, vec(90, 0, 0))      # a dummy's forward turned up (the rotor's pivot, top ports)
BEND_AXIS = ({"X": 0, "Y": H, "Z": 0, "W": H}, vec(0, 90, 0))      # the bend's pivot: its axis along the block's X
PLUGIN = ROOT / "src" / "GridRobotics" / "Game" / "ElbowJoint.cs"
KINDS_OF_MODEL = {"base": "", "fractured": "_Fractured", "deformed": "_Deformed"}
DECAL_SOURCES = ("RocketTurret/250/Models/NonFractured/Base/RocketTurret250_Base.model",   # (the game's models carrying its
                 "GatlingTurret/600/Models/NonFractured/Base/GatlingTurret600_Base.model",   # decal atlases' materials: the
                 "GatlingTurret/600/Models/Deformed/GatlingTurret600_Deformed.model")       # same in every model kind)
UNLOCK_MATERIALS = {"VRage:Keen.VRage.ContentPipeline.Models.ModelAssetSettings": {
    "UnlockLOD0TriangleLimits": False, "UnlockAllLODTriangleLimits": False, "UnlockHigherLODMaterialLimits": False,
    "UnlockMaterialLimits": True, "UnlockMeshPartLimits": False, "UnlockColliderLimits": False,
    "UnlockFracturesLimits": False, "UnlockLODCountLimits": False}}   # (the game's own metas carry these)


def material_limit(edge, lod, lods, broken):
    """The Mod SDK's most materials for a model's level (ModelLimitsChecker.GetMaxMaterialCount, decompiled): its last
    level 1, a broken model 32, by its longest edge over 2 m 18/18/12/7, 0.5 to 2 m 8/8/6/4, smaller 4/3 (taken a hair
    stricter here: an edge of just 0.5 m may come out smaller in its numbers)."""
    if lod == lods - 1:
        return 1
    if broken:
        return 32
    row = (18, 18, 12, 7, 1) if edge > 2.001 else (8, 8, 6, 4, 1) if edge >= 0.501 else (4, 3, 1)
    return row[min(lod, len(row) - 1)]


def manip(doc):
    v = doc["$Value"]
    return v["Manipulator"] if "Manipulator" in v else v


def cell_set(gltf: Path, skip_mounts=True) -> set:
    """The cells of the 0.25 m grid a block's collision overlaps, as the game counts them (rmblock.collision_cells')."""
    g = read_json(gltf)
    bins = [base64.b64decode(b["uri"].split(",", 1)[1]) for b in g["buffers"]]

    def accessor(i):
        a = g["accessors"][i]
        v = g["bufferViews"][a["bufferView"]]
        off = v.get("byteOffset", 0) + a.get("byteOffset", 0)
        if a["type"] == "VEC3":
            return [struct.unpack_from("<3f", bins[v["buffer"]], off + 12 * k) for k in range(a["count"])]
        return [struct.unpack_from("<H", bins[v["buffer"]], off + 2 * k)[0] for k in range(a["count"])]

    cells, eps = set(), 1e-4
    for node in g["nodes"]:
        if "mesh" not in node or (skip_mounts and node.get("name", "").startswith("Mountpoints")):
            continue
        prim = g["meshes"][node["mesh"]]["primitives"][0]
        pts = accessor(prim["attributes"]["POSITION"])
        idx = accessor(prim["indices"])
        centre = [sum(p[i] for p in pts) / len(pts) for i in range(3)]
        planes = []
        for k in range(0, len(idx), 3):
            a, b, c = pts[idx[k]], pts[idx[k + 1]], pts[idx[k + 2]]
            u, w = [b[i] - a[i] for i in range(3)], [c[i] - a[i] for i in range(3)]
            n = [u[1] * w[2] - u[2] * w[1], u[2] * w[0] - u[0] * w[2], u[0] * w[1] - u[1] * w[0]]
            ln = math.sqrt(sum(x * x for x in n))
            if ln < 1e-9:
                continue
            n = [x / ln for x in n]
            d = sum(n[i] * a[i] for i in range(3))
            if sum(n[i] * centre[i] for i in range(3)) > d:
                n, d = [-x for x in n], -d
            planes.append((n, d))
        lo = [min(p[i] for p in pts) for i in range(3)]
        hi = [max(p[i] for p in pts) for i in range(3)]
        for ix in range(math.floor(lo[0] / CELL), math.ceil(hi[0] / CELL)):
            for iy in range(math.floor(lo[1] / CELL), math.ceil(hi[1] / CELL)):
                for iz in range(math.floor(lo[2] / CELL), math.ceil(hi[2] / CELL)):
                    c0 = (ix * CELL, iy * CELL, iz * CELL)
                    if any(c0[i] + CELL <= lo[i] + eps or c0[i] >= hi[i] - eps for i in range(3)):
                        continue
                    corners = [(c0[0] + x * CELL, c0[1] + y * CELL, c0[2] + z * CELL) for x in (0, 1) for y in (0, 1) for z in (0, 1)]
                    if any(all(sum(n[i] * p[i] for i in range(3)) - d >= -eps for p in corners) for n, d in planes):
                        continue
                    cells.add((ix, iy, iz))
    return cells


def mount_heights(gltf: Path, node) -> set:
    """The heights (glTF Y, block up) of a mount face's corners."""
    g = read_json(gltf)
    bins = [base64.b64decode(b["uri"].split(",", 1)[1]) for b in g["buffers"]]
    a = g["accessors"][g["meshes"][node["mesh"]]["primitives"][0]["attributes"]["POSITION"]]
    v = g["bufferViews"][a["bufferView"]]
    off = v.get("byteOffset", 0) + a.get("byteOffset", 0)
    return {round(struct.unpack_from("<3f", bins[v["buffer"]], off + 12 * k)[1], 4) for k in range(a["count"])}


def islands(cells: set) -> int:
    left, count = set(cells), 0
    while left:
        count += 1
        todo = [left.pop()]
        while todo:
            x, y, z = todo.pop()
            for d in ((1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)):
                q = (x + d[0], y + d[1], z + d[2])
                if q in left:
                    left.remove(q)
                    todo.append(q)
    return count


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    vanilla = sdk / "GameData" / "Vanilla" / "Assets"
    if not (vanilla / "Blocks" / "Rotor" / "250" / "Rotor250.partialdef").exists():
        raise Fail(f"Mod SDK game data not found under {sdk}")
    assets = ROOT / "sdkmod" / "GridRobotics" / "Assets" / "ElbowJoint"
    layout_file = ROOT / "tools" / "elbow" / "layout.json"
    if not (assets / "Elbow250_Joint.fbx").exists() or not layout_file.exists():
        raise Fail(f"forge it first: blender --background --factory-startup --python tools/elbow/forge_elbow.py -- {assets}")
    lay = read_json(layout_file)
    meta(assets, S("Folder"))
    written = set()

    def put_def(name, doc, guid):
        put(assets / name, to_json(doc))
        meta(assets / name, guid)
        written.update((name, name + ".meta"))

    # ---- the forged files' metas (each size's own models; the 2.5 m icons for both)
    files = {}
    for f in sorted(assets.iterdir()):
        if f.name.startswith("Elbow") and f.suffix.lower() in (".fbx", ".gltf", ".png"):
            files[f.name] = S("file:" + f.name)
            meta(f, files[f.name])
            written.update((f.name, f.name + ".meta"))

    # the game's materials for each model kind, by name (the rotor's)
    their_models = {"base": "NonFractured/RotorBase/RotorBase.model", "fractured": "Fractured/Rotor250_Fractured.model",
                    "deformed": "Deformed/Rotor250_Deformed.model"}
    materials = {}
    for kind, rel in their_models.items():
        m = read_json(vanilla / "Blocks" / "Rotor" / "250" / "Models" / rel)["$Value"]
        materials[kind] = {x["MaterialName"]: x["MaterialReference"] for x in m["MaterialAssignments"]}
    decal_mats = {}   # (the decals' atlases: the game's turrets')
    for rel in DECAL_SOURCES:
        for x in read_json(vanilla / "Blocks" / rel)["$Value"]["MaterialAssignments"]:
            if x["MaterialName"].startswith("AtlasDecal_") and not x["MaterialName"].endswith("_Subpart"):
                decal_mats.setdefault(x["MaterialName"], x["MaterialReference"])
    for kind in materials:
        materials[kind].update(decal_mats)
    unlocked = []
    stage_mats = {}
    for kv in read_json(vanilla / "Blocks" / "RocketTurret" / "600" / "RocketTurret600_BlockModelDefinition.partialdef")["$Value"]["Manipulator"]["BuildProgressModels"]:
        for ch in kv["Value"]["PartChanges"]["_data"]:
            if ch["Value"]["SetMaterial"]:
                stage_mats[ch["Value"]["SetMaterial"][:8]] = ch["Value"]["SetMaterial"]
    templates = vanilla / "Templates" / "Blocks" / "BaseDefinitions"
    top_types = vanilla / "System" / "MechanicalBlockTopTypes"

    # ---- the cards: an Elbow Joints section in Mechanical, its + card, a kind per block (both sizes in it)
    ui = {"Game2": "2.3.0.826", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.826"}
    ID = {"Subcategory": S("Subcategory"), "Group": S("BlockGroup")}
    kinds = {b: S(f"kind:{b}") for b in BLOCKS}
    put_def("ElbowJointsSubcategoryDefinition.def", {
        "$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.SubcategoryDefinitionObjectBuilder",
        "$Value": {"Guid": ID["Subcategory"], "Name": "Elbow Joints", "Tooltip": "Elbow Joints: a rotor and a hinge in one",
                   "Order": 0, "Categories": [{"Key": S("subcategory:category"), "Value": MECHANICAL}]}}, ID["Subcategory"])
    put_def("ElbowJointBlockGroupDefinition.def", {
        "$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockGroupDefinitionObjectBuilder",
        "$Value": {"Guid": ID["Group"], "Name": "Elbow Joint", "Order": 0,
                   "Subcategories": [{"Key": S("group:subcategory"), "Value": ID["Subcategory"]}], "BlockKinds": []}}, ID["Group"])
    for b, (_, _, name, _, order) in BLOCKS.items():
        put_def(f"Elbow{b}BlockKindDefinition.def", {
            "$Bundles": ui, "$Type": "Game2:Keen.Game2.Simulation.StreamedUI.Categories.BlockKindDefinitionObjectBuilder",
            "$Value": {"Guid": kinds[b], "Name": name, "Description": ABOUT[b], "OrderingPriority": order,
                       "BlockGroups": [{"Key": S(f"kind:{b}:group"), "Value": ID["Group"]}]}}, kinds[b])

    plugin_ids = {}
    for n in SIZES:
        L = lay[n]
        sid = lambda key: S(f"{n}:{key}")   # noqa: E731
        # ---- each block's cells: one island; the Hinge's on the turntable's, touching, none shared (one grid)
        cells = {b: cell_set(assets / f"Elbow{n}_{b}_collision.gltf") for b in BLOCKS}
        for b, c in cells.items():
            if not c or islands(c) != 1:
                raise Fail(f"Elbow{n}_{b}: its cells are in {islands(c)} islands (the game splits such a block forever)")
        up = L["up_cells"]
        hinge_on_head = {(x, y + up, z) for x, y, z in cells["Hinge"]}
        if hinge_on_head & cells["RotorHead"]:
            raise Fail(f"Elbow{n}: the Hinge's cells overlap the turntable's (one grid holds both)")
        if islands(hinge_on_head | cells["RotorHead"]) != 1:
            raise Fail(f"Elbow{n}: the Hinge doesn't touch the turntable (the grid would split it off)")
        # ---- every mount face on a face of its cells (within the game's 2 cm): else it makes no mount point, and the
        # grid joins no block to it (the 0.5 m Hinge, split off its turntable, it fell)
        for b in BLOCKS:
            for node in read_json(assets / f"Elbow{n}_{b}_collision.gltf")["nodes"]:
                if not node.get("name", "").startswith("Mountpoints"):
                    continue
                ys = mount_heights(assets / f"Elbow{n}_{b}_collision.gltf", node)
                for y in ys:
                    if abs(y / CELL - round(y / CELL)) * CELL > 0.02:
                        raise Fail(f"Elbow{n}_{b}: its mount face at {y:.3f} m isn't on a cell face (no mount point: nothing joins it)")

        # ---- the models: the forged LODs, the game's materials, the collision
        model_ids = {}
        for b in BLOCKS:
            info = L["blocks"][b]
            for kind, suffix in KINDS_OF_MODEL.items():
                stem = info["stem"] + suffix
                used = info["materials"][kind]
                missing = {m for lod in used.values() for m in lod} - set(materials[kind])
                if missing:
                    raise Fail(f"{stem}: no game material for {sorted(missing)}")
                assigns = [{"MaterialName": m, "MaterialReference": materials[kind][m]} for m in sorted({m for lod in used.values() for m in lod})]
                # over the SDK's material limit (the 0.5 m heads, under 0.5 m, with their decals): only on its finest
                # level, which the SDK lets a model's meta unlock, as the game's own do
                over = [int(lod) for lod, ms in used.items() if len(ms) > material_limit(info["size"][kind], int(lod), len(used), kind != "base")]
                if any(lod > 0 for lod in over):
                    raise Fail(f"{stem}: LOD{max(over)} has more materials than the Mod SDK allows ({used})")
                zero = vec(0, 0, 0)
                model = {
                    "$Bundles": {"Game2": "4.0.0.3169", "System.Runtime": "1.0.0.0", "VRage": "4.0.0.3169"},
                    "$Type": "VRage:Keen.VRage.ContentPipeline.Models.ModelAssetData",
                    "$Value": {
                        "MaterialAssignments": assigns,
                        "MaterialStateOverrides": [],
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
                if any(not lod for lod in used.values()):
                    raise Fail(f"{stem}: an empty LOD (the game's renderer asserts on one)")
                f = assets / (stem + ".model")
                if not f.exists() or read_json(f) != model:
                    put(f, to_json(model))
                model_ids[(b, kind)] = S(f"model:{stem}")
                meta(f, model_ids[(b, kind)], UNLOCK_MATERIALS if over else None)
                if over:
                    unlocked.append(stem)
                written.update((f.name, f.name + ".meta"))

        # ---- the definitions: each block's, the game's with ids swapped
        sources = {}
        mapping = {}
        for b, (folder, stem_of, _, _, _) in BLOCKS.items():
            src = vanilla / "Blocks" / folder / n
            stem = stem_of.format(n=n)
            got = sorted(p for p in src.iterdir() if p.suffix in (".partialdef", ".def") and "Recipe" not in p.name
                         and (p.name.startswith(stem + "_") or p.stem == stem))
            if not any(p.stem == stem for p in got):
                raise Fail(f"the game's {stem} isn't under {src}")
            sources[b] = (stem, got)
            for p in got:
                g = manip(read_json(p))["Guid"]
                mapping[g] = sid(f"{b}:{g}")
        docs = {}
        for b, (stem, got) in sources.items():
            for p in got:
                docs[(b, p.name)] = (p.name.replace(stem, f"Elbow{n}_{b}", 1), json.loads(swap(read_text(p), mapping)))

        def find(b, part):
            hits = [k for k in docs if k[0] == b and part in k[1]]
            if len(hits) != 1:
                raise Fail(f"Elbow{n}_{b}: {len(hits)} of the game's files named *{part}*")
            return docs[hits[0]][1]

        # the heads' own tops (types of their own: only their own base takes them)
        tops = {}
        for head, (tdef, their, ttype) in TOPS.items():
            top = read_json(templates / tdef)
            if top["$Value"]["Guid"] != their or not top["$Value"].get("ConnectionGroups"):
                raise Fail(f"the game's {tdef} isn't as it was")
            tops[head] = (sid(f"{head}:MechanicalTop"), sid(f"{head}:TopType"))
            top["$Value"].update(Guid=tops[head][0], Type=tops[head][1])
            put_def(f"Elbow{n}_{head}_MechanicalTop.def", top, tops[head][0])
            kind_doc = read_json(top_types / ttype)
            kind_doc["$Value"] = {"Guid": tops[head][1]}
            put_def(f"Elbow{n}_{head}_TopType.def", kind_doc, tops[head][1])
            for which in ("ServerComposition", "ClientComposition"):
                comp = manip(find(head, "_" + which))["Components"]
                if TOP_COMPONENT not in comp["Keys"]:
                    raise Fail(f"Elbow{n}_{head}: the game's {which} has no top component")
                i = comp["Keys"].index(TOP_COMPONENT)
                comp["Changed"] = [c for c in comp["Changed"] if c["Index"] != i] + [{"Kind": "Update", "Index": i, "Value": {"Definition": tops[head][0]}}]
                comp["Changed"].sort(key=lambda c: c["Index"])

        for b, (folder, stem_of, name, mount, _) in BLOCKS.items():
            info = L["blocks"][b]
            # the block: its name, icon, card, mount faces
            block = manip(find(b, "PowerableBlockDefinition" if b in ("Joint", "Hinge") else "FunctionalBlockDefinition"))
            block["UIData"] = {"Name": PANEL_NAMES.get(b, name), "Icon": "{G}" + files[f"Elbow250_{b}_200.png"]}
            block["BlockKind"] = kinds[b]
            block["MountPointGeneratorSettings"] = {"Directions": mount}
            # its joint: its head's type, the hinge's limits
            if b in ("Joint", "Hinge"):
                head = "RotorHead" if b == "Joint" else "HingeHead"
                joint = manip(find(b, "HingeDefinition"))
                if not joint.get("TopPrefab"):
                    raise Fail(f"Elbow{n}_{b}: the game's joint builds no head")
                joint["AllowedTopTypes"] = [tops[head][1]]
                if b == "Hinge":
                    joint["Limits"] = {"X": LIMITS[0], "Y": LIMITS[1]}
            # breaking: losing any of its pieces wrecks it. Not every block the game makes breaks: its 0.5 m rotor head's
            # composition drops BreakableBlockComponent, and there no dummy may name a piece
            breakable = "BreakableBlockComponent" not in (manip(find(b, "_ServerComposition")).get("TagSlots", {}).get("RemovedKeys") or [])
            manip(find(b, "BreakableBlockDefinition"))["CriticalFractures"] = {
                "$DeltaEncoded": True, "Removed": [], "Added": [{"Id": x} for x in info["pieces"]]}
            # its model: whole, broken, damaged; its dummies; its build stages
            bm = manip(find(b, "BlockModelDefinition"))
            bm["Model"] = "{G}" + model_ids[(b, "base")]
            bm["FractureModel"] = "{G}" + model_ids[(b, "fractured")]
            bm["DamagedModel"] = "{G}" + model_ids[(b, "deformed")]
            theirs = [c["Value"] for c in bm["Dummies"]["Changed"] if c.get("Value")]
            by_type = {}
            for d in theirs:
                by_type.setdefault(d["Type"], []).append(d)
            if len(by_type.get(PIVOT, [])) != 1 or len(by_type.get(PORT, [])) != 1 or len(by_type.get(EFFECTS, [])) != 1:
                raise Fail(f"Elbow{n}_{b}: the game's dummies aren't a pivot, a port and an effects place")
            dummies = []
            for role, pos in info["dummies"].items():
                d = json.loads(json.dumps(by_type[PIVOT if role == "Pivot" else EFFECTS if role == "Effects" else PORT][0]))   # (its name
                # the game's: its effects and ports may look for it by name)
                d["Transform"]["Transform"]["Position"] = block_space(pos)
                if role == "Pivot":
                    turn, hint = UP_FACING if b in ("Joint", "RotorHead") else BEND_AXIS
                    d["Transform"]["Transform"]["Orientation"] = turn
                    d["Transform"]["EulerHint"] = hint
                    d["SupportingFracture"] = {"Id": "Fracture_01"} if b == "RotorHead" else None
                elif role == "Effects":
                    d["SupportingFracture"] = None
                else:   # (a port: facing out of its face; held by the piece at it)
                    if b in ("RotorHead", "HingeHead"):
                        d["Transform"]["Transform"]["Orientation"], d["Transform"]["EulerHint"] = UP_FACING
                    d["SupportingFracture"] = {"Id": {"Joint": "Fracture_01", "RotorHead": "Fracture_02", "Hinge": "Fracture_01",
                                                      "HingeHead": info["pieces"][-1]}[b]}   # (the 0.5 m head: one piece)
                if not breakable:
                    d["SupportingFracture"] = None
                d["HighlightSection"] = None
                dummies.append((role, d))
            bm["Dummies"] = {"$DeltaEncoded": True, "Keys": [sid(f"{b}:dummy:{r}") for r, _ in dummies],
                             "Changed": [{"Kind": "Insert", "Index": i, "Value": d} for i, (_, d) in enumerate(dummies)], "Removed": []}
            parts = info["parts"]["fractured"]
            painted = [x for x in parts if x.split("-", 1)[1] in ("PaintedMetalColorable", "PaintedMetalDarker")]
            metal = [x for x in parts if x.split("-", 1)[1] == "BrushedMetal"]
            late = [x for x in parts if x.split("-", 1)[1].startswith("AtlasDecal_")]   # (the decals: on from 53 %)
            if len(painted) + len(metal) + len(late) != len(parts):
                raise Fail(f"Elbow{n}_{b}: parts without a build stage: {sorted(set(parts) - set(painted + metal + late))}")

            def change(part, material=None, show=None):
                return {"Key": sid(f"{b}:stage-change:{part}:{material}" + ("" if show is None else f":{show}")),
                        "Value": {"MeshPart": part, "ShowPart": show, "SetMaterial": material, "ResetToSkinMaterial": False, "ApplyOnlyWhenDamaged": False}}
            stages = [
                (0.0, "{G}" + model_ids[(b, "fractured")], [change(x, stage_mats["2a8225c1"]) for x in painted] + [change(x, stage_mats["4050183d"]) for x in metal]
                 + [change(x, show=False) for x in late]),
                (0.3, None, [change(x, stage_mats["857c023a"]) for x in painted] + [change(x, stage_mats["0c3be477"]) for x in metal]),
                (0.5333, None, [change(x, stage_mats["f49fee87"]) for x in painted] + [change(x, show=True) for x in late]),
                (1.0, "{G}" + model_ids[(b, "base")], []),
            ]
            bm["BuildProgressModels"] = [{"Key": sid(f"{b}:stage:{r}"), "Value": {"BuildRatioLowerBound": r, "Model": model, "PartChanges": {"_data": ch}}}
                                         for r, model, ch in stages]
            for k in ("DamagedReplacementModels", "FractureReplacementModels"):
                bm.pop(k, None)

        for (b, src_name), (dst, doc) in docs.items():
            put_def(dst, doc, manip(doc)["Guid"])
        plugin_ids[n] = (manip(find("Joint", "PowerableBlockDefinition"))["Guid"], manip(find("Hinge", "_Server.partialdef"))["Guid"], up)

    # ---- the plugin knows the Joints, the Hinges' prefabs and how far up the Hinge goes
    text = PLUGIN.read_text(encoding="utf-8") if PLUGIN.exists() else ""
    missing = [f'(new Guid("{j}"), new Guid("{h}"), {u})' for n, (j, h, u) in plugin_ids.items()
               if f'(new Guid("{j}"), new Guid("{h}"), {u})' not in text]
    if missing:
        raise Fail(f"{PLUGIN.name} doesn't name the elbows as written: it needs\n  " + "\n  ".join(missing))

    for f in sorted(assets.iterdir()):   # (what this no longer writes)
        if f.is_file() and f.name not in written:
            f.unlink()
            print(f"  removed {f.name} (no longer written)")
    for n in SIZES:
        L = lay[n]
        print(f"Elbow Joint {n}: written (Joint block {plugin_ids[n][0]}, Hinge prefab {plugin_ids[n][1]}, the Hinge {L['up_cells']} cells up)")
    if unlocked:
        print(f"  material limit unlocked (finest level only): {', '.join(unlocked)}")


if __name__ == "__main__":
    run_main(main)
