# Forges the Mecha Brain: a 0.5 m automation block (sdkmod/GridRobotics/Assets/MechaBrain). A grid mech with a working one
# acts on its own (its NPC mode); without one it is only a pilot's (Game/GridNpcBrain.cs).
#
#   blender --background --factory-startup --python tools/mechabrain/forge_mecha_brain.py -- sdkmod/GridRobotics/Assets/MechaBrain
#
# Its lower half is the game's Event Controller case (its own meshes, UVs and normals, squeezed from 1 x 0.5 x 0.5 m to the
# 0.5 m block's lower half: front screen, status lights and corner brackets kept); on it the Grid Warper's emitter: a dark
# turntable deck, a glowing ring between brushed rims, four coil posts with glowing tips, and a glass dome over a glowing
# brain (its folds darker). Its glow is the light block's (EmissiveColorable: the game's Interior Light underneath,
# make_mecha_brain.py), the case's status lights too, in the colour set on its control panel.
#
# Detail levels: the Mod SDK's limits for a 0.5 m model (TRI_LIMITS; broken and damaged models FRACTURED_LIMITS times as
# high). The case's full-detail mesh alone (11.6k triangles) nearly fills LOD0's 12k, so LOD0 takes the game's LOD1 case.
#
# Writes:
#   MechaBrain*.fbx              the block's model -> MechaBrain_collision.gltf (the whole cube, its faces mount faces)
#   MechaBrain_Fractured*.fbx, MechaBrain_Deformed*.fbx  in 2 pieces: Fracture_01 the case, Fracture_02 the emitter
#   MechaBrain_200.png           the build menu icon
#   tools/mechabrain/layout.json what make_mecha_brain.py needs
# Coordinates: Blender Z up, +Y the block's front, metres, the block's centre at the origin; block space is (x, z, -y).
import bpy, bmesh, sys, os, json, math, struct, base64
from mathutils import Vector, Matrix, noise

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
OUT = os.path.abspath(argv[0] if argv else ".")
LAYOUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "layout.json")
os.makedirs(OUT, exist_ok=True)
STEM = "MechaBrain"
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


SDK_BLOCKS = os.environ.get("SE2_SDK_BLOCKS") or os.path.join(_find_sdk(), "GameData", "Vanilla", "Assets", "Blocks")
EC = os.path.join(SDK_BLOCKS, "EventController", "100", "Models", "NonFractured")
EC_FBX = {"hi": os.path.join(EC, "EventController100_LOD1.fbx"), "mid": os.path.join(EC, "EventController100_LOD2.fbx")}

H = 0.25                  # half the block (0.5 m: 2 cells of the 0.25 m grid each way)
TOP = 0.0                 # the case's top (the case fills the block's lower half)
DECK = (0.226, 0.012)     # the turntable deck: radius, thickness
RING = (0.165, 0.014)     # the emitter ring: radius, tube radius
POST = (0.215, 0.011, 0.17)   # the coil posts: how far out (diagonal), radius, height over the deck
DOME_R = 0.122            # the glass dome over the brain
BRAIN = (0.034, 0.074, 0.062, 0.030)   # a hemisphere's half width, half length, height; its centre's distance off the middle
LIGHT_Z = TOP + DECK[1] + 0.06
INTACT = "Fracture_03"
PIECES = ["Fracture_01", "Fracture_02"]
CRITICAL = ["Fracture_01", "Fracture_02"]
PIECE_BOX = {"Fracture_01": ((-H, -H, -H), (H, H, TOP + DECK[1])), "Fracture_02": ((-0.23, -0.23, TOP + DECK[1]), (0.23, 0.23, H))}
# (round segments, what's kept: parts whose keep is at least this, the case: the game's LOD1 or LOD2 mesh, or a plain box)
LEVELS = [(32, 0, "hi"), (24, 1, "hi"), (16, 2, "mid"), (10, 3, "mid"), (6, 3, "box")]
FAR = len(LEVELS)                             # (and after them, the plain cube)
TRI_LIMITS = [12000, 2000, 400, 32]           # the Mod SDK's triangle limits for a 0.5 m model (ModelLimitsChecker)
FRACTURED_LIMITS = 1.834
P, D, M, GLOW, GLASS, TERM = "PaintedMetalColorable", "PaintedMetalDarker", "BrushedMetal", "EmissiveColorable", "WindowGlass", "Terminal"
COLOURS = {P: (0.46, 0.48, 0.50, 1), D: (0.12, 0.125, 0.13, 1), M: (0.72, 0.72, 0.74, 1), GLOW: (0.35, 0.75, 1.0, 1),
           GLASS: (0.6, 0.8, 0.9, 0.3), TERM: (0.1, 0.45, 0.9, 1), "AtlasDecal_Parts02": (0.3, 0.3, 0.32, 1),
           "AtlasDecal_Trims03": (0.55, 0.5, 0.2, 1)}
# the case's materials: the game's, its two status lights made the block's glow, its stickers left out (0.5 m blocks may
# have 8 materials: the 3rd decal atlas would make 9)
EC_MATS = {"Emissive01": GLOW, "Emissive02": GLOW, "AtlasDecal_Stickers02": None}
# squeezed into the lower half: x 1.008 m -> 0.5, z 0.502 -> 0.25, y (its front's screen and handles stand 14 mm out)
# 0.515 -> 0.5, centred
EC_SCALE = (0.25 / 0.504, 0.5 / 0.515, 0.125 / 0.251)
EC_SHIFT = (0.0, -0.0065 * 0.5 / 0.515, TOP - 0.125)


def mat(name):
    m = bpy.data.materials.get(name)
    if m is None:
        m = bpy.data.materials.new(name)
        m.diffuse_color = COLOURS.get(name, (0.5, 0.5, 0.5, 1))
    return m


def glow_uv(co, groove=0.0):
    """Where a glowing corner reads the light bulb's picture (a radial gradient, brightest at 0.5, 0.5): a little off it
    by place (no face flat in it), further out the darker (a brain's folds)."""
    return (0.5 + 0.03 * (co[0] + 0.5 * co[2]) + 0.3 * groove, 0.5 + 0.03 * (co[1] - 0.5 * co[2]))


# ------------------------------------------------------------------------------------------- the game's Event Controller
CASE = {}   # (variant, material) -> verts, faces, uvs, normals


def load_case():
    sx, sy, sz = EC_SCALE
    S = Matrix.Diagonal((sx, sy, sz, 1.0))
    T = Matrix.Translation(EC_SHIFT)
    for variant, path in EC_FBX.items():
        bpy.ops.wm.read_factory_settings(use_empty=True)
        bpy.ops.import_scene.fbx(filepath=path)
        for o in [x for x in bpy.context.scene.objects if x.type == "MESH"]:
            me, mw = o.data, T @ S @ o.matrix_world
            nm = mw.to_3x3().inverted().transposed()
            uv = me.uv_layers.active
            cn = me.corner_normals
            for f in me.polygons:
                src = o.material_slots[f.material_index].material.name.split(".")[0]
                dst = EC_MATS.get(src, src)
                if dst is None:
                    continue
                g = CASE.setdefault((variant, dst), {"verts": [], "faces": [], "uvs": [], "normals": [], "map": {}})
                idx = []
                for vi in f.vertices:
                    key = (o.name, vi)
                    if key not in g["map"]:
                        g["map"][key] = len(g["verts"])
                        g["verts"].append(tuple(mw @ me.vertices[vi].co))
                    idx.append(g["map"][key])
                g["faces"].append(tuple(idx))
                if dst == GLOW:
                    g["uvs"].append(tuple(glow_uv(g["verts"][i]) for i in idx))
                else:
                    g["uvs"].append(tuple(tuple(uv.data[li].uv) for li in f.loop_indices))
                g["normals"].append(tuple(tuple((nm @ cn[li].vector).normalized()) for li in f.loop_indices))
    for (variant, m), g in sorted(CASE.items()):
        print(f"forge: the case ({variant}) in {m}: {len(g['faces'])} faces")


def case_part(variant, material):
    g = CASE[(variant, material)]

    def build(bm, segs):
        uvl = bm.loops.layers.uv.verify()
        vs = [bm.verts.new(v) for v in g["verts"]]
        build.used = []
        for fi, (f, cuv) in enumerate(zip(g["faces"], g["uvs"])):
            try:
                nf = bm.faces.new([vs[i] for i in f])
            except ValueError:
                continue   # (a doubled face)
            build.used.append(fi)
            for l, u in zip(nf.loops, cuv):
                l[uvl].uv = u
    build.own_uv = True
    build.normals = g["normals"]
    return build


# ------------------------------------------------------------------------------------------------------------ shapes
def chamfer_box(lo, hi, c):
    """A box with its top edges cut c (a bevel round its top)."""
    def b(bm, segs):
        x0, y0, z0 = lo
        x1, y1, z1 = hi
        bot = [(x0, y0, z0), (x1, y0, z0), (x1, y1, z0), (x0, y1, z0)]
        mid = [(x0, y0, z1 - c), (x1, y0, z1 - c), (x1, y1, z1 - c), (x0, y1, z1 - c)]
        top = [(x0 + c, y0 + c, z1), (x1 - c, y0 + c, z1), (x1 - c, y1 - c, z1), (x0 + c, y1 - c, z1)]
        rings = [[bm.verts.new(p) for p in r] for r in (bot, mid, top)]
        faces = [bm.faces.new(list(reversed(rings[0]))), bm.faces.new(rings[2])]
        for a, t in zip(rings, rings[1:]):
            for i in range(4):
                j = (i + 1) % 4
                faces.append(bm.faces.new([a[i], a[j], t[j], t[i]]))
        bmesh.ops.recalc_face_normals(bm, faces=faces)
    return b


def box(lo, hi):
    def b(bm, segs):
        geom = bmesh.ops.create_cube(bm, size=1.0)
        vs = geom["verts"]
        bmesh.ops.scale(bm, vec=Vector([h - l for l, h in zip(lo, hi)]), verts=vs)
        bmesh.ops.translate(bm, vec=Vector([(l + h) / 2 for l, h in zip(lo, hi)]), verts=vs)
    return b


def cyl(center, r, depth, r2=None, k=1.0):
    def b(bm, segs):
        n = max(6, int(segs * k))
        geom = bmesh.ops.create_cone(bm, cap_ends=True, cap_tris=False, segments=n, radius1=r, radius2=r if r2 is None else r2, depth=depth)
        bmesh.ops.translate(bm, vec=Vector(center), verts=geom["verts"])
    return b


def torus(center, R, r, k=1.0):
    def b(bm, segs):
        n, m = max(8, int(segs * k)), max(4, segs // 4)
        rings = []
        for i in range(n):
            a = 2 * math.pi * i / n
            rings.append([bm.verts.new((center[0] + (R + r * math.cos(c)) * math.cos(a), center[1] + (R + r * math.cos(c)) * math.sin(a),
                                        center[2] + r * math.sin(c))) for c in (2 * math.pi * j / m for j in range(m))])
        for i in range(n):
            a, b_ = rings[i], rings[(i + 1) % n]
            for j in range(m):
                jj = (j + 1) % m
                bm.faces.new((a[j], b_[j], b_[jj], a[jj]))
    return b


def tube(center, ro, ri, depth, k=1.0):
    """A flat ring (washer): outer and inner radius, its depth along Z."""
    def b(bm, segs):
        n = max(8, int(segs * k))
        h = depth / 2
        loops = [[bm.verts.new((center[0] + r * math.cos(2 * math.pi * i / n), center[1] + r * math.sin(2 * math.pi * i / n), center[2] + z))
                  for i in range(n)] for r, z in ((ro, -h), (ro, h), (ri, -h), (ri, h))]
        ob, ot, ib, it = loops
        faces = []
        for i in range(n):
            j = (i + 1) % n
            faces += [bm.faces.new([ob[i], ob[j], ot[j], ot[i]]), bm.faces.new([ib[j], ib[i], it[i], it[j]]),
                      bm.faces.new([ot[i], ot[j], it[j], it[i]]), bm.faces.new([ob[j], ob[i], ib[i], ib[j]])]
        bmesh.ops.recalc_face_normals(bm, faces=faces)
    return b


def dome(center, r):
    def b(bm, segs):
        n, m = max(8, segs), max(3, segs // 4)
        rings = [[bm.verts.new((center[0] + r * math.cos(t) * math.cos(2 * math.pi * i / n), center[1] + r * math.cos(t) * math.sin(2 * math.pi * i / n),
                                center[2] + r * math.sin(t))) for i in range(n)] for t in (math.pi / 2 * j / m for j in range(m))]
        top = bm.verts.new((center[0], center[1], center[2] + r))
        for a, b_ in zip(rings, rings[1:]):
            for i in range(n):
                j = (i + 1) % n
                bm.faces.new([a[i], a[j], b_[j], b_[i]])
        for i in range(n):
            bm.faces.new([rings[-1][i], rings[-1][(i + 1) % n], top])
        bm.faces.new(list(reversed(rings[0])))
    return b


def bolt(center, r=0.007, h=0.005):
    def b(bm, segs):
        geom = bmesh.ops.create_cone(bm, cap_ends=True, cap_tris=False, segments=6, radius1=r, radius2=r, depth=h)
        bmesh.ops.translate(bm, vec=Vector(center) + Vector((0, 0, h / 2)), verts=geom["verts"])
    return b


def hemisphere(side, base_z, folds=True):
    """One half of the brain: a squashed ball on the deck's stem, its folds pressed in (ridged noise), its UVs reading the
    glow darker in the folds."""
    hw, hl, hh, off = BRAIN

    def b(bm, segs):
        n, m = max(6, segs), max(4, segs // 2)
        uvl = bm.loops.layers.uv.verify()
        cx = side * off
        grid, grooves = [], []
        for j in range(m + 1):
            t = -0.35 + (math.pi / 2 + 0.35) * j / m     # (from a little under its middle to its top)
            row, grow = [], []
            for i in range(n if j < m else 1):
                a = 2 * math.pi * i / n
                d = Vector((math.cos(t) * math.cos(a), math.cos(t) * math.sin(a), math.sin(t)))
                p = Vector((d.x * hw, d.y * hl, max(d.z, -0.35) * hh))
                g = 0.0
                if folds:
                    w = abs(noise.noise(Vector((p.x * 38 + side * 5.0, p.y * 30, p.z * 38))))
                    g = max(0.0, 1.0 - w * 4.0)               # (1 in a fold's bottom)
                    inner = d.x * side < -0.6                 # (its inner face: the fissure between the halves, flat)
                    if not inner:
                        p = p * (1.0 - 0.13 * g)
                pos = (cx + p.x, p.y, base_z + hh * 0.35 + p.z)
                row.append(bm.verts.new(pos))
                grow.append(g)
            grid.append(row)
            grooves.append(grow)
        for j in range(m):
            lo, hi = grid[j], grid[j + 1]
            for i in range(n):
                k = (i + 1) % n
                vs = [lo[i], lo[k], hi[0]] if j == m - 1 else [lo[i], lo[k], hi[k], hi[i]]
                gs = [grooves[j][i], grooves[j][k], grooves[j + 1][0]] if j == m - 1 else [grooves[j][i], grooves[j][k], grooves[j + 1][k], grooves[j + 1][i]]
                f = bm.faces.new(vs)
                for l, gg in zip(f.loops, gs):
                    l[uvl].uv = glow_uv(l.vert.co, gg)
        bot = grid[0]
        f = bm.faces.new(list(reversed(bot)))
        for l in f.loops:
            l[uvl].uv = glow_uv(l.vert.co, 1.0)
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    b.own_uv = True
    b.smooth = True
    return b


# ------------------------------------------------------------------------------------------------------------ the design
class C:
    def __init__(self, name, build, material, piece, keep, case=None):
        self.name, self.build, self.material, self.piece, self.keep, self.case = name, build, material, piece, keep, case


def parts():
    top = TOP + DECK[1]
    cs = []
    # the case: the game's Event Controller (its LOD1 mesh, its LOD2 further off), or a plain box past those
    for variant in ("hi", "mid"):
        for (v, m), g in sorted(CASE.items()):
            if v == variant:
                cs.append(C(f"Case_{variant}_{m}", case_part(variant, m), m, "Fracture_01", 3, case=variant))
    cs.append(C("Case_box", chamfer_box((-H, -H, -H), (H, H, TOP), 0.02), P, "Fracture_01", 3, case="box"))
    cs.append(C("Case_box_screen", box((-0.07, H - 0.004, -0.19), (0.0, H + 0.002, -0.06)), TERM, "Fracture_01", 3, case="box"))
    # the Grid Warper's emitter on top: a dark turntable deck, the ring between brushed rims, four coil posts, the dome
    cs.append(C("Deck", cyl((0, 0, TOP + DECK[1] / 2), DECK[0], DECK[1]), D, "Fracture_01", 3))
    for i, a in enumerate(range(45, 360, 90)):   # (its bolts, between the posts)
        r = DECK[0] - 0.016
        cs.append(C(f"Bolt{i}", bolt((r * math.cos(math.radians(a + 45)), r * math.sin(math.radians(a + 45)), top)), M, "Fracture_01", 0))
    rz = top + 0.016
    cs.append(C("RingRimOut", tube((0, 0, rz - 0.004), RING[0] + RING[1] + 0.011, RING[0] + RING[1] - 0.002, 0.014), M, "Fracture_02", 2))
    cs.append(C("RingRimIn", tube((0, 0, rz - 0.004), RING[0] - RING[1] + 0.002, RING[0] - RING[1] - 0.011, 0.014), M, "Fracture_02", 2))
    cs.append(C("Ring", torus((0, 0, rz), RING[0], RING[1]), GLOW, "Fracture_02", 3))
    cs.append(C("DomeSeat", tube((0, 0, top + 0.006), DOME_R + 0.012, DOME_R - 0.01, 0.012), M, "Fracture_02", 2))
    cs.append(C("Stem", cyl((0, 0, top + 0.012), 0.028, 0.024, r2=0.018, k=0.5), D, "Fracture_02", 2))
    for side in (-1, 1):
        cs.append(C(f"Brain{'L' if side < 0 else 'R'}", hemisphere(side, top + 0.012), GLOW, "Fracture_02", 3))
    cs.append(C("Dome", dome((0, 0, top + 0.004), DOME_R), GLASS, "Fracture_02", 3))
    d = POST[0] / math.sqrt(2)
    for i, (x, y) in enumerate(((d, d), (-d, d), (-d, -d), (d, -d))):
        cs.append(C(f"Post{i}", cyl((x, y, top + POST[2] / 2), POST[1], POST[2], k=0.25), M, "Fracture_02", 2))
        cs.append(C(f"PostTip{i}", cyl((x, y, top + POST[2] + 0.011), POST[1] * 1.4, 0.022, k=0.25), GLOW, "Fracture_02", 2))
        cs.append(C(f"PostFoot{i}", cyl((x, y, top + 0.008), POST[1] * 2.0, 0.016, k=0.25), D, "Fracture_02", 1))
        for j in range(3):   # (its coil: rings up the post)
            cs.append(C(f"PostCoil{i}_{j}", torus((x, y, top + 0.05 + 0.035 * j), POST[1] * 1.5, 0.004, k=0.25), M, "Fracture_02", 0))
    return cs


# ---------------------------------------------------------------------------------------------------------- the objects
def tag(o, g):
    o["Group"] = g
    o["ColliderMeshGroups"] = g
    o["ConstructionMeshPreset"] = "Default"
    o["ConstructionMeshType"] = "Default"
    o["ConstructionMeshVisibility"] = "AlwaysVisible"


def box_uv(bm, glow):
    uv = bm.loops.layers.uv.verify()
    for f in bm.faces:
        n = f.normal
        ax = max(range(3), key=lambda i: abs(n[i]))
        for l in f.loops:
            co = l.vert.co
            if glow:   # (the light bulb's glow texture: lit evenly in its middle)
                l[uv].uv = glow_uv(co)
                continue
            u, v = [(co.y, co.z), (co.x, co.z), (co.x, co.y)][ax]
            l[uv].uv = (u * 2 + 0.5, v * 2 + 0.5)


def realise(c, segs, group, dent=0.0):
    me = bpy.data.meshes.new(c.name)
    bm = bmesh.new()
    c.build(bm, segs)
    if dent > 0:
        bm.normal_update()
        for v in bm.verts:
            d = noise.noise(v.co * 12 + Vector((3.1, 7.7, 1.3)))
            if d > 0.2:
                v.co -= v.normal * dent * (d - 0.2)
    bm.normal_update()
    if not getattr(c.build, "own_uv", False):
        box_uv(bm, c.material == GLOW)
    if getattr(c.build, "smooth", False):
        for f in bm.faces:
            f.smooth = True
    bm.to_mesh(me)
    bm.free()
    if getattr(c.build, "normals", None) is not None:   # (the game's own mesh: its own normals)
        me.normals_split_custom_set([n for fi in c.build.used for n in c.build.normals[fi]])
    o = bpy.data.objects.new(c.name, me)
    bpy.context.scene.collection.objects.link(o)
    o.data.materials.append(mat(c.material))
    tag(o, group)
    return o


def clear():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def export_fbx(path):
    bpy.ops.export_scene.fbx(filepath=path, use_selection=False, object_types={"MESH"}, mesh_smooth_type="FACE",
                             use_tspace=True, path_mode="STRIP", use_triangles=True, bake_anim=False, use_custom_props=True,
                             global_scale=0.01)   # Blender writes FBX in centimetres; the SDK reads the raw numbers as metres


load_case()
CS = parts()


def build_level(kind, level):
    """kind: base (the whole, group INTACT), fractured, deformed (in its pieces)."""
    clear()
    pieces = kind != "base"
    if level == FAR:   # (the plain cube, one material)
        c = C("Far", box((-H, -H, -H), (H, H, H * 0.5)), P, "Fracture_01", 9)
        return [realise(c, 8, INTACT if not pieces else "Fracture_01")]
    segs, left_out, case = LEVELS[level]
    out = []
    for c in CS:
        if c.keep < left_out or (c.case is not None and c.case != case):
            continue
        out.append(realise(c, segs, c.piece if pieces else INTACT, dent=0.004 if kind == "deformed" else 0.0))
    return out


def triangles_of(objs):
    return sum(len(p.vertices) - 2 for o in objs for p in o.data.polygons)


def lod_plan(kind, counts):
    limits = [x * (FRACTURED_LIMITS if kind != "base" else 1.0) for x in TRI_LIMITS]
    under = [i for i, x in enumerate(limits) if x >= counts[0]]
    if not under:
        raise SystemExit(f"forge: the {kind} model has {counts[0]} triangles, over the SDK's {limits[0]:.0f}")
    limits = limits[max(under):]
    chosen = [0]
    for limit in limits[1:]:
        level = chosen[-1] + 1
        while level < len(counts) and counts[level] > limit:
            level += 1
        if level >= len(counts):
            raise SystemExit(f"forge: the {kind} model has no detail level under {limit:.0f} triangles for its LOD{len(chosen)} ({counts})")
        chosen.append(level)
    return chosen, limits


# --------------------------------------------------------------------------------------------------------- collision
BOX_TRIS = [0, 1, 2, 1, 3, 2, 4, 6, 5, 5, 6, 7, 0, 4, 1, 1, 4, 5, 2, 3, 6, 3, 7, 6, 0, 2, 4, 2, 6, 4, 1, 5, 3, 3, 5, 7]


def box_shape(name, lo, hi):
    return name, [(x, y, z) for x in (lo[0], hi[0]) for y in (lo[1], hi[1]) for z in (lo[2], hi[2])], BOX_TRIS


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
        "asset": {"generator": "Grid Robotics forge_mecha_brain.py", "version": "2.0"},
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
parts_by_kind, materials, triangles = {}, {}, {}
for kind, base_name in names.items():
    counts = [triangles_of(build_level(kind, level)) for level in range(FAR + 1)]
    chosen, limits = lod_plan(kind, counts)
    for f in os.listdir(OUT):
        if f.startswith(base_name + "_LOD") and f.endswith((".fbx", ".fbx.meta")):
            os.remove(os.path.join(OUT, f))
    for lod, level in enumerate(chosen):
        objs = build_level(kind, level)
        used = sorted({s.material.name for o in objs for s in o.material_slots})
        materials.setdefault(kind, {})[str(lod)] = used
        triangles.setdefault(kind, []).append(triangles_of(objs))
        if lod == 0:
            parts_by_kind[kind] = sorted({f"{o['Group']}-{s.material.name}" for o in objs for s in o.material_slots})
        export_fbx(os.path.join(OUT, base_name + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"))
    print(f"forge: {kind}: levels {counts} -> LODs {triangles[kind]} (the SDK's {[int(x) for x in limits]}), materials {[len(v) for v in materials[kind].values()]}")
write_gltf(os.path.join(OUT, f"{STEM}_collision.gltf"), [box_shape(STEM, (-H, -H, -H), (H, H, H))])
for kind in ("fractured", "deformed"):
    write_gltf(os.path.join(OUT, f"{names[kind]}_collision.gltf"), [box_shape(p, *PIECE_BOX[p]) for p in PIECES])
# (0.5 m blocks: at most 8 materials in LOD0 and LOD1, 6 in LOD2, 1 in the last)
for lod, used in materials["base"].items():
    cap = [8, 8, 6, 4][int(lod)] if int(lod) < len(materials["base"]) - 1 else 1
    if len(used) > cap:
        raise SystemExit(f"forge: LOD{lod} uses {len(used)} materials, over the SDK's {cap}: {used}")


def render_icon(path, eye=(1.4, -1.1, 1.0)):
    clear()
    for c in CS:
        if c.case in (None, "hi"):
            realise(c, 48, INTACT)
    scene = bpy.context.scene
    cam_data = bpy.data.cameras.new("Cam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = 0.95
    cam = bpy.data.objects.new("Cam", cam_data)
    scene.collection.objects.link(cam)
    target = Vector((0, 0, -0.02))
    cam.location = target + Vector(eye)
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
    scene.render.filepath = path
    bpy.ops.render.render(write_still=True)


# (the front of the block faces +Y here: the icon looks at its front, from the right and above)
render_icon(os.path.join(OUT, f"{STEM}_200.png"), eye=(1.1, 1.4, 1.0))
layout = {"half": H, "light": [0, 0, LIGHT_Z], "flare": [0, 0, LIGHT_Z], "intact_group": INTACT, "pieces": PIECES, "critical": CRITICAL,
          "parts": parts_by_kind, "materials": materials, "triangles": triangles}
with open(LAYOUT, "w") as f:
    json.dump(layout, f, indent=1)
print(f"forged {STEM}: triangles {triangles}, materials {materials['base']['0']} -> {OUT}")
