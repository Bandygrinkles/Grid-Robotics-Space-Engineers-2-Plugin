# Forges the Grenade Launcher Turret's head (sdkmod/GridRobotics/Assets/GrenadeLauncher): a six-barrel rotary grenade
# launcher in place of the 2.5 m Rocket Turret's rocket pods. The base and turntable stay the game's.
#
#   blender --background --factory-startup --python tools/grenadelauncher/forge_grenade_launcher.py -- sdkmod/GridRobotics/Assets/GrenadeLauncher
#
# The head: six short, fat barrels round a spindle, a drum behind them, on a cradle whose two cheeks straddle the
# turntable's hub, with an ammo box on each side feeding the drum. The weapon sits above the hub so the head clears the
# turntable's column over the turret's whole elevation range (checked against the game's turntable mesh here).
#
# Writes:
#   GrenadeLauncher_S2*.fbx              the head's levels, in its own space (its elevation axis at the origin)
#   GrenadeLauncher_200.png              the build icon (the game's base and turntable with this head)
#   tools/grenadelauncher/layout.json    what make_grenade_launcher.py needs
# Coordinates: Blender, Z up, +Y forward, metres; game space is (x, z, -y).
import bpy, bmesh, sys, os, json, math
from mathutils import Vector, Matrix
from mathutils.bvhtree import BVHTree

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
OUT = os.path.abspath(argv[0] if argv else ".")
HERE = os.path.dirname(os.path.abspath(__file__))
LAYOUT = os.path.join(HERE, "layout.json")
os.makedirs(OUT, exist_ok=True)
STEM = "GrenadeLauncher"


def _find_sdk():
    if os.environ.get("SE2_MODSDK"):
        return os.environ["SE2_MODSDK"]
    sys.path.insert(0, os.path.dirname(HERE))
    from rmtools import find_sdk
    found = find_sdk()
    return str(found) if found else ""


TURRET = os.path.join(_find_sdk(), "GameData", "Vanilla", "Assets", "Blocks", "RocketTurret", "250", "Models", "NonFractured")
S1_FBX = os.path.join(TURRET, "S1", "RocketTurret250_S1.fbx")
BASE_FBX = os.path.join(TURRET, "Base", "RocketTurret250_Base.fbx")
PIVOT = 0.875               # the head's elevation axis over the turntable's origin (the game's S2 child transform)

P, D, CH = "PaintedMetalColorable", "PaintedMetalDarker", "Chrome"
UV_SCALE = {P: 0.4, D: 0.4, CH: 0.8}          # UV units a metre (the game's turret: ~2.5 m a unit painted, 1.25 chrome)
GROUP = "Fracture_16"                          # (the game's head's own group and props)
PROPS = {"Group": GROUP, "ColliderMeshGroups": f"{GROUP}|{GROUP}_Frame|{GROUP}_Hide|{GROUP}_Support",
         "ConstructionMeshPreset": "Default", "ConstructionMeshType": "Default", "ConstructionMeshVisibility": "AlwaysVisible",
         "Type": "Subpart"}

# ---- the head's measures (m)
AZ = 0.22                   # the weapon's axis over the elevation axis
DRUM_R, DRUM_Y = 0.205, (0.265, 0.50)
BARREL_R, BARREL_BORE, RING_R = 0.058, 0.040, 0.128
BARREL_Y = (0.52, 0.80)     # barrels: from the drum's front plate to the muzzles
BORE_DEPTH = 0.10
CLAMP = (0.215, 0.64, 0.675)            # the barrel clamp: hexagon circumradius, from, to
CHEEK = (0.10, 0.19, 0.24)              # the cradle's cheeks: inner x, outer x, radius (round about the elevation axis)
TRUNNION = (0.19, 0.215, 0.12)          # trunnion caps: from x, to x, radius
ARM = ((0.10, 0.19), (0.0, 0.40), (0.015, 0.23))          # the cheeks' arms up to the drum: x, y, z
BOX = ((0.215, 0.48), (-0.40, 0.28), (-0.19, 0.15))       # ammo boxes: x, y, z
CHUTE = ((0.165, 0.30), (0.18, 0.36), (0.10, 0.25))       # feed chutes from the boxes into the drum
MUZZLE = (0.0, BARREL_Y[1] + 0.02, AZ + RING_R)           # the top barrel's muzzle (dummies)
ELEVATION = (-45, 90)       # the game turret's range; narrowed if the head would touch the turntable
CLEARANCE = 0.01

LEVELS = [48, 24, 12, 8]    # round segments by level; FAR (after them) is the outline
FAR = len(LEVELS)
ROWS = [(0.25, [4000, 700, 32]), (0.5, [12000, 2000, 400, 32]), (2.5, [24000, 7000, 3000, 400, 32]), (5.0, [40000, 14000, 6000, 800, 32])]
STEPS = [(6 * s * s, v) for s, v in ROWS]
COLOURS = {P: (0.72, 0.74, 0.77, 1), D: (0.24, 0.24, 0.26, 1), CH: (0.9, 0.9, 0.92, 1), "CameraLens": (0.1, 0.2, 0.5, 1),
           "ConveyorsAtlas": (0.38, 0.36, 0.3, 1)}


def mat(name):
    m = bpy.data.materials.get(name)
    if m is None:
        m = bpy.data.materials.new(name)
        m.diffuse_color = COLOURS.get(name, (0.5, 0.5, 0.5, 1))
    return m


# ------------------------------------------------------------------------------------------------------------ shapes
def orient(f, want):
    f.normal_update()
    if f.normal.dot(want) < 0:
        f.normal_flip()


def circle(axis, centre, r, a, phase=0.0):
    """A point on a circle round an axis ("x" or "y") through centre (the other two coordinates)."""
    c, s = math.cos(a + phase), math.sin(a + phase)
    if axis == "y":
        return Vector((centre[0] + r * c, centre[1], centre[2] + r * s))
    return Vector((centre[0], centre[1] + r * c, centre[2] + r * s))


def cyl(axis, at, r, a0, a1, n, caps=(True, True), phase=0.0):
    """A closed cylinder along x or y: at = the axis' other two coordinates ((x, z) for y, (y, z) for x), from a0 to a1.
    Sides smooth (returned), caps flat."""
    def b(bm, segs):
        k = max(6, n(segs)) if callable(n) else n
        rings = []
        for t in (a0, a1):
            centre = (at[0], t, at[1]) if axis == "y" else (t, at[0], at[1])
            rings.append([bm.verts.new(circle(axis, centre, r, 2 * math.pi * i / k, phase)) for i in range(k)])
        ax = Vector((0, 1, 0)) if axis == "y" else Vector((1, 0, 0))
        mid = Vector((at[0], 0, at[1])) if axis == "y" else Vector((0, at[0], at[1]))
        smooth = []
        for i in range(k):
            j = (i + 1) % k
            f = bm.faces.new((rings[0][i], rings[0][j], rings[1][j], rings[1][i]))
            c = f.calc_center_median()
            out = c - mid
            out -= ax * out.dot(ax)
            orient(f, out)
            smooth.append(f)
        if caps[0]:
            orient(bm.faces.new(rings[0]), -ax)
        if caps[1]:
            orient(bm.faces.new(rings[1]), ax)
        return smooth if k > 6 else []
    return b


def tube_y(at, ro, ri, y0, y1, depth, n):
    """A barrel along y: closed at y0, open at y1 with a bore depth deep (its bottom closed)."""
    def b(bm, segs):
        k = max(6, n(segs))
        x, z = at
        ax = Vector((0, 1, 0))
        mid = Vector((x, 0, z))
        o0 = [bm.verts.new(circle("y", (x, y0, z), ro, 2 * math.pi * i / k)) for i in range(k)]
        o1 = [bm.verts.new(circle("y", (x, y1, z), ro, 2 * math.pi * i / k)) for i in range(k)]
        i1 = [bm.verts.new(circle("y", (x, y1, z), ri, 2 * math.pi * i / k)) for i in range(k)]
        i2 = [bm.verts.new(circle("y", (x, y1 - depth, z), ri, 2 * math.pi * i / k)) for i in range(k)]
        smooth = []
        for i in range(k):
            j = (i + 1) % k
            f = bm.faces.new((o0[i], o0[j], o1[j], o1[i]))
            out = f.calc_center_median() - mid
            out -= ax * out.dot(ax)
            orient(f, out)
            smooth.append(f)
            orient(bm.faces.new((o1[i], o1[j], i1[j], i1[i])), ax)        # (the muzzle's face)
            f = bm.faces.new((i1[i], i1[j], i2[j], i2[i]))                 # (the bore, seen from inside)
            inward = mid - f.calc_center_median()
            inward -= ax * inward.dot(ax)
            orient(f, inward)
            smooth.append(f)
        orient(bm.faces.new(i2), ax)                                       # (the bore's bottom)
        orient(bm.faces.new(o0), -ax)
        return smooth
    return b


def box(lo, hi):
    def b(bm, segs):
        geom = bmesh.ops.create_cube(bm, size=1.0)
        vs = geom["verts"]
        bmesh.ops.scale(bm, vec=Vector([h - l for l, h in zip(lo, hi)]), verts=vs)
        bmesh.ops.translate(bm, vec=Vector([(l + h) / 2 for l, h in zip(lo, hi)]), verts=vs)
        return []
    return b


def bevel_box(lo, hi, c):
    """A box with its edges along y cut c (an octagonal section): the ammo boxes, chutes."""
    def b(bm, segs):
        x0, z0, x1, z1 = lo[0], lo[2], hi[0], hi[2]
        sec = [(x0 + c, z0), (x1 - c, z0), (x1, z0 + c), (x1, z1 - c), (x1 - c, z1), (x0 + c, z1), (x0, z1 - c), (x0, z0 + c)]
        r0 = [bm.verts.new((x, lo[1], z)) for x, z in sec]
        r1 = [bm.verts.new((x, hi[1], z)) for x, z in sec]
        centre = Vector(((x0 + x1) / 2, 0, (z0 + z1) / 2))
        for i in range(8):
            j = (i + 1) % 8
            f = bm.faces.new((r0[i], r0[j], r1[j], r1[i]))
            out = f.calc_center_median() - centre
            out.y = 0
            orient(f, out)
        orient(bm.faces.new(r0), Vector((0, -1, 0)))
        orient(bm.faces.new(r1), Vector((0, 1, 0)))
        return []
    return b


def mirrored(build):
    """The same shape at -x."""
    def b(bm, segs):
        before = set(bm.verts)
        smooth = build(bm, segs) or []
        new = [v for v in bm.verts if v not in before]
        for v in new:
            v.co.x = -v.co.x
        faces = {f for v in new for f in v.link_faces}
        bmesh.ops.reverse_faces(bm, faces=list(faces))
        return smooth
    return b


# ------------------------------------------------------------------------------------------------------------ the head
class C:
    def __init__(self, name, build, material, keep=9):
        self.name, self.build, self.material, self.keep = name, build, material, keep


def parts():
    cs = []
    seg = lambda k: (lambda s: int(s * k))   # noqa: E731
    # the weapon: drum, plates, bands, spindle, six barrels, clamp
    cs.append(C("Drum", cyl("y", (0, AZ), DRUM_R, DRUM_Y[0], DRUM_Y[1], seg(1.0)), P, 3))
    cs.append(C("DrumRear", cyl("y", (0, AZ), DRUM_R - 0.015, DRUM_Y[0] - 0.015, DRUM_Y[0], seg(1.0)), D, 1))
    cs.append(C("DrumHub", cyl("y", (0, AZ), 0.06, DRUM_Y[0] - 0.025, DRUM_Y[0] - 0.015, seg(0.5)), CH, 1))
    cs.append(C("DrumFront", cyl("y", (0, AZ), DRUM_R - 0.01, DRUM_Y[1], BARREL_Y[0], seg(1.0)), D, 2))
    for k, (y0, y1) in enumerate(((0.285, 0.305), (0.445, 0.465))):
        cs.append(C(f"DrumBand{k}", cyl("y", (0, AZ), DRUM_R + 0.006, y0, y1, seg(1.0)), D, 1))
    cs.append(C("Spindle", cyl("y", (0, AZ), 0.05, BARREL_Y[0], CLAMP[2] + 0.07, seg(0.5)), CH, 2))
    for k in range(6):
        a = math.radians(90 + 60 * k)
        at = (RING_R * math.cos(a), AZ + RING_R * math.sin(a))
        cs.append(C(f"Barrel{k}", tube_y(at, BARREL_R, BARREL_BORE, BARREL_Y[0], BARREL_Y[1], BORE_DEPTH, seg(0.5)), D, 1))
        cs.append(C(f"BarrelLow{k}", cyl("y", at, BARREL_R, BARREL_Y[0], BARREL_Y[1], 8), D, 3))   # (far: no bore)
        cs.append(C(f"MuzzleRing{k}", cyl("y", at, BARREL_R + 0.005, BARREL_Y[1] - 0.035, BARREL_Y[1] - 0.012, seg(0.5)), CH, 0))
    cs.append(C("Clamp", cyl("y", (0, AZ), CLAMP[0], CLAMP[1], CLAMP[2], 6, phase=math.radians(90)), P, 3))
    # the cradle: cheeks round the elevation axis (the turntable's hub between them), their arms, trunnion caps
    for side, f in ((1, lambda b: b), (-1, mirrored)):
        n = "R" if side > 0 else "L"
        cs.append(C(f"Cheek{n}", f(cyl("x", (0, 0), CHEEK[2], CHEEK[0], CHEEK[1], seg(1.0))), P, 3))
        cs.append(C(f"Trunnion{n}", f(cyl("x", (0, 0), TRUNNION[2], TRUNNION[0], TRUNNION[1], seg(0.5))), D, 2))
        cs.append(C(f"Arm{n}", f(box((ARM[0][0], ARM[1][0], ARM[2][0]), (ARM[0][1], ARM[1][1], ARM[2][1]))), P, 3))
        # the ammo box: bevelled, a lid, two ribs; its chute into the drum
        lo, hi = (BOX[0][0], BOX[1][0], BOX[2][0]), (BOX[0][1], BOX[1][1], BOX[2][1])
        cs.append(C(f"Box{n}", f(bevel_box(lo, hi, 0.03)), P, 3))
        cs.append(C(f"Lid{n}", f(box((lo[0] + 0.03, lo[1] + 0.03, hi[2] - 0.005), (hi[0] - 0.03, hi[1] - 0.03, hi[2] + 0.012))), D, 1))
        for r, (y0, y1) in enumerate(((-0.27, -0.23), (0.05, 0.09))):
            cs.append(C(f"Rib{n}{r}", f(box((hi[0] - 0.005, y0, lo[2] + 0.03), (hi[0] + 0.012, y1, hi[2] - 0.03))), D, 1))
        cs.append(C(f"BoxFront{n}", f(box((lo[0] + 0.04, hi[1] - 0.005, lo[2] + 0.05), (hi[0] - 0.04, hi[1] + 0.01, hi[2] - 0.06))), D, 1))
        cs.append(C(f"Chute{n}", f(bevel_box((CHUTE[0][0], CHUTE[1][0], CHUTE[2][0]), (CHUTE[0][1], CHUTE[1][1], CHUTE[2][1]), 0.02)), D, 3))
    return cs


def outline():
    """The last level: the weapon as a hexagonal prism and the cradle as one box, one material (32 triangles)."""
    return [C("OutlineWeapon", cyl("y", (0, AZ), CLAMP[0], DRUM_Y[0] - 0.015, BARREL_Y[1], 6, phase=math.radians(90)), P),
            C("OutlineCradle", box((-BOX[0][1], BOX[1][0], BOX[2][0]), (BOX[0][1], BOX[1][1], BOX[2][1])), P)]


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


def realise(c, segs, offset=Vector((0, 0, 0)), props=True):
    me = bpy.data.meshes.new(c.name)
    bm = bmesh.new()
    smooth = c.build(bm, segs) or []
    for f in bm.faces:
        f.smooth = False
    for f in smooth:
        if f.is_valid:
            f.smooth = True
    if offset.length:
        bmesh.ops.translate(bm, vec=offset, verts=bm.verts)
    bm.normal_update()
    box_uv(bm, UV_SCALE.get(c.material, 0.4))
    bm.to_mesh(me)
    bm.free()
    o = bpy.data.objects.new(c.name, me)
    bpy.context.scene.collection.objects.link(o)
    o.data.materials.append(mat(c.material))
    if props:
        for k, v in PROPS.items():
            o[k] = v
    return o


def clear():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def export_fbx(path):
    bpy.ops.export_scene.fbx(filepath=path, use_selection=False, object_types={"MESH"}, mesh_smooth_type="FACE",
                             use_tspace=True, path_mode="STRIP", use_triangles=True, bake_anim=False, use_custom_props=True,
                             global_scale=0.01)   # Blender writes FBX in centimetres; the SDK reads the raw numbers as metres


CS = parts()


def build_level(level):
    clear()
    if level == FAR:
        return [realise(c, 6) for c in outline()]
    segs = LEVELS[level]
    out = []
    for c in CS:
        if c.keep < level:
            continue
        if c.name.startswith("BarrelLow") and level < 2:
            continue   # (near: the bored barrels)
        if c.name.startswith("Barrel") and not c.name.startswith("BarrelLow") and level >= 2:
            continue
        out.append(realise(c, segs))
    return out


def triangles_of(objs):
    return sum(len(p.vertices) - 2 for o in objs for p in o.data.polygons)


def bounds_of(objs):
    pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
    return Vector([min(p[i] for p in pts) for i in range(3)]), Vector([max(p[i] for p in pts) for i in range(3)])


def sdk_plan(lo, hi, lod0):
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
        limits.append(v)
    return count, limits


def material_cap(edge, lod, lods):
    if lod == lods - 1:
        return 1
    row = (18, 18, 12, 7, 1) if edge > 2 else (8, 8, 6, 4, 1) if edge >= 0.5 else (4, 3, 1)
    return row[min(lod, len(row) - 1)]


# ------------------------------------------------------------------------------------------------- turntable clearance
def mesh_points(objs, samples=True):
    pts = []
    for o in objs:
        vs = [o.matrix_world @ v.co for v in o.data.vertices]
        pts += vs
        if samples:
            for e in o.data.edges:
                a, b = vs[e.vertices[0]], vs[e.vertices[1]]
                pts += [a.lerp(b, t) for t in (0.25, 0.5, 0.75)]
    return pts


RAYS = (Vector((0.577, 0.571, 0.583)).normalized(), Vector((-0.62, 0.41, -0.667)).normalized())


def inside(bvh, p):
    """A point inside a closed mesh: an odd number of crossings along each of two skew rays."""
    for d in RAYS:
        n, o = 0, p.copy()
        for _ in range(64):
            loc = bvh.ray_cast(o, d)[0]
            if loc is None:
                break
            n += 1
            o = loc + d * 1e-4
        if n % 2 == 0:
            return False
    return True


def touches(bvhs, pts):
    """The first point within CLEARANCE of (or inside) any of the meshes, else None."""
    for p in pts:
        for bvh, lo, hi in bvhs:
            if any(p[i] < lo[i] - CLEARANCE or p[i] > hi[i] + CLEARANCE for i in range(3)):
                continue
            loc, _, _, dist = bvh.find_nearest(p)
            if loc is not None and (dist < CLEARANCE or inside(bvh, p)):
                return p
    return None


def solids(objs, transform=Matrix.Identity(4)):
    """Each object as a BVH with its bounds (each of ours is one closed shape)."""
    out = []
    for o in objs:
        m = transform @ o.matrix_world
        verts = [m @ v.co for v in o.data.vertices]
        if not verts:
            continue
        out.append((BVHTree.FromPolygons(verts, [list(p.vertices) for p in o.data.polygons]),
                    Vector([min(v[i] for v in verts) for i in range(3)]), Vector([max(v[i] for v in verts) for i in range(3)])))
    return out


def surface_samples(objs, transform, spacing=0.02):
    """Points over a mesh's faces, about spacing apart (its vertices among them)."""
    out = []
    for o in objs:
        m = transform @ o.matrix_world
        vs = [m @ v.co for v in o.data.vertices]
        for p in o.data.polygons:
            ids = list(p.vertices)
            for k in range(1, len(ids) - 1):
                a, b, c = vs[ids[0]], vs[ids[k]], vs[ids[k + 1]]
                n = max(1, math.ceil(max((b - a).length, (c - a).length, (c - b).length) / spacing))
                for i in range(n + 1):
                    for j in range(n + 1 - i):
                        out.append(a + (b - a) * (i / n) + (c - a) * (j / n))
    return out


def elevation_range():
    """How far the head tips down and up (within the game turret's range) before it would come within CLEARANCE of the
    game's turntable (its hub and column) or dip under the base's top. The turntable's mesh isn't closed, so: no point
    of its surface may be in (or near) one of the head's closed shapes, and no point of the head near its surface."""
    clear()
    bpy.ops.import_scene.fbx(filepath=S1_FBX)
    s1 = [o for o in bpy.data.objects if o.type == "MESH"]
    down = Matrix.Translation((0, 0, -PIVOT))
    s1_pts = surface_samples(s1, down)
    s1_solid = solids(s1, down)[0][0]
    clear()
    bpy.ops.import_scene.fbx(filepath=BASE_FBX)
    base_top = max(p.z for p in mesh_points([o for o in bpy.data.objects if o.type == "MESH"], samples=False)) - PIVOT
    head = build_level(1)
    head_pts = mesh_points(head)
    head_solids = solids(head)
    reach = max(max(abs(p.y), abs(p.z)) for p in head_pts) * math.sqrt(2) + CLEARANCE
    width = max(abs(p.x) for p in head_pts) + CLEARANCE
    s1_pts = [p for p in s1_pts if abs(p.x) <= width and math.hypot(p.y, p.z) <= reach]   # (only what the head can sweep)

    def clear_at(deg, why=None):
        r = Matrix.Rotation(math.radians(deg), 4, "X")
        pts = [r @ p for p in head_pts]
        low = min(pts, key=lambda p: p.z)
        hit = ("the base", low) if low.z < base_top + CLEARANCE else None
        if hit is None:
            for p in pts:
                if s1_solid.find_nearest(p, CLEARANCE)[0] is not None:
                    hit = ("the turntable", p)
                    break
        if hit is None:   # (the turntable's surface in the head's own frame)
            back = r.inverted()
            q = touches(head_solids, [back @ p for p in s1_pts])
            hit = ("the turntable (its surface in the head)", r @ q) if q is not None else None
        if hit and why is not None:
            why.append(f"{hit[0]} at {tuple(round(v, 3) for v in hit[1])} (pivot space, tipped {deg} degrees)")
        return hit is None

    why = []
    if not clear_at(0, why):
        raise SystemExit(f"forge: the head touches {why[0]} at rest")
    lo = 0
    while lo - 1 >= ELEVATION[0] and clear_at(lo - 1):
        lo -= 1
    hi = 0
    while hi + 1 <= ELEVATION[1] and clear_at(hi + 1):
        hi += 1
    for deg in (lo - 1, hi + 1):
        if ELEVATION[0] <= deg <= ELEVATION[1]:
            clear_at(deg, why)
    for w in why:
        print(f"forge: stops at {w}")
    print(f"forge: checked against {len(s1_pts)} points of the turntable's surface")
    return lo, hi


# ------------------------------------------------------------------------------------------------------------ the forge
counts = [triangles_of(build_level(level)) for level in range(FAR + 1)]
lo, hi = bounds_of(build_level(0))
lods, limits = sdk_plan(lo, hi, counts[0])
chosen = []
for i, limit in enumerate(limits):
    if i == lods - 1:
        if counts[FAR] > limit:
            raise SystemExit(f"forge: the outline has {counts[FAR]} triangles, over the SDK's {limit}")
        chosen.append(FAR)
        continue
    start = chosen[-1] + 1 if chosen else 0
    level = next((l for l in range(start, FAR) if counts[l] <= limit), None)
    if level is None:
        raise SystemExit(f"forge: no level under {limit} triangles for LOD{i} ({counts})")
    chosen.append(level)
for f in os.listdir(OUT):
    if f.startswith(STEM + "_S2") and f.endswith((".fbx", ".fbx.meta")) and "_LOD" in f:
        os.remove(os.path.join(OUT, f))
materials, triangles = {}, []
edge = max(hi - lo)
for lod, level in enumerate(chosen):
    objs = build_level(level)
    used = sorted({s.material.name for o in objs for s in o.material_slots})
    cap = material_cap(edge, lod, len(chosen))
    if len(used) > cap:
        raise SystemExit(f"forge: LOD{lod} uses {len(used)} materials, over the SDK's {cap}")
    materials[str(lod)] = used
    triangles.append(triangles_of(objs))
    export_fbx(os.path.join(OUT, f"{STEM}_S2" + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"))
print(f"forge: head levels {counts} -> LODs {triangles} (the SDK's {limits}), size {tuple(round(v, 3) for v in hi - lo)}")
min_el, max_el = elevation_range()
print(f"forge: the head clears the turntable from {min_el} to {max_el} degrees")


# ------------------------------------------------------------------------------------------------------------ the icon
def render_icon(path):
    clear()
    for f, z in ((BASE_FBX, 0.0), (S1_FBX, 0.0)):
        before = set(bpy.data.objects)
        bpy.ops.import_scene.fbx(filepath=f)
        for o in set(bpy.data.objects) - before:
            if o.type != "MESH":
                continue
            names = [s.material.name.split(".")[0] for s in o.material_slots if s.material]
            if names and all(n.startswith("AtlasDecal") for n in names):
                o.hide_render = True   # (decal overlays: flat colours only fight the surface)
                continue
            for s in o.material_slots:
                if s.material:
                    s.material.diffuse_color = COLOURS.get(s.material.name.split(".")[0], (0.5, 0.5, 0.5, 1))
    for c in CS:
        if not c.name.startswith("BarrelLow"):
            realise(c, 48, offset=Vector((0, 0, PIVOT)), props=False)
    scene = bpy.context.scene
    cam_data = bpy.data.cameras.new("Cam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = 2.35
    cam = bpy.data.objects.new("Cam", cam_data)
    scene.collection.objects.link(cam)
    target = Vector((0, 0.1, 0.62))
    cam.location = target + Vector((-1.7, 2.6, 1.6))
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
layout = {"materials": materials, "triangles": triangles, "levels": chosen, "muzzle": list(MUZZLE),
          "min_elevation": min_el, "max_elevation": max_el, "size": [round(v, 4) for v in hi - lo]}
with open(LAYOUT, "w") as f:
    json.dump(layout, f, indent=1)
print(f"forged {STEM} head: LODs {triangles}, materials {materials}, muzzle {MUZZLE}, elevation {min_el}..{max_el} -> {OUT}")
