# Forges the Ship Gravity Wave Gun, a fixed 2 m ship tool (sdkmod/GravityWaves/Assets/ShipGravityGun)
#
#   blender --background --factory-startup --python tools/shipgun/forge_ship_gravity_gun.py -- <out folder> [--sdk <Mod SDK folder>]
#
# The game's 2 m Rocket Launcher's footprint (0.5 x 0.5 x 2 m, firing along +Y here: the block's front) and its sleeve with the
# small conveyor port underneath (tools/gwlauncher.py); from the 2 m Laser Cannon's design, its collar, heat sinks and coils
# (dark formers wound with glowing rings, chrome tie rods), front and back; in front, the Tractor Beam Turret's head: a dark
# gimbal ring on two arms (chrome hubs), a glowing ring on its inner face, struts back to a collar, a chrome socket round the
# orb's rear axle, and the orb (the game's small gyroscope's sphere, its trims in the gravity glow, a model of its own:
# make_ship_gravity_gun.py makes it a spinning part, in every palette colour). The beam leaves from the orb's front axle's tip.
# Every shape on the game's own block materials; the tractor turret forge's shapes and writing reused (run up to its forging).
# Writes ShipGravityGun_Base*.fbx (+ _collision.gltf with mount faces), _Fractured*.fbx and _Deformed*.fbx (5 pieces, the
# orb a still copy in them), _Orb*.fbx, ShipGravityGun_200.png (the icon), tools/shipgun/layout.json.
# Coordinates: Blender Z up, +Y the block's front, metres, the block's middle at the origin (block space (x, z, -y)).
import bpy, bmesh, sys, os, json, math
from mathutils import Vector

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.dirname(HERE)
sys.path.insert(0, TOOLS)
argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
SDK_ARG = None
if "--sdk" in argv:
    i = argv.index("--sdk")
    SDK_ARG = argv[i + 1]
    del argv[i:i + 2]
OUT = os.path.abspath(argv[0] if argv else ".")
os.makedirs(OUT, exist_ok=True)
STEM = "ShipGravityGun"
LAYOUT = os.path.join(HERE, "layout.json")

# ---- the Tractor Beam Turret's forge, up to its own forging: its shapes, orb, building and writing
FORGE = os.path.join(TOOLS, "tractor", "forge_tractor_turret.py")
src = open(FORGE, encoding="utf-8").read()
marker = "\ncs = components(gwturret.load_port(find_sdk_folder())"
if src.count(marker) != 1:
    raise SystemExit(f"forge: {FORGE} isn't laid out as it was (no one '{marker.strip()}')")
F = {"__name__": "tractor_part", "__file__": FORGE}
saved = sys.argv
sys.argv = ["blender", "--", OUT, os.path.join(HERE, "unused_layout.json")] + (["--sdk", SDK_ARG] if SDK_ARG else [])
try:
    exec(compile(src.split(marker)[0], FORGE, "exec"), F)
finally:
    sys.argv = saved
import gwlauncher  # noqa: E402  (the launcher's body)

C, cyl, tube, torus_y, strut, octagon = F["C"], F["cyl"], F["tube"], F["torus_y"], F["strut"], F["octagon"]
realise, clear, export_fbx, orb_objects = F["realise"], F["clear"], F["export_fbx"], F["orb_objects"]
triangles_of, bounds_box, sdk_plan = F["triangles_of"], F["bounds_box"], F["sdk_plan"]
hull, write_gltf, box_points = F["hull"], F["write_gltf"], F["box_points"]
LEVELS = F["LEVELS"]                 # [48, 16, 10, 6]: round things' segments at each of the forge's levels
FAR = len(LEVELS)                    # (the outline: after them)
P, D, CH, CU, GREY = "PaintedMetalColorable", "PaintedMetalDarker", "Chrome", "Copper", "PaintedMetalGrey"
GLOW = "EmissiveColorable"           # the block's glow: lit in its light's colour (make_ship_gravity_gun.py)
INVENTORY = "InventoryAccess"        # the highlight section of what opens its inventory

# ---- the block: 0.5 x 0.5 across, y -1 .. 1
HALF, LONG = 0.25, 1.0
CUT = gwlauncher.FRONT               # the launcher's body to here (its sleeve's collar's front)
BACK_CUT = -0.5015                   # the launcher's body from here: its sleeve (its cage behind left out)
SLEEVE_BACK, SLEEVE_RECESS = -0.500, -0.474   # the sleeve's back: its ring's back face, the plate sunk in the ring
BACK_BLOCK = (-0.880, -0.977)        # the back's dark block: its top, its bottom (y)
BACK_FACE = (-0.977, -0.990)         # its chrome face under it, where the inventory opens
# ---- the 2 m Laser Cannon's collar, heat sinks and coils
COLLAR = (0.215, 0.068, CUT + 0.026)  # half width, chamfer, its front (y)
CLAMP, CLAMP_CH, CLAMP_T = 0.215, 0.068, 0.05   # the heat sinks: half width, chamfer, thickness
COIL_LEN = 0.09                      # a coil between each two heat sinks
FORMER_R, WIND_R, WIRE, PITCH = 0.196, 0.203, 0.008, 0.023   # a coil: its former, its windings' radius, wire, pitch
TIE_RODS = ((0.178, 0.145), (-0.178, 0.145), (0.178, -0.145), (-0.178, -0.145))
TIE_R = 0.012
FRONT_SINKS, BACK_SINKS = 2, 3       # heat sinks in front of the sleeve, behind it
PLATE_T, FACE_T = 0.030, 0.010       # the head's mount plate (dark), its chrome face
# ---- the Tractor Beam Turret's head, smaller: the gyroscope's sphere (its ball 0.136 m in radius, its axle 0.161 m either
# side) at ORB_SCALE, in a gimbal ring
ORB_SCALE = 1.1
ORB_R, AXLE = 0.136 * ORB_SCALE, 0.161 * ORB_SCALE
ORB_Y = 0.800                        # the orb's middle (y)
MUZZLE = ORB_Y + AXLE + 0.008        # where the beam leaves: the orb's front axle's tip
SHOT = 1.02                          # where its harmless round leaves (Barrel1): just ahead of the block, out of its collision
RING_R, RING_T = ORB_R + 0.034, 0.020   # the gimbal ring (its radius, its tube's)
GLOW_R, GLOW_T = RING_R - 0.021, 0.0065   # the glowing ring on its inner face (clear of the spinning orb)
ARM_X, ARM_W, ARM_H = 0.222, 0.030, 0.064   # the arms holding the ring: their middle (x), width, height
INTACT = "Fracture_06"
PIECES = ["Fracture_01", "Fracture_02", "Fracture_03", "Fracture_04", "Fracture_05"]   # back, sleeve, coils, mount, head
CRITICAL = ["Fracture_01", "Fracture_02", "Fracture_03", "Fracture_05"]
# (the turret forge's orb is read from its globals: this size)
F.update(ORB_SCALE=ORB_SCALE, ORB_R=ORB_R, INTACT=INTACT)

if MUZZLE > LONG - 0.005 or ARM_X + ARM_W / 2 > HALF - 0.01 or RING_R + RING_T > ARM_X - ARM_W / 2:
    raise SystemExit("forge: the head would reach out of the block or into its arms")
if GLOW_R - GLOW_T < ORB_R + 0.005:
    raise SystemExit("forge: the glowing ring would touch the spinning orb")
if math.hypot(*TIE_RODS[0]) - TIE_R < WIND_R + WIRE + 0.003:
    raise SystemExit("forge: the tie rods would touch the coils' windings")


def prism_y(poly, y0, y1):
    """A prism along +Y over a convex polygon in (x, z), from y0 to y1, closed at both ends, facing out."""
    def b(bm, segs):
        lo = [bm.verts.new((x, y0, z)) for x, z in poly]
        hi = [bm.verts.new((x, y1, z)) for x, z in poly]
        faces = [bm.faces.new(lo), bm.faces.new(hi)]
        n = len(poly)
        for i in range(n):
            j = (i + 1) % n
            faces.append(bm.faces.new([lo[i], lo[j], hi[j], hi[i]]))
        bmesh.ops.recalc_face_normals(bm, faces=faces)
        return []
    return b


def coil_winding(center_y, R, r, sides=6, segs_scale=0.5):
    """A coil's glowing ring round the forward axis (+Y), about (0, center_y, 0): a closed loop of round wire, fewer segments
    round than the turret forge's torus_y (its tube's sides up close, 4 further off)."""
    def b(bm, segs):
        n = max(8, int(segs * segs_scale))
        k = sides if segs >= LEVELS[0] else min(sides, 4)
        rings = []
        for i in range(n):
            a = 2 * math.pi * i / n
            ring = []
            for j in range(k):
                c = 2 * math.pi * j / k
                rad = R + r * math.cos(c)
                ring.append(bm.verts.new((rad * math.cos(a), center_y + r * math.sin(c), rad * math.sin(a))))
            rings.append(ring)
        smooth = []
        for i in range(n):
            a_, b_ = rings[i], rings[(i + 1) % n]
            for j in range(k):
                jj = (j + 1) % k
                smooth.append(bm.faces.new((a_[j], a_[jj], b_[jj], b_[j])))
        return smooth
    return b


def box_lohi(lo, hi):
    """A box from its corners (the turret forge's box takes a middle and a size)."""
    return F["box"](tuple((a + c) / 2 for a, c in zip(lo, hi)), tuple(c - a for a, c in zip(lo, hi)))


def components(body, port):
    cs = []

    def add(name, build, material, piece, keep, props=None, first=0):
        cs.append(C(name, build, material, "base", piece, keep, props, first))

    # ---- the launcher's body: its sleeve (its ring's back face and decals kept, the cage behind left out), the port underneath
    def piece_of_body(x, y, z):
        return None if y < BACK_CUT else "Fracture_02"
    for (material, key), levels in sorted(gwlauncher.split(body, piece_of_body).items(), key=lambda kv: (kv[0][1], kv[0][0])):
        add(f"Body{key[-2:]}{material}", gwlauncher.builder(levels, LEVELS), material, key, 2)
    for material, levels in sorted(port.items()):
        add(f"PortBottom{material}", gwlauncher.builder(levels, LEVELS), material, "Fracture_02", 2, {"SECTION": gwlauncher.PORT_SECTION})
    add("SleeveLow", box_lohi((-0.245, SLEEVE_BACK, -0.245), (0.245, CUT, 0.245)), P, "Fracture_02", 3, first=3)   # (far off: whole)

    def sinks_and_coils(start, sign, count, prefix, piece):
        """Heat sinks and coils from start along +y (sign 1) or -y (-1), count heat sinks, a coil between each two; returns
        where they end."""
        plates, coils = [], []
        y = start
        for k in range(count):
            plates.append(tuple(sorted((y, y + sign * CLAMP_T))))
            y += sign * CLAMP_T
            if k < count - 1:
                coils.append(tuple(sorted((y, y + sign * COIL_LEN))))
                y += sign * COIL_LEN
        w = 0
        for k, (y0, y1) in enumerate(coils):
            add(f"{prefix}Former{k}", cyl((0, (y0 + y1) / 2, 0), FORMER_R, y1 - y0, axis="Y", segs_scale=0.5), D, piece, 3)
            n = int((y1 - y0 - 0.03) / PITCH) + 1   # (as many as fit, the run of them in the coil's middle)
            winds = [y0 + (y1 - y0 - (n - 1) * PITCH) / 2 + j * PITCH for j in range(n)]
            for wy in winds:
                add(f"{prefix}Winding{w:02d}", coil_winding(wy, WIND_R, WIRE), GLOW, piece, 1)
                w += 1
            add(f"{prefix}CoilGlow{k}", cyl((0, (winds[0] + winds[-1]) / 2, 0), WIND_R + WIRE * 0.6, winds[-1] - winds[0] + 2 * WIRE, axis="Y",
                                            segs_scale=0.5), GLOW, piece, 3, first=2)
        for k, (y0, y1) in enumerate(plates):
            add(f"{prefix}Clamp{k}", prism_y(octagon(CLAMP, CLAMP_CH), y0, y1), D, piece, 3)
        return y

    def tie_rods(prefix, y0, y1, piece):
        for j, (tx, tz) in enumerate(TIE_RODS):
            add(f"{prefix}TieRod{j}", cyl((tx, (y0 + y1) / 2, tz), TIE_R, y1 - y0, axis="Y", segs_scale=0.25), CH, piece, 2)

    # ---- the front: the collar on the sleeve's front, two heat sinks and a coil, the tie rods
    hw, hc, hy = COLLAR
    add("Collar", prism_y(octagon(hw, hc), CUT - 0.004, hy), D, "Fracture_03", 3)
    plate = sinks_and_coils(hy, 1, FRONT_SINKS, "", "Fracture_03")
    face = plate + PLATE_T
    front = face + FACE_T
    tie_rods("", hy, plate, "Fracture_03")

    # ---- the head's mount: a dark plate and its chrome face; two arms from it to the gimbal ring's sides, round ends (chrome
    # hubs), axle stubs into the ring
    add("MountPlate", prism_y(octagon(CLAMP, CLAMP_CH), plate, face), D, "Fracture_04", 3)
    add("MountFace", prism_y(octagon(0.195, 0.06), face, front), CH, "Fracture_04", 2)
    for side in (-1, 1):
        x0, x1 = side * (ARM_X - ARM_W / 2), side * (ARM_X + ARM_W / 2)
        add(f"Arm{side}", box_lohi((min(x0, x1), front - 0.004, -ARM_H / 2), (max(x0, x1), ORB_Y, ARM_H / 2)), P, "Fracture_04", 3)
        add(f"ArmHub{side}", cyl((side * ARM_X, ORB_Y, 0), ARM_H / 2, ARM_W + 0.004, axis="X", segs_scale=0.5), CH, "Fracture_04", 2)
        inner = ARM_X - ARM_W / 2
        add(f"AxleStub{side}", cyl((side * (RING_R + inner + 0.004) / 2, ORB_Y, 0), 0.016, inner + 0.004 - RING_R, axis="X", segs_scale=0.25),
            CH, "Fracture_05", 2)
        add(f"RingHub{side}", cyl((side * (RING_R + RING_T + 0.003), ORB_Y, 0), 0.03, 0.012, axis="X", segs_scale=0.5), GREY, "Fracture_05", 1)

    # ---- the head (the Tractor Beam Turret's, smaller): the gimbal ring, its glowing ring, a collar on the mount's face, the
    # chrome socket from it round the orb's rear axle, four struts from the collar to the ring (the orb: a model of its own)
    add("GimbalRing", torus_y((0, ORB_Y, 0), RING_R, RING_T), D, "Fracture_05", 3)
    add("GimbalGlow", torus_y((0, ORB_Y, 0), GLOW_R, GLOW_T, sides=6), GLOW, "Fracture_05", 2)
    cr, cd = 0.072, 0.034
    collar_y = front + cd / 2 - 0.002
    add("HeadCollar", cyl((0, collar_y, 0), cr, cd, axis="Y"), GREY, "Fracture_05", 2)
    s0, s1_ = collar_y + cd / 2 - 0.004, ORB_Y - (ORB_R - 0.006)   # (the socket: from in the collar to just in the ball)
    if ORB_Y - AXLE < s0 + 0.004:
        raise SystemExit("forge: the orb's rear axle would reach into the collar")
    add("Socket", cyl((0, (s0 + s1_) / 2, 0), 0.027, s1_ - s0, axis="Y", segs_scale=0.5), CH, "Fracture_05", 2)
    for k in range(4):
        a = math.radians(45 + 90 * k)
        c, s = math.cos(a), math.sin(a)
        add(f"Strut{k}", strut((0.9 * cr * c, collar_y, 0.9 * cr * s), ((RING_R - 0.002) * c, ORB_Y - 0.014, (RING_R - 0.002) * s), 0.017, 0.014),
            GREY, "Fracture_05", 1)

    # ---- the back, the gun's again from the sleeve's back: the collar in the ring's recess, the heat sinks and coils, a dark
    # core seen past the last, then a dark block and the chrome face at the block's back (its inventory opens there), two
    # studs on it
    hb = SLEEVE_BACK - (hy - CUT)   # (out of the ring as far as the front's collar out of the sleeve)
    add("BackCollar", prism_y(octagon(hw, hc), hb, SLEEVE_RECESS - 0.002), D, "Fracture_01", 3)
    y = sinks_and_coils(hb, -1, BACK_SINKS, "Back", "Fracture_01")
    if y < BACK_BLOCK[0] + 0.015:
        raise SystemExit(f"forge: the back's heat sinks and coils run to {y:.3f}, past its block's top")
    add("BackCore", cyl((0, (y + BACK_BLOCK[0]) / 2, 0), 0.13, y - BACK_BLOCK[0] + 0.004, axis="Y", segs_scale=0.5), D, "Fracture_01", 2)
    tie_rods("Back", BACK_BLOCK[0], hb, "Fracture_01")
    add("BackBlock", prism_y(octagon(CLAMP, CLAMP_CH), BACK_BLOCK[1], BACK_BLOCK[0]), D, "Fracture_01", 3)
    add("BackFace", prism_y(octagon(0.195, 0.06), BACK_FACE[1], BACK_FACE[0]), CH, "Fracture_01", 2, {"SECTION": INVENTORY})
    for k, z in enumerate((0.15, -0.15)):
        add(f"BackStud{k}", cyl((0, BACK_FACE[1] - 0.004, z), 0.014, 0.008, axis="Y", segs_scale=0.25), CH, "Fracture_01", 1,
            {"SECTION": INVENTORY})
    return cs, plate, front


def outline(front):
    """The last detail level: the body, the gun and the head as three boxes in one material."""
    return [C("OutlineBody", box_lohi((-HALF, -LONG, -HALF), (HALF, CUT, HALF)), P, "base", None, 9),
            C("OutlineGun", box_lohi((-CLAMP, CUT, -CLAMP), (CLAMP, front, CLAMP)), P, "base", None, 9),
            C("OutlineHead", box_lohi((-(RING_R + RING_T), front, -(RING_R + RING_T)), (RING_R + RING_T, MUZZLE, RING_R + RING_T)), P, "base", None, 9)]


def build_level(kind, level, cs, front):
    """kind: base (whole), fractured, deformed (in pieces, the orb a still copy in the head's: hidden while the spinning one is
    there), orb (the orb alone); level: one of LEVELS' indices, or FAR (the outline)."""
    clear()
    if kind == "orb":
        return orb_objects(min(level, 3), props={"Type": "Subpart"})
    objs = []
    pieces = kind in ("fractured", "deformed")
    if level == FAR:
        for c in outline(front):
            objs.append(realise(c, 8, group=INTACT, bare=pieces))
        return objs
    segs = LEVELS[level]
    for c in cs:
        if c.keep < level or c.first > level:
            continue
        if kind == "base":
            objs.append(realise(c, segs, group=INTACT))
        else:
            objs.append(realise(c, segs, dent=0.012 if kind == "deformed" else 0.0))
    if pieces:
        objs += orb_objects(min(level, 3), offset=Vector((0, ORB_Y, 0)), suffix="_Subpart", group="Fracture_05")
    return objs


def quad(face, a0, a1, b0, b1):
    """A mount face on one of the block's faces: face (x+, x-, y-, z+, z-), the rectangle a0..a1 by b0..b1 on it (its two
    other axes in order: x faces (y, z), y faces (x, z), z faces (x, y))."""
    if face[0] == "x":
        x = HALF if face[1] == "+" else -HALF
        pts = [(x, a0, b0), (x, a1, b0), (x, a1, b1), (x, a0, b1)]
    elif face[0] == "y":
        y = -LONG if face[1] == "-" else LONG
        pts = [(a0, y, b0), (a1, y, b0), (a1, y, b1), (a0, y, b1)]
    else:
        z = HALF if face[1] == "+" else -HALF
        pts = [(a0, b0, z), (a1, b0, z), (a1, b1, z), (a0, b1, z)]
    return pts, [0, 1, 2, 0, 2, 3]


def prism_y_points(poly, y0, y1):
    return [(x, y0, z) for x, z in poly] + [(x, y1, z) for x, z in poly]


# ----------------------------------------------------------------------------------------------------------- the forge
sdk = F["find_sdk_folder"]()
body, port = gwlauncher.load(sdk, FAR + 1)
cs, plate, front = components(body, port)
names = {"base": f"{STEM}_Base", "fractured": f"{STEM}_Fractured", "deformed": f"{STEM}_Deformed", "orb": f"{STEM}_Orb"}
parts_by_kind, materials, triangles, plans, unlocked = {}, {}, {}, {}, []
piece_boxes = {}
for kind, base_name in names.items():
    counts = []
    for level in range(FAR + 1):
        objs = build_level(kind, level, cs, front)
        counts.append(triangles_of(objs))
        if level == 0:
            lo, hi = bounds_box(objs)
    count, limits, surface = sdk_plan(lo, hi, counts[0], kind in ("fractured", "deformed"))
    chosen = [0] if counts[0] <= limits[0] else list(range(FAR + 1))   # (over at its first: all its levels, unlocked)
    if len(chosen) > 1:
        unlocked.append(kind)
    for limit in (limits[1:] if len(chosen) == 1 else []):
        level = chosen[-1] + 1
        while level <= FAR and counts[level] > limit:
            level += 1
        if level > FAR:   # (all its own levels, unlocked)
            chosen = list(range(FAR + 1))
            unlocked.append(kind)
            break
        chosen.append(level)
    plans[kind] = {"surface": round(surface, 2), "limits": limits, "levels": chosen, "counts": counts, "size": [round(v, 4) for v in (hi - lo)]}
    for f in os.listdir(OUT):
        if f.startswith(base_name + "_LOD") and f.endswith(".fbx"):
            os.remove(os.path.join(OUT, f))
    for lod, level in enumerate(chosen):
        objs = build_level(kind, level, cs, front)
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
            if kind == "fractured":
                for p in PIECES:
                    po = [o for o in objs if o.get("Group") == p]
                    if po:
                        piece_boxes[p] = bounds_box(po)
        export_fbx(os.path.join(OUT, base_name + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"))
missing = [p for p in PIECES if p not in piece_boxes]
if missing:
    raise SystemExit(f"forge: the broken model has no {missing}")

# collision of the whole block: the body, the gun, the head; mount faces on its back and along its body (its four sides)
shapes = []
head_r = RING_R + RING_T + 0.004
for name, pts in (("Body", box_points(Vector((-HALF, -LONG, -HALF)), Vector((HALF, CUT, HALF)))),
                  ("Gun", prism_y_points(octagon(CLAMP + 0.004, CLAMP_CH + 0.002), CUT, front)),
                  ("Head", box_points(Vector((-(ARM_X + ARM_W / 2), front, -head_r)), Vector((ARM_X + ARM_W / 2, MUZZLE, head_r))))):
    p, t = hull(pts)
    shapes.append((name, p, t))
e = HALF - 0.02
mounts = [("y-", -e, e, -e, e)] + [(face, -LONG + 0.02, CUT - 0.02, -e, e) for face in ("x+", "x-")] + \
         [(face, -e, e, -LONG + 0.02, CUT - 0.02) for face in ("z+", "z-")]
for k, (face, a0, a1, b0, b1) in enumerate(mounts):
    pts, tris = quad(face, a0, a1, b0, b1)
    shapes.append(("Mountpoints_Collider" + (f".{k:03d}" if k else ""), pts, tris))
write_gltf(os.path.join(OUT, f"{STEM}_Base_collision.gltf"), shapes)
collider_points = sum(len(p) for n, p, t in shapes if not n.startswith("Mountpoints"))
for kind in ("fractured", "deformed"):
    sh = []
    for p in PIECES:
        lo, hi = piece_boxes[p]
        pts, tris = hull(box_points(lo, hi))
        sh.append((p, pts, tris))
    write_gltf(os.path.join(OUT, f"{STEM}_{kind.capitalize()}_collision.gltf"), sh)


# ------------------------------------------------------------------------------------------------------------- the icon
def render_icon():
    clear()
    for c in cs:
        if c.first == 0:
            realise(c, LEVELS[0])
    orb_objects(0, offset=Vector((0, ORB_Y, 0)), bare=True)
    scene = bpy.context.scene
    cam_data = bpy.data.cameras.new("Cam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = 2.35
    cam = bpy.data.objects.new("Cam", cam_data)
    scene.collection.objects.link(cam)
    target = Vector((0, 0.02, -0.02))
    cam.location = target + Vector((3.4, 2.8, 2.0))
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

coil = (COLLAR[2] + CLAMP_T, COLLAR[2] + CLAMP_T + COIL_LEN)   # (the front coil: the light in its middle)
layout = {
    "stem": STEM, "barrel": [0.0, SHOT, 0.0], "muzzle": round(MUZZLE, 4), "orb": [0.0, ORB_Y, 0.0], "orb_axis": [0, 0, 1],
    "orb_scale": ORB_SCALE, "light": [0.0, round(sum(coil) / 2, 4), 0.0], "light_piece": "Fracture_03",
    "intact_group": INTACT, "pieces": PIECES, "critical": CRITICAL, "collider_points": collider_points, "port_piece": "Fracture_02",
    # (its inventory opens at its back, as the 2 m Laser Cannon's: the launcher's inventory dummy moved there)
    "inventory": {"at": [0, -LONG + 0.02, 0], "size": [2 * HALF - 0.06, 0.05, 2 * HALF - 0.06], "piece": "Fracture_01"},
    "parts": parts_by_kind, "materials": materials, "triangles": triangles, "plans": plans, "unlocked": unlocked,
}
with open(LAYOUT, "w") as f:
    json.dump(layout, f, indent=1)
print("forged ship gravity wave gun: %d components, plate %.3f, front %.3f, orb at %.3f, muzzle %.3f, %d collider points, triangles %s, plans %s -> %s"
      % (len(cs), plate, front, ORB_Y, MUZZLE, collider_points, triangles,
         {k: (v["limits"], v["levels"], v["counts"]) for k, v in plans.items()}, OUT))
