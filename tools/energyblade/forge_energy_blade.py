# Forges the Energy Blades' blocks (sdkmod/GridRobotics/Assets/EnergyBlade, EnergyBladeSmall). The blade itself is a
# particle effect the plugin draws (make_energy_blade.py writes it); this is the block it comes out of: Future Tech's
# fixed-gun stand with an emitter on its front in place of a barrel.
# - large (5 m, 1.5 x 1.5 x 5 m): the 5 m fixed guns' stand, the game's small ship welder's body, its port pockets capped
#   (the block takes no items), the emitter ahead of it.
# - --small (0.5 x 0.5 x 1.5 m): the small fixed guns' 0.5 m body (the game's Gatling Cannon's, its port pockets capped)
#   with the emitter at a third of the large one's size.
# tools/futuretech holds Future Tech's own forge modules (ftwelder, ftturret, ftforge, ftdecal), copied unchanged.
#
#   blender --background --factory-startup --python tools/energyblade/forge_energy_blade.py -- sdkmod/GridRobotics/Assets/EnergyBlade
#   blender --background --factory-startup --python tools/energyblade/forge_energy_blade.py -- sdkmod/GridRobotics/Assets/EnergyBladeSmall --small
#
# Writes:
#   <Stem>*.fbx                          the block's model -> <Stem>_collision.gltf (stand or body, emitter; mount faces)
#   <Stem>_Fractured*.fbx, _Deformed*.fbx   in 3 pieces: Fracture_01 stand or body, 02 emitter barrel, 03 emitter head
#   <Stem>_200.png                       the build icon
#   tools/energyblade/layout.json (layout_small.json)   what make_energy_blade.py needs
# Coordinates: Blender Z up, +Y the block's front, metres; block space is (x, z, -y) + 0.125.
import bpy, bmesh, sys, os, json, math, struct, base64
from mathutils import Vector, Matrix, noise

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
SMALL = "--small" in argv
argv = [a for a in argv if a != "--small"]
OUT = os.path.abspath(argv[0] if argv else ".")
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(os.path.dirname(HERE), "futuretech"))
sys.path.insert(0, os.path.dirname(HERE))
import ftwelder  # noqa: E402  (the 5 m stand: the game's welder's body)
import ftturret  # noqa: E402  (shapes, decals)
import ftdecal  # noqa: E402  (the game's own decals)
from rmtools import find_sdk  # noqa: E402

LAYOUT = os.path.join(HERE, "layout_small.json" if SMALL else "layout.json")
os.makedirs(OUT, exist_ok=True)
STEM = "EnergyBladeSmall" if SMALL else "EnergyBlade"
SDK = os.environ.get("SE2_MODSDK") or str(find_sdk() or "")
if not SDK or not os.path.isdir(os.path.join(SDK, "GameData")):
    raise SystemExit("forge: the Mod SDK wasn't found (the stand is read from it): set SE2_MODSDK")

# ---- the emitter, in its own units (the large one's metres: its foot at y 0, the stand's front)
COLLAR_END = 0.25            # the collar's front
BARREL_R = 0.40              # the emitter barrel
HEAD_AT = 1.95               # where the emitter head starts
MOUTH = 2.44                 # the lens: where the blade starts
SPLIT = 1.6                  # the barrel's two pieces meet here
# ---- the block
if SMALL:
    HALF = 0.25              # the body: a 0.5 m cube, its middle at the origin (the game's Gatling Cannon's)
    EDGE = 0.02              # its edges chamfered
    POCKET = 0.2185          # its ports' pockets' floors (the game's ports reach 0.219 in from its faces)
    K = 1.0 / 3.0            # the emitter's scale
    FOOT = HALF              # the emitter's foot (y)
    BACK, FRONT = -HALF, 1.25   # the block's cells along it
else:
    TUBE = 0.75              # the stand: as wide as the game's large conveyor tube (the 5 m guns')
    K = 1.0
    FOOT = 0.0               # the stand's front face, the emitter's foot
    BACK, FRONT = -2.5, 2.5
EMITTER_XF = Matrix.Translation((0, FOOT, 0)) @ Matrix.Scale(K, 4)
MOUTH_B = FOOT + K * MOUTH   # (block metres)

P, D, CH, BM, GLOW = "PaintedMetalColorable", "PaintedMetalDarker", "Chrome", "BrushedMetal", "EmissiveWhite"
UV_SCALE = {P: 0.4, D: 0.4, CH: 0.8, BM: 0.6}
INTACT = "Fracture_04"
PIECES = ["Fracture_01", "Fracture_02", "Fracture_03"]
CRITICAL = ["Fracture_01", "Fracture_03"]
LEVELS = [48, 24, 12, 6]     # round segments by level
FAR = len(LEVELS)
ROWS = [(0.25, [4000, 700, 32]), (0.5, [12000, 2000, 400, 32]), (2.5, [24000, 7000, 3000, 400, 32]), (5.0, [40000, 14000, 6000, 800, 32])]
STEPS = [(6 * s * s, v) for s, v in ROWS]
BROKEN = 1.83425
COLOURS = {P: (0.72, 0.74, 0.77, 1), D: (0.22, 0.23, 0.25, 1), CH: (0.9, 0.9, 0.92, 1), BM: (0.55, 0.56, 0.58, 1),
           GLOW: (0.45, 0.75, 1.0, 1), "PaintedMetalYellow": (0.85, 0.65, 0.1, 1)}


def mat(name):
    m = bpy.data.materials.get(name)
    if m is None:
        m = bpy.data.materials.new(name)
        m.diffuse_color = COLOURS.get(name, (0.45, 0.46, 0.48, 1))
    return m


# ------------------------------------------------------------------------------------------------------------ shapes
def ngon(n, r, phase=0.0):
    return [(r * math.cos(phase + 2 * math.pi * k / n), r * math.sin(phase + 2 * math.pi * k / n)) for k in range(n)]


def chamfered_square(h, c):
    return [(-h + c, -h), (h - c, -h), (h, -h + c), (h, h - c), (h - c, h), (-h + c, h), (-h, h - c), (-h, -h + c)]


def prism_y(poly, y0, y1, smooth=False):
    """A prism along y over a convex section [(x, z)...], closed."""
    def b(bm, segs):
        r0 = [bm.verts.new((x, y0, z)) for x, z in poly]
        r1 = [bm.verts.new((x, y1, z)) for x, z in poly]
        n = len(poly)
        sides = [bm.faces.new((r0[k], r0[(k + 1) % n], r1[(k + 1) % n], r1[k])) for k in range(n)]
        bm.faces.new(r0)
        bm.faces.new(r1)
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
        return sides if smooth else []
    return b


def prism_z(poly, z0, z1):
    """A prism up z over a convex section [(x, y)...], closed."""
    def b(bm, segs):
        r0 = [bm.verts.new((x, y, z0)) for x, y in poly]
        r1 = [bm.verts.new((x, y, z1)) for x, y in poly]
        n = len(poly)
        for k in range(n):
            bm.faces.new((r0[k], r0[(k + 1) % n], r1[(k + 1) % n], r1[k]))
        bm.faces.new(r0)
        bm.faces.new(r1)
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
        return []
    return b


def round_y(r, y0, y1, k=1.0, phase=0.0):
    """A closed cylinder along y (k: its share of the level's segments)."""
    def b(bm, segs):
        n = max(6, int(segs * k))
        return prism_y(ngon(n, r, phase), y0, y1, smooth=n > 6)(bm, segs)
    return b


def frustum_y(r0, r1, y0, y1, k=1.0):
    def b(bm, segs):
        n = max(6, int(segs * k))
        a = [bm.verts.new((x, y0, z)) for x, z in ngon(n, r0)]
        c = [bm.verts.new((x, y1, z)) for x, z in ngon(n, r1)]
        sides = [bm.faces.new((a[i], a[(i + 1) % n], c[(i + 1) % n], c[i])) for i in range(n)]
        bm.faces.new(a)
        bm.faces.new(c)
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
        return sides if n > 6 else []
    return b


def ring_y(r_out, r_in, y0, y1, k=1.0):
    """A thick ring (a short tube) along y."""
    def b(bm, segs):
        n = max(6, int(segs * k))
        o0 = [bm.verts.new((x, y0, z)) for x, z in ngon(n, r_out)]
        o1 = [bm.verts.new((x, y1, z)) for x, z in ngon(n, r_out)]
        i0 = [bm.verts.new((x, y0, z)) for x, z in ngon(n, r_in)]
        i1 = [bm.verts.new((x, y1, z)) for x, z in ngon(n, r_in)]
        smooth = []
        for a in range(n):
            j = (a + 1) % n
            smooth.append(bm.faces.new((o0[a], o0[j], o1[j], o1[a])))
            smooth.append(bm.faces.new((i0[a], i1[a], i1[j], i0[j])))
            bm.faces.new((o0[a], i0[a], i0[j], o0[j]))
            bm.faces.new((o1[a], o1[j], i1[j], i1[a]))
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
        return smooth if n > 6 else []
    return b


def disc_y(r, y, k=1.0, facing=1):
    """A flat disc facing +y (or -y)."""
    def b(bm, segs):
        n = max(6, int(segs * k))
        f = bm.faces.new([bm.verts.new((x, y, z)) for x, z in ngon(n, r)])
        f.normal_update()
        if f.normal.y * facing < 0:
            f.normal_flip()
        return []
    return b


def box(lo, hi):
    def b(bm, segs):
        geom = bmesh.ops.create_cube(bm, size=1.0)
        vs = geom["verts"]
        bmesh.ops.scale(bm, vec=Vector([h - l for l, h in zip(lo, hi)]), verts=vs)
        bmesh.ops.translate(bm, vec=Vector([(l + h) / 2 for l, h in zip(lo, hi)]), verts=vs)
        return []
    return b


def bevelled_box(lo, hi, bevel):
    """A box from lo to hi, its edges chamfered (Future Tech's small guns' body)."""
    def b(bm, segs):
        geom = bmesh.ops.create_cube(bm, size=1.0)
        vs = geom["verts"]
        bmesh.ops.scale(bm, vec=Vector(hi) - Vector(lo), verts=vs)
        bmesh.ops.translate(bm, vec=(Vector(hi) + Vector(lo)) / 2, verts=vs)
        bmesh.ops.bevel(bm, geom=[e for e in bm.edges if e.verts[0] in vs], offset=bevel, segments=1, affect="EDGES",
                        profile=0.5, clamp_overlap=True)
        return []
    return b


def beam(p0, p1, w, h, up=(0, 0, 1)):
    """A box from p0 to p1, w wide and h high."""
    def b(bm, segs):
        a, c = Vector(p0), Vector(p1)
        ax = (c - a).normalized()
        u = Vector(up)
        u = (u - ax * u.dot(ax)).normalized()
        s = ax.cross(u).normalized()
        vs = []
        for t in (a, c):
            for i, j in ((-1, -1), (1, -1), (1, 1), (-1, 1)):
                vs.append(bm.verts.new(t + s * (i * w / 2) + u * (j * h / 2)))
        bm.faces.new(vs[:4])
        bm.faces.new(vs[4:])
        for k in range(4):
            m = (k + 1) % 4
            bm.faces.new([vs[k], vs[m], vs[4 + m], vs[4 + k]])
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
        return []
    return b


def carved(base, cutters):
    """base's shape with the cutters' shapes cut out of it (Blender's exact boolean; Future Tech's small body's pockets)."""
    def b(bm, segs):
        whole = bmesh.new()
        base(whole, segs)
        me = bpy.data.meshes.new("carve")
        whole.to_mesh(me)
        whole.free()
        before = len(me.polygons)
        target = bpy.data.objects.new("carve", me)
        scene = bpy.context.scene
        scene.collection.objects.link(target)
        coll = bpy.data.collections.new("carvers")
        scene.collection.children.link(coll)
        tools = []
        for i, cut in enumerate(cutters):
            t = bmesh.new()
            cut(t, segs)
            bmesh.ops.recalc_face_normals(t, faces=t.faces[:])
            cm = bpy.data.meshes.new(f"carver{i}")
            t.to_mesh(cm)
            t.free()
            o = bpy.data.objects.new(f"carver{i}", cm)
            coll.objects.link(o)
            tools.append(o)
        mod = target.modifiers.new("carve", "BOOLEAN")
        mod.operation = "DIFFERENCE"
        mod.operand_type = "COLLECTION"
        mod.collection = coll
        mod.solver = "EXACT"
        ev = target.evaluated_get(bpy.context.evaluated_depsgraph_get())
        em = ev.to_mesh()
        n = len(em.polygons)
        bm.from_mesh(em)
        ev.to_mesh_clear()
        for o in tools:
            m = o.data
            bpy.data.objects.remove(o)
            bpy.data.meshes.remove(m)
        bpy.data.collections.remove(coll)
        bpy.data.objects.remove(target)
        bpy.data.meshes.remove(me)
        if n <= before:
            raise SystemExit(f"forge: a cut didn't take ({before} faces before, {n} after)")
        return []
    return b


def joined(builds):
    def b(bm, segs):
        out = []
        for f in builds:
            out += f(bm, segs) or []
        return out
    return b


def mesh_data(levels):
    """A mesh given as data (the game's) at each of our levels (None: not there)."""
    def b(bm, segs):
        i = LEVELS.index(segs) if segs in LEVELS else FAR
        d = levels[i] if i < len(levels) else None
        if not d:
            return []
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


# ------------------------------------------------------------------------------------------------------------ the block
class C:
    def __init__(self, name, build, material, piece, keep=9, first=0, glow=False, xf=None, nodent=False):
        self.name, self.build, self.material, self.piece, self.keep, self.first, self.glow = name, build, material, piece, keep, first, glow
        self.xf, self.nodent = xf, nodent


def piece_at(y):
    return "Fracture_01" if y < COLLAR_END else "Fracture_02" if y < SPLIT else "Fracture_03"


def emitter_parts():
    """The emitter, in its own units (made the large one's size, set on the stand by EMITTER_XF): a collar, a barrel with
    chrome rings and glowing bands, four focusing prongs, a chrome head with the glowing lens the blade leaves from."""
    cs = []
    cs.append(C("Collar", prism_y(chamfered_square(0.56, 0.16), -0.01, COLLAR_END), D, "Fracture_01", 3))
    cs.append(C("CollarGlow", ring_y(0.47, 0.40, COLLAR_END - 0.005, COLLAR_END + 0.03), GLOW, "Fracture_01", 2, glow=True))
    cs.append(C("Coupling", ring_y(BARREL_R + 0.07, BARREL_R - 0.01, COLLAR_END + 0.02, COLLAR_END + 0.14), D, "Fracture_02", 2))
    cs.append(C("BarrelBack", round_y(BARREL_R, COLLAR_END - 0.01, SPLIT), P, "Fracture_02", 3))
    cs.append(C("BarrelFront", round_y(BARREL_R, SPLIT, HEAD_AT + 0.01), P, "Fracture_03", 3))
    for k, y in enumerate((0.5, 1.0, 1.5)):
        cs.append(C(f"Ring{k}", ring_y(BARREL_R + 0.05, BARREL_R - 0.01, y - 0.04, y + 0.04), CH, piece_at(y), 2))
    for k, y in enumerate((0.75, 1.25)):
        cs.append(C(f"Band{k}", ring_y(BARREL_R + 0.012, BARREL_R - 0.01, y - 0.07, y + 0.07), GLOW, piece_at(y), 2, glow=True))
    for k in range(4):
        a = math.pi / 4 + k * math.pi / 2
        d = Vector((math.cos(a), 0, math.sin(a)))
        p0 = Vector((0, 1.05, 0)) + d * (BARREL_R + 0.03)
        p1 = Vector((0, MOUTH - 0.02, 0)) + d * 0.47
        cs.append(C(f"Prong{k}", beam(tuple(p0), tuple(p1), 0.09, 0.07, up=tuple(d)), D, "Fracture_03", 3))
        cs.append(C(f"ProngTip{k}", beam(tuple(p1 - (p1 - p0).normalized() * 0.18), tuple(p1 + (p1 - p0).normalized() * 0.01), 0.1, 0.08, up=tuple(d)),
                    CH, "Fracture_03", 2))
    cs.append(C("HeadRing", ring_y(0.52, 0.30, HEAD_AT, HEAD_AT + 0.16), CH, "Fracture_03", 3))
    cs.append(C("Mouth", frustum_y(0.48, 0.34, HEAD_AT + 0.16, MOUTH), BM, "Fracture_03", 3))
    cs.append(C("MouthLip", ring_y(0.36, 0.30, MOUTH - 0.015, MOUTH + 0.012), CH, "Fracture_03", 2))
    cs.append(C("Lens", disc_y(0.31, MOUTH + 0.004), GLOW, "Fracture_03", 3, glow=True))
    cs.append(C("LensCore", disc_y(0.12, MOUTH + 0.008), CH, "Fracture_03", 1))
    for c in cs:
        c.xf = EMITTER_XF
    return cs


def stand_parts():
    """The 5 m guns' stand (Future Tech's body_parts_large): the game's welder's body along the back 2.5 m (its panels,
    latches and decals; no lights), its front closed by a painted cap; its side ports' pockets and its back's port opening
    capped plain (the block takes no items); far off its plainest copy."""
    cs = []
    for material, levels in sorted(WELDER.items()):
        cs.append(C(f"Stand{material}", mesh_data(levels), material, "Fracture_01", 3 if material in WELDER_FAR else 2, nodent=True))
    cs.append(C("StandFront", prism_y(ftwelder.front_outline(), FOOT - 0.06, FOOT - 0.004), P, "Fracture_01", 3))
    for side, (y0, y1), (z0, z1), floor in POCKETS:   # (a cover a few millimetres in from the pocket's mouth)
        x0, x1 = sorted((side * (floor - 0.002), side * (TUBE - 0.012)))
        cs.append(C(f"PortCover{'R' if side > 0 else 'L'}", box((x0, y0 + 0.004, z0 + 0.004), (x1, y1 - 0.004, z1 - 0.004)), D, "Fracture_01", 2))
    cs.append(C("BackCap", prism_y(BACK_OUTLINE, BACK + 0.006, BACK + 0.06), D, "Fracture_01", 2))
    if not WELDER_FAR:
        cs.append(C("StandLow", box((-TUBE + 0.005, BACK, -TUBE + 0.005), (TUBE - 0.005, FOOT, TUBE - 0.005)), P, "Fracture_01", 3, first=3))
    return cs


def body_parts():
    """Future Tech's small fixed guns' body (its body_parts): a 0.5 m cube, its edges chamfered, a pocket in its back and
    underside where the Gatling Cannon's ports are (capped plain here: the block takes no items), a recessed panel in each
    side, the game's decals."""
    cs = []
    out = HALF + 0.01
    back = prism_y([(x, z) for x, z in ftturret.grown(OUTLINES["back"], 0.0008)], -out, -POCKET)
    bottom = prism_z([(x, y) for x, y in ftturret.grown(OUTLINES["bottom"], 0.0008)], -out, -POCKET)
    sides = [ftturret.box((s * HALF, 0.0, 0.0), (0.006, 0.34, 0.30)) for s in (-1, 1)]
    shell = bevelled_box((-HALF, -HALF, -HALF), (HALF, HALF, HALF), EDGE)
    cs.append(C("Body", carved(shell, [back, bottom] + sides), P, "Fracture_01", 1))
    cs.append(C("BodyPlain", bevelled_box((-HALF, -HALF + 0.001, -HALF + 0.001), (HALF, HALF, HALF), EDGE), P, "Fracture_01", 3, first=2))
    # the pockets' painted covers, a few millimetres in from their mouths
    cs.append(C("BackCover", prism_y([(x, z) for x, z in ftturret.grown(OUTLINES["back"], -0.004)], -POCKET - 0.001, -HALF + 0.006), P, "Fracture_01", 1))
    cs.append(C("BottomCover", prism_z([(x, y) for x, y in ftturret.grown(OUTLINES["bottom"], -0.004)], -POCKET - 0.001, -HALF + 0.006), P, "Fracture_01", 1))
    here = []
    for s in (-1, 1):
        x = s * (HALF - 0.003)
        ftturret._decal(DECALS, here, f"DecalPlate{s}", "label_plate", (x, -0.10, 0.07), (s, 0, 0), None, "base", "Fracture_01")
        ftturret._decal(DECALS, here, f"DecalVents{s}", "vent_dots", (x, 0.08, 0.07), (s, 0, 0), None, "base", "Fracture_01")
        ftturret._decal(DECALS, here, f"DecalHazard{s}", "label_hv_hazard", (x, 0.0, -0.08), (s, 0, 0), None, "base", "Fracture_01")
    ftturret._decal(DECALS, here, "DecalChevrons", "chevrons", (0.12, 0.16, HALF), (0, 0, 1), (0, 1, 0), "base", "Fracture_01")
    ftturret._decal(DECALS, here, "DecalSerial", "label_serial", (-0.125, 0.02, HALF), (0, 0, 1), (0, 1, 0), "base", "Fracture_01")
    ftturret._decal(DECALS, here, "DecalStripes", "hazard_stripes", (0.0, -0.205, HALF), (0, 0, 1), (1, 0, 0), "base", "Fracture_01", 0.85)
    for i, (x, z) in enumerate(((0.21, 0.21), (-0.21, 0.21), (0.21, -0.21), (-0.21, -0.21))):
        ftturret._decal(DECALS, here, f"DecalBackScrew{i}", "screw", (x, -HALF, z), (0, -1, 0), (-1, 0, 0), "base", "Fracture_01", 0.3)
        ftturret._decal(DECALS, here, f"DecalFrontScrew{i}", "screw", (x, HALF, z), (0, 1, 0), (1, 0, 0), "base", "Fracture_01", 0.3)
    for name, build, material, part, piece, keep, props, first in here:
        cs.append(C(name, build, material, piece, keep, first, nodent=True))
    return cs


def far_parts():
    """The farthest level, one material: the stand or body and the emitter as two boxes."""
    w = 0.84 * K
    if SMALL:
        stand = C("FarBody", box((-HALF, -HALF, -HALF), (HALF, HALF, HALF)), P, "Fracture_01")
    else:
        stand = C("FarStand", box((-TUBE, BACK, -TUBE), (TUBE, FOOT, TUBE)), P, "Fracture_01")
    return [stand, C("FarEmitter", box((-w / 2, FOOT, -w / 2), (w / 2, MOUTH_B, w / 2)), P, "Fracture_03")]


# ------------------------------------------------------------------------------------------------- the game's parts
def port_outlines():
    """The Gatling Cannon's two small ports' outlines (their yellow frames' convex hulls across their faces), for the small
    body's pockets (Future Tech's load_ports)."""
    path = os.path.join(SDK, "GameData", "Vanilla", "Assets", "Blocks", "GatlingCannon", "GatlingCannon", "200", "Models", "NonFractured", "GatlingCannon.fbx")
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=path)
    bpy.context.view_layer.update()
    pts = {"back": [], "bottom": []}
    for o in bpy.data.objects:
        if o.type != "MESH":
            continue
        names = [s.material.name.split(".")[0] if s.material else "" for s in o.material_slots]
        if "PaintedMetalYellow" not in names:
            continue
        m = o.matrix_world
        slot = names.index("PaintedMetalYellow")
        world = [m @ v.co for v in o.data.vertices]
        used = sorted({v for p in o.data.polygons if p.material_index == slot for v in p.vertices})
        ps = [world[v] for v in used]
        face = "back" if max(p.y for p in ps) < -0.2 else "bottom" if max(p.z for p in ps) < -0.2 else None
        if face is None:
            raise SystemExit(f"forge: a port frame of the game's Gatling Cannon isn't on its back or underside ({o.name})")
        pts[face] += [(p.x, p.z) if face == "back" else (p.x, p.y) for p in ps]
    out = {f: ftturret.convex_hull_2d(p) for f, p in pts.items()}
    for face, poly in out.items():
        if not poly or max(max(abs(x), abs(y)) for x, y in poly) > 0.205:
            raise SystemExit(f"forge: the game's {face} port isn't the size it was ({poly})")
    return out


def back_outline():
    """The welder's back seen from behind: the opening its port leaves (the hull of its back band's points), to cap."""
    return ftturret.grown(ftturret.convex_hull_2d([(x, z) for x, z in ((-0.55, -0.55), (0.55, -0.55), (0.55, 0.55), (-0.55, 0.55))]), 0.0)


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


def glow_uv(bm):
    """Glowing parts sample the middle of the emissive texture."""
    uv = bm.loops.layers.uv.verify()
    for f in bm.faces:
        for l in f.loops:
            l[uv].uv = (0.5, 0.5)


def tag(o, group):
    o["Group"] = group
    o["ColliderMeshGroups"] = group
    o["ConstructionMeshPreset"] = "Default"
    o["ConstructionMeshType"] = "Default"
    o["ConstructionMeshVisibility"] = "AlwaysVisible"


def realise(c, level, group, dent=0.0, props=True):
    me = bpy.data.meshes.new(c.name)
    bm = bmesh.new()
    segs = LEVELS[min(level, len(LEVELS) - 1)] if level < FAR else 6
    smooth = c.build(bm, segs) or []
    if c.xf is not None:
        bmesh.ops.transform(bm, matrix=c.xf, verts=bm.verts[:])
    if not getattr(c.build, "own_uv", False):
        for f in bm.faces:
            f.smooth = False
    for f in smooth:
        if f.is_valid:
            f.smooth = True
    if dent > 0 and not c.glow and not c.nodent:
        bm.normal_update()
        for vtx in bm.verts:
            d = noise.noise(vtx.co * 2.5 / K + Vector((3.1, 7.7, 1.3)))
            if d > 0.2:
                vtx.co -= vtx.normal * dent * K * (d - 0.2)
    bm.normal_update()
    if not getattr(c.build, "own_uv", False):
        if c.glow:
            glow_uv(bm)
        else:
            box_uv(bm, UV_SCALE.get(c.material, 0.4) / max(K, 0.5))
    bm.to_mesh(me)
    bm.free()
    if not me.polygons:
        bpy.data.meshes.remove(me)
        return None
    o = bpy.data.objects.new(c.name, me)
    bpy.context.scene.collection.objects.link(o)
    o.data.materials.append(mat(c.material))
    if props:
        tag(o, group)
    return o


def clear():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def export_fbx(path):
    bpy.ops.export_scene.fbx(filepath=path, use_selection=False, object_types={"MESH"}, mesh_smooth_type="FACE",
                             use_tspace=True, path_mode="STRIP", use_triangles=True, bake_anim=False, use_custom_props=True,
                             global_scale=0.01)   # Blender writes FBX in centimetres; the SDK reads the raw numbers as metres


# ---- the game's parts (each read into a fresh scene: before anything is built)
if SMALL:
    OUTLINES = port_outlines()
    DECALS = ftdecal.load(SDK)
    WELDER, WELDER_FAR, POCKETS = {}, [], []
else:
    WELDER = ftwelder.load(SDK, FAR + 1)
    WELDER_FAR = ftwelder.far_level(WELDER, 3)   # (its plainer copy at level 3: no box there)
    POCKETS = ftwelder.side_port_pockets(SDK)
    BACK_OUTLINE = back_outline()
CS = (body_parts() if SMALL else stand_parts()) + emitter_parts()


def build_level(kind, level):
    """kind: base (the whole), fractured, deformed (in its pieces)."""
    clear()
    pieces = kind != "base"
    dent = 0.01 if kind == "deformed" else 0.0
    cs = far_parts() if level == FAR else [c for c in CS if c.first <= level <= c.keep]
    return [o for o in (realise(c, level, c.piece if pieces else INTACT, dent=dent) for c in cs) if o]


def triangles_of(objs):
    return sum(len(p.vertices) - 2 for o in objs for p in o.data.polygons)


def bounds_of(objs):
    pts = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
    return Vector([min(p[i] for p in pts) for i in range(3)]), Vector([max(p[i] for p in pts) for i in range(3)])


def sdk_plan(lo, hi, lod0, broken):
    """The Mod SDK's LOD count and triangle limits for a model (ModelLimitsChecker)."""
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


def box_shape(name, lo, hi):
    return name, [(x, y, z) for x in (lo[0], hi[0]) for y in (lo[1], hi[1]) for z in (lo[2], hi[2])], BOX_TRIS


def quad_shape(name, pts):
    """A mount face (four corners in order), facing out from the block's middle."""
    n = (Vector(pts[1]) - Vector(pts[0])).cross(Vector(pts[2]) - Vector(pts[0]))
    mid = sum((Vector(p) for p in pts), Vector()) / 4
    return name, pts, [0, 1, 2, 0, 2, 3] if n.dot(mid) > 0 else [0, 2, 1, 0, 3, 2]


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
        "asset": {"generator": "Grid Robotics forge_energy_blade.py", "version": "2.0"},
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
parts_by_kind, materials, triangles, sizes, plans, unlocked, piece_boxes = {}, {}, {}, {}, {}, [], {}
for kind, base_name in names.items():
    broken = kind != "base"
    counts = [triangles_of(build_level(kind, level)) for level in range(FAR + 1)]
    lo, hi = bounds_of(build_level(kind, 0))
    lods, limits = sdk_plan(lo, hi, counts[0], broken)
    edge = max(hi - lo)
    chosen = []
    for i, limit in enumerate(limits):
        start = chosen[-1] + 1 if chosen else 0
        last = i == lods - 1
        level = FAR if last and counts[FAR] <= limit else next((l for l in range(start, FAR) if counts[l] <= limit), None)
        if level is None:
            break
        chosen.append(level)
    if len(chosen) < lods:   # (a level over the SDK's limit: all our own levels, the box last, the limits unlocked in the
        #   model's meta, as Future Tech's 5 m guns' are)
        chosen = list(range(FAR + 1))
        unlocked.append(kind)
    if kind == "base":  # (no outline box far off: its coarsest real level last, as Future Tech's fixed guns end)
        chosen, boxless = ftturret.no_box(chosen, counts, FAR)
        if boxless and kind not in unlocked:
            unlocked.append(kind)
    plans[kind] = {"limits": limits, "levels": chosen, "counts": counts}
    for f in os.listdir(OUT):
        if f.startswith(base_name + "_LOD") and f.endswith((".fbx", ".fbx.meta")):
            os.remove(os.path.join(OUT, f))
    sizes[kind] = [round(v, 4) for v in hi - lo]
    for lod, level in enumerate(chosen):
        objs = build_level(kind, level)
        used = sorted({s.material.name for o in objs for s in o.material_slots})
        cap = material_cap(edge, lod, len(chosen), broken)
        if len(used) > cap and kind not in unlocked:
            unlocked.append(kind)
        if not used or triangles_of(objs) == 0:
            raise SystemExit(f"forge: the {kind} model's LOD{lod} is empty")
        materials.setdefault(kind, {})[str(lod)] = used
        triangles.setdefault(kind, []).append(triangles_of(objs))
        if lod == 0:
            parts_by_kind[kind] = sorted({f"{o['Group']}-{s.material.name}" for o in objs for s in o.material_slots})
            if kind == "fractured":
                for p in PIECES:
                    po = [o for o in objs if o.get("Group") == p]
                    if not po:
                        raise SystemExit(f"forge: piece {p} has nothing in it")
                    piece_boxes[p] = tuple(tuple(round(v, 4) for v in b) for b in bounds_of(po))
        export_fbx(os.path.join(OUT, base_name + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"))
    print(f"forge: {kind}: levels {counts} -> LODs {triangles[kind]} (the SDK's {limits}{', unlocked' if kind in unlocked else ''}), "
          f"materials {[len(v) for v in materials[kind].values()]}")

# collision: the stand or body and the emitter (as before for the large one: its cells unchanged); mount faces on the back
# and the stand's or body's sides
I = 0.02
if SMALL:
    ew = round(0.52 * K, 3)
    collision_end = round(MOUTH_B - 0.005, 3)   # (to the lens: the block's cells to y 1.25)
    parts_c = [box_shape("Body", (-HALF, -HALF, -HALF), (HALF, HALF, HALF)), box_shape("Emitter", (-ew, HALF, -ew), (ew, collision_end, ew))]
    h = HALF - I
    mounts = [quad_shape(f"Mountpoints_{name}", q) for name, q in (
        ("Back", [(-h, -HALF, -h), (h, -HALF, -h), (h, -HALF, h), (-h, -HALF, h)]),
        ("Bottom", [(-h, -h, -HALF), (h, -h, -HALF), (h, h, -HALF), (-h, h, -HALF)]),
        ("Top", [(-h, -h, HALF), (h, -h, HALF), (h, h, HALF), (-h, h, HALF)]),
        ("Right", [(HALF, -h, -h), (HALF, h, -h), (HALF, h, h), (HALF, -h, h)]),
        ("Left", [(-HALF, -h, -h), (-HALF, h, -h), (-HALF, h, h), (-HALF, -h, h)]))]
else:
    H = TUBE
    parts_c = [box_shape("Housing", (-H, BACK, -H), (H, COLLAR_END, H)), box_shape("Emitter", (-0.5, COLLAR_END, -0.5), (0.5, FRONT, 0.5))]
    mounts = [quad_shape("Mountpoints_Back", [(-H + I, BACK, -H + I), (H - I, BACK, -H + I), (H - I, BACK, H - I), (-H + I, BACK, H - I)])]
    y0, y1 = BACK + I, FOOT - I
    for name, pts in (("Right", [(H, y0, -H + I), (H, y1, -H + I), (H, y1, H - I), (H, y0, H - I)]),
                      ("Left", [(-H, y0, -H + I), (-H, y1, -H + I), (-H, y1, H - I), (-H, y0, H - I)]),
                      ("Top", [(-H + I, y0, H), (H - I, y0, H), (H - I, y1, H), (-H + I, y1, H)]),
                      ("Bottom", [(-H + I, y0, -H), (H - I, y0, -H), (H - I, y1, -H), (-H + I, y1, -H)])):
        mounts.append(quad_shape(f"Mountpoints_{name}", pts))
write_gltf(os.path.join(OUT, f"{STEM}_collision.gltf"), parts_c + mounts)
for kind in ("fractured", "deformed"):
    write_gltf(os.path.join(OUT, f"{names[kind]}_collision.gltf"), [box_shape(p, *piece_boxes[p]) for p in PIECES])

# the block's cells (every 0.25 m cell its collision reaches into): one island, from BACK to FRONT
GRID = 0.25
cells = set()
for _, pts, _ in parts_c:
    lo = [min(p[i] for p in pts) for i in range(3)]
    hi = [max(p[i] for p in pts) for i in range(3)]
    for ix in range(int(math.floor(lo[0] / GRID + 1e-6)), int(math.ceil(hi[0] / GRID - 1e-6))):
        for iy in range(int(math.floor(lo[1] / GRID + 1e-6)), int(math.ceil(hi[1] / GRID - 1e-6))):
            for iz in range(int(math.floor(lo[2] / GRID + 1e-6)), int(math.ceil(hi[2] / GRID - 1e-6))):
                cells.add((ix, iy, iz))
ys = sorted({c[1] for c in cells})
if ys[0] * GRID != BACK or (ys[-1] + 1) * GRID != FRONT:
    raise SystemExit(f"forge: the block's cells run {ys[0] * GRID} to {(ys[-1] + 1) * GRID} along it, not {BACK} to {FRONT}")
seen, todo = set(), [next(iter(cells))]
while todo:
    c = todo.pop()
    if c in seen:
        continue
    seen.add(c)
    for d in ((1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)):
        n = (c[0] + d[0], c[1] + d[1], c[2] + d[2])
        if n in cells and n not in seen:
            todo.append(n)
if len(seen) != len(cells):
    raise SystemExit("forge: the block's cells aren't one island")


def render_icon(path):
    clear()
    for c in CS:
        if c.first == 0 and not c.material.startswith("AtlasDecal"):
            realise(c, 0, INTACT, props=False)
    # a short stub of the blade, so the icon reads as a sword
    me = bpy.data.meshes.new("BladeStub")
    bm = bmesh.new()
    frustum_y(0.16 * K, 0.06 * K, MOUTH_B, MOUTH_B + 1.9 * K)(bm, 24)
    bm.to_mesh(me)
    bm.free()
    o = bpy.data.objects.new("BladeStub", me)
    bpy.context.scene.collection.objects.link(o)
    o.data.materials.append(mat(GLOW))
    scene = bpy.context.scene
    cam_data = bpy.data.cameras.new("Cam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = 1.9 if SMALL else 6.4
    cam = bpy.data.objects.new("Cam", cam_data)
    scene.collection.objects.link(cam)
    target = Vector((0, 0.72, 0.0)) if SMALL else Vector((0, 0.45, 0.1))
    cam.location = target + (Vector((3.6, 3.4, 2.6)) if SMALL else Vector((9.0, 6.5, 5.5)))
    cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.camera = cam
    scene.render.engine = "BLENDER_WORKBENCH"
    scene.render.film_transparent = True
    scene.view_settings.view_transform = "Standard"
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
layout = {"stem": STEM, "size": "small" if SMALL else "large", "intact_group": INTACT, "pieces": PIECES, "critical": CRITICAL,
          "parts": parts_by_kind, "materials": materials, "triangles": triangles, "sizes": sizes, "plans": plans, "unlocked": unlocked,
          "cells": len(cells), "front": FRONT, "mouth": [0.0, round(MOUTH_B + 0.01 * K, 4), 0.0], "light": [0.0, round(MOUTH_B + 0.02 * K, 4), 0.0],
          "particles": [0.0, 0.0, 0.0] if SMALL else [0.0, -1.2, 0.0], "glow": GLOW}
with open(LAYOUT, "w") as f:
    json.dump(layout, f, indent=1)
print(f"forged {STEM}: triangles {triangles}, materials {materials['base']['0']}, cells {len(cells)}, unlocked {unlocked} -> {OUT}")
