# Forges the Elbow Joint: a rotor that spins with a hinge on it that bends (sdkmod/GridRobotics/Assets/ElbowJoint). A
# junction box, hoses, bolt rings and access covers; the game's own decals (decals.py: screws, grilles, labels, hazard
# stripes) on the flat faces.
#
#   blender --background --factory-startup --python tools/elbow/forge_elbow.py -- sdkmod/GridRobotics/Assets/ElbowJoint [--preview DIR]
#
# Four blocks a size (make_elbow.py copies the game's rotor and hinge definitions onto them):
#   Joint      the rotor's base: a mount plate, a dark motor housing, a flange on top (placed by the player)
#   RotorHead  the rotor's head: a turntable on the flange (the Joint builds it)
#   Hinge      the hinge's base: a fork on the turntable (the plugin adds it to the turntable's grid; by hand without it)
#   HingeHead  the hinge's head: a knuckle between the fork's arms, a neck, a mount plate on top (the Hinge builds it)
# The Joint and RotorHead share one frame (their pivots, the spin's, meet at the flange); the Hinge and HingeHead share one
# a whole number of cells higher (their pivots, the bend's, on the fork's axle). All four fit the Joint's one cube.
#
# Writes, for each size (250, 50) and block: Elbow<size>_<block>*.fbx (LODs), _Fractured / _Deformed (in pieces),
# _collision.gltf (convex shapes; Mountpoints_Collider quads on its mount faces), the build icons Elbow250_<block>_200.png
# (shared by both sizes), and tools/elbow/layout.json for make_elbow.py.
# Coordinates: Blender Z up, +Y the block's front, metres; block space is (x, z, -y).
import bpy, bmesh, sys, os, json, math, struct, base64
from mathutils import Vector, noise

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import decals   # noqa: E402

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
PREVIEW = None
if "--preview" in argv:
    i = argv.index("--preview")
    PREVIEW = os.path.abspath(argv[i + 1])
    del argv[i:i + 2]
OUT = os.path.abspath(argv[0] if argv else ".")
LAYOUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "layout.json")
os.makedirs(OUT, exist_ok=True)

P, D, M = "PaintedMetalColorable", "PaintedMetalDarker", "BrushedMetal"
COLOURS = {P: (0.50, 0.52, 0.55, 1), D: (0.07, 0.075, 0.08, 1), M: (0.72, 0.72, 0.74, 1),
           "AtlasDecal_Parts02": (0.3, 0.3, 0.32, 1), "AtlasDecal_Stickers01": (0.1, 0.1, 0.1, 1), "AtlasDecal_Stickers02": (0.85, 0.85, 0.8, 1)}
DECAL = "AtlasDecal"                          # (the game's decal atlases' materials start so)
LEVELS = [(64, 0), (32, 0), (20, 1), (12, 2), (8, 3)]   # (round segments, what's kept: parts whose keep is at least this)
FAR = len(LEVELS)                             # (and after them, plain boxes)
ROWS = [(0.25, [4000, 700, 32]), (0.5, [12000, 2000, 400, 32]), (2.5, [24000, 7000, 3000, 400, 32]), (5.0, [40000, 14000, 6000, 800, 32])]
STEPS = [(6 * s * s, v) for s, v in ROWS]     # (the Mod SDK's ModelLimitsChecker: triangles per LOD by the bounds' surface)
BOLT_ANGLES = (50, 70, 90, 110, 130, 230, 250, 270, 290, 310)   # (the turntable's bolts: clear of the fork's plate)


def mat(name):
    m = bpy.data.materials.get(name)
    if m is None:
        m = bpy.data.materials.new(name)
        m.diffuse_color = COLOURS.get(name, (0.5, 0.5, 0.5, 1))
    return m


# ------------------------------------------------------------------------------------------------------------ shapes
def circ(c, r, n, axis, a, phase=0.0):
    """n points round a circle of radius r about the axis through c, at a along it."""
    out = []
    for i in range(n):
        t = phase + 2 * math.pi * i / n
        u, v = r * math.cos(t), r * math.sin(t)
        out.append({"z": (c[0] + u, c[1] + v, a), "x": (a, c[1] + u, c[2] + v), "y": (c[0] + u, a, c[2] + v)}[axis])
    return out


def solid(loops_of):
    """A closed solid through loops of points (each the same count), capped at both ends."""
    def b(bm, segs):
        for loops in loops_of(segs):
            vs = [[bm.verts.new(p) for p in L] for L in loops]
            faces = []
            n = len(vs[0])
            for a, t in zip(vs, vs[1:]):
                for i in range(n):
                    j = (i + 1) % n
                    faces.append(bm.faces.new([a[i], a[j], t[j], t[i]]))
            faces.append(bm.faces.new(list(reversed(vs[0]))))
            faces.append(bm.faces.new(vs[-1]))
            bmesh.ops.recalc_face_normals(bm, faces=faces)
    return b


def nseg(segs, k):
    return max(6, int(round(segs * k)))


def cyl(c, r, a0, a1, axis="z", k=1.0, ch0=0.0, ch1=0.0, n=None):
    """A cylinder along an axis from a0 to a1, its ends' edges chamfered ch0, ch1."""
    def loops(segs):
        m = n or nseg(segs, k)
        L = [circ(c, r - ch0, m, axis, a0)] if ch0 else []
        L += [circ(c, r, m, axis, a0 + ch0), circ(c, r, m, axis, a1 - ch1)]
        L += [circ(c, r - ch1, m, axis, a1)] if ch1 else []
        return [L]
    return solid(loops)


def tube(c, ro, ri, a0, a1, axis="z", k=1.0):
    """A washer: outer and inner radius, from a0 to a1 along the axis."""
    def b(bm, segs):
        n = nseg(segs, k)
        loops = [[bm.verts.new(p) for p in circ(c, r, n, axis, a)] for r, a in ((ro, a0), (ro, a1), (ri, a0), (ri, a1))]
        ob, ot, ib, it = loops
        faces = []
        for i in range(n):
            j = (i + 1) % n
            faces += [bm.faces.new([ob[i], ob[j], ot[j], ot[i]]), bm.faces.new([ib[j], ib[i], it[i], it[j]]),
                      bm.faces.new([ot[i], ot[j], it[j], it[i]]), bm.faces.new([ob[j], ob[i], ib[i], ib[j]])]
        bmesh.ops.recalc_face_normals(bm, faces=faces)
    return b


def octagon(x0, y0, x1, y1, c):
    if c <= 0:
        return [(x0, y0), (x1, y0), (x1, y1), (x0, y1)]
    return [(x0 + c, y0), (x1 - c, y0), (x1, y0 + c), (x1, y1 - c), (x1 - c, y1), (x0 + c, y1), (x0, y1 - c), (x0, y0 + c)]


def prism(lo, hi, c=0.0):
    """A box along Z, its four upright edges cut c."""
    return solid(lambda segs: [[[(x, y, lo[2]) for x, y in octagon(lo[0], lo[1], hi[0], hi[1], c)],
                                [(x, y, hi[2]) for x, y in octagon(lo[0], lo[1], hi[0], hi[1], c)]]])


def box(lo, hi):
    return prism(lo, hi, 0.0)


def loft(r0, z0, r1, z1, c0, c1):
    """A tapered post: the octagon of half-sizes r0 (x, y) at z0 to r1's at z1."""
    return solid(lambda segs: [[[(x, y, z0) for x, y in octagon(-r0[0], -r0[1], r0[0], r0[1], c0)],
                                [(x, y, z1) for x, y in octagon(-r1[0], -r1[1], r1[0], r1[1], c1)]]])


def fork(x0, x1, xo, hy, zb, zt, ztop):
    """The fork in one piece (its far level): a U seen from the front (the plate from zb to zt, arms x0..x1 up to ztop),
    hy deep each way."""
    u = [(-xo, zb), (xo, zb), (xo, ztop), (x0, ztop), (x0, zt), (-x0, zt), (-x0, ztop), (-xo, ztop)]
    return solid(lambda segs: [[[(x, -hy, z) for x, z in u], [(x, hy, z) for x, z in u]]])


def arm_profile(hy, zb, za, m):
    """The fork's arm seen from the side (y, z): upright from zb to the axle za, rounded over it."""
    return [(-hy, zb), (hy, zb)] + [(hy * math.cos(math.pi * i / m), za + hy * math.sin(math.pi * i / m)) for i in range(m + 1)]


def arm(x0, x1, hy, zb, za):
    return solid(lambda segs: [[[(x0, y, z) for y, z in arm_profile(hy, zb, za, max(4, segs // 2))],
                                [(x1, y, z) for y, z in arm_profile(hy, zb, za, max(4, segs // 2))]]])


def frame(n):
    """Two unit vectors square to the direction n and to each other."""
    n = Vector(n).normalized()
    u = n.cross(Vector((0, 0, 1)) if abs(n.z) < 0.9 else Vector((1, 0, 0))).normalized()
    return u, n.cross(u)


def studs(spots, r, h, sides=6):
    """Bolt heads (hexagons; sides None: round) at spots, each (a point on a face, the way out of it), h tall."""
    def loops(segs):
        m = sides or nseg(segs, 0.25)
        out = []
        for p, d in spots:
            d = Vector(d).normalized()
            u, v = frame(d)
            ring = [Vector(p) + (u * math.cos(t) + v * math.sin(t)) * r for t in (math.pi / 6 + 2 * math.pi * i / m for i in range(m))]
            out.append([[tuple(q) for q in ring], [tuple(q + d * h) for q in ring]])
        return out
    return solid(loops)


def catmull(p0, p1, p2, p3, t):
    return 0.5 * (2 * p1 + (p2 - p0) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t * t + (3 * p1 - p0 - 3 * p2 + p3) * t ** 3)


def hose(path, r, k=0.16):
    """A pipe of radius r along a smooth curve through the points of path, its ends capped."""
    def loops(segs):
        m = nseg(segs, k)
        sub = max(2, segs // 16)
        ps = [Vector(p) for p in path]
        pts = []
        for i in range(len(ps) - 1):
            p0, p1, p2, p3 = ps[max(i - 1, 0)], ps[i], ps[i + 1], ps[min(i + 2, len(ps) - 1)]
            pts += [catmull(p0, p1, p2, p3, j / sub) for j in range(sub)]
        pts.append(ps[-1])
        u = frame(pts[1] - pts[0])[0]
        rings = []
        for i, p in enumerate(pts):
            t = (pts[min(i + 1, len(pts) - 1)] - pts[max(i - 1, 0)]).normalized()
            u = (u - t * u.dot(t)).normalized()   # (carried along the curve: no twist)
            v = t.cross(u)
            rings.append([tuple(p + (u * math.cos(a) + v * math.sin(a)) * r) for a in (2 * math.pi * j / m for j in range(m))])
        return [rings]
    return solid(loops)


def rbox(r0, r1, hw, z0, z1, ang, c=0.0):
    """A box along Z standing out from the axis at ang degrees: r0 to r1 out, hw each way across, its upright edges cut c."""
    ca, sa = math.cos(math.radians(ang)), math.sin(math.radians(ang))
    pts = [(ca * u - sa * v, sa * u + ca * v) for u, v in octagon(r0, -hw, r1, hw, c)]
    return solid(lambda segs: [[[(x, y, z0) for x, y in pts], [(x, y, z1) for x, y in pts]]])


def turn(p, ang):
    """(out, across, z) at ang degrees about Z: the point."""
    ca, sa = math.cos(math.radians(ang)), math.sin(math.radians(ang))
    return (ca * p[0] - sa * p[1], sa * p[0] + ca * p[1], p[2])


def xplate(x0, x1, y0, y1, z0, z1, c=0.0):
    """A plate across X (x0 to x1), its outline in (y, z) with its corners cut c."""
    o = octagon(y0, z0, y1, z1, c)
    return solid(lambda segs: [[[(x0, y, z) for y, z in o], [(x1, y, z) for y, z in o]]])


def bolts(points, r, h, axis="z"):
    """Hex bolt heads at points, h along the axis (negative: the other way)."""
    def loops(segs):
        out = []
        for p in points:
            a0 = {"z": p[2], "x": p[0]}[axis]
            out.append([circ(p, r, 6, axis, a0, math.pi / 6), circ(p, r, 6, axis, a0 + h, math.pi / 6)])
        return out
    return solid(loops)


def ring_points(z, R, angles):
    return [(R * math.cos(math.radians(a)), R * math.sin(math.radians(a)), z) for a in angles]


# ------------------------------------------------------------------------------------------------------- conveyor ports The
# game's own conveyor port (its yellow-framed opening, ConveyorsAtlas), taken from its rotor's models in the Mod SDK: the
# bottom one onto the Joint's underside, the top one onto the RotorHead's disc and the HingeHead's top plate, so the elbow's
# ports look as the game's do. Our plates get a hole where they sit.
def _find_sdk():
    """The Space Engineers 2 Mod SDK (Steam tool): SE2_MODSDK, else found through Steam (tools/rmtools.py)."""
    if os.environ.get("SE2_MODSDK"):
        return os.environ["SE2_MODSDK"]
    try:
        here = os.path.dirname(os.path.abspath(__file__))
        sys.path.insert(0, os.path.dirname(here))
        from rmtools import find_sdk
        found = find_sdk()
        return str(found) if found else ""
    except Exception:
        return ""


SDK = _find_sdk()
SDK_BLOCKS = os.environ.get("SE2_SDK_BLOCKS", os.path.join(SDK, "GameData", "Vanilla", "Assets", "Blocks"))
PORT_SOURCES = {("250", "bottom"): ("Rotor/250/Models/NonFractured/RotorBase/RotorBase.fbx", "ConveyorBottom"),
                ("250", "top"): ("Rotor/250/Models/NonFractured/S1_RotorHead/S1_RotorHead.fbx", "ConveyorTop"),
                ("50", "bottom"): ("Rotor/50/Models/NonFractured/RotorBase/RotorBase.fbx", "ConveyorBottom"),
                ("50", "top"): ("Rotor/50/Models/NonFractured/S1_RotorHead/S1_RotorHead.fbx", "ConveyorTop")}
PORT_MAT = "ConveyorsAtlas"
PORTS = {}


def load_ports():
    """Each port's triangles: (verts, faces, uvs per face corner), and its outline: half width, the face it sits in, depth."""
    for key, (rel, obj_name) in PORT_SOURCES.items():
        bpy.ops.wm.read_factory_settings(use_empty=True)
        bpy.ops.import_scene.fbx(filepath=os.path.join(SDK_BLOCKS, rel))
        o = next((x for x in bpy.data.objects if x.type == "MESH" and x.name.startswith(obj_name)), None)
        if o is None:
            raise SystemExit(f"forge: no {obj_name} in {rel}")
        me, mw = o.data, o.matrix_world
        uv = me.uv_layers.active
        verts = [tuple(mw @ v.co) for v in me.vertices]
        faces, uvs = [], []
        for f in me.polygons:
            faces.append(tuple(f.vertices))
            uvs.append(tuple(tuple(uv.data[li].uv) for li in f.loop_indices))
        zs = [v[2] for v in verts]
        half = max(max(abs(v[0]), abs(v[1])) for v in verts)
        face = min(zs) if key[1] == "bottom" else max(zs)
        PORTS[key] = dict(verts=verts, faces=faces, uvs=uvs, half=half, face=face, depth=max(zs) - min(zs))
        print(f"forge: port {key}: {len(faces)} faces, {2 * half:.3f} m wide, {PORTS[key]['depth'] * 100:.1f} cm deep")


def port_part(key, face_z, scale=1.0):
    """The port set into a face at height face_z (its outer face there), scaled about its middle."""
    P_ = PORTS[key]

    def build(bm, segs):
        uvl = bm.loops.layers.uv.verify()
        vs = [bm.verts.new(((x * scale), (y * scale), face_z + (z - P_["face"]) * scale)) for x, y, z in P_["verts"]]
        for f, cuv in zip(P_["faces"], P_["uvs"]):
            try:
                nf = bm.faces.new([vs[i] for i in f])
            except ValueError:
                continue   # (a doubled face)
            for l, u in zip(nf.loops, cuv):
                l[uvl].uv = u
    build.own_uv = True
    return build


def port_cut(key, face_z, scale=1.0):
    """The box our parts lose where the port sits: its width, from its face to its depth (and a hair beyond)."""
    P_ = PORTS[key]
    h = P_["half"] * scale - 0.0005
    d = P_["depth"] * scale + 0.002
    lo, hi = (face_z - 0.001, face_z + d) if key[1] == "bottom" else (face_z - d, face_z + 0.001)
    return (-h, -h, lo), (h, h, hi)


# ---------------------------------------------------------------------------------------------------------------- decals
# The game's own decals (decals.py copies their pieces, atlas UVs and sizes from the Mod SDK's turret models at forge
# time): flat pieces a hair off the faces, on the game's decal materials. A decal's place is a function of the level's
# round segments, so one on a round part sits on that level's flat facet.
DECALS = {}


def decal_mesh(specs):
    """Decals in one mesh: specs of (catalogue name, place(segs) -> (centre, normal, right), scale, lift)."""
    def build(bm, segs):
        uvl = bm.loops.layers.uv.verify()
        for name, place, scale, lift in specs:
            centre, normal, right = place(segs)
            for poly in decals.lay(decals.get(DECALS, name), centre, normal, right, scale, lift):
                f = bm.faces.new([bm.verts.new(p) for p, _ in poly])
                for loop, (_, uv) in zip(f.loops, poly):
                    loop[uvl].uv = uv
    build.own_uv = True
    return build


def flat(c, n, right=None):
    """A decal's place on a flat face: its middle c, facing n; it reads upright from outside (or along right)."""
    n_ = Vector(n).normalized()
    r_ = Vector(right) if right is not None else Vector((0, 0, 1)).cross(n_)
    return lambda segs: (Vector(c), n_, r_)


def on_round_x(cy, cz, r, x, deg, k=1.0, right=(1, 0, 0)):
    """A decal's place on a round part along X (its axis at (cy, cz), radius r, segs * k round): at x, on the level's flat
    facet nearest deg (0 = +Y, 90 = +Z), its picture's right along right."""
    def place(segs):
        m = nseg(segs, k)
        step = 2 * math.pi / m
        t = (round(math.radians(deg) / step - 0.5) + 0.5) * step
        d = r * math.cos(step / 2)
        return Vector((x, cy + d * math.cos(t), cz + d * math.sin(t))), Vector((0, math.cos(t), math.sin(t))), Vector(right)
    return place


# The atlases' pictures, for the icons and previews (Workbench shows a material's active image in TEXTURE colour mode;
# the game draws its own): each its albedo with its alpha mask, read once.
ATLAS_DIR = os.path.join(SDK, "GameData", "Vanilla", "Assets", "BlockMaterials", "Decals", "Atlases")
ATLASES = {"AtlasDecal_Parts02": ("Stickers", "AtlasDecal_Parts02", "AtlasDecal_Parts02"),
           "AtlasDecal_Stickers01": ("Stickers", "AtlasSticker01", "Merged", "AtlasDecal_Stickers01"),
           "AtlasDecal_Stickers02": ("Stickers", "AtlasSticker02", "Atlas_Sticker02")}
_PIXELS = {}


def atlas_image(name, res=2048):
    import numpy as np
    if name not in _PIXELS:
        got = []
        for suffix in ("_albedo.png", "_alphamask.png"):
            im = bpy.data.images.load(os.path.join(ATLAS_DIR, *ATLASES[name]) + suffix)
            im.scale(res, res)
            px = np.empty(res * res * 4, dtype=np.float32)
            im.pixels.foreach_get(px)
            bpy.data.images.remove(im)
            got.append(px)
        got[0][3::4] = got[1][0::4]
        _PIXELS[name] = got[0]
    img = bpy.data.images.new(name, res, res, alpha=True)
    img.pixels.foreach_set(_PIXELS[name])
    return img


def show_decals(objs):
    """The decals' materials given their atlas pictures (with alpha), for a render."""
    for m in {s.material for o in objs for s in o.material_slots if s.material and s.material.name in ATLASES}:
        m.use_nodes = True
        nt = m.node_tree
        bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = atlas_image(m.name)
        nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
        nt.links.new(tex.outputs["Alpha"], bsdf.inputs["Alpha"])
        nt.nodes.active = tex
        m.blend_method = "CLIP"


# ------------------------------------------------------------------------------------------------------------ the design
class C:
    def __init__(self, name, build, material, piece, keep):
        self.name, self.build, self.material, self.piece, self.keep = name, build, material, piece, keep


def design(size):
    """The four blocks of a size: each its parts (in its own frame), far boxes, collision, mount faces, dummies, pieces. The
    whole elbow fits the one cube the Elbow Joint is placed in, the head's top plate its top face (it stood 4.25 m); the
    0.5 m is the 2.5 m a fifth the size. The numbers are the 2.5 m's: k() and z() scale them. Bent 90 degrees either way
    the head's plate clears the fork's arms and the turntable."""
    big = size == "250"
    s = 1.0 if big else 0.2
    W = 1.25 * s
    SPIN = -0.75 * s                     # the spin's pivot (the Joint's and RotorHead's frame), between their cells
    UP = 0.5 if big else 0.25            # the Hinge's frame over theirs: whole cells (2 / 1)
    PZ = 0.5 * s - UP                    # the bend's pivot in the Hinge's and HingeHead's frame (0 / -0.15)
    # (the Hinge's collision starts over the turntable's cells (one grid holds both): at 0.5 m its fork's plate shows only)
    FLOOR = math.ceil(-0.5 * s / 0.25 - 1e-6) * 0.25 - UP
    out = {"W": W, "spin": SPIN, "up": UP, "bend": PZ}

    def k(v):                            # a length
        return v * s

    def z(v):                            # a height in the Hinge's frame, from the bend's axle
        return PZ + v * s

    DK = 0 if big else -1                # (a decal's keep: at 0.5 m on its finest level only)

    def decal_parts(specs):
        """A block's decals (catalogue name, its piece, place, scale at 2.5 m) as parts: one a material and piece."""
        groups = {}
        for name, piece, place, scale in specs:
            groups.setdefault((decals.CATALOGUE[name][1], piece), []).append((name, place, scale * s, 0.0006))
        return [C(f"Decals_{m[len(DECAL) + 1:]}_{p[-2:]}", decal_mesh(g), m, p, DK) for (m, p), g in sorted(groups.items())]

    # ---- the Joint: mount plate, motor housing, flange (the stator)
    cs = [C("Plate", prism((-W, -W, k(-1.25)), (W, W, k(-1.13)), k(0.10)), P, "Fracture_01", 9),
          C("CornerBolts", bolts([(x * k(1.05), y * k(1.05), k(-1.13)) for x in (-1, 1) for y in (-1, 1)], k(0.045), k(0.035)), M, "Fracture_01", 0),
          C("Housing", cyl((0, 0, 0), k(1.05), k(-1.13), k(-0.88)), D, "Fracture_01", 9),
          C("Flange", cyl((0, 0, 0), k(1.20), k(-0.88), k(-0.765), ch0=k(0.02), ch1=k(0.03)), P, "Fracture_02", 9),
          C("Race", tube((0, 0, 0), k(0.55), k(0.30), k(-0.77), k(-0.755)), M, "Fracture_02", 2),
          C("FlangeBolts", bolts(ring_points(k(-0.765), k(1.165), range(0, 360, 30 if big else 45)), k(0.03), k(0.018)), M, "Fracture_02", 0)]
    if big:
        cs.append(C("Hub", cyl((0, 0, 0), 0.30, -0.77, -0.758), D, "Fracture_02", 2))
    PK = 0 if big else -1                # (a port's keep: -1 = LOD0 only)
    cs.append(C("Port", port_part((size, "bottom"), k(-1.25)), PORT_MAT, "Fracture_01", PK))
    joint_cut = port_cut((size, "bottom"), k(-1.25))
    for i, zz in enumerate((-1.06, -0.96)):
        cs.append(C(f"Rib{i}", tube((0, 0, 0), k(1.10), k(1.0), k(zz - 0.022), k(zz + 0.022)), D, "Fracture_01", 1))
    # a junction box on the housing at its front right corner, a cable gland on it, a conduit from it into the plate
    JA = -45.0

    def jbox(across, zz):                # (a point on the box's outer face)
        return turn((k(1.28), k(across), k(zz)), JA)
    jn = turn((1, 0, 0), JA)
    cs += [C("JunctionBox", rbox(k(1.02), k(1.28), k(0.17), k(-1.13), k(-0.905), JA, k(0.03)), P, "Fracture_01", 2),
           C("Gland", studs([(jbox(0, -1.05), jn)], k(0.04), k(0.025), None), M, "Fracture_01", 1),
           C("Conduit", hose([turn((k(r_), 0, k(z_)), JA) for r_, z_ in ((1.29, -1.05), (1.34, -1.055), (1.37, -1.085), (1.38, -1.14))],
                             k(0.028)), D, "Fracture_01", 1)]
    zp = k(-1.19)                        # (the plate's sides: their middle's height)
    jd = [("label_serial", flat((k(-0.55), -W, zp), (0, -1, 0)), 1.4),
          ("slot", flat((k(0.40), -W, zp), (0, -1, 0)), 1.0), ("slot", flat((k(0.47), -W, zp), (0, -1, 0)), 1.0),
          ("label_a2", flat((k(-0.45), W, zp), (0, 1, 0)), 1.1),
          ("slot", flat((k(0.40), W, zp), (0, 1, 0)), 1.0), ("slot", flat((k(0.47), W, zp), (0, 1, 0)), 1.0),
          ("label_barcode", flat((W, k(0.45), zp), (1, 0, 0)), 1.3), ("label_barcode", flat((-W, k(-0.45), zp), (-1, 0, 0)), 1.3),
          ("label_hv_supply", flat(jbox(0, -0.955), jn), 1.2)]
    jd += [("hazard_stripes", flat((x * k(1.20), y * k(1.20), k(-1.13)), (0, 0, 1), (abs(y), abs(x), 0)), 1.4)   # (round the turntable)
           for x, y in ((0, -1), (0, 1), (1, 0), (-1, 0))]
    jd += [("screw", flat(jbox(a, zz), jn), 0.7) for a in (-0.115, 0.115) for zz in (-0.94, -1.10)]
    cs += decal_parts([(name, "Fracture_01", place, sc) for name, place, sc in jd])
    far = [box((-W, -W, k(-1.25)), (W, W, k(-0.765)))]
    shapes = [("Plate", hull_box((-W, -W, k(-1.25)), (W, W, k(-1.13)))),
              ("Housing", hull_points(circ((0, 0, 0), k(1.2), 16, "z", k(-1.13)) + circ((0, 0, 0), k(1.2), 16, "z", k(-0.765))))]
    mounts = [quad(k(-1.25), k(1.2), k(1.2), False)]
    dummies = {"Pivot": (0, 0, SPIN), "ConveyorBottom": (0, 0, k(-1.25)), "Effects": (0, 0, SPIN)}
    out["Joint"] = dict(cs=cs, far=far, shapes=shapes, mounts=mounts, dummies=dummies, pieces=["Fracture_01", "Fracture_02"], cut=joint_cut)

    # ---- the RotorHead: the turntable (a dark skirt under a flange disc in two, a dark band between, bolts round its top)
    # (everything that spins stays within SPIN_R of its axle, its collision within SPIN_HULL; its turntable reached 1.226 m,
    # the fork 1.32, the head's plate 1.5)
    cs = [C("Skirt", cyl((0, 0, 0), k(1.08), k(-0.745), k(-0.70)), D, "Fracture_01", 9),
          C("DiscLow", cyl((0, 0, 0), k(1.16), k(-0.70), k(-0.62), ch0=k(0.015)), P, "Fracture_01", 9),
          C("Band", tube((0, 0, 0), k(1.166), k(1.09), k(-0.62), k(-0.60)), D, "Fracture_01", 2),
          C("DiscTop", cyl((0, 0, 0), k(1.16), k(-0.60), k(-0.50), ch1=k(0.025)), P, "Fracture_02", 9),
          C("TopBolts", bolts(ring_points(k(-0.50), k(1.02), BOLT_ANGLES), k(0.04), k(0.014)), M, "Fracture_02", 0),
          # bolt heads round its lower disc's rim (from a hair inside it: its facets lie inside its round)
          C("RimBolts", studs([((k(1.152) * math.cos(a), k(1.152) * math.sin(a), k(-0.66)), (math.cos(a), math.sin(a), 0))
                               for a in (math.radians(11.25 + 22.5 * i) for i in range(16))], k(0.022), k(0.018)), M, "Fracture_01", 1)]
    zt = k(-0.5)                         # (its top, round its port: the Hinge's plate covers only |y| < 0.5)
    cs += decal_parts([("label_plate", "Fracture_02", flat((k(-0.30), k(-0.86), zt), (0, 0, 1), (1, 0, 0)), 1.6),
                       ("strip_marked", "Fracture_02", flat((k(0.22), k(-0.86), zt), (0, 0, 1), (1, 0, 0)), 1.0),
                       ("chevrons", "Fracture_02", flat((0, k(0.88), zt), (0, 0, 1), (0, 1, 0)), 2.0),
                       ("label_serial", "Fracture_02", flat((k(0.30), k(0.86), zt), (0, 0, 1), (-1, 0, 0)), 1.2)])
    far = [box((-k(1.16), -k(1.16), k(-0.745)), (k(1.16), k(1.16), k(-0.5)))]
    shapes = [("Turntable", hull_points(circ((0, 0, 0), k(1.14), 16, "z", k(-0.745)) + circ((0, 0, 0), k(1.14), 16, "z", k(-0.5))))]
    # its mount face on its top cell's face (the hinge's cells join its cells only through mount points there: at 0.5 m
    # its top, 0.1 m, lies 10 cm inside the cell, and the hinge, unjoined, was split off the grid and fell)
    TOPFACE = math.ceil(k(-0.5) / 0.25 - 1e-6) * 0.25
    mounts = [quad(TOPFACE, k(0.84) if big else W - 0.01, k(0.84) if big else W - 0.01, True)]
    # its top conveyor port, the game's rotor head's, set into the disc inside its bolt ring (the Hinge's plate covers
    # it when the Hinge is on)
    rs = min(1.0, k(0.94) / (PORTS[(size, "top")]["half"] * math.sqrt(2)))   # (inside its bolt ring, k(1.02))
    cs.append(C("Port", port_part((size, "top"), k(-0.5), rs), PORT_MAT, "Fracture_02", PK))
    rotor_cut = port_cut((size, "top"), k(-0.5), rs)
    dummies = {"Pivot": (0, 0, SPIN), "ConveyorTop": (0, 0, k(-0.5)), "Effects": (0, 0, SPIN)}
    out["RotorHead"] = dict(cs=cs, far=far, shapes=shapes, mounts=mounts, dummies=dummies, pieces=["Fracture_01", "Fracture_02"], cut=rotor_cut)

    # ---- the Hinge: the fork (its plate on the turntable, two arms rounded over the axle; dark bosses with screws outside)
    B0, T0 = z(-1.0), z(-0.86)           # (its plate: on the turntable)
    X0, X1, HY = k(0.80), k(1.03), k(0.50)
    PX = k(1.06)                         # (its plate's half length; the bosses stand out to k(1.10), the screws k(1.115))
    pieces = ["Fracture_01", "Fracture_02", "Fracture_03"] if big else ["Fracture_01", "Fracture_02"]   # (a 0.5 m block may break in 2)
    cs = [C("Plate", prism((-PX, -HY, B0), (PX, HY, T0), k(0.22)), P, "Fracture_01", 9)]
    if big:
        cs.append(C("PlateBolts", bolts([(x * 0.45, y * 0.36, T0) for x in (-1, 1) for y in (-1, 1)], 0.04, 0.025), M, "Fracture_01", 0))
    zs = z(-0.93)                        # (the plate's sides: their middle's height)
    hd = [("hazard_stripes", "Fracture_01", flat((x * k(0.20), y * k(0.48), T0), (0, 0, 1), (1, 0, 0)), 1.3)   # (under the knuckle)
          for x in (-1, 1) for y in (-1, 1)]
    hd += [("label_serial", "Fracture_01", flat((k(-0.40), -HY, zs), (0, -1, 0)), 1.3),
           ("slot", "Fracture_01", flat((k(0.30), -HY, zs), (0, -1, 0)), 1.0), ("slot", "Fracture_01", flat((k(0.36), -HY, zs), (0, -1, 0)), 1.0),
           ("label_a2", "Fracture_01", flat((k(0.40), HY, zs), (0, 1, 0)), 1.0),
           ("slot", "Fracture_01", flat((k(-0.30), HY, zs), (0, 1, 0)), 1.0), ("slot", "Fracture_01", flat((k(-0.36), HY, zs), (0, 1, 0)), 1.0)]
    for sd, piece in ((-1, pieces[1] if big else pieces[0]), (1, pieces[-1])):
        lo, hi = sorted((sd * X0, sd * X1))
        cs += [C(f"Arm{sd}", arm(lo, hi, HY, T0, PZ), P, piece, 9),
               C(f"Boss{sd}", cyl((0, 0, PZ), k(0.30), *sorted((sd * X1, sd * k(1.10))), axis="x",
                                  ch0=0.0 if sd > 0 else k(0.02), ch1=k(0.02) if sd > 0 else 0.0), D, piece, 2),   # (not on its two farthest levels: the SDK's limit there)
               C(f"Screw{sd}", cyl((0, 0, PZ), k(0.09), *sorted((sd * k(1.10), sd * k(1.115))), axis="x", n=6), M, piece, 1),
               # a bolt ring on the boss, an access cover on the arm under it
               C(f"BossBolts{sd}", studs([((sd * k(1.10), k(0.20) * math.cos(a), PZ + k(0.20) * math.sin(a)), (sd, 0, 0))
                                          for a in (math.radians(30 + 60 * i) for i in range(6))], k(0.026), k(0.012)), M, piece, 1),
               C(f"Cover{sd}", xplate(*sorted((sd * X1, sd * k(1.05))), -k(0.40), k(0.40), z(-0.80), z(-0.36), k(0.04)), P, piece, 2)]
        if big:
            cs.append(C(f"Bearing{sd}", tube((0, 0, PZ), 0.40, 0.24, *sorted((sd * (X0 - 0.015), sd * X0)), axis="x"), M, piece, 2))

        def on_cover(across, zz, sd=sd):   # (its access cover's face: across it as read from outside)
            return (sd * k(1.05), sd * k(across), z(zz))
        out_ = (sd, 0, 0)
        hd += [("grille", piece, flat(on_cover(-0.10, -0.58), out_), 1.25),
               ("label_hv_hazard", piece, flat(on_cover(0.23, -0.50), out_), 1.0),
               ("label_barcode", piece, flat(on_cover(0.23, -0.60), out_), 1.0)]
        hd += [("screw", piece, flat(on_cover(a, zz), out_), 0.8) for a in (-0.35, 0.35) for zz in (-0.41, -0.75)]
        for fy in (-1, 1):               # (the arm's front and back)
            hd.append(("latch_dark", piece, flat((sd * k(0.915), fy * HY, z(-0.42)), (0, fy, 0)), 1.0))
            hd += [("screw", piece, flat((sd * k(0.915) + dx, fy * HY, z(-0.76)), (0, fy, 0)), 0.7) for dx in (-k(0.07), k(0.07))]
    cs += decal_parts(hd)
    far = [fork(X0, X1, PX, HY, B0, T0, PZ + HY)]
    zb = max(T0, FLOOR)
    shapes = ([("Plate", hull_box((-k(1.0), -k(0.47), B0), (k(1.0), k(0.47), T0)))] if B0 >= FLOOR - 1e-6 else []) + [
        ("ArmL", hull_points([(x, y, zz) for x in (-X1, -X0) for y, zz in arm_profile(HY, zb, PZ, 6)])),
        ("ArmR", hull_points([(x, y, zz) for x in (X0, X1) for y, zz in arm_profile(HY, zb, PZ, 6)]))]
    # its mount face on its lowest cells' face, over the turntable's top one (at 0.5 m its plate hangs below it), all of it
    mounts = [quad(B0, k(1.0), k(0.47), False)] if big else [quad(FLOOR, W - 0.01, W - 0.01, False)]
    dummies = {"Pivot": (0, 0, PZ), "Conveyor": (0, 0, B0), "Effects": (0, 0, PZ)}
    out["Hinge"] = dict(cs=cs, far=far, shapes=shapes, mounts=mounts, dummies=dummies, pieces=pieces, floor=FLOOR)

    # ---- the HingeHead: the knuckle (a dark band round it, bright seal rings near its ends), a neck with hoses down its
    # front and back into the knuckle, a dark flange, the mount plate (its bevel gears' teeth removed)
    KX = k(0.72)                         # (inside the fork's arms, k(0.80))
    # its top plate's half sides (x along the axle, y across) and corner cut: at 2.5 m square; at 0.5 m 0.38 m along the
    # axle, so the SDK still lets it break in 2 (a model's longest side under 0.375 m may break in 1 only, and a breakable
    # block needs 2)
    THX, THY, TC = (k(0.84), k(0.84), k(0.14)) if big else (0.19, 0.14, 0.03)
    cs = [C("Knuckle", cyl((0, 0, PZ), k(0.50), -KX, KX, axis="x", ch0=k(0.03), ch1=k(0.03)), P, "Fracture_01", 9),
          C("Band", tube((0, 0, PZ), k(0.515), k(0.42), k(-0.12), k(0.12), axis="x"), D, "Fracture_01", 2),
          C("CapL", cyl((0, 0, PZ), k(0.34), k(-0.78), -KX, axis="x"), M, "Fracture_01", 2),
          C("CapR", cyl((0, 0, PZ), k(0.34), KX, k(0.78), axis="x"), M, "Fracture_01", 2),
          C("SealL", cyl((0, 0, PZ), k(0.525), k(-0.60), k(-0.54), axis="x"), M, "Fracture_01", 1),
          C("SealR", cyl((0, 0, PZ), k(0.525), k(0.54), k(0.60), axis="x"), M, "Fracture_01", 1),
          C("Neck", loft((k(0.52), k(0.40)), z(0.30), (k(0.46), k(0.36)), z(0.60), k(0.10), k(0.08)), P, "Fracture_02", 9),
          C("Flange", cyl((0, 0, 0), k(0.84), z(0.58), z(0.645), ch0=k(0.02)), D, "Fracture_02", 9),
          C("FlangeBolts", bolts(ring_points(z(0.58), k(0.74), range(0, 360, 45)), k(0.03), -k(0.018)), M, "Fracture_02", 0),
          # (its top plate square, k(0.84) each way, its corners cut: spun, within SPIN_R; bent, within its own cube)
          C("Top", prism((-THX, -THY, z(0.645)), (THX, THY, z(0.75)), TC), P, "Fracture_02", 9)]
    for fy in (-1, 1):                   # (they reach 0.69 m from the axle at most: bent 90 degrees they clear the fork's plate)
        for sx in (-1, 1):
            cs.append(C(f"Hose{'F' if fy < 0 else 'B'}{'L' if sx < 0 else 'R'}",
                        hose([(sx * k(0.28), fy * k(yy), z(zz)) for yy, zz in ((0.37, 0.60), (0.46, 0.53), (0.51, 0.41), (0.50, 0.28), (0.44, 0.17))],
                             k(0.03)), D, "Fracture_02", 1))
    zm, lean = z(0.6975), math.atan2(0.04, 0.30)   # (the top plate's sides' middle; the neck's faces lean in so)
    hh = []
    for fy in (-1, 1):
        hh += [("hazard_stripes", "Fracture_02", flat((sx * THX * 0.6, fy * THY, zm), (0, fy, 0)), 1.2) for sx in (-1, 1)]
        hh += [("label_serial", "Fracture_02", flat((0, fy * THY, zm), (0, fy, 0)), 1.2),
               ("inset_tall", "Fracture_02", flat((0, fy * k(0.38), z(0.45)), (0, fy * math.cos(lean), math.sin(lean))), 0.8)]
        hh += [("hazard_stripes", "Fracture_01", on_round_x(0, PZ, k(0.50), sx * k(0.33), 90 - fy * 90), 1.0) for sx in (-1, 1)]
    hh += [("label_mainframe", "Fracture_02", flat((sx * THX, 0, zm), (sx, 0, 0)), 1.5 if big else 1.2) for sx in (-1, 1)]
    hh += [("screw", "Fracture_02", flat((sx * (THX - TC - k(0.04)), fy * (THY - TC - k(0.04)), z(0.75)), (0, 0, 1), (1, 0, 0)), 2.0) for sx in (-1, 1) for fy in (-1, 1)]
    cs += decal_parts(hh)
    ps = min(1.0, (min(THX, THY) - k(0.08)) / PORTS[(size, "top")]["half"])   # (it fits the plate: at 0.5 m a little smaller)
    cs.append(C("Port", port_part((size, "top"), z(0.75), ps), PORT_MAT, "Fracture_02", 0 if big else -1))
    head_cut = port_cut((size, "top"), z(0.75), ps)
    far = [box((-k(0.78), -k(0.5), z(-0.5)), (k(0.78), k(0.5), z(0.645))), box((-THX, -THY, z(0.645)), (THX, THY, z(0.75)))]
    # (at 0.5 m a small model to the SDK: few collision points)
    NK = 12 if big else 10
    top_pts = octagon_pts(k(0.82), k(0.14)) if big else [(x, y) for x in (-0.18, 0.18) for y in (-0.13, 0.13)]
    shapes = [("Knuckle", hull_points(circ((0, 0, PZ), k(0.56), NK, "x", k(-0.78)) + circ((0, 0, PZ), k(0.56), NK, "x", k(0.78)) +
                                      [(x, y, z(0.60)) for x in (-k(0.46), k(0.46)) for y in (-k(0.36), k(0.36))])),
              ("Top", hull_points([(x, y, zz) for zz in (z(0.58), z(0.75)) for x, y in top_pts]))]
    head_pieces = ["Fracture_01", "Fracture_02"]
    mounts = [quad(z(0.75), THX - k(0.04), THY - k(0.04), True)]
    dummies = {"Pivot": (0, 0, PZ), "Conveyor": (0, 0, z(0.75)), "Effects": (0, 0, PZ)}
    out["HingeHead"] = dict(cs=cs, far=far, shapes=shapes, mounts=mounts, dummies=dummies, pieces=head_pieces, cut=head_cut)
    return out


# --------------------------------------------------------------------------------------------------------- collision
def hull_points(pts):
    """The convex hull of points: (points, triangles)."""
    bm = bmesh.new()
    vs = [bm.verts.new(p) for p in pts]
    res = bmesh.ops.convex_hull(bm, input=vs)
    bmesh.ops.delete(bm, geom=[g for g in res["geom_interior"] + res["geom_unused"] if isinstance(g, bmesh.types.BMVert)], context="VERTS")
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    bm.verts.ensure_lookup_table()
    bm.verts.index_update()
    pts = [tuple(round(c, 5) for c in v.co) for v in bm.verts]
    tris = [v.index for f in bm.faces for v in f.verts]
    bm.free()
    return pts, tris


def octagon_pts(h, c):
    """A square of half side h, its corners cut c: its 8 corners (x, y)."""
    return [(sx * h, sy * (h - c)) for sx in (-1, 1) for sy in (-1, 1)] + [(sx * (h - c), sy * h) for sx in (-1, 1) for sy in (-1, 1)]


def hull_box(lo, hi):
    return hull_points([(x, y, z) for x in (lo[0], hi[0]) for y in (lo[1], hi[1]) for z in (lo[2], hi[2])])


def quad(z, hx, hy, up):
    """A mount face: a rectangle at height z, its triangles facing up (or down)."""
    pts = [(-hx, -hy, z), (hx, -hy, z), (hx, hy, z), (-hx, hy, z)]
    return pts, ([0, 1, 2, 0, 2, 3] if up else [0, 2, 1, 0, 3, 2])


def write_gltf(path, shapes):
    # (0.5/0.5/0: a registered physics material, as the game's wheels'; 0.1 has none: a character bumping such a body
    # crashed the game, Tank Treads)
    blob = b""
    views, accessors, meshes, nodes, colliders = [], [], [], [], []
    for i, (name, (pts, tris)) in enumerate(shapes):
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
        "asset": {"generator": "Grid Robotics forge_elbow.py", "version": "2.0"},
        "extensionsUsed": ["MSFT_collision_primitives", "MSFT_rigid_bodies"],
        "extensions": {"MSFT_collision_primitives": {"colliders": colliders},
                       "MSFT_rigid_bodies": {"physicsMaterials": [{"staticFriction": 0.5, "dynamicFriction": 0.5, "restitution": 0.0}]}},
        "scene": 0, "scenes": [{"name": "Scene", "nodes": list(range(len(nodes)))}],
        "nodes": nodes, "meshes": meshes, "accessors": accessors, "bufferViews": views,
        "buffers": [{"byteLength": len(blob), "uri": "data:application/octet-stream;base64," + base64.b64encode(blob).decode()}],
    }
    with open(path, "w") as f:
        json.dump(gltf, f, indent=1)


# ---------------------------------------------------------------------------------------------------------- the objects
def tag(o, g):
    o["Group"] = g
    o["ColliderMeshGroups"] = g
    o["ConstructionMeshPreset"] = "Default"
    o["ConstructionMeshType"] = "Default"
    o["ConstructionMeshVisibility"] = "AlwaysVisible"


def box_uv(bm):
    uv = bm.loops.layers.uv.verify()
    for f in bm.faces:
        n = f.normal
        ax = max(range(3), key=lambda i: abs(n[i]))
        for l in f.loops:
            co = l.vert.co
            u, v = [(co.y, co.z), (co.x, co.z), (co.x, co.y)][ax]
            l[uv].uv = (u + 0.5, v + 0.5)


def realise(name, build, material, segs, group, dent=0.0, shift=0.0):
    me = bpy.data.meshes.new(name)
    bm = bmesh.new()
    build(bm, segs)
    if shift:
        bmesh.ops.translate(bm, vec=Vector((0, 0, shift)), verts=bm.verts[:])
    if dent > 0:
        bm.normal_update()
        for v in bm.verts:
            d = noise.noise(v.co * (12 / max(dent * 60, 0.2)) + Vector((3.1, 7.7, 1.3)))
            if d > 0.2:
                v.co -= v.normal * dent * (d - 0.2)
    bm.normal_update()
    if not getattr(build, "own_uv", False):
        box_uv(bm)
    bm.to_mesh(me)
    bm.free()
    o = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(o)
    o.data.materials.append(mat(material))
    tag(o, group)
    return o


def clear():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def export_fbx(path):
    bpy.ops.export_scene.fbx(filepath=path, use_selection=False, object_types={"MESH"}, mesh_smooth_type="FACE",
                             use_tspace=True, path_mode="STRIP", use_triangles=True, bake_anim=False, use_custom_props=True,
                             global_scale=0.01)   # Blender writes FBX in centimetres; the SDK reads the raw numbers as metres


def build_level(block, kind, level, W, mono=False):
    """kind: base (the whole, one group), fractured, deformed (in its pieces); mono: all in one material."""
    clear()
    pieces = block["pieces"]
    intact = f"Fracture_{len(pieces) + 1:02d}"
    dent = (0.004 if W < 1 else 0.02) if kind == "deformed" else 0.0
    if level == FAR:
        if kind == "base":
            return [realise(f"Far{i}", b, P, 8, intact) for i, b in enumerate(block["far"])]
        out = []   # (the broken models: a box round each piece)
        for p in pieces:
            lo, hi = block["bounds"][p]
            out.append(realise(f"Far_{p}", box(lo, hi), P, 8, p))
        return out
    segs, left_out = LEVELS[level]
    if W < 1:
        segs = max(8, segs * 2 // 3)
    out, port = [], False
    for c in block["cs"]:
        if (c.keep == -1 and level != 0) or (c.keep >= 0 and c.keep < left_out):   # (keep -1: the finest level only)
            continue
        is_decal = c.material.startswith(DECAL)
        if c.material == PORT_MAT or is_decal:
            if mono or (c.material == PORT_MAT and kind != "base"):
                continue
            port = port or c.material == PORT_MAT
        out.append(realise(c.name, c.build, P if mono else c.material, segs, c.piece if kind != "base" else intact,
                           dent=0.0 if is_decal else dent))   # (a decal isn't dented: it would sink into its face)
    if port and block.get("cut"):
        hole(out, *block["cut"])
    return out


def hole(objs, lo, hi):
    """Every part but the port loses the box lo..hi (where the port sits)."""
    me = bpy.data.meshes.new("Cutter")
    bm = bmesh.new()
    box(lo, hi)(bm, 8)
    bm.to_mesh(me)
    bm.free()
    cutter = bpy.data.objects.new("Cutter", me)
    bpy.context.scene.collection.objects.link(cutter)
    for o in objs:
        if any(s.material and (s.material.name == PORT_MAT or s.material.name.startswith(DECAL)) for s in o.material_slots):
            continue
        blo, bhi = bounds_of([o])
        if any(bhi[i] <= lo[i] or blo[i] >= hi[i] for i in range(3)):
            continue
        mod = o.modifiers.new("Hole", "BOOLEAN")
        mod.operation, mod.object, mod.solver = "DIFFERENCE", cutter, "EXACT"
        dg = bpy.context.evaluated_depsgraph_get()
        new = bpy.data.meshes.new_from_object(o.evaluated_get(dg))
        o.modifiers.remove(mod)
        old = o.data
        mats = list(old.materials)
        new.materials.clear()
        for m in mats:
            new.materials.append(m)
        o.data = new
        bpy.data.meshes.remove(old)
    bpy.data.objects.remove(cutter)


def triangles_of(objs):
    return sum(len(p.vertices) - 2 for o in objs for p in o.data.polygons)


def bounds_of(objs):
    pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
    return [min(p[i] for p in pts) for i in range(3)], [max(p[i] for p in pts) for i in range(3)]


def sdk_plan(lo, hi, lod0, fractured):
    x, y, z = [hi[i] - lo[i] for i in range(3)]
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
        limits.append(int(math.floor(v * 1.83425)) if fractured else v)
    return limits


# ------------------------------------------------------------------------------------------------------------ the forge
BLOCKS = ["Joint", "RotorHead", "Hinge", "HingeHead"]
SPIN_R, SPIN_HULL = 1.19, 1.17   # (at 2.5 m: what spins, its look and its collision, reaches no farther from its axle)


def clearance(size, name, block, des):
    """Boxed in by blocks on every side: everything on the turntable stays within SPIN_R of the spin's axle (its collision
    within SPIN_HULL), and the head, bent any way, within its own cube."""
    if name == "Joint":
        return
    s = 1.0 if size == "250" else 0.2
    objs = build_level(block, "base", 0, des["W"])
    pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
    r = max(math.hypot(p.x, p.y) for p in pts)
    hull = max(math.hypot(x, y) for _, (ps, _t) in block["shapes"] for x, y, _z in ps) if block["shapes"] else 0.0
    bent = max(math.hypot(p.y, p.z - des["bend"]) for p in pts) if name == "HingeHead" else 0.0
    print(f"forge: Elbow{size}_{name}: reaches {r:.3f} m from the spin axle (collision {hull:.3f})" +
          (f", {bent:.3f} m from the bend axle" if bent else ""))
    if r > SPIN_R * s + 1e-4 or hull > SPIN_HULL * s + 1e-4:
        raise SystemExit(f"forge: Elbow{size}_{name}: spun, it would hit the blocks round it ({r:.3f} m, collision {hull:.3f}; at most {SPIN_R * s:.3f} / {SPIN_HULL * s:.3f})")
    if bent > SPIN_R * s + 1e-4:
        raise SystemExit(f"forge: Elbow{size}_{name}: bent, it would leave its cube ({bent:.3f} m from the bend axle)")


DECALS.update(decals.load(SDK))   # (each read into a fresh scene: before anything is built)
load_ports()
layout = {}
designs = {}
for size in ("250", "50"):
    des = design(size)
    designs[size] = des
    W = des["W"]
    lay = {"spin": des["spin"], "up": des["up"], "up_cells": round(des["up"] / 0.25), "blocks": {}}
    for name in BLOCKS:
        block = des[name]
        stem = f"Elbow{size}_{name}"
        # each broken piece's bounds (its far box), from the finest level
        objs = build_level(block, "fractured", 0, W)
        block["bounds"] = {}
        for p in block["pieces"]:
            po = [o for o in objs if o["Group"] == p]
            if not po:
                raise SystemExit(f"forge: {stem}: piece {p} has nothing in it")
            lo, hi = bounds_of(po)
            block["bounds"][p] = (tuple(max(-W, v) for v in lo[:2]) + (max(lo[2], block.get("floor", lo[2])),),
                                  tuple(min(W, v) for v in hi[:2]) + (hi[2],))   # (none under the block's floor: the 0.5 m Hinge's)
        clearance(size, name, block, des)
        info = {"stem": stem, "pieces": block["pieces"], "intact": f"Fracture_{len(block['pieces']) + 1:02d}",
                "dummies": {k: list(v) for k, v in block["dummies"].items()}, "parts": {}, "materials": {}, "triangles": {}, "limits": {}}
        names = {"base": stem, "fractured": stem + "_Fractured", "deformed": stem + "_Deformed"}
        for kind, base_name in names.items():
            counts, lo, hi = [], None, None
            for level in range(FAR + 1):
                objs = build_level(block, kind, level, W)
                counts.append(triangles_of(objs))
                if level == 0:
                    lo, hi = bounds_of(objs)
            info.setdefault("size", {})[kind] = round(max(hi[i] - lo[i] for i in range(3)), 5)   # (the SDK's material limits go by it)
            limits = sdk_plan(lo, hi, counts[0], kind != "base")
            if counts[0] > limits[0]:
                raise SystemExit(f"forge: {base_name}: {counts[0]} triangles, over the SDK's {limits[0]} (levels {counts})")
            chosen = [0]
            for limit in limits[1:]:
                level = chosen[-1] + 1
                while level <= FAR and (counts[level] > limit or counts[level] == 0):
                    level += 1
                if level > FAR:
                    raise SystemExit(f"forge: {base_name}: no level under {limit} triangles for LOD{len(chosen)} (levels {counts}, limits {limits}, size {[round(hi[i] - lo[i], 3) for i in range(3)]})")
                chosen.append(level)
            for f in os.listdir(OUT):
                if f.startswith(base_name + "_LOD") and f.endswith(".fbx"):
                    os.remove(os.path.join(OUT, f))
            small = max(hi[i] - lo[i] for i in range(3)) < 0.5   # (the SDK: a model under 0.5 m has one material from LOD2 on)
            for lod, level in enumerate(chosen):
                objs = build_level(block, kind, level, W, mono=small and lod >= 2 and kind == "base")
                info["materials"].setdefault(kind, {})[str(lod)] = sorted({s.material.name for o in objs for s in o.material_slots})
                info["triangles"].setdefault(kind, []).append(triangles_of(objs))
                if lod == 0:
                    info["parts"][kind] = sorted({f"{o['Group']}-{s.material.name}" for o in objs for s in o.material_slots})
                export_fbx(os.path.join(OUT, base_name + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"))
            info["limits"][kind] = limits
            print(f"forge: {base_name}: levels {counts} -> LODs {info['triangles'][kind]} (the SDK's {limits})")
        shapes = list(block["shapes"]) + [("Mountpoints_Collider" + (f".{k:03d}" if k else ""), q) for k, q in enumerate(block["mounts"])]
        write_gltf(os.path.join(OUT, f"{stem}_collision.gltf"), shapes)
        for kind in ("fractured", "deformed"):
            write_gltf(os.path.join(OUT, f"{names[kind]}_collision.gltf"),
                       [(p, hull_box(*block["bounds"][p])) for p in block["pieces"]])
        info["colliders"] = len(block["shapes"])
        info["collider_points"] = sum(len(pts) for _, (pts, _t) in block["shapes"])
        lay["blocks"][name] = info
    layout[size] = lay


# ------------------------------------------------------------------------------------------------------------ pictures
def scene_of(size, bend=0.0, spin=0.0, only=None):
    """The elbow assembled (or one block of it), the head bent and the whole turned (degrees)."""
    clear()
    des = designs[size]
    objs = []
    for name in BLOCKS:
        if only and name not in only:
            continue
        shift = des["up"] if name in ("Hinge", "HingeHead") else 0.0
        for c in des[name]["cs"]:
            o = realise(c.name, c.build, c.material, 48, "x")
            if name == "HingeHead" and bend:   # (about its pivot: the 0.5 m's isn't at its frame's origin)
                from mathutils import Matrix
                pz = des["bend"]
                o.matrix_world = Matrix.Translation((0, 0, shift + pz)) @ Matrix.Rotation(math.radians(bend), 4, "X") @ Matrix.Translation((0, 0, -pz))
            else:
                o.location = (0, 0, shift)
            objs.append((name, o))
    bpy.context.view_layer.update()
    if spin:
        for name, o in objs:
            if name != "Joint":
                q = o.matrix_world.copy()
                from mathutils import Matrix
                o.matrix_world = Matrix.Rotation(math.radians(spin), 4, "Z") @ q
    return [o for _, o in objs]


def render(path, objs, res=200, view=(1.4, -1.1, 1.0), scale=1.2):
    scene = bpy.context.scene
    lo, hi = bounds_of(objs)
    centre = Vector([(a + b) / 2 for a, b in zip(lo, hi)])
    size = max(hi[i] - lo[i] for i in range(3))
    cam_data = bpy.data.cameras.new("Cam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = size * scale
    cam = bpy.data.objects.new("Cam", cam_data)
    scene.collection.objects.link(cam)
    cam.location = centre + Vector(view).normalized() * size * 4
    cam.rotation_euler = (centre - cam.location).to_track_quat("-Z", "Y").to_euler()
    cam_data.clip_end = size * 10
    scene.camera = cam
    scene.render.engine = "BLENDER_WORKBENCH"
    scene.render.film_transparent = True
    show_decals(objs)
    sh = scene.display.shading
    sh.light = "STUDIO"
    sh.color_type = "TEXTURE"            # (the decals' atlases; every other material its colour)
    sh.show_cavity = True
    sh.show_shadows = True
    sh.show_specular_highlight = True
    scene.render.resolution_x = scene.render.resolution_y = res
    scene.render.filepath = path
    bpy.ops.render.render(write_still=True)


ICONS = {"Joint": None, "RotorHead": ("RotorHead",), "Hinge": ("Hinge",), "HingeHead": ("HingeHead",)}
for name, only in ICONS.items():
    render(os.path.join(OUT, f"Elbow250_{name}_200.png"), scene_of("250", bend=0.0, only=only), scale=1.15)
if PREVIEW:
    os.makedirs(PREVIEW, exist_ok=True)
    for i, (bend, spin, view) in enumerate(((0, 0, (1.4, -1.1, 1.0)), (45, 30, (1.4, -1.1, 0.8)), (-90, 0, (1.0, -1.6, 0.4)),
                                           (90, 0, (1.6, 0.4, 0.3)), (30, 0, (0.0, -1.0, 0.05)))):
        render(os.path.join(PREVIEW, f"elbow250_{i}.png"), scene_of("250", bend=bend, spin=spin), res=700, view=view, scale=1.15)
        render(os.path.join(PREVIEW, f"elbow50_{i}.png"), scene_of("50", bend=bend, spin=spin), res=500, view=view, scale=1.15)

with open(LAYOUT, "w") as f:
    json.dump(layout, f, indent=1)
print(f"forged the Elbow Joint -> {OUT}")
