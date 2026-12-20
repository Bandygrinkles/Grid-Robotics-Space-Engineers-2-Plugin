# Forges the Mine Layer: a 2.5 m fixed weapon block (sdkmod/GridRobotics/Assets/MineLayer).
#
#   blender --background --factory-startup --python tools/minelayer/forge_mine_layer.py -- sdkmod/GridRobotics/Assets/MineLayer
#
# The 2.5 m Rocket Turret's head (its two rocket pods, the game's own meshes and levels) scaled x1.9 onto a body with four
# mine magazines and the turret's elevation hub, on a slab with the game's large conveyor port (the fixed Rocket
# Launcher's) flush in the middle of its bottom and an access hatch in its back.
#
# Writes:
#   MineLayer*.fbx                    the block's model -> MineLayer_collision.gltf (slab, body, head; mount faces: bottom
#                                     and the slab's four sides)
#   MineLayer_Fractured*.fbx, MineLayer_Deformed*.fbx   in 3 pieces: Fracture_01 slab and port, 02 body, 03 head
#   MineLayer_200.png                 the build icon
#   tools/minelayer/layout.json       what make_mine_layer.py needs
# Coordinates: Blender Z up, +Y the block's front, metres, the block's centre at the origin; block space is (x, z, -y).
import bpy, bmesh, sys, os, json, math, struct, base64
from mathutils import Vector, Matrix, noise

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
OUT = os.path.abspath(argv[0] if argv else ".")
HERE = os.path.dirname(os.path.abspath(__file__))
LAYOUT = os.path.join(HERE, "layout.json")
os.makedirs(OUT, exist_ok=True)
STEM = "MineLayer"


def _find_sdk():
    if os.environ.get("SE2_MODSDK"):
        return os.environ["SE2_MODSDK"]
    sys.path.insert(0, os.path.dirname(HERE))
    from rmtools import find_sdk
    found = find_sdk()
    return str(found) if found else ""


BLOCKS = os.path.join(_find_sdk(), "GameData", "Vanilla", "Assets", "Blocks")
S2_FBX = [os.path.join(BLOCKS, "RocketTurret", "250", "Models", "NonFractured", "S2", f"RocketTurret250_S2{s}.fbx")
          for s in ("", "_LOD1", "_LOD2", "_LOD3")]
PORT_FBX = [os.path.join(BLOCKS, "RocketLauncher", "500", "Models", "NonFractured", f"RocketLauncher500{s}.fbx")
            for s in ("", "_LOD1", "_LOD2", "_LOD3")]
PORT_SECTION = "ConveyorBottom01"   # (the launcher's bottom port object; it sits under its rear cell, 1.25 m back)
PORT_SHIFT = Vector((0, 1.25, 0))

H = 1.25                     # half the block
K = 1.9                      # the head's scale
HEAD_AT = Vector((0, -0.232, 0.7365))   # where the head's own origin (its elevation axis) goes: centred front to back, top at 1.24
SLAB_TOP, CHAMFER = -0.85, 0.05
PORT_HALF = 0.65             # the port's frame, its hole in the slab's bottom
HATCH = (0.6, -1.18, -0.96, 0.025)      # the access hatch in the slab's back: half width, bottom, top, depth
BODY = (0.80, 0.95, 0.10, 0.32)         # the body: half width, half depth, its corners' cut, its top
MAG = (0.88, 0.80, 0.17, 0.27)          # mine magazines: x, y (each side), radius, top
HUB = (0.233 * K, 0.083 * K)            # the turret's elevation hub at the head's axis (the game's, scaled): radius, half width
BARRELS = [(-0.2997, 0.775, 0.0), (0.3039, 0.775, 0.0)]   # the game head's muzzles in its own space (its Barrel1/2 dummies)
LASTLOD_GREY = (0.66, 0.42)  # a plain painted spot of the game turret's far texture: the far body's colour

P, D, CH, PORT = "PaintedMetalColorable", "PaintedMetalDarker", "Chrome", "ConveyorsAtlas"
LAST = "RocketTurret250_LastLOD"
UV_SCALE = {P: 0.4, D: 0.4, CH: 0.8}
INTACT = "Fracture_16"
PIECES = ["Fracture_01", "Fracture_02", "Fracture_03"]
LEVELS = [32, 16, 8, 6]      # round segments by level; each level takes the game meshes' own level of that number
FAR = len(LEVELS)
ROWS = [(0.25, [4000, 700, 32]), (0.5, [12000, 2000, 400, 32]), (2.5, [24000, 7000, 3000, 400, 32]), (5.0, [40000, 14000, 6000, 800, 32])]
STEPS = [(6 * s * s, v) for s, v in ROWS]
BROKEN = 1.83425
COLOURS = {P: (0.72, 0.74, 0.77, 1), D: (0.24, 0.24, 0.26, 1), CH: (0.9, 0.9, 0.92, 1), "CameraLens": (0.1, 0.2, 0.5, 1),
           PORT: (0.62, 0.55, 0.3, 1), LAST: (0.6, 0.62, 0.65, 1)}


def mat(name):
    m = bpy.data.materials.get(name)
    if m is None:
        m = bpy.data.materials.new(name)
        m.diffuse_color = COLOURS.get(name, (0.5, 0.5, 0.5, 1))
    return m


# ------------------------------------------------------------------------------------------------------- game meshes
def load(path, pick, transform):
    """A game FBX's chosen objects as mesh data by material: {material: {verts, faces, uvs, normals}} (Blender space,
    transform applied; their own UVs and normals)."""
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=path)
    out = {}
    for o in [x for x in bpy.context.scene.objects if x.type == "MESH" and pick(x)]:
        me, mw = o.data, transform @ o.matrix_world
        nm = mw.to_3x3().inverted().transposed()
        flip = mw.to_3x3().determinant() < 0
        uv = me.uv_layers.active
        cn = me.corner_normals
        for f in me.polygons:
            name = o.material_slots[f.material_index].material.name.split(".")[0]
            g = out.setdefault(name, {"verts": [], "faces": [], "uvs": [], "normals": [], "map": {}})
            idx, uvs, ns = [], [], []
            for vi, li in zip(f.vertices, f.loop_indices):
                key = (o.name, vi)
                if key not in g["map"]:
                    g["map"][key] = len(g["verts"])
                    g["verts"].append(tuple(mw @ me.vertices[vi].co))
                idx.append(g["map"][key])
                uvs.append(tuple(uv.data[li].uv))
                ns.append(tuple((nm @ cn[li].vector).normalized()))
            if flip:
                idx.reverse(); uvs.reverse(); ns.reverse()
            g["faces"].append(idx)
            g["uvs"].append(uvs)
            g["normals"].append(ns)
    for g in out.values():
        del g["map"]
    if not out:
        raise SystemExit(f"forge: nothing picked from {path}: look at it")
    return out


HEAD_M = Matrix.Translation(HEAD_AT) @ Matrix.Scale(K, 4)
HEAD = [load(f, lambda o: True, HEAD_M) for f in S2_FBX]
PORTS = [load(f, lambda o: o.get("SECTION") == PORT_SECTION, Matrix.Translation(PORT_SHIFT)) for f in PORT_FBX]
for lvl, (h, p) in enumerate(zip(HEAD, PORTS)):
    print(f"forge: level {lvl}: the game's head {sorted(h)} {sum(len(g['faces']) for g in h.values())} faces, "
          f"port {sum(len(g['faces']) for g in p.values())} faces")


def game_part(data):
    def build(bm, segs):
        uvl = bm.loops.layers.uv.verify()
        vs = [bm.verts.new(v) for v in data["verts"]]
        build.used = []
        for fi, (f, cuv) in enumerate(zip(data["faces"], data["uvs"])):
            try:
                nf = bm.faces.new([vs[i] for i in f])
            except ValueError:
                continue   # (a face twice over)
            build.used.append(fi)
            for l, u in zip(nf.loops, cuv):
                l[uvl].uv = u
        return []
    build.own_uv = True
    build.normals = data["normals"]
    return build


# ------------------------------------------------------------------------------------------------------------ shapes
def orient(f, want):
    f.normal_update()
    if f.normal.dot(want) < 0:
        f.normal_flip()


class Verts:
    """Shared vertices by position (a mesh built face by face)."""
    def __init__(self, bm):
        self.bm, self.at = bm, {}

    def __call__(self, p):
        k = tuple(round(c, 5) for c in p)
        if k not in self.at:
            self.at[k] = self.bm.verts.new(p)
        return self.at[k]


def quad(bm, v, pts, want):
    f = bm.faces.new([v(p) for p in pts])
    orient(f, Vector(want))
    return f


def slab():
    """The slab: the block's footprint up to SLAB_TOP, its top edges cut, a hole for the port in its bottom and one for
    the hatch in its back (the hatch panel is a part of its own)."""
    def b(bm, segs):
        v = Verts(bm)
        z0, z1, zt, c, ph = -H, SLAB_TOP - CHAMFER, SLAB_TOP, CHAMFER, PORT_HALF
        hw, hz0, hz1, hd = HATCH
        # bottom: a frame round the port's hole
        o = [(-H, -H, z0), (H, -H, z0), (H, H, z0), (-H, H, z0)]
        i = [(-ph, -ph, z0), (ph, -ph, z0), (ph, ph, z0), (-ph, ph, z0)]
        for k in range(4):
            quad(bm, v, (o[k], o[(k + 1) % 4], i[(k + 1) % 4], i[k]), (0, 0, -1))
        # front, left, right sides
        quad(bm, v, ((-H, H, z0), (H, H, z0), (H, H, z1), (-H, H, z1)), (0, 1, 0))
        quad(bm, v, ((-H, -H, z0), (-H, H, z0), (-H, H, z1), (-H, -H, z1)), (-1, 0, 0))
        quad(bm, v, ((H, -H, z0), (H, H, z0), (H, H, z1), (H, -H, z1)), (1, 0, 0))
        # back: a frame round the hatch, and the hatch's recess walls
        y = -H
        quad(bm, v, ((-H, y, z0), (H, y, z0), (H, y, hz0), (-H, y, hz0)), (0, -1, 0))
        quad(bm, v, ((-H, y, hz1), (H, y, hz1), (H, y, z1), (-H, y, z1)), (0, -1, 0))
        quad(bm, v, ((-H, y, hz0), (-hw, y, hz0), (-hw, y, hz1), (-H, y, hz1)), (0, -1, 0))
        quad(bm, v, ((hw, y, hz0), (H, y, hz0), (H, y, hz1), (hw, y, hz1)), (0, -1, 0))
        yi = y + hd
        quad(bm, v, ((-hw, y, hz0), (hw, y, hz0), (hw, yi, hz0), (-hw, yi, hz0)), (0, 0, 1))
        quad(bm, v, ((-hw, y, hz1), (hw, y, hz1), (hw, yi, hz1), (-hw, yi, hz1)), (0, 0, -1))
        quad(bm, v, ((-hw, y, hz0), (-hw, y, hz1), (-hw, yi, hz1), (-hw, yi, hz0)), (1, 0, 0))
        quad(bm, v, ((hw, y, hz0), (hw, y, hz1), (hw, yi, hz1), (hw, yi, hz0)), (-1, 0, 0))
        # the cut top edges and the top
        r0 = [(-H, -H, z1), (H, -H, z1), (H, H, z1), (-H, H, z1)]
        r1 = [(-H + c, -H + c, zt), (H - c, -H + c, zt), (H - c, H - c, zt), (-H + c, H - c, zt)]
        outs = [(0, -1, 1), (1, 0, 1), (0, 1, 1), (-1, 0, 1)]
        for k in range(4):
            quad(bm, v, (r0[k], r0[(k + 1) % 4], r1[(k + 1) % 4], r1[k]), outs[k])
        quad(bm, v, r1, (0, 0, 1))
        return []
    return b


def hatch():
    hw, hz0, hz1, hd = HATCH
    y = -H + hd
    def b(bm, segs):
        v = Verts(bm)
        quad(bm, v, ((-hw, y, hz0), (hw, y, hz0), (hw, y, hz1), (-hw, y, hz1)), (0, -1, 0))
        return []
    return b


def prism_z(section, z0, z1):
    """A prism along z over a convex section [(x, y)...] (counter-clockwise), closed."""
    def b(bm, segs):
        r0 = [bm.verts.new((x, y, z0)) for x, y in section]
        r1 = [bm.verts.new((x, y, z1)) for x, y in section]
        n = len(section)
        cx = sum(x for x, _ in section) / n
        cy = sum(y for _, y in section) / n
        for k in range(n):
            j = (k + 1) % n
            f = bm.faces.new((r0[k], r0[j], r1[j], r1[k]))
            m = f.calc_center_median()
            orient(f, Vector((m.x - cx, m.y - cy, 0)))
        orient(bm.faces.new(r0), Vector((0, 0, -1)))
        orient(bm.faces.new(r1), Vector((0, 0, 1)))
        return []
    return b


def octagon(hx, hy, c, grow=0.0):
    hx, hy = hx + grow, hy + grow
    return [(-hx + c, -hy), (hx - c, -hy), (hx, -hy + c), (hx, hy - c), (hx - c, hy), (-hx + c, hy), (-hx, hy - c), (-hx, -hy + c)]


def cyl(axis, at, r, a0, a1, n):
    """A closed cylinder along x or z (at: the other two coordinates), from a0 to a1; sides smooth."""
    def b(bm, segs):
        k = max(6, n(segs)) if callable(n) else n
        rings = []
        for t in (a0, a1):
            pts = []
            for i in range(k):
                a = 2 * math.pi * i / k
                if axis == "z":
                    pts.append((at[0] + r * math.cos(a), at[1] + r * math.sin(a), t))
                else:
                    pts.append((t, at[0] + r * math.cos(a), at[1] + r * math.sin(a)))
            rings.append([bm.verts.new(p) for p in pts])
        ax = Vector((0, 0, 1)) if axis == "z" else Vector((1, 0, 0))
        mid = Vector((at[0], at[1], 0)) if axis == "z" else Vector((0, at[0], at[1]))
        smooth = []
        for i in range(k):
            j = (i + 1) % k
            f = bm.faces.new((rings[0][i], rings[0][j], rings[1][j], rings[1][i]))
            out = f.calc_center_median() - mid
            out -= ax * out.dot(ax)
            orient(f, out)
            smooth.append(f)
        orient(bm.faces.new(rings[0]), -ax)
        orient(bm.faces.new(rings[1]), ax)
        return smooth if k > 6 else []
    return b


def box(lo, hi):
    def b(bm, segs):
        geom = bmesh.ops.create_cube(bm, size=1.0)
        vs = geom["verts"]
        bmesh.ops.scale(bm, vec=Vector([h - l for l, h in zip(lo, hi)]), verts=vs)
        bmesh.ops.translate(bm, vec=Vector([(l + h) / 2 for l, h in zip(lo, hi)]), verts=vs)
        return []
    return b


# ------------------------------------------------------------------------------------------------------------ the block
class C:
    def __init__(self, name, build, material, piece, keep=9, props=None, game=None):
        self.name, self.build, self.material, self.piece, self.keep = name, build, material, piece, keep
        self.props, self.game = props or {}, game   # game: (meshes by level, material) for the game's own parts


def parts():
    seg = lambda k: (lambda s: int(s * k))   # noqa: E731
    cs = [C("Slab", slab(), P, "Fracture_01", 3),
          C("Hatch", hatch(), D, "Fracture_01", 3, props={"SECTION": "InventoryAccess"})]
    bx, by, bc, btop = BODY
    cs.append(C("Body", prism_z(octagon(bx, by, bc), SLAB_TOP, btop), P, "Fracture_02", 3))
    for k, z in enumerate((SLAB_TOP + 0.05, btop - 0.12)):
        cs.append(C(f"BodyBand{k}", prism_z(octagon(bx, by, bc, 0.008), z, z + 0.05), D, "Fracture_02", 1))
    mx, my, mr, mtop = MAG
    for i, (sx, sy) in enumerate(((1, 1), (-1, 1), (1, -1), (-1, -1))):
        at = (sx * mx, sy * my)
        cs.append(C(f"Magazine{i}", cyl("z", at, mr, SLAB_TOP, mtop, seg(1.0)), D, "Fracture_02", 3))
        for j, z in enumerate((SLAB_TOP + 0.06, mtop - 0.1)):
            cs.append(C(f"MagazineRing{i}{j}", cyl("z", at, mr + 0.012, z, z + 0.04, seg(1.0)), CH, "Fracture_02", 1))
    hr, hw = HUB
    cs.append(C("Hub", cyl("x", (HEAD_AT.y, HEAD_AT.z), hr, -hw, hw, seg(1.0)), D, "Fracture_02", 3))
    for name in sorted({m for lvl in HEAD for m in lvl}):
        cs.append(C(f"Head_{name}", None, name, "Fracture_03", 3, game=(HEAD, name)))
    for name in sorted({m for lvl in PORTS for m in lvl}):
        cs.append(C(f"Port_{name}", None, name, "Fracture_01", 3,
                    props={"SECTION": PORT_SECTION, "ConstructionMeshPreset": "Conveyor_Port"}, game=(PORTS, name)))
    return cs


def far_parts():
    """The last level, one material (the game turret's far texture): the game head's far mesh and the body and slab as
    one box in a plain painted spot of that texture."""
    def body_box(bm, segs):
        box((-H, -H, -H), (H, H, MAG[3]))(bm, segs)
        uv = bm.loops.layers.uv.verify()
        for f in bm.faces:
            for l in f.loops:
                l[uv].uv = LASTLOD_GREY
        return []
    body_box.own_uv = True
    out = [C("FarBody", body_box, LAST, "Fracture_01")]
    for name in sorted(HEAD[-1]):
        if name != LAST:
            raise SystemExit(f"forge: the game head's far level isn't all {LAST} any more ({sorted(HEAD[-1])})")
        out.append(C(f"Head_{name}", None, name, "Fracture_03", game=(HEAD, name)))
    return out


# ------------------------------------------------------------------------------------------------------------ objects
def box_uv(bm, scale):
    uv = bm.loops.layers.uv.verify()
    for f in bm.faces:
        n = f.normal
        ax = max(range(3), key=lambda i: abs(n[i]))
        for l in f.loops:
            co = l.vert.co
            u, v = [(co.y, co.z), (co.x, co.z), (co.x, co.y)][ax]
            l[uv].uv = (u * scale + 0.5, v * scale + 0.5)


def tag(o, group, props):
    o["Group"] = group
    o["ColliderMeshGroups"] = group
    o["ConstructionMeshPreset"] = "Default"
    o["ConstructionMeshType"] = "Default"
    o["ConstructionMeshVisibility"] = "AlwaysVisible"
    for k, val in props.items():
        o[k] = val


def realise(c, level, group, dent=0.0, props=True):
    if c.game is not None:
        meshes, name = c.game
        data = meshes[min(level, len(meshes) - 1)].get(name)
        if not data:
            return None
        build = game_part(data)
    else:
        build = c.build
    me = bpy.data.meshes.new(c.name)
    bm = bmesh.new()
    segs = LEVELS[min(level, len(LEVELS) - 1)]
    smooth = build(bm, segs) or []
    for f in bm.faces:
        f.smooth = c.game is not None
    for f in smooth:
        if f.is_valid:
            f.smooth = True
    if dent > 0:
        bm.normal_update()
        for vtx in bm.verts:
            d = noise.noise(vtx.co * 2.5 + Vector((3.1, 7.7, 1.3)))
            if d > 0.2:
                vtx.co -= vtx.normal * dent * (d - 0.2)
    bm.normal_update()
    if not getattr(build, "own_uv", False):
        box_uv(bm, UV_SCALE.get(c.material, 0.4))
    bm.to_mesh(me)
    bm.free()
    if getattr(build, "normals", None) is not None:   # (the game's meshes: their own normals)
        me.normals_split_custom_set([n for fi in build.used for n in build.normals[fi]])
    o = bpy.data.objects.new(c.name, me)
    bpy.context.scene.collection.objects.link(o)
    o.data.materials.append(mat(c.material))
    if props:
        extra = dict(c.props)
        if group == INTACT and "SECTION" in extra:
            group = c.piece   # (the port and hatch keep their piece's group, as the game's launcher has them)
        tag(o, group, extra)
    return o


def clear():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def export_fbx(path):
    bpy.ops.export_scene.fbx(filepath=path, use_selection=False, object_types={"MESH"}, mesh_smooth_type="FACE",
                             use_tspace=True, path_mode="STRIP", use_triangles=True, bake_anim=False, use_custom_props=True,
                             global_scale=0.01)   # Blender writes FBX in centimetres; the SDK reads the raw numbers as metres


CS = parts()


def build_level(kind, level):
    """kind: base (the whole), fractured, deformed (in its pieces)."""
    clear()
    pieces = kind != "base"
    dent = 0.012 if kind == "deformed" else 0.0
    cs = far_parts() if level == FAR else [c for c in CS if c.keep >= level]
    out = []
    for c in cs:
        o = realise(c, FAR if level == FAR else level, c.piece if pieces else INTACT, dent=dent if c.game is None else 0.0)
        if o is not None:
            out.append(o)
    return out


def triangles_of(objs):
    return sum(len(p.vertices) - 2 for o in objs for p in o.data.polygons)


def bounds_of(objs):
    pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
    return Vector([min(p[i] for p in pts) for i in range(3)]), Vector([max(p[i] for p in pts) for i in range(3)])


def sdk_plan(lo, hi, lod0, broken):
    """The Mod SDK's LOD count and triangle limits for a model (ModelLimitsChecker, as the tractor turret's forge has it)."""
    x, y, z = (hi - lo)
    surface = 2 * (x * y + y * z + x * z)
    data, li, ui, ratio = None, 0, 0, 0.0
    for ui, (step, row) in enumerate(STEPS):
        if surface <= step:
            li = max(0, ui - 1)
            lstep, lrow = STEPS[li]
            ratio = (surface - lstep) / (step - lstep) if step > lstep else 0.0
            data = [lrow[min(i, len(lrow) - 1)] + (row[i] - lrow[min(i, len(lrow) - 1)]) * ratio for i in range(len(row))]
            break
    if data is None:
        li = ui = len(STEPS) - 1
        data = list(STEPS[li][1])
    bias = len(data) - 1
    while data[bias] < lod0 and bias > 0:
        bias -= 1
    num = len(STEPS[li][1]) if not ratio > 25 / 74 else len(STEPS[ui][1])
    count = 1 if num <= bias else min(num - bias, 8)
    limits = []
    for lod in range(count):
        idx = min(bias + lod, len(data) - 1)
        v = int(STEPS[li][1][-1]) if (ratio < 25 / 74 and idx == len(STEPS[li][1]) - 1) else int(data[idx])
        limits.append(int(math.floor(v * BROKEN)) if broken else v)
    return count, limits


def material_cap(edge, lod, lods, broken):
    if lod == lods - 1:
        return 1
    if broken:
        return 32
    row = (18, 18, 12, 7, 1) if edge > 2 else (8, 8, 6, 4, 1) if edge >= 0.5 else (4, 3, 1)
    return row[min(lod, len(row) - 1)]


# --------------------------------------------------------------------------------------------------------- collision
BOX_TRIS = [0, 1, 2, 1, 3, 2, 4, 6, 5, 5, 6, 7, 0, 4, 1, 1, 4, 5, 2, 3, 6, 3, 7, 6, 0, 2, 4, 2, 6, 4, 1, 5, 3, 3, 5, 7]
QUAD_TRIS = [0, 1, 2, 0, 2, 3]


def box_shape(name, lo, hi):
    return name, [(x, y, z) for x in (lo[0], hi[0]) for y in (lo[1], hi[1]) for z in (lo[2], hi[2])], BOX_TRIS


def quad_shape(name, pts):
    return name, pts, QUAD_TRIS


def write_gltf(path, shapes):
    blob = b""
    views, accessors, meshes, nodes, colliders = [], [], [], [], []
    for i, (name, pts, tris) in enumerate(shapes):
        verts = [(x, z, -y) for x, y, z in pts]
        pos = b"".join(struct.pack("<3f", *v) for v in verts)
        idx = b"".join(struct.pack("<H", t) for t in tris)
        for data, target in ((pos, 34962), (idx, 34963)):
            blob += bytes((4 - len(blob) % 4) % 4)
            views.append({"buffer": 0, "byteLength": len(data), "byteOffset": len(blob), "target": target})
            blob += data
        accessors.append({"bufferView": 2 * i, "componentType": 5126, "count": len(verts), "type": "VEC3",
                          "min": [min(v[j] for v in verts) for j in range(3)], "max": [max(v[j] for v in verts) for j in range(3)]})
        accessors.append({"bufferView": 2 * i + 1, "componentType": 5123, "count": len(tris), "type": "SCALAR"})
        meshes.append({"name": name, "primitives": [{"attributes": {"POSITION": 2 * i}, "indices": 2 * i + 1}]})
        colliders.append({"collisionSystems": ["System_0"], "collideWithSystems": ["System_0"], "convex": {"mesh": i}})
        nodes.append({"extensions": {"MSFT_rigid_bodies": {"rigidBody": {"inverseMass": 1}, "collider": i, "physicsMaterial": 0}},
                      "mesh": i, "name": name})
    gltf = {
        "asset": {"generator": "Grid Robotics forge_mine_layer.py", "version": "2.0"},
        "extensionsUsed": ["MSFT_collision_primitives", "MSFT_rigid_bodies"],
        "extensions": {"MSFT_collision_primitives": {"colliders": colliders},
                       "MSFT_rigid_bodies": {"physicsMaterials": [{"staticFriction": 0.5, "dynamicFriction": 0.5, "restitution": 0}]}},
        "scene": 0, "scenes": [{"name": "Scene", "nodes": list(range(len(nodes)))}],
        "nodes": nodes, "meshes": meshes, "accessors": accessors, "bufferViews": views,
        "buffers": [{"byteLength": len(blob), "uri": "data:application/octet-stream;base64," + base64.b64encode(blob).decode()}],
    }
    with open(path, "w") as f:
        json.dump(gltf, f, indent=1)


# ------------------------------------------------------------------------------------------------------------ the forge
names = {"base": STEM, "fractured": STEM + "_Fractured", "deformed": STEM + "_Deformed"}
parts_by_kind, materials, triangles, sizes = {}, {}, {}, {}
for kind, base_name in names.items():
    broken = kind != "base"
    counts = [triangles_of(build_level(kind, level)) for level in range(FAR + 1)]
    lo, hi = bounds_of(build_level(kind, 0))
    lods, limits = sdk_plan(lo, hi, counts[0], broken)
    chosen = []
    for i, limit in enumerate(limits):
        if i == lods - 1:
            if counts[FAR] > limit:
                raise SystemExit(f"forge: the {kind} model's far level has {counts[FAR]} triangles, over the SDK's {limit}")
            chosen.append(FAR)
            continue
        start = chosen[-1] + 1 if chosen else 0
        level = next((l for l in range(start, FAR) if counts[l] <= limit), None)
        if level is None:
            raise SystemExit(f"forge: the {kind} model has no level under {limit} triangles for its LOD{i} ({counts})")
        chosen.append(level)
    for f in os.listdir(OUT):
        if f.startswith(base_name + "_LOD") and f.endswith((".fbx", ".fbx.meta")):
            os.remove(os.path.join(OUT, f))
    edge = max(hi - lo)
    sizes[kind] = [round(v, 4) for v in hi - lo]
    for lod, level in enumerate(chosen):
        objs = build_level(kind, level)
        used = sorted({s.material.name for o in objs for s in o.material_slots})
        cap = material_cap(edge, lod, len(chosen), broken)
        if len(used) > cap:
            raise SystemExit(f"forge: the {kind} model's LOD{lod} uses {len(used)} materials, over the SDK's {cap}: {used}")
        if not used:
            raise SystemExit(f"forge: the {kind} model's LOD{lod} is empty")
        materials.setdefault(kind, {})[str(lod)] = used
        triangles.setdefault(kind, []).append(triangles_of(objs))
        if lod == 0:
            parts_by_kind[kind] = sorted({f"{o['Group']}-{s.material.name}" for o in objs for s in o.material_slots})
        export_fbx(os.path.join(OUT, base_name + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"))
    print(f"forge: {kind}: levels {counts} -> LODs {triangles[kind]} (the SDK's {limits}), materials {[len(v) for v in materials[kind].values()]}")

# collision: the slab, the body with its magazines, the head; mount faces on the bottom and the slab's sides
head_lo = HEAD_M @ Vector((-0.556, -0.512, -0.25))
head_hi = HEAD_M @ Vector((0.556, 0.756, 0.265))
mid = (MAG[0] + MAG[2], max(BODY[1], MAG[1] + MAG[2]))
slab_box = ((-H, -H, -H), (H, H, SLAB_TOP + 0.01))
mid_box = ((-mid[0], -mid[1], SLAB_TOP), (mid[0], mid[1], MAG[3] + 0.01))
head_box = (tuple(head_lo), tuple(head_hi))
mounts = [quad_shape("Mountpoints_Bottom", [(-H, -H, -H), (H, -H, -H), (H, H, -H), (-H, H, -H)])]
z1 = SLAB_TOP - CHAMFER
for name, pts in (("Back", [(-H, -H, -H), (H, -H, -H), (H, -H, z1), (-H, -H, z1)]),
                  ("Front", [(-H, H, -H), (H, H, -H), (H, H, z1), (-H, H, z1)]),
                  ("Left", [(-H, -H, -H), (-H, H, -H), (-H, H, z1), (-H, -H, z1)]),
                  ("Right", [(H, -H, -H), (H, H, -H), (H, H, z1), (H, -H, z1)])):
    mounts.append(quad_shape(f"Mountpoints_{name}", pts))
write_gltf(os.path.join(OUT, f"{STEM}_collision.gltf"),
           [box_shape("Slab", *slab_box), box_shape("Body", *mid_box), box_shape("Head", *head_box)] + mounts)
piece_boxes = {"Fracture_01": slab_box, "Fracture_02": mid_box, "Fracture_03": head_box}
for kind in ("fractured", "deformed"):
    write_gltf(os.path.join(OUT, f"{names[kind]}_collision.gltf"), [box_shape(p, *piece_boxes[p]) for p in PIECES])


def render_icon(path):
    clear()
    for c in CS:
        o = realise(c, 0, INTACT, props=False)
        if o is not None and c.material.startswith("AtlasDecal"):
            o.hide_render = True
    scene = bpy.context.scene
    cam_data = bpy.data.cameras.new("Cam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = 4.3
    cam = bpy.data.objects.new("Cam", cam_data)
    scene.collection.objects.link(cam)
    target = Vector((0, 0, -0.05))
    cam.location = target + Vector((-2.2, 3.4, 2.4))
    cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.camera = cam
    scene.render.engine = "BLENDER_WORKBENCH"
    scene.render.film_transparent = True
    scene.view_settings.view_transform = "Standard"   # (the default tone mapping greys it down)
    scene.view_settings.exposure = 0.8
    sh = scene.display.shading
    sh.light = "STUDIO"
    sh.color_type = "MATERIAL"
    sh.show_cavity = True
    sh.show_shadows = True
    sh.show_specular_highlight = True
    scene.render.resolution_x = scene.render.resolution_y = 200
    scene.render.filepath = path
    bpy.ops.render.render(write_still=True)


render_icon(os.path.join(OUT, f"{STEM}_200.png"))
muzzles = [list(HEAD_M @ Vector(p)) for p in BARRELS]
layout = {"half": H, "intact_group": INTACT, "pieces": PIECES, "critical": PIECES, "parts": parts_by_kind,
          "materials": materials, "triangles": triangles, "sizes": sizes, "muzzles": [[round(c, 4) for c in m] for m in muzzles],
          "port": [0, 0, -H + 0.0227], "hatch": [0, -H + HATCH[3], (HATCH[1] + HATCH[2]) / 2], "hatch_size": [2 * HATCH[0], HATCH[2] - HATCH[1]],
          "head_scale": K, "head_at": list(HEAD_AT), "pods_back": round((HEAD_M @ Vector((0, -0.512, 0))).y, 4)}
with open(LAYOUT, "w") as f:
    json.dump(layout, f, indent=1)
print(f"forged {STEM}: triangles {triangles}, materials {materials['base']['0']}, muzzles {layout['muzzles']} -> {OUT}")
