"""The block definitions' helpers the Tractor Beam Turret's make script uses (tools/tractor/make_tractor_turret.py):
how the game works out a block's mass from its collision's cells, the game's materials the turret's models use beyond the
Rocket Turret's, the Mod SDK's material limits (and the model meta's settings that unlock them), and small builders for
partial definitions (an Override of one of the game's tables, a dictionary's added entries)."""
import base64
import json
import math
import struct
from pathlib import Path

from gwtools import Fail, read_json, read_text

MIN_BLOCK_MASS = 5.0                                   # CubeBlockMassConfiguration
CELL = 0.25                                            # the block grid
TURRET_SUBCATEGORY = "9b709de8-b870-4dce-bf42-a360b125453d"   # build menu: Weapons, Turrets
CAMERA_SYSTEM = "08468404-9b25-4c66-809a-16fa3963e178"     # the game's camera system: which camera a controlled entity gets


def mass_of(cells: int, curve: float) -> float:
    """A block's mass, as the game works it out from its cells and its density's mass curve."""
    return curve * math.sqrt(cells) * math.log10(cells) + MIN_BLOCK_MASS


def collision_cells(gltf: Path) -> int:
    """The cells of the 0.25 m grid a block's collision (convex shapes, glTF) overlaps, as the game counts a block's
    cells (the mount faces, flat, overlap none). A cell counts unless it lies wholly outside a shape's bounds or beyond
    one of its faces."""
    g = read_json(gltf)
    bins = [base64.b64decode(b["uri"].split(",", 1)[1]) if b["uri"].startswith("data:") else (gltf.parent / b["uri"]).read_bytes()
            for b in g["buffers"]]

    def accessor(i):
        a = g["accessors"][i]
        v = g["bufferViews"][a["bufferView"]]
        off = v.get("byteOffset", 0) + a.get("byteOffset", 0)
        if a["type"] == "VEC3":
            return [struct.unpack_from("<3f", bins[v["buffer"]], off + 12 * k) for k in range(a["count"])]
        fmt = {5123: "<H", 5125: "<I"}[a["componentType"]]
        return [struct.unpack_from(fmt, bins[v["buffer"]], off + struct.calcsize(fmt) * k)[0] for k in range(a["count"])]

    cells, eps = set(), 1e-4
    for node in g["nodes"]:
        if "mesh" not in node or node.get("name", "").startswith("Mountpoints"):
            continue
        prim = g["meshes"][node["mesh"]]["primitives"][0]
        t = node.get("translation", [0, 0, 0])
        pts = [(p[0] + t[0], p[1] + t[1], p[2] + t[2]) for p in accessor(prim["attributes"]["POSITION"])]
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
            if sum(n[i] * centre[i] for i in range(3)) > d:   # (outward)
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
    return len(cells)


def by_guid(folder: Path, guid: str) -> dict:
    """The definition with this id among a folder's definitions."""
    for f in list(folder.rglob("*.def")) + list(folder.rglob("*.partialdef")):
        text = read_text(f)
        if f'"Guid": "{guid}"' in text:
            return json.loads(text)
    raise Fail(f"definition {guid} not found under {folder}")


# the game's materials the turret's model may use that the Rocket Turret's don't (make_tractor_turret.py takes it):
# window glass and a white glow
MORE_MATERIALS = {"WindowGlass": "646cbd24-5fd8-4b80-9c45-4e3ddee5a79d", "EmissiveWhite": "8ffced10-c911-4a5a-921f-075ee31ca2cc",
                  # a turret camera's (the game's Gatling Turret's camera lens and its glass)
                  "CameraLens": "755ee8b1-2c5f-4fd3-8e71-12aa028407c3", "CameraGlass": "83c075f5-f177-460d-94a7-8aca19fd4d6f"}
# the game's decal atlases the turrets' shared stand and yoke wear (tools/gwturret.py, its decals tools/gwdecal.py; they
# were the Ion Cannon's alone)
DECAL_MATERIALS = {"AtlasDecal_Parts02": "8affab53-a343-4c9d-b513-2f82180c0326", "AtlasDecal_Stickers01": "2a953884-e538-4bec-a334-1fef9d3712ce",
                   "AtlasDecal_Stickers02": "c3e749ff-35ff-469c-b7ae-84a5a5d829b3", "AtlasDecal_Trims03": "6166bee4-12a2-4d4f-82c8-0b481aa5823f"}
MORE_MATERIALS.update(DECAL_MATERIALS)
UNLOCK_MATERIALS = {"VRage:Keen.VRage.ContentPipeline.Models.ModelAssetSettings": {
    "UnlockLOD0TriangleLimits": False, "UnlockAllLODTriangleLimits": False, "UnlockHigherLODMaterialLimits": False,
    "UnlockMaterialLimits": True, "UnlockMeshPartLimits": False, "UnlockColliderLimits": False,
    "UnlockFracturesLimits": False, "UnlockLODCountLimits": False}}   # (the game's own metas carry these)


def material_limit(edge, lod, lods, fractured):
    """The Mod SDK's most materials for a model's level by its longest edge (ModelLimitsChecker.GetMaxMaterialCount,
    decompiled): its last level 1, a fractured model 32, over 2 m 18/18/12/7, 0.5 to 2 m 8/8/6/4, smaller 4/3."""
    if lod == lods - 1:
        return 1
    if fractured:
        return 32
    row = (18, 18, 12, 7, 1) if edge > 2 else (8, 8, 6, 4, 1) if edge >= 0.5 else (4, 3, 1)
    return row[min(lod, len(row) - 1)]


def material_unlock(lay, kind):
    """The model meta's settings unlocking the Mod SDK's material limits when a level of the forged model kind has more
    materials than they allow (the turrets' shared stand with its decals, its terminal and its port has 9 on its first
    level), else None. The forge's layout gives each level's materials and the model's size (plans[kind]["size"])."""
    used = lay["materials"][kind]
    size = lay.get("plans", {}).get(kind, {}).get("size")
    if size is None:
        return None
    over = any(len(m) > material_limit(max(size), int(lod), len(used), kind in ("fractured", "deformed")) for lod, m in used.items())
    return UNLOCK_MATERIALS if over else None


def vec(x, y, z):
    return {"X": x, "Y": y, "Z": z}


def block_space(p, snap=0.125):
    """Blender (x, y, z) to block space (x, z, -y), on the block grid as the builder snaps the block's model."""
    x, y, z = p
    return vec(round(x + snap, 4), round(z + snap, 4), round(-y + snap, 4))


def override(target: str, definition_type: str, manipulator: dict) -> dict:
    """An Override partial definition: changes to one of the game's own definitions (here, additions to its tables)."""
    return {"$Bundles": {"Game2": "2.3.0.1847", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.1847"},
            "$Type": "VRage:Keen.VRage.ContentPipeline.Definitions.PartialDefinitionDiff",
            "$Value": {"BaseDefinition": target, "PartialDefinitionKind": "Override", "Manipulator": manipulator,
                       "DefinitionType": definition_type, "PriorityOverride": False}}


def added(entries) -> dict:
    """A dictionary's added (or replaced) entries [(key, value)], as a partial definition writes them."""
    return {"$DeltaEncoded": True, "RemovedKeys": [], "ModifiedKeys": [{"$Key": k, "$Value": v} for k, v in entries]}


def type_of(doc):
    t = doc["$Type"]
    return t[:-len("ObjectBuilder")] if t.endswith("ObjectBuilder") else t
