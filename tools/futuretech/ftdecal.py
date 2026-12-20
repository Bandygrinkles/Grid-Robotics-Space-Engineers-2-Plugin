"""The game's own decals for the mod's block forges (inside Blender: tools/*/forge_*.py).

The detail on the game's turrets is mostly decals: flat pieces of mesh a hair off the block's faces on the game's decal
atlases, PBR parallax materials whose height maps make them read as indents, embossed plates, screw heads, grilles,
latches and dark polymer insets (AtlasDecal_Parts02), labels and markings (AtlasDecal_Stickers01/02) and trims
(AtlasDecal_Trims03). This copies those pieces, their atlas UVs and their size, from the Mod SDK's copy of the game's
turret models (nothing of the game's is kept in the mod's sources: read at forge time, as ftforge reads the game's
terminal), for a forge to lay on its own faces: the very same textures, at the game's own size.

Pieces are picked by name from CATALOGUE: each the piece on a decal material with that atlas box (u0, v0, u1, v1) in one
of SOURCES. If the game's atlases change, get() fails rather than lay a wrong picture.
"""
import math
import os

import bmesh
import bpy
from mathutils import Vector

SOURCES = {   # the game's models the pieces come from (Vanilla/Assets/...)
    "RocketTurret250_Base": ("Blocks", "RocketTurret", "250", "Models", "NonFractured", "Base", "RocketTurret250_Base.fbx"),
    "RocketTurret250_S1": ("Blocks", "RocketTurret", "250", "Models", "NonFractured", "S1", "RocketTurret250_S1.fbx"),
    "GatlingTurret600_Base": ("Blocks", "GatlingTurret", "600", "Models", "NonFractured", "Base", "GatlingTurret600_Base.fbx"),
    "GatlingTurret600_S1": ("Blocks", "GatlingTurret", "600", "Models", "NonFractured", "S1", "GatlingTurret600_S1.fbx"),
}

# name: (source, material, atlas box). The pictures, as the game's turrets wear them (found by rendering every piece of
# those models' decals on contact sheets):
CATALOGUE = {
    # labels (AtlasDecal_Stickers02: black or white print)
    "label_mainframe": ("RocketTurret250_Base", "AtlasDecal_Stickers02", (0.24307, 0.19497, 0.38040, 0.22354)),     # "MAINFRAME", a barcode under it, 8 x 2 cm
    "label_mainframe_tall": ("GatlingTurret600_Base", "AtlasDecal_Stickers02", (0.39355, 0.28001, 0.41755, 0.40320)),  # "MAINFRAME Prototype X367-B", upright, 3 x 17 cm
    "label_mainframe_small": ("RocketTurret250_Base", "AtlasDecal_Stickers02", (0.59616, 0.16419, 0.61297, 0.25701)),  # the same, 1.4 x 8 cm
    "label_serial": ("GatlingTurret600_Base", "AtlasDecal_Stickers02", (0.40422, 0.20070, 0.47882, 0.21988)),       # "058967537513 ....", 13 x 3 cm
    "label_hv_supply": ("GatlingTurret600_Base", "AtlasDecal_Stickers02", (0.12523, 0.12868, 0.25936, 0.17138)),    # "WARNING HIGH VOLTAGE POWER SUPPLY", 15 x 5 cm
    "label_hv_hazard": ("GatlingTurret600_Base", "AtlasDecal_Stickers02", (0.54733, 0.30814, 0.65978, 0.33597)),    # "WARNING HIGH VOLTAGE ELECTRONIC HAZARD LEVEL 07", 16 x 4 cm
    "label_caution": ("GatlingTurret600_S1", "AtlasDecal_Stickers02", (0.00237, 0.23527, 0.11685, 0.27509)),        # "CAUTION MAINTENANCE REQUIRED", 13 x 5 cm
    "label_a2": ("GatlingTurret600_Base", "AtlasDecal_Stickers02", (0.76488, 0.14542, 0.99431, 0.20790)),           # the "A2 AIRSTAGE" tag, 16 x 4 cm
    "label_barcode": ("GatlingTurret600_Base", "AtlasDecal_Stickers02", (0.02785, 0.00029, 0.11234, 0.03184)),      # a barcode "650-B <<", 9 x 3 cm
    "label_remote": ("RocketTurret250_Base", "AtlasDecal_Stickers02", (0.56844, 0.26004, 0.79575, 0.30768)),        # "Engine: Remote Operated System", 13 x 3 cm
    "label_plate": ("RocketTurret250_Base", "AtlasDecal_Stickers02", (0.48350, 0.12017, 0.59107, 0.22384)),         # an info plate (MXS-9870-B, NET/TARE, a QR code), 7 x 7 cm
    # markings (AtlasDecal_Stickers01: black)
    "chevrons": ("GatlingTurret600_S1", "AtlasDecal_Stickers01", (0.09384, 0.93720, 0.12477, 0.96835)),             # ">>", 4 x 4 cm
    "hazard_stripes": ("GatlingTurret600_Base", "AtlasDecal_Stickers01", (0.25024, 0.91849, 0.28057, 0.92394)),     # diagonal stripes, 23 x 4 cm
    "corner_bracket": ("GatlingTurret600_S1", "AtlasDecal_Stickers01", (0.47305, 0.81141, 0.50000, 0.83883)),       # a corner bracket, 11 x 11 cm
    # embossed parts (AtlasDecal_Parts02: their height map makes them indents and raised plates)
    "screw": ("RocketTurret250_Base", "AtlasDecal_Parts02", (0.82177, 0.88891, 0.87158, 0.93910)),                  # a round screw head, 5 cm
    "screw_big": ("GatlingTurret600_S1", "AtlasDecal_Parts02", (0.82177, 0.48925, 0.87158, 0.53944)),               # a bigger one, 7.5 cm
    "slot": ("RocketTurret250_Base", "AtlasDecal_Parts02", (0.01463, 0.89132, 0.02627, 0.93288)),                   # a rounded slot, 2.3 x 8 cm
    "slot_dark": ("RocketTurret250_Base", "AtlasDecal_Parts02", (0.00096, 0.49166, 0.01260, 0.53322)),              # a dark one
    "grille": ("GatlingTurret600_S1", "AtlasDecal_Parts02", (0.21636, 0.40565, 0.30165, 0.46521)),                  # a vent grille in a dark frame, 31 x 21 cm
    "latch": ("GatlingTurret600_S1", "AtlasDecal_Parts02", (0.18316, 0.78934, 0.21559, 0.86512)),                   # a dark latch with two clips, 6.5 x 15 cm
    "latch_dark": ("RocketTurret250_Base", "AtlasDecal_Parts02", (0.18316, 0.38969, 0.21313, 0.46546)),             # a dark grip, 4.6 x 12 cm
    "inset_big": ("GatlingTurret600_S1", "AtlasDecal_Parts02", (0.30187, 0.40526, 0.36930, 0.46521)),               # a dark polymer inset, 40 x 36 cm
    "inset": ("RocketTurret250_S1", "AtlasDecal_Parts02", (0.33125, 0.34129, 0.36874, 0.40420)),                    # a dark polymer inset, 10 x 11 cm
    "inset_small": ("RocketTurret250_S1", "AtlasDecal_Parts02", (0.10086, 0.33778, 0.14735, 0.39058)),              # a small one, 4.5 x 5 cm
    "inset_tall": ("GatlingTurret600_Base", "AtlasDecal_Parts02", (0.91645, 0.47689, 1.00047, 0.60000)),            # a tall one, 17 x 25 cm
    "panel_framed": ("GatlingTurret600_Base", "AtlasDecal_Parts02", (0.00054, 0.39494, 0.08861, 0.48255)),          # a recessed panel in a dark frame, 11 cm
    "vent_dots": ("GatlingTurret600_Base", "AtlasDecal_Parts02", (0.05800, 0.54249, 0.08840, 0.57337)),             # a grid of round holes, 10 cm
    "plate_metal": ("RocketTurret250_Base", "AtlasDecal_Parts02", (0.04685, 0.03730, 0.09949, 0.08325)),            # a small metal plate, 5 x 5 cm
    "bar_dark": ("GatlingTurret600_Base", "AtlasDecal_Parts02", (0.21103, 0.51337, 0.40046, 0.57183)),              # a dark bar, 26 x 8 cm
    "strip_marked": ("GatlingTurret600_Base", "AtlasDecal_Parts02", (0.22275, 0.66148, 0.34902, 0.68978)),          # a strip with triangles, 29 x 6.5 cm
}


def load(sdk):
    """The flat decal pieces of SOURCES: {(source, material, box rounded): piece}, each piece {"mat", "size" (m),
    "faces": [[(x, y, u, v), ...], ...]}: its faces flat in its own frame (metres about its middle, x along the atlas's
    +u, y along +v, so it reads as it does in the atlas). Each model read into a fresh scene: call it before a forge
    builds anything."""
    out = {}
    for src, parts in SOURCES.items():
        path = os.path.join(sdk, "GameData", "Vanilla", "Assets", *parts)
        if not os.path.exists(path):
            raise SystemExit(f"forge: the game's {parts[-1]} isn't in the Mod SDK any more ({path})")
        bpy.ops.wm.read_factory_settings(use_empty=True)
        bpy.ops.import_scene.fbx(filepath=path)
        for o in [o for o in bpy.context.scene.objects if o.type == "MESH"]:
            mats = [s.material.name.split(".")[0] if s.material else "" for s in o.material_slots]
            bm = bmesh.new()
            bm.from_mesh(o.data)
            bm.transform(o.matrix_world)
            bm.normal_update()
            uvl = bm.loops.layers.uv.active
            faces = [f for f in bm.faces if uvl is not None and f.material_index < len(mats) and mats[f.material_index].startswith("AtlasDecal")]
            for group in _islands(faces):
                piece = _flat(group, uvl, mats[group[0].material_index])
                if piece:
                    out.setdefault((src, piece["mat"], tuple(round(c, 3) for c in piece["box"])), piece)
            bm.free()
    bpy.ops.wm.read_factory_settings(use_empty=True)
    return out


def _islands(faces):
    """Faces in groups joined by their vertices (each group on one material)."""
    parent = {f.index: f.index for f in faces}

    def find(a):
        while parent[a] != a:
            parent[a] = parent[parent[a]]
            a = parent[a]
        return a
    first = {}
    for f in faces:
        for v in f.verts:
            key = (v.index, f.material_index)
            if key in first:
                a, b = find(first[key]), find(f.index)
                if a != b:
                    parent[a] = b
            else:
                first[key] = f.index
    groups = {}
    for f in faces:
        groups.setdefault(find(f.index), []).append(f)
    return list(groups.values())


def _flat(faces, uvl, mat):
    """A piece flat in its own frame (None: bent round an edge, or no area)."""
    area = sum(f.calc_area() for f in faces)
    if area < 1e-6:
        return None
    n = sum((f.normal * f.calc_area() for f in faces), Vector()).normalized()
    if max(math.degrees(f.normal.angle(n, 0)) for f in faces) > 3:
        return None
    f = max(faces, key=lambda f: f.calc_area())
    ls = f.loops
    p0, p1, p2 = ls[0].vert.co, ls[1].vert.co, ls[2].vert.co
    t0, t1, t2 = ls[0][uvl].uv, ls[1][uvl].uv, ls[2][uvl].uv
    e1, e2 = p1 - p0, p2 - p0
    du1, dv1, du2, dv2 = t1.x - t0.x, t1.y - t0.y, t2.x - t0.x, t2.y - t0.y
    det = du1 * dv2 - du2 * dv1
    if abs(det) < 1e-12:
        return None
    ex = ((e1 * dv2 - e2 * dv1) / det).normalized()   # (the 3D way of +u)
    ey = n.cross(ex).normalized()
    if ey.dot((e2 * du1 - e1 * du2) / det) < 0:      # (+v's way: the atlas may be mirrored on the model)
        ey = -ey
    corners = [v.co for f in faces for v in f.verts]
    c = sum(corners, Vector()) / len(corners)
    flat = [[((l.vert.co - c).dot(ex), (l.vert.co - c).dot(ey), l[uvl].uv.x, l[uvl].uv.y) for l in f.loops] for f in faces]
    us = [p[2] for poly in flat for p in poly]
    vs = [p[3] for poly in flat for p in poly]
    xs = [p[0] for poly in flat for p in poly]
    ys = [p[1] for poly in flat for p in poly]
    return {"mat": mat, "box": (min(us), min(vs), max(us), max(vs)), "size": (max(xs) - min(xs), max(ys) - min(ys)), "faces": flat}


def get(lib, name):
    """A catalogued piece (CATALOGUE) from load()'s pieces."""
    src, mat, box = CATALOGUE[name]
    for (s, m, b), piece in lib.items():
        if s == src and m == mat and all(abs(x - y) < 0.002 for x, y in zip(b, box)):
            return piece
    raise SystemExit(f"forge: the game's decal '{name}' ({mat} {box} in {src}) isn't there any more: look at the atlas")


def lay(piece, centre, normal, right, scale=1.0, lift=0.0006):
    """A piece laid flat on a face: its middle at centre, facing normal (outward), its picture's right along right (so
    its print reads), at its own size times scale, lift off the face. Returns [[(xyz, uv), ...], ...], each face's
    corners in order round normal (counter-clockwise seen from outside)."""
    n = Vector(normal).normalized()
    r = Vector(right)
    r = (r - n * r.dot(n)).normalized()
    up = n.cross(r)
    c = Vector(centre) + n * lift
    out = []
    for poly in piece["faces"]:
        pts = [(tuple(c + r * (x * scale) + up * (y * scale)), (u, v)) for x, y, u, v in poly]
        # (the piece's own winding: face it the way of normal)
        a, b, d = (Vector(p[0]) for p in pts[:3])
        if (b - a).cross(d - a).dot(n) < 0:
            pts.reverse()
        out.append(pts)
    return out
