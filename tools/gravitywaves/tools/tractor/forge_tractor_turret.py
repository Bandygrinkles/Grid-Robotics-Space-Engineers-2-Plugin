# Forges the Tractor Beam Turret: a small turret block of the mod's own design, about 2.5 m tall
# (sdkmod/GravityWaves/Assets/TractorTurret).
#
#   blender --background --factory-startup --python tools/tractor/forge_tractor_turret.py -- <out folder> [--sdk <Mod SDK folder>]
#
# Built like the game's own turrets (the 2.5 m Rocket Turret's layout: a fixed base, a part that turns about the
# vertical (S1: a turntable and its yoke) and a part that tips up and down (S2: the head, its orb spinning in it)), every mesh on the
# game's own block materials (the slot names are the game's; make_tractor_turret.py assigns them):
#   - the base: an octagonal plinth 1.5 m across with the game's small conveyor port (the 2.5 m Rocket Turret's, from
#     the Mod SDK's copy of the game's content) sunk into the middle of its underside; a slim octagonal column with a
#     control panel screen on its front; on the column, the Teleporter's light (tools/teleporter/forge_teleporter.py):
#     a glowing tube on the light blocks' EmissiveColorable material in a glass sleeve wound with a copper coil,
#     between chrome caps as wide as the bearing ring on top, glowing strips round the caps (no cage of bars). The
#     block is a light too (make_tractor_turret.py): its point light shines from the tube, and the tube and the strips
#     take the colour and brightness set on its control panel (the game recolours a light block's own model only, so
#     the light stands in the fixed base);
#   - S1: a turntable on the bearing; the yoke on it: a base plate flush on the turntable (all of it within the
#     turntable's edge), two arms rising from the plate, round at their tops, chrome hubs;
#   - S2: the head between the arms, as the Gravity Wave Gun's barrel (its proportions): a dark gimbal ring on axle stubs
#     from the arms, a glowing ring on its inner face (the gun's own green glow, GravityGlow), four struts from it back
#     to a collar behind the orb, a chrome socket from the collar round the orb's rear axle;
#   - the orb (a model of its own, which make_tractor_turret.py makes a spinning part of the head's, as the gyroscope's
#     sphere is the gyroscope's): the game's small gyroscope's sphere (its own meshes, the Mod SDK's copy; its trims
#     glowing green, its painted metal grey, as the gun's orb) at 1.47 times its size, in the ring, its axle along the
#     beam; the beam leaves from its front axle's tip.
# Each model in as many detail levels as the Mod SDK asks for (ModelLimitsChecker: by its first level's triangles and its
# size), each the most detailed of the forge's own levels under that level's triangle limit; the last a plain outline in
# one material (the broken and damaged models' bare, in no piece).
#
# Writes:
#   TractorTurret_Base*.fbx       the base, the block's own model -> TractorTurret_Base_collision.gltf: the plinth, the
#                                 column with the light, the turret as a round shape about its turning axis (a block's
#                                 collision doesn't turn with it, and its turning parts have none of their own), the
#                                 underside a mount face
#   TractorTurret_S1*.fbx         turntable and yoke, about the turret's vertical axis
#   TractorTurret_S2*.fbx         the head (ring, struts, collar, socket), about its elevation axis (its own origin)
#   TractorTurret_Orb*.fbx        the orb, about its middle (the head's elevation axis), its axle along the beam
#   TractorTurret_S2Glow*.fbx     the gimbal's glowing ring alone (S2 has none, likewise)
#   TractorTurret_Fractured*.fbx  the whole turret in 5 pieces (Fracture_01 the plinth with the port, 02 the column
#                                 with the control panel, 03 the light, 04 the turntable and yoke, 05 the head and its orb) ->
#                                 TractorTurret_Fractured_collision.gltf (one box per piece). The game breaks the block
#                                 along these pieces and builds it up through them
#   TractorTurret_Deformed*.fbx   the same pieces, dented: the block damaged -> TractorTurret_Deformed_collision.gltf
#   TractorTurret_200.png         the build menu icon
#   tools/tractor/layout.json     what make_tractor_turret.py needs (pivots, muzzle, dummies, how far the head tips,
#                                 cells, part and material names; not among the assets: the builder would read it)
# Coordinates: Blender Z up, +Y the block's front, metres; FBX written with the axes the game reads (block space is
# (x, z, -y)). The block origin is the middle of the base's underside, as the game's 2.5 m turret's.
import bpy, bmesh, sys, os, json, math, struct, base64
from mathutils import Vector, Matrix, noise
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
import gwforge  # noqa: E402  (the game's small access terminal, shared by the turrets' forges)
import gwdecal  # noqa: E402  (the game's own decals: its turrets' labels, embossed parts, grilles, latches)
import gwturret  # noqa: E402  (the turrets' shared stand, rotating plate and yoke: the Ion Cannon's)

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
SDK_ARG = None
if "--sdk" in argv:
    i = argv.index("--sdk")
    SDK_ARG = argv[i + 1]
    del argv[i:i + 2]
STEM = "TractorTurret"
OUT = os.path.abspath(argv[0] if argv else ".")
LAYOUT = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.join(os.path.dirname(os.path.abspath(__file__)), "layout.json")
os.makedirs(OUT, exist_ok=True)

# the stand, the rotating plate and the yoke: the turrets' shared ones (gwturret: the Ion Cannon's; before, its own
# column with the terminal, round-topped arms on a plain plate). Its glowing light pillar stands on the pedestal, the
# rotating plate on the pillar
HALF, CHAMFER = gwturret.HALF, gwturret.CHAMFER
PLINTH_TOP, TRIM_TOP = gwturret.PLINTH_TOP, gwturret.TRIM_TOP
PED_HALF, PED_CHAMFER = gwturret.PED_HALF, gwturret.PED_CHAMFER
PED_TOP = gwturret.PED_TOP
CAP_R = gwturret.BEARING_R          # the light: chrome caps, the glowing tube in its glass sleeve, the copper coil (its
#                                     tube 6 cm shorter, so the head, on the shared pedestal's 0.86 m, stays
#                                     inside the block's 2.5 m)
CAP_LO = PED_TOP
TUBE_LO = CAP_LO + 0.10
TUBE_HI = TUBE_LO + 0.39
CAP_HI = TUBE_HI + 0.10
# the caps and the glass sleeve round the coil (its cylindrical window) as wide as the rotating plate's bearing on them,
# its side running on up into the bearing's (the caps were 0.24, the sleeve 0.155)
SLEEVE_R = CAP_R
# its coil, the Plasma Cannon's (tools/plasma/forge_plasma_cannon.py) stood up and scaled to the sleeve (the copper spring
# before): a dark core wound with glowing rings, their spacing as the Plasma Cannon's for their wire (1.3 times as thick;
# its wire 1.2 times, its spacing 1.15: 8 rings, were 9; were 0.06, 0.094, 0.011, 0.042)
CORE_R = 0.078                      # its dark core
WIND_R, WIRE, PITCH = 0.122, 0.013, 0.048   # its glowing windings: ring radius, wire radius, spacing
LIGHT_Z = (TUBE_LO + TUBE_HI) / 2   # the point light: the middle of the tube
H = gwturret.heights(CAP_HI)         # (the rotating plate on the pillar)
BEARING_TOP, BEARING_R = H["bearing_top"], gwturret.BEARING_R
TURNTABLE_TOP, TURNTABLE_R = H["table_top"], gwturret.TURNTABLE_R
PIVOT = H["pivot"]                   # the head's elevation axis above the origin (2.21)
ARM_X, ARM_T = gwturret.ARM_X, gwturret.ARM_T
# the head: the game's small gyroscope's sphere (its ball 0.136 m in radius, its axle 0.161 m either side of its middle and
# 0.019 m thick: measured from the Mod SDK's copy) at ORB_SCALE, in a gimbal ring as the Gravity Wave Gun's
ORB_SCALE = 1.47
ORB_R, AXLE = 0.136 * ORB_SCALE, 0.161 * ORB_SCALE   # its ball's radius, its axle's half length
RING_R, RING_T = ORB_R + 0.040, 0.026   # the gimbal ring round it (its radius, its tube's)
GLOW_R, GLOW_T = RING_R - 0.026, 0.0085  # the glowing ring on the ring's inner face (clear of the spinning orb)
COLLAR_Y, COLLAR = -(AXLE + 0.066), (0.095, 0.045)   # the collar behind the orb: its middle, its radius and depth
SOCKET = 0.036                      # the chrome socket from the collar round the orb's rear axle (its radius)
MUZZLE = AXLE + 0.008               # where the beam leaves: the orb's front axle's tip
GYRO = ("Blocks", "Gyroscopes", "Gyroscopes", "50", "Models", "NonFractured", "S3 - Sphere")
ORB_PAINT = {"PaintedMetalColorable": "PaintedMetalGrey", "AtlasDecal_Trims01": "GravityGlow"}   # (as the gun's orb)
TERMINAL = gwturret.TERMINAL       # the game's small access terminal on the pedestal's front (the stand's)
INTACT = "Fracture_06"              # the group of the whole (unbroken) models
PIECES = ["Fracture_01", "Fracture_02", "Fracture_03", "Fracture_04", "Fracture_05"]
HEAD = ["Fracture_04", "Fracture_05"]
CRITICAL = ["Fracture_01", "Fracture_04", "Fracture_05"]   # lost, the block is wrecked: its plinth, its turret
LEVELS = [48, 16, 10, 6]            # the forge's own detail levels: round things' segments (a part is in levels <= its keep)

# the game's materials (slot names), with a colour for the icon render
COLOURS = {
    "PaintedMetalColorable": (0.46, 0.48, 0.50, 1), "PaintedMetalDarker": (0.13, 0.135, 0.14, 1),
    "Chrome": (0.78, 0.79, 0.80, 1), "Terminal": (0.05, 0.25, 0.32, 1), "WindowGlass": (0.70, 0.80, 0.90, 1),
    "EmissiveColorable": (1.0, 1.0, 0.95, 1), "EmissiveWhite": (0.85, 0.95, 1.0, 1), "Copper": (0.72, 0.42, 0.22, 1),
    "ConveyorsAtlas": (0.32, 0.33, 0.34, 1), "PaintedMetalGrey": (0.40, 0.41, 0.43, 1), "GravityGlow": (0.34, 1.0, 0.02, 1),
    "AtlasDecal_Parts01": (0.30, 0.30, 0.30, 1),
}


def mat(name):
    m = bpy.data.materials.get(name)
    if m is None:
        m = bpy.data.materials.new(name)
        m.diffuse_color = COLOURS.get(name.replace("_Subpart", ""), (0.5, 0.5, 0.5, 1))
    return m


# ------------------------------------------------------------------------------------------- the game's conveyor port
def find_sdk_folder():
    if SDK_ARG:
        return SDK_ARG
    sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
    try:
        from gwtools import find_sdk
        p = find_sdk(None)
        return str(p) if p else None
    except Exception as e:
        print("forge: can't look for the Mod SDK:", e)
        return None


class C:
    def __init__(self, name, build, material, part, piece, keep, props=None, first=0):
        self.name, self.build, self.material, self.part, self.piece, self.keep = name, build, material, part, piece, keep
        self.props = props or {}
        self.first = first   # (the first of the forge's levels it is in: a plainer stand-in for finer parts)


def box(center, size):
    def b(bm, segs):
        geom = bmesh.ops.create_cube(bm, size=1.0)
        vs = geom["verts"]
        bmesh.ops.scale(bm, vec=Vector(size), verts=vs)
        bmesh.ops.translate(bm, vec=Vector(center), verts=vs)
        return []
    return b


def obox(center, size, angle):
    """A box turned about the vertical by angle."""
    def b(bm, segs):
        geom = bmesh.ops.create_cube(bm, size=1.0)
        vs = geom["verts"]
        bmesh.ops.scale(bm, vec=Vector(size), verts=vs)
        bmesh.ops.rotate(bm, cent=(0, 0, 0), matrix=Matrix.Rotation(angle, 3, "Z"), verts=vs)
        bmesh.ops.translate(bm, vec=Vector(center), verts=vs)
        return []
    return b


def place(bm, vs, center, axis):
    """Turns geometry made along Z to lie along the axis (+Z to +axis), and moves it to center."""
    if axis == "X":
        bmesh.ops.rotate(bm, cent=(0, 0, 0), matrix=Matrix.Rotation(math.pi / 2, 3, "Y"), verts=vs)
    elif axis == "Y":
        bmesh.ops.rotate(bm, cent=(0, 0, 0), matrix=Matrix.Rotation(-math.pi / 2, 3, "X"), verts=vs)
    bmesh.ops.translate(bm, vec=Vector(center), verts=vs)


def cyl(center, radius, depth, axis="Z", radius2=None, segs_scale=1.0, min_segs=6):
    def b(bm, segs):
        n = max(min_segs, int(segs * segs_scale))
        geom = bmesh.ops.create_cone(bm, cap_ends=True, cap_tris=False, segments=n, radius1=radius,
                                     radius2=radius if radius2 is None else radius2, depth=depth)
        place(bm, geom["verts"], center, axis)
        return [f for f in bm.faces if len(f.verts) == 4]
    return b


def tube(center, r_out, r_in, depth, axis="Z", segs_scale=1.0, min_segs=8, ends=(True, True), inner=True):
    """A hollow cylinder along an axis: outer wall, inner wall (facing in; left out where it would never be seen), the
    rings at its ends (-axis, +axis)."""
    def b(bm, segs):
        n = max(min_segs, int(segs * segs_scale))
        h = depth / 2

        def loop(r, z):
            return [bm.verts.new((r * math.cos(2 * math.pi * k / n), r * math.sin(2 * math.pi * k / n), z)) for k in range(n)]
        ob, ot, ib, it = loop(r_out, -h), loop(r_out, h), loop(r_in, -h), loop(r_in, h)
        smooth = []
        for k in range(n):
            j = (k + 1) % n
            smooth.append(bm.faces.new([ob[k], ob[j], ot[j], ot[k]]))
            if inner:
                smooth.append(bm.faces.new([ib[j], ib[k], it[k], it[j]]))
            if ends[1]:
                bm.faces.new([ot[k], ot[j], it[j], it[k]])
            if ends[0]:
                bm.faces.new([ob[j], ob[k], ib[k], ib[j]])
        place(bm, ob + ot + ib + it, center, axis)
        return smooth
    return b


def disc(center, radius, axis="Y", segs_scale=1.0, min_segs=8):
    """A flat round face, facing +axis."""
    def b(bm, segs):
        n = max(min_segs, int(segs * segs_scale))
        vs = [bm.verts.new((radius * math.cos(2 * math.pi * k / n), radius * math.sin(2 * math.pi * k / n), 0)) for k in range(n)]
        bm.faces.new(vs)
        place(bm, vs, center, axis)
        return []
    return b


def annulus(center, r_out, r_in, segs_scale=1.0, min_segs=8):
    """A flat ring facing up (a glowing strip on a cap's rim)."""
    def b(bm, segs):
        n = max(min_segs, int(segs * segs_scale))
        cx, cy, cz = center
        o = [bm.verts.new((cx + r_out * math.cos(2 * math.pi * k / n), cy + r_out * math.sin(2 * math.pi * k / n), cz)) for k in range(n)]
        i = [bm.verts.new((cx + r_in * math.cos(2 * math.pi * k / n), cy + r_in * math.sin(2 * math.pi * k / n), cz)) for k in range(n)]
        for k in range(n):
            j = (k + 1) % n
            bm.faces.new([i[k], o[k], o[j], i[j]])
        return []
    return b


def screen(center, size, region=(0.0, 0.0, 1.0, 1.0)):
    """A screen: a thin box whose front (+Y) shows region (u0, v0, u1, v1) of its picture the right way round, as the
    game's own screens; its edges take the region's corner."""
    def b(bm, segs):
        geom = bmesh.ops.create_cube(bm, size=1.0)
        vs = geom["verts"]
        bmesh.ops.scale(bm, vec=Vector(size), verts=vs)
        bmesh.ops.translate(bm, vec=Vector(center), verts=vs)
        bm.normal_update()
        uv = bm.loops.layers.uv.verify()
        u0, v0, u1, v1 = region
        x0, x1 = center[0] - size[0] / 2, center[0] + size[0] / 2
        z0, z1 = center[2] - size[2] / 2, center[2] + size[2] / 2
        for f in bm.faces:
            front = f.normal.y > 0.9
            for l in f.loops:
                if front:   # (facing +Y, the viewer's right is -X)
                    l[uv].uv = (u0 + (x1 - l.vert.co.x) / (x1 - x0) * (u1 - u0), v0 + (l.vert.co.z - z0) / (z1 - z0) * (v1 - v0))
                else:
                    l[uv].uv = (u0 + 0.002, v0 + 0.002)
        return []
    b.own_uv = True
    return b


def torus_z(center, R, r, min_segs=8, sides=8, segs_scale=1.0):
    """A level ring round the vertical axis (+Z), about center: a closed loop of round wire (sides: its tube's, up
    close), as the Plasma Cannon's coil's windings stood up. (torus_y's points with Y and Z swapped: a mirror, so its faces
    are wound the other way round to face out; checked by their signed volume.)"""
    def b(bm, segs):
        n = max(min_segs, round(segs * segs_scale))
        k = sides if segs >= LEVELS[0] else min(sides, 4)
        rings = []
        for i in range(n):
            a = 2 * math.pi * i / n
            ring = []
            for j in range(k):
                c = 2 * math.pi * j / k
                rad = R + r * math.cos(c)
                ring.append(bm.verts.new((center[0] + rad * math.cos(a), center[1] + rad * math.sin(a), center[2] + r * math.sin(c))))
            rings.append(ring)
        smooth = []
        for i in range(n):
            a_, b_ = rings[i], rings[(i + 1) % n]
            for j in range(k):
                jj = (j + 1) % k
                smooth.append(bm.faces.new((a_[j], b_[j], b_[jj], a_[jj])))
        bm.normal_update()
        if bm.calc_volume(signed=True) <= 0:
            raise SystemExit("forge: a coil winding came out inside out (torus_z)")
        return smooth
    return b


def windings():
    """Where the coil's rings are up the light, PITCH apart (as near as fits) between its caps."""
    lo, hi = TUBE_LO + 0.035, TUBE_HI - 0.035
    n = int(round((hi - lo) / PITCH)) + 1
    return [lo + (hi - lo) * k / (n - 1) for k in range(n)]


def helix(radius, z0, z1, turns, wire, per_turn=24):
    """The copper coil: a round wire wound round the vertical from z0 to z1 (its ends sunk in the caps)."""
    def b(bm, segs):
        k = max(8, round(per_turn * segs / LEVELS[0]))
        steps = max(2, round(turns * k))
        sides = 8 if segs >= LEVELS[0] else 5
        pts = [Vector((radius * math.cos(2 * math.pi * turns * i / steps), radius * math.sin(2 * math.pi * turns * i / steps),
                       z0 + (z1 - z0) * i / steps)) for i in range(steps + 1)]
        rings = []
        for i, p in enumerate(pts):
            t = (pts[min(i + 1, steps)] - pts[max(i - 1, 0)]).normalized()
            out = Vector((p.x, p.y, 0)).normalized()
            side = t.cross(out).normalized()
            rings.append([bm.verts.new(p + (out * math.cos(2 * math.pi * j / sides) + side * math.sin(2 * math.pi * j / sides)) * wire)
                          for j in range(sides)])
        smooth = []
        for r0, r1 in zip(rings, rings[1:]):
            for j in range(sides):
                jj = (j + 1) % sides
                smooth.append(bm.faces.new([r0[j], r0[jj], r1[jj], r1[j]]))
        return smooth
    return b


def octagon(half, chamfer):
    h, c = half, chamfer
    return [(-h + c, -h), (h - c, -h), (h, -h + c), (h, h - c), (h - c, h), (-h + c, h), (-h, h - c), (-h, -h + c)]


def clip(poly, keep):
    """A convex polygon cut by a half plane keep(x, y) -> signed distance (>= 0 kept)."""
    out = []
    for i in range(len(poly)):
        a, b = poly[i], poly[(i + 1) % len(poly)]
        da, db = keep(*a), keep(*b)
        if da >= 0:
            out.append(a)
        if (da >= 0) != (db >= 0):
            t = da / (da - db)
            out.append((a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t))
    return out


def area(poly):
    n = len(poly)
    return abs(sum(poly[i][0] * poly[(i + 1) % n][1] - poly[(i + 1) % n][0] * poly[i][1] for i in range(n))) / 2 if n > 2 else 0.0


def prism(poly, z0, z1, bottom=True):
    """A prism over a convex polygon (counter-clockwise); bottom: with its underside."""
    def b(bm, segs):
        n = len(poly)
        lo = [bm.verts.new((x, y, z0)) for x, y in poly]
        hi = [bm.verts.new((x, y, z1)) for x, y in poly]
        if bottom:
            bm.faces.new(list(reversed(lo)))
        bm.faces.new(hi)
        for i in range(n):
            j = (i + 1) % n
            bm.faces.new([lo[i], lo[j], hi[j], hi[i]])
        return []
    return b


def mesh_data(levels):
    """A mesh given as data (the game's conveyor port): the first level up close, the second below that."""
    def b(bm, segs):
        d = levels[0] if segs >= LEVELS[0] else levels[1]
        vs = [bm.verts.new(co) for co in d["verts"]]
        uv = bm.loops.layers.uv.verify()
        smooth = []
        for idx, t, sm in zip(d["faces"], d["uvs"], d["smooth"]):
            try:
                f = bm.faces.new([vs[i] for i in idx])
            except ValueError:   # (a face twice over)
                continue
            for l, c in zip(f.loops, t):
                l[uv].uv = c
            if sm:
                smooth.append(f)
        return smooth
    b.own_uv = True
    return b


def torus_y(center, R, r, min_segs=8, sides=8):
    """A ring round the forward axis (+Y), in the plane across it, about center (sides: its tube's, up close)."""
    def b(bm, segs):
        n = max(min_segs, segs)
        k = sides if segs >= LEVELS[0] else min(sides, 4)
        rings = []
        for i in range(n):
            a = 2 * math.pi * i / n
            ring = []
            for j in range(k):
                c = 2 * math.pi * j / k
                rad = R + r * math.cos(c)
                ring.append(bm.verts.new((center[0] + rad * math.cos(a), center[1] + r * math.sin(c), center[2] + rad * math.sin(a))))
            rings.append(ring)
        smooth = []
        for i in range(n):
            a, b_ = rings[i], rings[(i + 1) % n]
            for j in range(k):
                jj = (j + 1) % k
                smooth.append(bm.faces.new((a[j], a[jj], b_[jj], b_[j])))
        return smooth
    return b


def strut(p0, p1, width, depth):
    """A bar from p0 to p1: width across (round the forward axis), depth the other way."""
    def b(bm, segs):
        a, c = Vector(p0), Vector(p1)
        d = (c - a).normalized()
        side = d.cross(Vector((0, 1, 0))) if abs(d.y) < 0.99 else Vector((1, 0, 0))
        side.normalize()
        up = side.cross(d).normalized()
        sec = [side * sx * width / 2 + up * sz * depth / 2 for sx, sz in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
        r0 = [bm.verts.new(a + s) for s in sec]
        r1 = [bm.verts.new(c + s) for s in sec]
        faces = [bm.faces.new(r0), bm.faces.new(r1)]
        for i in range(4):
            j = (i + 1) % 4
            faces.append(bm.faces.new((r0[i], r0[j], r1[j], r1[i])))
        bmesh.ops.recalc_face_normals(bm, faces=faces)   # (all facing out)
        return []
    return b


def orb_objects(level, offset=Vector((0, 0, 0)), suffix="", group=None, props=None, bare=False):
    """The orb: the game's small gyroscope's sphere at ORB_SCALE, its axle (the gyroscope's X) along +Y, its middle at
    offset, at an orb level (0, 1: the gyroscope's own first two levels; 2, 3: plain balls of 80 and 20 triangles, the
    gyroscope's last level being a text FBX Blender can't read): its objects, on the gyroscope's materials (ORB_PAINT
    swapped) with suffix; bare: without a part's custom properties."""
    place = Matrix.Translation(offset) @ Matrix.Rotation(math.radians(90), 4, "Z") @ Matrix.Scale(ORB_SCALE, 4)
    objs = []
    if level <= 1:
        sdk = find_sdk_folder()
        if not sdk:
            raise SystemExit("forge: the Mod SDK wasn't found (its copy of the game's gyroscope is needed): pass --sdk <folder>")
        folder = os.path.join(sdk, "GameData", "Vanilla", "Assets", *GYRO)
        before = set(bpy.data.objects)
        bpy.ops.import_scene.fbx(filepath=os.path.join(folder, "Gyroscope50_S3_Sphere.fbx" if level == 0 else "Gyroscope50_S3_Sphere_LOD1.fbx"))
        bpy.context.view_layer.update()
        for o in set(bpy.data.objects) - before:
            if o.type != "MESH" or not len(o.data.vertices):
                bpy.data.objects.remove(o)
                continue
            if o.matrix_world != Matrix.Identity(4):   # (the game's are placed in their meshes; kept so)
                o.data.transform(o.matrix_world)
                o.matrix_world = Matrix.Identity(4)
            o.data.transform(place)
            for s in o.material_slots:
                if s.material:
                    base = s.material.name.split(".")[0]
                    s.material = mat(ORB_PAINT.get(base, base) + suffix)
            gwturret.glow_uv_object(o)   # (its glowing trims: on the light-bulb glow's bright middle)
            objs.append(o)
        if not objs:
            raise SystemExit("forge: the game's gyroscope sphere had no meshes: look at " + folder)
    else:
        bm = bmesh.new()
        bmesh.ops.create_icosphere(bm, subdivisions=2 if level == 2 else 1, radius=ORB_R)   # (80 triangles, 20)
        bmesh.ops.translate(bm, vec=offset, verts=bm.verts)
        bm.normal_update()
        box_uv(bm)   # (the game's builder wants every mesh's UVs)
        me = bpy.data.meshes.new("Orb")
        bm.to_mesh(me)
        bm.free()
        for poly in me.polygons:
            poly.use_smooth = True
        o = bpy.data.objects.new("Orb", me)
        bpy.context.scene.collection.objects.link(o)
        o.data.materials.append(mat("PaintedMetalGrey" + suffix))
        objs.append(o)
    for o in objs:
        o.name = "Orb"
        if bare:
            continue
        g = group or INTACT
        o["Group"] = g
        o["ColliderMeshGroups"] = g
        o["ConstructionMeshPreset"] = "Default"
        o["ConstructionMeshType"] = "Default"
        o["ConstructionMeshVisibility"] = "AlwaysVisible"
        for k, v in (props or {}).items():
            o[k] = v
    return objs



def level_of(segs):
    """Which of the game's terminal's levels a forge level shows (by its round things' segments)."""
    return LEVELS.index(segs) if segs in LEVELS else len(LEVELS)

# ------------------------------------------------------------------------------------------------------------- the design
def components(port, terminal, decals):
    cs = []
    P, D, CH = "PaintedMetalColorable", "PaintedMetalDarker", "Chrome"
    GLOW = "EmissiveColorable"

    def add(name, build, material, part, piece, keep, props=None, first=0):
        cs.append(C(name, build, material, part, piece, keep, props, first))

    # the stand (the plinth with the game's conveyor port flush in its underside, the pedestal with the game's access
    # terminal and decals): the turrets' shared one (gwturret)
    for part in gwturret.stand(port, terminal, decals, ("Fracture_01", "Fracture_02")):
        add(*part)

    # the light on the pedestal: chrome caps; between them, in the glass sleeve (its cylindrical window), the Plasma
    # Cannon's coil stood up: a dark core wound with glowing rings (closed loops, on the base's colourable glow: the game
    # lights them in its light menu's colour), chrome collars at its ends, further off one glowing drum (as the Plasma
    # Cannon's); glowing strips round the caps, the bearing on top (no cage of chrome bars round it)
    add("CapLow", cyl((0, 0, (CAP_LO + TUBE_LO) / 2), CAP_R, TUBE_LO - CAP_LO), CH, "base", "Fracture_03", 3)
    add("Core", cyl((0, 0, LIGHT_Z), CORE_R, TUBE_HI - TUBE_LO, segs_scale=0.25), D, "base", "Fracture_03", 0)
    rings = windings()
    for k, z in enumerate(rings):
        add(f"Winding{k:02d}", torus_z((0, 0, z), WIND_R, WIRE, sides=5, segs_scale=0.4), GLOW, "base", "Fracture_03", 0)
    lo, hi = rings[0] - WIRE, rings[-1] + WIRE
    add("CoilGlow", cyl((0, 0, (lo + hi) / 2), WIND_R + WIRE * 0.6, hi - lo, segs_scale=0.5), GLOW, "base", "Fracture_03", 3, first=1)
    for k, z in enumerate((TUBE_LO + 0.012, TUBE_HI - 0.012)):
        add(f"CoilCollar{k}", tube((0, 0, z), WIND_R + WIRE + 0.01, CORE_R - 0.004, 0.024, inner=False), CH, "base", "Fracture_03", 2)
    add("Sleeve", tube((0, 0, LIGHT_Z), SLEEVE_R, SLEEVE_R - 0.008, TUBE_HI - TUBE_LO, ends=(False, False)), "WindowGlass", "base", "Fracture_03", 2)
    add("CapHigh", cyl((0, 0, (TUBE_HI + CAP_HI) / 2), CAP_R, CAP_HI - TUBE_HI), CH, "base", "Fracture_03", 3)
    add("GlowLow", annulus((0, 0, TUBE_LO + 0.002), CAP_R - 0.02, CAP_R - 0.06), GLOW, "base", "Fracture_03", 1)
    add("GlowHigh", annulus((0, 0, TUBE_HI - 0.002), CAP_R - 0.06, CAP_R - 0.02), GLOW, "base", "Fracture_03", 1)

    # the rotating plate on the pillar (its bearing in the pillar's piece; no glowing ring round its foot: the pillar's
    # caps glow) and the yoke: the turrets' shared ones (gwturret), its glow strips the head's gravity glow
    for part in (gwturret.rotator(CAP_HI, ("Fracture_03", "Fracture_04"), glow_foot=False)
                 + gwturret.yoke(decals, "GravityGlow", CAP_HI, "Fracture_04")):
        add(*part)

    # S2: the head (in its own space: its elevation axis at the origin, ahead +Y), as the Gravity Wave Gun's barrel: axle
    # stubs from the arms into a dark gimbal ring round the orb, grey bearing hubs where they meet it, a glowing ring on
    # its inner face, four struts from it back to a collar behind the orb, a chrome socket from the collar round the
    # orb's rear axle (the orb itself is a model of its own, spinning: orb_objects)
    inner, outer = ARM_X - ARM_T / 2, RING_R + RING_T
    for side in (-1, 1):
        add(f"AxleStub{side}", cyl((side * (RING_R + inner + 0.005) / 2, 0, 0), 0.03, inner + 0.005 - RING_R, axis="X", segs_scale=0.5),
            CH, "s2", "Fracture_05", 2)
        add(f"RingHub{side}", cyl((side * (outer + 0.008), 0, 0), 0.048, 0.032, axis="X", segs_scale=0.5), "PaintedMetalGrey", "s2", "Fracture_05", 1)
    add("GimbalRing", torus_y((0, 0, 0), RING_R, RING_T), D, "s2", "Fracture_05", 3)
    add("GimbalGlow", torus_y((0, 0, 0), GLOW_R, GLOW_T, sides=6), "GravityGlow", "s2", "Fracture_05", 2)
    cr, cd = COLLAR
    add("Collar", cyl((0, COLLAR_Y, 0), cr, cd, axis="Y"), "PaintedMetalGrey", "s2", "Fracture_05", 2)
    add("CollarCap", cyl((0, COLLAR_Y - cd / 2 - 0.003, 0), cr - 0.015, 0.008, axis="Y"), D, "s2", "Fracture_05", 1)
    s0, s1_ = COLLAR_Y + cd / 2 - 0.004, -(ORB_R - 0.006)   # (the socket: from in the collar to just in the ball)
    add("Socket", cyl((0, (s0 + s1_) / 2, 0), SOCKET, s1_ - s0, axis="Y", segs_scale=0.5), CH, "s2", "Fracture_05", 2)
    for k in range(4):
        a = math.radians(45 + 90 * k)
        c, s = math.cos(a), math.sin(a)
        add(f"Strut{k}", strut((0.9 * cr * c, COLLAR_Y, 0.9 * cr * s), ((RING_R - 0.002) * c, -0.018, (RING_R - 0.002) * s), 0.022, 0.018),
            "PaintedMetalGrey", "s2", "Fracture_05", 1)
    return cs


def outline(kind):
    """The last detail level: plain shapes in one material (the plinth and column, the turntable and yoke, the head
    with its orb), at most 32 triangles a model."""
    P = "PaintedMetalColorable"
    out = []
    ys = gwturret.outline_yoke(CAP_HI)
    if kind in ("base", "pieces"):   # (the plinth, the pedestal and the light up to the bearing's top)
        out.append(C("OutlinePlinth", box(*gwturret.outline_stand()[0][1:]), P, "base", None, 9))
        out.append(C("OutlineColumn", box((0, 0, (TRIM_TOP + BEARING_TOP) / 2), (2 * CAP_R, 2 * CAP_R, BEARING_TOP - TRIM_TOP)), P, "base", None, 9))
    if kind == "s1":   # (the broken models' outline: the yoke alone, to stay under their limit)
        out.append(C(ys["turntable"][0], box(*ys["turntable"][1:]), P, "s1", None, 9))
    if kind in ("s1", "pieces"):
        out.append(C(ys["yoke"][0], box(*ys["yoke"][1:]), P, "s1", None, 9))   # (the arms)
    if kind in ("s2", "pieces"):
        back, w = COLLAR_Y - COLLAR[1] / 2, 2 * (RING_R + RING_T)
        out.append(C("OutlineHead", box((0, (back + MUZZLE) / 2, 0), (w, MUZZLE - back, w)), P, "s2", None, 9))
    return out


def box_uv(bm, scale=0.5):
    uv = bm.loops.layers.uv.verify()
    for f in bm.faces:
        n = f.normal
        ax = max(range(3), key=lambda i: abs(n[i]))
        for l in f.loops:
            co = l.vert.co
            u, v = [(co.y, co.z), (co.x, co.z), (co.x, co.y)][ax]
            l[uv].uv = (u * scale, v * scale)


def realise(c, segs, offset=Vector((0, 0, 0)), suffix="", group=None, props=None, dent=0.0, bare=False):
    """The component as a mesh object; bare: without the custom properties (group, construction) of a part."""
    me = bpy.data.meshes.new(c.name)
    bm = bmesh.new()
    smooth = c.build(bm, segs) or []
    for f in smooth:
        if f.is_valid:
            f.smooth = True
    bmesh.ops.translate(bm, vec=offset, verts=bm.verts)
    if dent > 0:
        bm.normal_update()
        for v in bm.verts:
            d = noise.noise(v.co * 2.2 + Vector((3.1, 7.7, 1.3)))
            if d > 0.15:
                v.co -= v.normal * dent * (d - 0.15)
    bm.normal_update()
    if not getattr(c.build, "own_uv", False):   # (the screen and the game's port bring their own)
        box_uv(bm)
        if c.material in gwturret.GLOW_MATERIALS:   # (its lights: on the light-bulb glow's bright middle, gwturret)
            gwturret.glow_uv(bm)
    bm.to_mesh(me)
    bm.free()
    o = bpy.data.objects.new(c.name, me)
    bpy.context.scene.collection.objects.link(o)
    o.data.materials.append(mat(c.material + suffix))
    if bare:
        return o
    g = group or c.piece
    o["Group"] = g
    o["ColliderMeshGroups"] = g
    o["ConstructionMeshPreset"] = "Default"
    o["ConstructionMeshType"] = "Default"
    o["ConstructionMeshVisibility"] = "AlwaysVisible"
    for k, v in {**c.props, **(props or {})}.items():
        o[k] = v
    return o


def clear():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def export_fbx(path):
    bpy.ops.export_scene.fbx(filepath=path, use_selection=False, object_types={"MESH"}, mesh_smooth_type="FACE",
                             use_tspace=True, path_mode="STRIP", use_triangles=True, bake_anim=False, use_custom_props=True,
                             global_scale=0.01)   # Blender writes FBX in centimetres; the SDK reads the raw numbers as metres


S2_AT = Vector((0, 0, PIVOT))
FAR = len(LEVELS)   # (the outline: after the forge's own levels)
# Gravity Waves: the turning parts' glow (GravityGlow: the yoke's strips on S1, the gimbal's ring on S2) as models of their
# own, S1 and S2 without it; make_tractor_turret.py makes a copy of each (and of the orb) per palette colour, the mod's
# script shows the one nearest the turret's light colour
GLOWS = {"s2glow": "s2"}  # (the yoke's glow, s1glow: its lights removed, nothing of it glows)


def glow_speck(part):
    """A glow model's level with none of its glow: a speck of it (one material, 12 triangles) at its part's origin,
    inside it (the turntable's middle, the orb's)."""
    return C(f"GlowSpeck_{part}", box((0, 0, 0), (0.01, 0.01, 0.01)), "GravityGlow", part, None, 9)


def build_level(kind, level, cs):
    """kind: base, s1, s2, orb (whole parts, each in its own space), fractured, deformed (the whole turret in its
    pieces); level: one of LEVELS, or FAR (the outline; the broken and damaged models' bare, in no piece; the orb's last
    level its plainest ball)."""
    clear()
    if kind == "orb":
        return orb_objects(min(level, 3), props={"Type": "Subpart"})
    if kind in GLOWS:   # (a turning part's glow alone)
        part, props = GLOWS[kind], {"Type": "Subpart"}
        lit = [c for c in cs if c.part == part and c.material == "GravityGlow" and c.first <= level <= c.keep] if level != FAR else []
        return [realise(c, LEVELS[level], group=INTACT, props=props) for c in lit] or [realise(glow_speck(part), 8, group=INTACT, props=props)]
    objs = []
    pieces = kind in ("fractured", "deformed")
    if level == FAR:
        for c in outline("pieces" if pieces else kind):
            o = realise(c, 8, offset=S2_AT if (pieces and c.part == "s2") else Vector((0, 0, 0)), bare=pieces,
                        group=INTACT, props={"Type": "Subpart"} if (not pieces and kind != "base") else None)
            objs.append(o)
        return objs
    segs = LEVELS[level]
    for c in cs:
        if c.keep < level or c.first > level:
            continue
        if kind in ("base", "s1", "s2"):
            if c.part != kind or (kind != "base" and c.material == "GravityGlow"):
                continue   # (the turning parts' glow: models of their own, GLOWS)
            props = {"Type": "Subpart"} if kind != "base" else {}
            objs.append(realise(c, segs, group=INTACT, props=props))
        else:
            head = c.part != "base"
            objs.append(realise(c, segs, offset=S2_AT if c.part == "s2" else Vector((0, 0, 0)),
                                suffix="_Subpart" if head else "", props={"Type": "Subpart"} if head else {},
                                dent=0.025 if kind == "deformed" else 0.0))
    if pieces:   # (the orb in the head's piece, at its level)
        objs += orb_objects(min(level, 3), offset=S2_AT, suffix="_Subpart", group="Fracture_05", props={"Type": "Subpart"})
    return objs


def triangles_of(objs):
    return sum(len(p.vertices) - 2 for o in objs for p in o.data.polygons)


def bounds_box(objs):
    lo = Vector((1e9,) * 3); hi = Vector((-1e9,) * 3)
    for o in objs:
        for v in o.data.vertices:
            w = o.matrix_world @ v.co
            lo = Vector(map(min, lo, w)); hi = Vector(map(max, hi, w))
    return lo, hi


# ---------------------------------------------------------------------------------------- the Mod SDK's detail levels
# ModelLimitsChecker (decompiled): per size (the surface of a cube that size, 6 s^2) a row of triangle limits; a model's
# row is interpolated between the rows round its LOD0's surface (2(xy+yz+zx) of its bounding box); it wants as many
# LODs as the row has from the last limit its LOD0 is under; each LOD under its limit (x1.83425 for broken models).
ROWS = [(0.25, [4000, 700, 32]), (0.5, [12000, 2000, 400, 32]), (2.5, [24000, 7000, 3000, 400, 32]), (5.0, [40000, 14000, 6000, 800, 32])]
STEPS = [(6 * s * s, v) for s, v in ROWS]


def sdk_plan(lo, hi, lod0, fractured):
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
        limits.append(int(math.floor(v * 1.83425)) if fractured else v)
    return count, limits, surface


# ------------------------------------------------------------------------------------------------ how far the head tips
# It tips about its axis over the turntable and the yoke's plate: how far down (to 45 degrees at most) and up (to 90) it
# goes before any of it (its ring, struts and collar, and its orb) would come within 3 cm of them: the turret's limits
# (make_tractor_turret.py). (The yoke turns with it, so the plate stays under it.)
BELOW_DISC, BELOW_BOXES = gwturret.below(CAP_HI)   # (the turntable, and the yoke's deck, shoulders, rear blocks and hips)


def points_of(objs):
    pts = []
    for o in objs:
        vs = [o.matrix_world @ v.co for v in o.data.vertices]
        pts += [tuple(v) for v in vs]
        for e in o.data.edges:
            a, b = vs[e.vertices[0]], vs[e.vertices[1]]
            pts += [tuple(a.lerp(b, t)) for t in (0.25, 0.5, 0.75)]
    return pts


def gap(pts, deg):
    a = math.radians(deg)
    c, s = math.cos(a), math.sin(a)
    worst = 1e9
    for x, y, z in pts:
        yy, zz = y * c - z * s, y * s + z * c + PIVOT
        if math.hypot(x, yy) <= BELOW_DISC[0]:
            worst = min(worst, zz - BELOW_DISC[1])
        for x0, x1, y0, y1, top in BELOW_BOXES:
            if x0 <= abs(x) <= x1 and y0 <= yy <= y1:
                worst = min(worst, zz - top)
    return worst


def reach(pts, step, limit):
    deg = 0
    while abs(deg + step) <= limit and gap(pts, deg + step) >= 0.03:
        deg += step
    return deg


# --------------------------------------------------------------------------------------------------------- collision
def write_gltf(path, shapes):
    """shapes: (name, points (Blender space), triangles). Convex colliders (MSFT_collision_primitives) with the buffers
    inline, Y up."""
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
        "asset": {"generator": "Gravity Waves forge_tractor_turret.py", "version": "2.0"},
        "extensionsUsed": ["MSFT_collision_primitives", "MSFT_rigid_bodies"],
        "extensions": {"MSFT_collision_primitives": {"colliders": colliders},
                       "MSFT_rigid_bodies": {"physicsMaterials": [{"staticFriction": 0.5, "dynamicFriction": 0.5, "restitution": 0}]}},
        "scene": 0, "scenes": [{"name": "Scene", "nodes": list(range(len(nodes)))}],
        "nodes": nodes, "meshes": meshes, "accessors": accessors, "bufferViews": views,
        "buffers": [{"byteLength": len(blob), "uri": "data:application/octet-stream;base64," + base64.b64encode(blob).decode()}],
    }
    with open(path, "w") as f:
        json.dump(gltf, f, indent=1)


def hull(pts):
    """A convex hull: its points and triangles (outward)."""
    bm = bmesh.new()
    for p in pts:
        bm.verts.new(p)
    res = bmesh.ops.convex_hull(bm, input=bm.verts[:])
    for g in res["geom_interior"] + res["geom_unused"]:
        if isinstance(g, bmesh.types.BMVert) and g.is_valid:
            bm.verts.remove(g)
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    bm.normal_update()
    vs = list(bm.verts)
    index = {v: i for i, v in enumerate(vs)}
    out_pts = [tuple(v.co) for v in vs]
    tris = []
    centre = sum((v.co for v in vs), Vector()) / max(1, len(vs))
    for f in bm.faces:
        a, b, c = (index[v] for v in f.verts)
        n = (f.verts[1].co - f.verts[0].co).cross(f.verts[2].co - f.verts[0].co)
        if n.dot(f.verts[0].co - centre) < 0:
            b, c = c, b
        tris += [a, b, c]
    bm.free()
    return out_pts, tris


def prism_points(poly, z0, z1):
    return [(x, y, z0) for x, y in poly] + [(x, y, z1) for x, y in poly]


def ring_poly(r, n=8):
    """A ring about the vertical axis whose flat sides touch the radius (its corners a little outside it)."""
    k = 1 / math.cos(math.pi / n)
    return [(r * k * math.cos(2 * math.pi * (i + 0.5) / n), r * k * math.sin(2 * math.pi * (i + 0.5) / n)) for i in range(n)]


def box_points(lo, hi):
    return [(x, y, z) for x in (lo.x, hi.x) for y in (lo.y, hi.y) for z in (lo.z, hi.z)]


# ----------------------------------------------------------------------------------------------------------- the forge
cs = components(gwturret.load_port(find_sdk_folder()), gwforge.load_terminal(find_sdk_folder()), gwdecal.load(find_sdk_folder()))
names = {"base": f"{STEM}_Base", "s1": f"{STEM}_S1", "s2": f"{STEM}_S2", "orb": f"{STEM}_Orb",
         "fractured": f"{STEM}_Fractured", "deformed": f"{STEM}_Deformed",
         "s2glow": f"{STEM}_S2Glow"}
parts_by_kind, materials, triangles, plans = {}, {}, {}, {}
top = 0.0
piece_boxes = {}
min_elevation = max_elevation = 0
head_pts = []
for kind, base_name in names.items():
    # every level first (its triangles), then the SDK's plan from the first: which level each LOD is
    counts = []
    for level in range(FAR + 1):
        objs = build_level(kind, level, cs)
        counts.append(triangles_of(objs))
        if level == 0:
            lo, hi = bounds_box(objs)
    count, limits, surface = sdk_plan(lo, hi, counts[0], kind in ("fractured", "deformed"))
    if counts[0] > limits[0] and kind not in GLOWS:
        raise SystemExit(f"forge: the {kind} model has {counts[0]} triangles, over the SDK's {limits[0]}")
    # (a glow model over its first level's limit: the yoke's few glowing slits, so flat and small the SDK allows 32
    # triangles; make_tractor_turret.py unlocks that limit in its meta, as the game's own metas can)
    chosen = [0]
    for limit in limits[1:]:
        level = chosen[-1] + 1
        while level <= FAR and counts[level] > limit:
            level += 1
        if level > FAR:
            raise SystemExit(f"forge: the {kind} model has no level under {limit} triangles for its LOD{len(chosen)} (levels: {counts})")
        chosen.append(level)
    plans[kind] = {"surface": round(surface, 2), "limits": limits, "levels": chosen, "size": [round(v, 4) for v in (hi - lo)],
                   "unlock_lod0": counts[0] > limits[0]}   # (size: the SDK's material limits go by its longest edge)
    for f in os.listdir(OUT):   # (stale detail levels of an earlier forge)
        if f.startswith(base_name + "_LOD") and f.endswith(".fbx"):
            os.remove(os.path.join(OUT, f))
    for lod, level in enumerate(chosen):
        objs = build_level(kind, level, cs)
        materials.setdefault(kind, {})[str(lod)] = sorted({s.material.name for o in objs for s in o.material_slots})
        triangles.setdefault(kind, []).append(triangles_of(objs))
        if lod == 0:
            parts = set()
            for o in objs:
                g = o.get("Group")
                if g:
                    for s in o.material_slots:
                        parts.add(f"{g}-{s.material.name}")
            parts_by_kind[kind] = sorted(parts)
            if kind == "s2":   # (how far the head tips: the S2's points and the orb's)
                head_pts = points_of(objs)
            if kind == "orb":
                pts = head_pts + points_of(objs)
                min_elevation, max_elevation = reach(pts, -1, 45), reach(pts, 1, 90)
            if kind == "fractured":
                top = bounds_box(objs)[1].z
                for p in PIECES:
                    po = [o for o in objs if o.get("Group") == p and o.name != "Port"]
                    if po:
                        piece_boxes[p] = bounds_box(po)
        export_fbx(os.path.join(OUT, base_name + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"))

# collision of the whole block: the plinth, the column with the light (to the bearing's top), the turret over it (round
# about its turning axis, as far out as the turntable and the yoke's hubs reach), the underside as a mount face
HEAD_R = TURNTABLE_R + 0.03
shapes = []
for name, pts in (("Plinth", prism_points(octagon(HALF, CHAMFER), 0.0, TRIM_TOP)),
                  ("Column", prism_points(octagon(PED_HALF, PED_CHAMFER), TRIM_TOP, BEARING_TOP)),
                  ("Turret", prism_points(ring_poly(HEAD_R), BEARING_TOP, PIVOT + RING_R + RING_T + 0.02))):
    p, t = hull(pts)
    shapes.append((name, p, t))
# (no box of its own for the game's small access terminal: sunk into the pedestal's front, its front level with the face,
# the column's collision is where the terminal is. The game picks a block's part only where the model under the crosshair
# is at most 1 % of the 5 m interaction ray (5 cm) in front of the block's collision; behind it is always fine
# (BlockPhysicsUtils.RaycastBlockPrecisely). It had one while it stood 4 cm out in a raised surround.)
quad = [(-HALF + 0.05, -HALF + 0.05, 0.0), (HALF - 0.05, -HALF + 0.05, 0.0), (HALF - 0.05, HALF - 0.05, 0.0), (-HALF + 0.05, HALF - 0.05, 0.0)]
shapes.append(("Mountpoints_Collider", quad, [0, 2, 1, 0, 3, 2]))
write_gltf(os.path.join(OUT, f"{STEM}_Base_collision.gltf"), shapes)
collider_points = sum(len(p) for n, p, t in shapes if n != "Mountpoints_Collider")
for kind in ("fractured", "deformed"):
    sh = []
    for p in PIECES:
        if p in piece_boxes:
            lo, hi = piece_boxes[p]
            pts, tris = hull(box_points(lo, hi))
            sh.append((p, pts, tris))
    write_gltf(os.path.join(OUT, f"{STEM}_{kind.capitalize()}_collision.gltf"), sh)

# the block's cells, as the game counts them: every cell of the 0.25 m grid its collision reaches into
GRID = 0.25
cells = 0
z = 0.0
turret_top = PIVOT + RING_R + RING_T + 0.02
while z < turret_top - 1e-9:
    z0, z1 = z, z + GRID
    polys = []
    if z0 < TRIM_TOP - 1e-9:
        polys.append(octagon(HALF, CHAMFER))
    if min(z1, BEARING_TOP) - max(z0, TRIM_TOP) > 1e-9:
        polys.append(octagon(PED_HALF, PED_CHAMFER))
    if min(z1, turret_top) - max(z0, BEARING_TOP) > 1e-9:
        polys.append(ring_poly(HEAD_R))
    n = int(round(2 * HALF / GRID))
    for ix in range(n):
        for iy in range(n):
            x0, y0 = -HALF + ix * GRID, -HALF + iy * GRID
            for poly in polys:
                q = clip(clip(clip(clip(poly, lambda x, y: x - x0), lambda x, y: x0 + GRID - x), lambda x, y: y - y0), lambda x, y: y0 + GRID - y)
                if area(q) > 1e-6:
                    cells += 1
                    break
    z += GRID


# ------------------------------------------------------------------------------------------------------------- icons
def render_icon():
    clear()
    for c in cs:
        if c.first == 0:
            realise(c, LEVELS[0], offset=S2_AT if c.part == "s2" else Vector((0, 0, 0)))
    orb_objects(0, offset=S2_AT, bare=True)
    scene = bpy.context.scene
    cam_data = bpy.data.cameras.new("Cam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = 3.1
    cam = bpy.data.objects.new("Cam", cam_data)
    scene.collection.objects.link(cam)
    target = Vector((0, 0, 1.22))
    cam.location = target + Vector((5.6, 6.8, 4.0))
    cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.camera = cam
    scene.render.engine = "BLENDER_WORKBENCH"
    scene.render.film_transparent = True
    sh = scene.display.shading
    sh.light = "STUDIO"
    sh.color_type = "MATERIAL"
    sh.show_cavity = True
    sh.show_shadows = True
    sh.show_specular_highlight = True
    scene.render.resolution_x = scene.render.resolution_y = 200
    scene.render.filepath = os.path.join(OUT, f"{STEM}_200.png")
    bpy.ops.render.render(write_still=True)


render_icon()

layout = {
    "half": HALF, "bottom": 0.0, "pivot": PIVOT, "azimuth": BEARING_TOP, "muzzle": round(MUZZLE, 4), "top": round(top, 3),
    "orb": [0.0, 0.0, 0.0], "orb_axis": [0, 0, 1], "orb_scale": ORB_SCALE,
    "light": [0, 0, LIGHT_Z], "intact_group": INTACT, "pieces": PIECES, "critical": CRITICAL, "cells": cells,
    "min_elevation": min_elevation, "max_elevation": max_elevation, "collider_points": collider_points,
    "terminal": list(gwturret.terminal_middle()),  # (sunk into the pedestal)
    "terminal_size": list(gwforge.TERMINAL_SIZE[:2]),
    "conveyor": [0, 0, 0.015], "port_piece": "Fracture_01", "terminal_piece": "Fracture_02",
    "parts": parts_by_kind, "materials": materials, "triangles": triangles, "plans": plans,
}
with open(LAYOUT, "w") as f:
    json.dump(layout, f, indent=1)
print("forged tractor turret (its head the gyroscope's orb in a gimbal ring): %d components, top %.2f m, %d cells, %d collider points, tips %d to %d degrees, triangles %s, plans %s -> %s"
      % (len(cs), top, cells, collider_points, min_elevation, max_elevation, triangles, plans, OUT))
