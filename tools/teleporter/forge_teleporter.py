# Forges the Teleporter: a 2.5 m block of Grid Robotics' own design (sdkmod/GridRobotics/Assets/Teleporter).
#
#   blender --background --factory-startup --python tools/teleporter/forge_teleporter.py -- <out folder>
#
# A cube clad as the game's light armor (the Light Armor Block's own material, at the armor's own scale, so its panel
# lines run as on a Light Armor Block, and it takes the block's paint) with a window in its top: glass in a dark bevelled
# frame over a chamber cut down into the block, its walls ribbed. In the chamber stands a light put together from the
# game's light block materials (the Interior Light's): a glowing tube on its EmissiveColorable material (the material the
# game's light blocks light in the colour set on their control panel) in a glass sleeve wound with a copper coil, between
# chrome caps on a bolted, painted pedestal; on top, facing the window, the upper cap's chrome in a bolted chrome bezel
# among cooling fins; round the pedestal, a glowing ring set in the floor between chrome trims. Round the light is its cabled
# housing: a cage of collared chrome bars between two dark rings, each with a glowing strip and a ring of bolts on top
# and spokes to the caps. Cable bundles (braided steel and rubber, banded with ties, copper ends, the braid's own texture
# wound round them as on the game's cables) run level out of terminal blocks on the upper ring and up into bolted sockets
# on the chamber's walls, each with a status light; rubber cables run level out of terminal blocks on the lower ring, down
# over the floor (clamped down) and into chrome glands on junction boxes set flush in its corners (their backs against
# both walls, their fronts cut square to face the light; bolted lids, a status light). The block is the game's light
# block underneath (make_teleporter_mod.py): its point light shines from the tube, lighting the chamber and, through the
# glass, round the block, and every glowing part takes the colour and brightness set on its control panel.
#
# Detail levels: the Mod SDK asks a 2.5 m model for as many as its triangles call for, each under its own limit
# (TRI_LIMITS; the broken and damaged models' FRACTURED_LIMITS times as high). The forge builds each model at every level
# it has (LEVELS: everything; without the smallest parts (bolts, ties, collars, clamps); without the coil, glands, trims
# and lights either, coarser; the shell, window and light alone; then the plain cube in one material, as the game's far
# detail levels) and keeps, for each detail level the SDK wants, the most detailed of its own under that level's limit.
#
# Writes:
#   Teleporter*.fbx            the block's own model -> Teleporter_collision.gltf (the whole cube, its six faces mount
#                              faces)
#   Teleporter_Fractured*.fbx  the block in 6 pieces: Fracture_01 the base under the chamber, Fracture_02..05 the walls
#                              round the chamber (a pinwheel, each with its share of the top and the window frame),
#                              Fracture_06 the chamber's contents (the light, its housing and cables, the glass) ->
#                              Teleporter_Fractured_collision.gltf (one box per piece; the boxes tile the cube). The game
#                              breaks the block along these pieces, and builds it up through them (build stages)
#   Teleporter_Deformed*.fbx   the same pieces, dented: the block damaged -> Teleporter_Deformed_collision.gltf
#   Teleporter_200.png         the build menu icon
#   tools/teleporter/layout.json  what make_teleporter_mod.py needs (dummies, pieces, parts, materials; not among the
#                              assets: the builder would read it)
# Coordinates: Blender Z up, +Y the block's front, metres, the block's centre at the origin; block space is (x, z, -y).
import bpy, bmesh, sys, os, json, math, struct, base64
from mathutils import Vector, Matrix, noise

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
OUT = os.path.abspath(argv[0] if argv else ".")
LAYOUT = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.join(os.path.dirname(os.path.abspath(__file__)), "layout.json")
os.makedirs(OUT, exist_ok=True)

H = 1.25                 # half the block (2.5 m: 10 cells of the 0.25 m grid each way)
WIN = 0.8                # the window and the chamber under it: half their width
FRAME = 0.98             # the window frame's outer edge on the top
LIP = H - 0.045          # the frame's inner edge, where the glass sits
GLASS_Z = LIP - 0.012    # the glass
FLOOR = -0.35            # the chamber's floor
PED_TOP = FLOOR + 0.10   # the light: its pedestal, lower cap, glowing tube, upper cap, the bezel on top
CAP_LO = PED_TOP + 0.10
TUBE_TOP = 0.70
CAP_HI = TUBE_TOP + 0.10
LENS_R = 0.128                      # the bezel on top of the light: its opening's radius
LIGHT_Z = (CAP_LO + TUBE_TOP) / 2   # the point light: the middle of the tube
COIL_R, COIL_TURNS = 0.19, 9        # the copper coil round the sleeve (its ends inside the caps)
RING_R, RING_D = 0.46, 0.06         # the housing: its rings' (and bars') radius, the rings' depth
RING_LO_Z, RING_HI_Z = CAP_LO - 0.02, TUBE_TOP + 0.02
SOCKET_Z = TUBE_TOP + 0.22          # the wall sockets' middle
BUNDLE_OFF = 0.03                   # each bundle's two cables: either side of its middle
J_IN = WIN - 0.001                  # the junction boxes' backs: against the chamber's walls, in its corners
J_SIDE = 0.20                       # how far each runs along both walls from its corner
J_FRONT = 0.17                      # its front, towards the light: the corner nearest the light cut off square to the
                                    # diagonal, this wide
INTACT = "Fracture_07"   # the group of the whole (unbroken) model
ARMOR_TILE = (10.0, 5.0) # the light armor's texture covers 10 x 5 m (its material's TileSize)
ARMOR_OFFSET = (0.31, 0.12)

# the pieces the block breaks into: boxes tiling the cube (no two overlap), so a piece knocked off clears the rest
PIECE_BOX = {
    "Fracture_01": ((-H, -H, -H), (H, H, FLOOR)),          # the base under the chamber
    "Fracture_02": ((WIN, -WIN, FLOOR), (H, H, H)),        # the walls round the chamber, a pinwheel
    "Fracture_03": ((-H, WIN, FLOOR), (WIN, H, H)),
    "Fracture_04": ((-H, -H, FLOOR), (-WIN, WIN, H)),
    "Fracture_05": ((-WIN, -H, FLOOR), (H, -WIN, H)),
    "Fracture_06": ((-WIN, -WIN, FLOOR), (WIN, WIN, H)),   # the chamber's contents
}
PIECES = sorted(PIECE_BOX)
CRITICAL = ["Fracture_01", "Fracture_06"]   # lost, the block is wrecked: its base, or the light and its housing

# detail levels, most detailed first: (round things' segments, the parts in it: those kept to this level or further).
# A part's keep: 0 the smallest (bolts, ties, collars, clamps), only up close; 1 the coil, ferrules, glands, receptacles,
# trims, lids, ribs and status lights; 2 the housing, cables, terminals, sockets and boxes; 3 the shell, window and light
LEVELS = [(32, 0), (16, 1), (10, 2), (8, 3)]
FAR = len(LEVELS)                             # (and after them, the plain cube)
TRI_LIMITS = [24000, 7000, 3000, 400, 32]     # the Mod SDK's triangle limits for a 2.5 m model (ModelLimitsChecker)
FRACTURED_LIMITS = 1.834                      # (the broken and damaged models': this times as high)

# the game's materials (slot names), with a colour for the icon render
COLOURS = {
    "LightArmor": (0.58, 0.60, 0.62, 1), "PaintedMetalColorable": (0.46, 0.48, 0.50, 1),
    "PaintedMetalDarker": (0.22, 0.23, 0.24, 1), "Chrome": (0.80, 0.81, 0.82, 1), "WindowGlass": (0.70, 0.82, 0.92, 1),
    "EmissiveColorable": (0.85, 1.0, 1.0, 1), "Rubber": (0.03, 0.03, 0.03, 1), "BraidedSteel": (0.42, 0.43, 0.44, 1),
    "Copper": (0.80, 0.45, 0.22, 1), "FracturedMaterial01": (0.30, 0.27, 0.24, 1),
}
# how the game's cable textures wrap a tube: (repeats round a metre of girth, repeats along a metre). The braided steel's
# from the game's own straight cable (its braid ~29 and ~31); the others are plain, once round and once a metre
TUBE_UV = {"BraidedSteel": (29.0, 31.0), "Rubber": (0.0, 1.0), "Copper": (0.0, 1.0)}


def mat(name):
    m = bpy.data.materials.get(name)
    if m is None:
        m = bpy.data.materials.new(name)
        m.diffuse_color = COLOURS.get(name, (0.5, 0.5, 0.5, 1))
    return m


# ---------------------------------------------------------------------------------------------------------------- shapes
# A component: geometry (a bmesh builder), its material, the detail levels it is in (keep: see LEVELS), how its texture
# is laid on (uv: "box" projected, "armor" at the armor's scale, "own" the builder's), and, for a broken face, the piece
# it is (only in the broken and damaged models).
class C:
    def __init__(self, name, build, material, keep=3, uv="box", piece=None):
        self.name, self.build, self.material, self.keep, self.uv, self.piece = name, build, material, keep, uv, piece


def Z(z):
    return Vector((0, 0, z))


def rq(v, k):
    """v turned k quarter turns round the block's up axis."""
    x, y, z = v
    for _ in range(k % 4):
        x, y = -y, x
    return Vector((x, y, z))


def poly(bm, pts, facing):
    """A flat face through the points, turned to face the given way."""
    f = bm.faces.new([bm.verts.new(p) for p in pts])
    f.normal_update()
    if f.normal.dot(Vector(facing)) < 0:
        f.normal_flip()
    return f


def armor(bm, segs):
    """The outside: the bottom, the four sides and the top round the window frame."""
    poly(bm, [(-H, -H, -H), (H, -H, -H), (H, H, -H), (-H, H, -H)], (0, 0, -1))
    for s in (1, -1):
        poly(bm, [(s * H, -H, -H), (s * H, H, -H), (s * H, H, H), (s * H, -H, H)], (s, 0, 0))
        poly(bm, [(-H, s * H, -H), (H, s * H, -H), (H, s * H, H), (-H, s * H, H)], (0, s, 0))
        poly(bm, [(s * FRAME, -FRAME, H), (s * H, -H, H), (s * H, H, H), (s * FRAME, FRAME, H)], (0, 0, 1))
        poly(bm, [(-FRAME, s * FRAME, H), (-H, s * H, H), (H, s * H, H), (FRAME, s * FRAME, H)], (0, 0, 1))
    return []


def frame(bm, segs):
    """The window frame: a bevel from the top down to the glass."""
    for s in (1, -1):
        poly(bm, [(s * FRAME, -FRAME, H), (s * FRAME, FRAME, H), (s * WIN, WIN, LIP), (s * WIN, -WIN, LIP)], (-s * 0.2, 0, 1))
        poly(bm, [(-FRAME, s * FRAME, H), (FRAME, s * FRAME, H), (WIN, s * WIN, LIP), (-WIN, s * WIN, LIP)], (0, -s * 0.2, 1))
    return []


def chamber(bm, segs):
    """The chamber under the window: its walls (from the frame down) and floor, facing in."""
    for s in (1, -1):
        poly(bm, [(s * WIN, -WIN, FLOOR), (s * WIN, WIN, FLOOR), (s * WIN, WIN, LIP), (s * WIN, -WIN, LIP)], (-s, 0, 0))
        poly(bm, [(-WIN, s * WIN, FLOOR), (WIN, s * WIN, FLOOR), (WIN, s * WIN, LIP), (-WIN, s * WIN, LIP)], (0, -s, 0))
    poly(bm, [(-WIN, -WIN, FLOOR), (WIN, -WIN, FLOOR), (WIN, WIN, FLOOR), (-WIN, WIN, FLOOR)], (0, 0, 1))
    return []


def glass(bm, segs):
    """The window's glass, seen from above and from inside."""
    w = WIN
    for facing in (1, -1):
        poly(bm, [(-w, -w, GLASS_Z), (w, -w, GLASS_Z), (w, w, GLASS_Z), (-w, w, GLASS_Z)], (0, 0, facing))
    return []


def cap(pts, facing):
    """One flat face (a broken face inside the block)."""
    def b(bm, segs):
        poly(bm, pts, facing)
        return []
    return b


def box(center, size):
    def b(bm, segs):
        geom = bmesh.ops.create_cube(bm, size=1.0)
        bmesh.ops.scale(bm, vec=Vector(size), verts=geom["verts"])
        bmesh.ops.translate(bm, vec=Vector(center), verts=geom["verts"])
        return []
    return b


def prism(footprint, z0, z1):
    """A closed prism: the footprint (a convex polygon in x and y, its corners in order round it) from z0 up to z1."""
    def b(bm, segs):
        n = len(footprint)
        lo = [Vector((x, y, z0)) for x, y in footprint]
        hi = [Vector((x, y, z1)) for x, y in footprint]
        mid = Vector((sum(x for x, _ in footprint) / n, sum(y for _, y in footprint) / n, 0))
        poly(bm, lo, (0, 0, -1))
        poly(bm, hi, (0, 0, 1))
        for i in range(n):
            j = (i + 1) % n
            out = (lo[i] + lo[j]) / 2 - mid
            poly(bm, [lo[i], lo[j], hi[j], hi[i]], (out.x, out.y, 0))
        return []
    return b


def obox(center, size, angle=0.0):
    """A box of the size (x, y, z), turned by the angle round the up axis, at the centre."""
    def b(bm, segs):
        vs = bmesh.ops.create_cube(bm, size=1.0)["verts"]
        bmesh.ops.scale(bm, vec=Vector(size), verts=vs)
        if angle:
            bmesh.ops.rotate(bm, cent=Vector((0, 0, 0)), matrix=Matrix.Rotation(angle, 3, "Z"), verts=vs)
        bmesh.ops.translate(bm, vec=Vector(center), verts=vs)
        return []
    return b


def cyl(center, radius, depth, segs_scale=1.0, min_segs=6):
    """An upright cylinder."""
    def b(bm, segs):
        n = max(min_segs, int(segs * segs_scale))
        geom = bmesh.ops.create_cone(bm, cap_ends=True, cap_tris=False, segments=n, radius1=radius, radius2=radius, depth=depth)
        bmesh.ops.translate(bm, vec=Vector(center), verts=geom["verts"])
        return [f for f in bm.faces if len(f.verts) == 4]
    return b


def ring(center, r_out, r_in, depth, segs_scale=1.0, min_segs=8, inner=True, ends=True):
    """An upright hollow cylinder: outer wall, inner wall (facing in), its top and bottom rings."""
    def b(bm, segs):
        n = max(min_segs, int(segs * segs_scale))
        h = depth / 2
        cx, cy, cz = center

        def loop(r, z):
            return [bm.verts.new((cx + r * math.cos(2 * math.pi * k / n), cy + r * math.sin(2 * math.pi * k / n), cz + z)) for k in range(n)]
        ob, ot, ib, it = loop(r_out, -h), loop(r_out, h), loop(r_in, -h), loop(r_in, h)
        smooth = []
        for k in range(n):
            j = (k + 1) % n
            smooth.append(bm.faces.new([ob[k], ob[j], ot[j], ot[k]]))
            if inner:
                smooth.append(bm.faces.new([ib[j], ib[k], it[k], it[j]]))
            if ends:
                bm.faces.new([ot[k], ot[j], it[j], it[k]])
                bm.faces.new([ob[j], ob[k], ib[k], ib[j]])
        return smooth
    return b


def annulus(center, r_out, r_in, segs_scale=1.0, min_segs=8):
    """A flat ring facing up (a glowing strip set in a ring's top)."""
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


def dome(center, r, h, rows_scale=0.125):
    """A lens: a spherical cap r across its base (at the centre) and h high, its base open (it sits in its bezel)."""
    def b(bm, segs):
        n = max(8, segs)
        rows = max(2, int(segs * rows_scale))
        R = (r * r + h * h) / (2 * h)
        cx, cy, cz = center
        z0 = cz + h - R
        top_angle = math.asin(r / R)
        loops = []
        for i in range(rows):
            th = top_angle * (1 - i / rows)
            loops.append([bm.verts.new((cx + R * math.sin(th) * math.cos(2 * math.pi * k / n),
                                        cy + R * math.sin(th) * math.sin(2 * math.pi * k / n), z0 + R * math.cos(th))) for k in range(n)])
        apex = bm.verts.new((cx, cy, cz + h))
        smooth = []
        for l0, l1 in zip(loops, loops[1:]):
            for k in range(n):
                j = (k + 1) % n
                smooth.append(bm.faces.new([l0[k], l0[j], l1[j], l1[k]]))
        for k in range(n):
            smooth.append(bm.faces.new([loops[-1][k], loops[-1][(k + 1) % n], apex]))
        return smooth
    return b


def frames_along(pts):
    """Parallel-transported frames (tangent, normal, binormal) along a polyline."""
    ts = []
    for i in range(len(pts)):
        a, b = pts[max(0, i - 1)], pts[min(len(pts) - 1, i + 1)]
        ts.append((b - a).normalized())
    up = Vector((0, 0, 1)) if abs(ts[0].z) < 0.9 else Vector((1, 0, 0))
    n = (up - ts[0] * up.dot(ts[0])).normalized()
    out = []
    for i, t in enumerate(ts):
        if i:
            n = (n - t * n.dot(t)).normalized()
        out.append((t, n, t.cross(n)))
    return out


def catmull(ctrl, steps):
    """Points along a Catmull-Rom curve through the control points (ends held)."""
    c = [Vector(p) for p in ctrl]
    c = [c[0] * 2 - c[1]] + c + [c[-1] * 2 - c[-2]]
    pts = []
    for i in range(1, len(c) - 2):
        p0, p1, p2, p3 = c[i - 1], c[i], c[i + 1], c[i + 2]
        for k in range(steps):
            t = k / steps
            pts.append(0.5 * ((2 * p1) + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t * t + (-p0 + 3 * p1 - 3 * p2 + p3) * t ** 3))
    pts.append(c[-2])
    return pts


def along(path, f):
    """The point at a fraction f of the way along a polyline, and the way it runs there."""
    d = [0.0]
    for a, b in zip(path, path[1:]):
        d.append(d[-1] + (b - a).length)
    goal = f * d[-1]
    for i in range(1, len(path)):
        if d[i] >= goal:
            w = (goal - d[i - 1]) / max(1e-9, d[i] - d[i - 1])
            return path[i - 1].lerp(path[i], w), (path[i] - path[i - 1]).normalized()
    return path[-1], (path[-1] - path[-2]).normalized()


def sides(segs):
    """A cable's or the coil's sides at a level of this many segments."""
    return 10 if segs >= 32 else 6 if segs >= 16 else 5


def tube(bm, pts, radius, n, uv):
    """A round tube through the points (its ends open: they sit in sockets, glands and caps), its texture wrapped round
    it (uv: repeats round a metre of girth, at least once round; repeats along a metre)."""
    layer = bm.loops.layers.uv.verify()
    turns = max(1, round(2 * math.pi * radius * uv[0]))
    rings, at, total = [], [], 0.0
    for i, (p, (t, nn, bb)) in enumerate(zip(pts, frames_along(pts))):
        if i:
            total += (p - pts[i - 1]).length
        at.append(total * uv[1])
        rings.append([bm.verts.new(p + (nn * math.cos(2 * math.pi * k / n) + bb * math.sin(2 * math.pi * k / n)) * radius) for k in range(n)])
    smooth = []
    for i in range(len(rings) - 1):
        r0, r1 = rings[i], rings[i + 1]
        for k in range(n):
            j = (k + 1) % n
            f = bm.faces.new([r0[k], r0[j], r1[j], r1[k]])
            u0, u1 = k / n * turns, (k + 1) / n * turns
            for loop, coord in zip(f.loops, ((u0, at[i]), (u1, at[i]), (u1, at[i + 1]), (u0, at[i + 1]))):
                loop[layer].uv = coord
            smooth.append(f)
    return smooth


def cable(ctrl, radius, material, steps=6):
    """A cable: a round tube along a smooth curve through the control points, its material's texture wrapped round it."""
    def b(bm, segs):
        st = steps if segs >= 32 else max(2, steps // 2) if segs >= 16 else 2
        return tube(bm, catmull(ctrl, st), radius, sides(segs), TUBE_UV[material])
    return b


def helix(center, radius, z0, z1, turns, wire, per_turn=36):
    """A coil: a wire wound round the up axis from z0 to z1."""
    def b(bm, segs):
        k = max(8, round(per_turn * segs / 32))
        steps = max(2, round(turns * k))
        pts = [Vector((center[0] + radius * math.cos(2 * math.pi * turns * i / steps), center[1] + radius * math.sin(2 * math.pi * turns * i / steps),
                       z0 + (z1 - z0) * i / steps)) for i in range(steps + 1)]
        return tube(bm, pts, wire, sides(segs), TUBE_UV["Copper"])
    return b


def sleeve(p, direction, radius, length, segs_scale=0.25, min_segs=6):
    """A short closed cylinder from p along a direction (a cable's copper end, a band, a gland, a bolt)."""
    def b(bm, segs):
        n = max(min_segs, int(segs * segs_scale))
        d = Vector(direction).normalized()
        a = Vector((0, 0, 1)) if abs(d.z) < 0.9 else Vector((1, 0, 0))
        u = (a - d * a.dot(d)).normalized()
        w = d.cross(u)
        lo = [bm.verts.new(Vector(p) + (u * math.cos(2 * math.pi * k / n) + w * math.sin(2 * math.pi * k / n)) * radius) for k in range(n)]
        hi = [bm.verts.new(v.co + d * length) for v in lo]
        smooth = []
        for k in range(n):
            j = (k + 1) % n
            smooth.append(bm.faces.new([lo[k], lo[j], hi[j], hi[k]]))
        bm.faces.new(list(reversed(lo)))
        bm.faces.new(hi)
        return smooth
    return b


def bolt(p, direction=(0, 0, 1), r=0.011, h=0.010):
    """A hex bolt head on a surface at p, standing out along the direction."""
    return sleeve(p, direction, r, h, segs_scale=0, min_segs=6)


# ------------------------------------------------------------------------------------------------------------- the design
def components():
    cs = []

    def add(name, build, material, keep, uv="box", piece=None):
        cs.append(C(name, build, material, keep, uv, piece))

    add("Armor", armor, "LightArmor", 3, uv="armor")
    add("Frame", frame, "PaintedMetalDarker", 3)
    add("Chamber", chamber, "PaintedMetalDarker", 3)
    add("Glass", glass, "WindowGlass", 3)

    # the light, put together from the light block's materials: pedestal, caps, the glowing tube in its glass sleeve
    # wound with a copper coil, a bolted chrome bezel on the upper cap among cooling fins (no glowing lens in it: the
    # light block's glowing material has a dimpled diffuser's texture, which looked like a golf ball from above)
    add("Pedestal", cyl((0, 0, FLOOR + 0.05), 0.32, 0.10), "PaintedMetalColorable", 3)
    add("CapLow", cyl((0, 0, PED_TOP + 0.05), 0.21, 0.10), "Chrome", 3)
    add("LightTube", cyl((0, 0, LIGHT_Z), 0.10, TUBE_TOP - CAP_LO), "EmissiveColorable", 3)
    add("Sleeve", ring((0, 0, LIGHT_Z), 0.155, 0.147, TUBE_TOP - CAP_LO, ends=False), "WindowGlass", 2)
    add("Coil", helix((0, 0), COIL_R, CAP_LO - 0.03, TUBE_TOP + 0.03, COIL_TURNS, 0.010), "Copper", 1, uv="own")
    add("CapHigh", cyl((0, 0, TUBE_TOP + 0.05), 0.21, 0.10), "Chrome", 3)
    add("Bezel", ring((0, 0, CAP_HI + 0.015), LENS_R + 0.04, LENS_R, 0.03), "Chrome", 2)
    for k in range(6):
        a = 2 * math.pi * (k + 0.5) / 6
        add(f"BezelBolt{k}", bolt(((LENS_R + 0.02) * math.cos(a), (LENS_R + 0.02) * math.sin(a), CAP_HI + 0.03), r=0.007, h=0.007), "Chrome", 0)
    for k in range(8):
        a = math.pi / 8 + k * math.pi / 4      # (between the spokes)
        m = (0.21 + 0.30) / 2
        add(f"Fin{k}", obox((m * math.cos(a), m * math.sin(a), CAP_HI - 0.05), (0.09, 0.016, 0.09), a), "PaintedMetalDarker", 2)
        add(f"PedestalBolt{k}", bolt((0.27 * math.cos(a), 0.27 * math.sin(a), PED_TOP)), "Chrome", 0)
    # the glowing ring set in the floor round the pedestal, between chrome trims
    add("FloorGlow", ring((0, 0, FLOOR + 0.006), 0.64, 0.60, 0.012), "EmissiveColorable", 3)
    add("FloorTrimIn", ring((0, 0, FLOOR + 0.008), 0.60, 0.578, 0.016), "Chrome", 1)
    add("FloorTrimOut", ring((0, 0, FLOOR + 0.008), 0.662, 0.64, 0.016), "Chrome", 1)

    # the housing: two rings (a glowing strip and a ring of bolts in each one's top), spokes to the caps, collared bars.
    # The bolts keep clear of the bars (at 30 + 60 n degrees) and of the cables' terminal blocks (the upper ring's towards
    # the walls, at 90 n; the lower ring's towards the corners, at 45 + 90 n)
    bolts = {"Low": [60 * n for n in range(6)], "High": [15 + 30 * n for n in range(12)]}
    for z, nm in ((RING_LO_Z, "Low"), (RING_HI_Z, "High")):
        add(f"Ring{nm}", ring((0, 0, z), RING_R + 0.04, RING_R - 0.04, RING_D), "PaintedMetalDarker", 2)
        add(f"RingGlow{nm}", annulus((0, 0, z + RING_D / 2 + 0.0015), RING_R + 0.015, RING_R - 0.015), "EmissiveColorable", 2)
        for k, deg in enumerate(bolts[nm]):
            a = math.radians(deg)
            add(f"RingBolt{nm}{k}", bolt(((RING_R + 0.028) * math.cos(a), (RING_R + 0.028) * math.sin(a), z + RING_D / 2)), "Chrome", 0)
        for k, (dx, dy) in enumerate(((1, 0), (0, 1), (-1, 0), (0, -1))):
            m = (0.21 + RING_R - 0.04) / 2
            ln = RING_R - 0.04 - 0.21 + 0.02
            add(f"Spoke{nm}{k}", box((dx * m, dy * m, z), (ln if dx else 0.035, ln if dy else 0.035, 0.03)), "PaintedMetalDarker", 2)
    for i in range(6):
        a = 2 * math.pi * (i + 0.5) / 6
        x, y = RING_R * math.cos(a), RING_R * math.sin(a)
        add(f"Bar{i}", cyl((x, y, (RING_LO_Z + RING_HI_Z) / 2), 0.022, RING_HI_Z - RING_LO_Z + 0.03, segs_scale=0.25), "Chrome", 2)
        for j, z in enumerate((RING_LO_Z + RING_D / 2, (RING_LO_Z + RING_HI_Z) / 2 - 0.015, RING_HI_Z - RING_D / 2 - 0.03)):
            add(f"Collar{i}{j}", sleeve((x, y, z), (0, 0, 1), 0.031, 0.03, min_segs=8), "Chrome", 0)

    # the walls: two ribs each, and in each one's middle a bolted socket (a status light over it) where a cable bundle
    # plugs in: braided steel and rubber, copper ends, banded with ties, running level out of a terminal block on the upper
    # ring (set into the ring's curve) before it rises to the socket
    for k in range(4):
        a, s, turn = rq((1, 0, 0), k), rq((0, 1, 0), k), k * math.pi / 2
        for side in (1, -1):
            add(f"Rib{k}{side}", obox(a * (WIN - 0.006) + s * 0.42 * side + Z((FLOOR + LIP) / 2), (0.012, 0.03, LIP - FLOOR), turn),
                "PaintedMetalDarker", 1)
        face = a * (WIN - 0.025) + Z(SOCKET_Z)   # the socket plate's face
        add(f"Socket{k}", obox(a * (WIN - 0.0125) + Z(SOCKET_Z), (0.025, 0.26, 0.20), turn), "PaintedMetalColorable", 2)
        add(f"SocketLight{k}", obox(face - a * 0.004 + Z(0.07), (0.008, 0.06, 0.018), turn), "EmissiveColorable", 1)
        for i, (u, v) in enumerate(((1, 1), (1, -1), (-1, 1), (-1, -1))):
            add(f"SocketBolt{k}{i}", bolt(face + s * 0.105 * u + Z(0.075 * v), -a), "Chrome", 0)
        add(f"RingTerminalHigh{k}", obox(a * (RING_R + 0.0575) + Z(RING_HI_Z), (0.045, 0.13, 0.07), turn), "PaintedMetalColorable", 2)
        middle = [a * (RING_R + 0.075) + Z(RING_HI_Z), a * 0.60 + Z(RING_HI_Z - 0.005), a * 0.65 + Z(RING_HI_Z + 0.04),
                  a * 0.69 + Z(SOCKET_Z - 0.04), a * 0.72 + Z(SOCKET_Z - 0.003), a * 0.745 + Z(SOCKET_Z)]
        path = catmull(middle, 12)
        t0, t1 = (path[1] - path[0]).normalized(), (path[-1] - path[-2]).normalized()
        for side, material, r in ((1, "BraidedSteel", 0.024), (-1, "Rubber", 0.020)):
            ctrl = [p + s * BUNDLE_OFF * side for p in middle]
            add(f"Bundle{k}{material}", cable(ctrl, r, material), material, 2, uv="own")
            add(f"BundleEndA{k}{material}", sleeve(ctrl[0] - t0 * 0.005, t0, r + 0.008, 0.04), "Copper", 1)
            add(f"BundleEndB{k}{material}", sleeve(ctrl[-1] - t1 * 0.04, t1, r + 0.008, 0.04), "Copper", 1)
            add(f"Receptacle{k}{material}", sleeve(face + s * BUNDLE_OFF * side, -a, 0.034, 0.035, segs_scale=0.3, min_segs=8), "Chrome", 1)
        for j, f in enumerate((0.3, 0.55, 0.8)):
            p, t = along(path, f)
            add(f"Tie{k}{j}", sleeve(p - t * 0.008, t, BUNDLE_OFF + 0.024 + 0.006, 0.016, segs_scale=0.3, min_segs=8), "Rubber", 0)

    # the corners: a junction box each, set flush in the corner (its back against both walls, J_SIDE along each) with
    # the corner nearest the light cut off square to the diagonal: its front, facing the light (a chrome gland in it), a
    # bolted lid with a status light; and a rubber cable from a terminal block on the lower ring: level out of it, down
    # over the floor (clamped down) and straight into the gland, all along the corner's diagonal. Built for the corner at
    # +x +y and turned to the others
    d = Vector((1, 1, 0)).normalized()
    a = J_IN - J_SIDE                          # (where the box ends along each wall)
    c = 2 * a + J_FRONT / math.sqrt(2)         # (its front: the line x + y = c)
    footprint = [Vector(v) for v in ((c - a, a), (J_IN, a), (J_IN, J_IN), (a, J_IN), (a, c - a))]
    centre = sum(footprint, Vector((0, 0))) / len(footprint)
    front = (footprint[0] + footprint[-1]) / 2  # (the middle of its front)
    face = Vector((front.x, front.y, 0))
    for k in range(4):
        R = lambda v: rq(v, k)   # noqa: E731
        turn = math.pi / 4 + k * math.pi / 2
        foot = [tuple(R(Vector((v.x, v.y, 0)))[:2]) for v in footprint]
        add(f"Junction{k}", prism(foot, FLOOR, FLOOR + 0.26), "PaintedMetalColorable", 2)
        add(f"JunctionLid{k}", prism(foot, FLOOR + 0.26, FLOOR + 0.28), "PaintedMetalDarker", 1)
        light = Vector((centre.x, centre.y, 0)) - d * 0.03
        add(f"JunctionLight{k}", obox(R(light + Z(FLOOR + 0.283)), (0.04, 0.04, 0.006), turn), "EmissiveColorable", 1)
        for i, v in enumerate(footprint):   # (a bolt in from each of the lid's corners)
            inward = (centre - v).normalized() * 0.03
            add(f"JunctionBolt{k}{i}", bolt(R(Vector((v.x + inward.x, v.y + inward.y, FLOOR + 0.28)))), "Chrome", 0)
        add(f"Gland{k}", sleeve(R(face + Z(FLOOR + 0.10)), R(-d), 0.036, 0.035, segs_scale=0.3, min_segs=8), "Chrome", 1)
        add(f"RingTerminalLow{k}", obox(R(d * (RING_R + 0.0575) + Z(RING_LO_Z)), (0.045, 0.075, 0.07), turn), "PaintedMetalColorable", 2)
        gland_tip = face.length - 0.035 + 0.005   # (5 mm into the gland)
        ctrl = [R(d * r + Z(z)) for r, z in ((RING_R + 0.075, RING_LO_Z), (0.60, RING_LO_Z - 0.01), (0.665, FLOOR + 0.115),
                                             (0.72, FLOOR + 0.06), (0.78, FLOOR + 0.08),
                                             (gland_tip, FLOOR + 0.10))]
        path = catmull(ctrl, 12)
        t0, t1 = (path[1] - path[0]).normalized(), (path[-1] - path[-2]).normalized()
        add(f"CableLow{k}", cable(ctrl, 0.026, "Rubber"), "Rubber", 2, uv="own")
        add(f"CableLowEndA{k}", sleeve(ctrl[0] - t0 * 0.005, t0, 0.034, 0.04), "Copper", 1)
        add(f"CableLowEndB{k}", sleeve(ctrl[-1] - t1 * 0.04, t1, 0.034, 0.04), "Copper", 1)
        low = min(range(len(path)), key=lambda j: path[j].z)   # (the clamp where the cable lies lowest, past the trims)
        p, t = path[low], (path[min(low + 1, len(path) - 1)] - path[max(low - 1, 0)]).normalized()
        height = p.z + 0.034 - FLOOR
        add(f"FloorClamp{k}", obox((p.x, p.y, FLOOR + height / 2), (0.03, 0.075, height), math.atan2(t.y, t.x)), "PaintedMetalDarker", 0)

    # the broken faces where the pieces meet inside the block (the game's broken material), only in the broken and damaged
    # models: a piece knocked off is solid, not hollow. The pinwheel's joints (their tops follow the window frame), the
    # walls' undersides and the base's top under them
    def rot(p, k):
        x, y, z = p
        for _ in range(k):
            x, y = -y, x
        return (x, y, z)
    joint = [(WIN, WIN, FLOOR), (WIN, H, FLOOR), (WIN, H, H), (WIN, FRAME, H), (WIN, WIN, LIP)]
    foot = [(WIN, -WIN, FLOOR), (H, -WIN, FLOOR), (H, H, FLOOR), (WIN, H, FLOOR)]
    walls = ["Fracture_02", "Fracture_03", "Fracture_04", "Fracture_05"]
    for k in range(4):
        a, b = walls[k], walls[(k + 1) % 4]
        pts = [rot(q, k) for q in joint]
        add(f"Break{a}{b}", cap(pts, rot((-1, 0, 0), k)), "FracturedMaterial01", 3, piece=a)
        add(f"Break{b}{a}", cap(pts, rot((1, 0, 0), k)), "FracturedMaterial01", 3, piece=b)
        under = [rot(q, k) for q in foot]
        add(f"BreakUnder{a}", cap(under, (0, 0, -1)), "FracturedMaterial01", 3, piece=a)
        add(f"BreakBase{k}", cap(under, (0, 0, 1)), "FracturedMaterial01", 3, piece="Fracture_01")
    return cs


# ------------------------------------------------------------------------------------------------------------ realising
def armor_uv(bm):
    """The light armor's own scale: its texture covers ARMOR_TILE metres, projected on each face's plane."""
    uv = bm.loops.layers.uv.verify()
    for f in bm.faces:
        n = f.normal
        ax = max(range(3), key=lambda i: abs(n[i]))
        for l in f.loops:
            co = l.vert.co
            u, v = [(co.y, co.z), (co.x, co.z), (co.x, co.y)][ax]
            l[uv].uv = (u / ARMOR_TILE[0] + ARMOR_OFFSET[0], v / ARMOR_TILE[1] + ARMOR_OFFSET[1])


def box_uv(bm, scale=0.5):
    uv = bm.loops.layers.uv.verify()
    for f in bm.faces:
        n = f.normal
        ax = max(range(3), key=lambda i: abs(n[i]))
        for l in f.loops:
            co = l.vert.co
            u, v = [(co.y, co.z), (co.x, co.z), (co.x, co.y)][ax]
            l[uv].uv = (u * scale, v * scale)


GLOW = "EmissiveColorable"
GLOW_UV = (0.5, 0.5, 0.02)   # the light bulb's glow texture: its evenly lit middle, and the UV units a metre round it
GLOW_UV_REACH = 0.01         # (a glow face's UVs at most this far from the middle)


def glow_uv(bm):
    """A glowing part's UVs: all within a few texels of the glow texture's bright middle, each face about its own middle."""
    uv = bm.loops.layers.uv.verify()
    cu, cv, s = GLOW_UV
    for f in bm.faces:
        n = f.normal
        ax = max(range(3), key=lambda i: abs(n[i]))
        mid = f.calc_center_median()
        mu, mv = [(mid.y, mid.z), (mid.x, mid.z), (mid.x, mid.y)][ax]
        for l in f.loops:
            co = l.vert.co
            u, v = [(co.y, co.z), (co.x, co.z), (co.x, co.y)][ax]
            l[uv].uv = (cu + max(-GLOW_UV_REACH, min(GLOW_UV_REACH, (u - mu) * s)),
                        cv + max(-GLOW_UV_REACH, min(GLOW_UV_REACH, (v - mv) * s)))


def piece_of(f):
    """The piece a face belongs to: the box holding a point just behind it (inside what it is the surface of)."""
    p = f.calc_center_median() - f.normal * 0.004
    best, gap = None, 1e9
    for name, (lo, hi) in PIECE_BOX.items():
        d = max(max(lo[i] - p[i], p[i] - hi[i]) for i in range(3))   # (<= 0 inside)
        if d < gap:
            best, gap = name, d
    return best


CUTS = [((WIN, 0, 0), (1, 0, 0)), ((-WIN, 0, 0), (1, 0, 0)), ((0, WIN, 0), (0, 1, 0)), ((0, -WIN, 0), (0, 1, 0)),
        ((0, 0, FLOOR), (0, 0, 1))]


def dent(bm, amount):
    """Dents by position (each point pushed in towards the block's centre by noise there), so faces that meet stay met."""
    for v in bm.verts:
        d = noise.noise(v.co * 1.7 + Vector((3.1, 7.7, 1.3)))
        if d > 0.12:
            v.co -= v.co.normalized() * amount * (d - 0.12)


def make_object(name, bm, material, group, uv):
    bm.normal_update()
    if material == GLOW:
        glow_uv(bm)
    elif uv == "armor":
        armor_uv(bm)
    elif uv == "box":
        box_uv(bm)
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    o = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(o)
    o.data.materials.append(mat(material))
    if group:
        o["Group"] = group
        o["ColliderMeshGroups"] = group
        o["ConstructionMeshPreset"] = "Default"
        o["ConstructionMeshType"] = "Default"
        o["ConstructionMeshVisibility"] = "AlwaysVisible"
    return o


def realise(c, segs, pieces=False, dent_by=0.0):
    """The component as mesh objects: whole (the intact group), or split into the pieces it crosses."""
    bm = bmesh.new()
    smooth = c.build(bm, segs) or []
    for f in smooth:
        if f.is_valid:
            f.smooth = True
    if not pieces:
        return [make_object(c.name, bm, c.material, INTACT, c.uv)]
    if c.piece:
        if dent_by:
            dent(bm, dent_by)
        return [make_object(c.name, bm, c.material, c.piece, c.uv)]
    for co, no in CUTS:
        bmesh.ops.bisect_plane(bm, geom=bm.verts[:] + bm.edges[:] + bm.faces[:], dist=1e-6, plane_co=co, plane_no=no)
    bm.normal_update()
    tag = bm.faces.layers.int.new("piece")
    for f in bm.faces:
        f[tag] = PIECES.index(piece_of(f))
    objs = []
    for i in sorted({f[tag] for f in bm.faces}):
        part = bm.copy()
        ptag = part.faces.layers.int.get("piece")
        bmesh.ops.delete(part, geom=[f for f in part.faces if f[ptag] != i], context="FACES")
        bmesh.ops.delete(part, geom=[v for v in part.verts if not v.link_faces], context="VERTS")
        if dent_by:
            dent(part, dent_by)
        objs.append(make_object(f"{c.name}_{PIECES[i]}", part, c.material, PIECES[i], c.uv))
    bm.free()
    return objs


def outline(bm, segs):
    """The far detail level: the cube."""
    bmesh.ops.create_cube(bm, size=2 * H)
    return []


def clear():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def export_fbx(path):
    bpy.ops.export_scene.fbx(filepath=path, use_selection=False, object_types={"MESH"}, mesh_smooth_type="FACE",
                             use_tspace=True, path_mode="STRIP", use_triangles=True, bake_anim=False, use_custom_props=True,
                             global_scale=0.01)   # Blender writes FBX in centimetres; the SDK reads the raw numbers as metres


def build_level(kind, level, cs):
    """kind: base (the whole block), fractured (in its pieces), deformed (its pieces, dented); level: one of LEVELS, or
    FAR (the plain cube, one material; the broken and damaged models' bare, in no piece)."""
    clear()
    pieces = kind != "base"
    if level == FAR:
        bm = bmesh.new()
        outline(bm, 0)
        return [make_object("Outline", bm, "LightArmor", None if pieces else INTACT, "armor")]
    segs, need = LEVELS[level]
    objs = []
    for c in cs:
        if c.keep < need or (c.piece and not pieces):
            continue
        objs += realise(c, segs, pieces=pieces, dent_by=0.035 if kind == "deformed" else 0.0)
    return objs


def triangles_of(objs):
    return sum(len(p.vertices) - 2 for o in objs for p in o.data.polygons)


def lod_plan(kind, counts):
    """The detail levels a model's LODs are: as many LODs as the SDK asks for its LOD0's triangles (the last limit its
    LOD0 is under: the limits from there on are its LODs'), each the most detailed level left under its limit."""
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
            raise SystemExit(f"forge: the {kind} model has no detail level under {limit:.0f} triangles for its LOD{len(chosen)} "
                             f"(its levels: {counts})")
        chosen.append(level)
    return chosen, limits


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
        "asset": {"generator": "Grid Robotics forge_teleporter.py", "version": "2.0"},
        "extensionsUsed": ["MSFT_collision_primitives", "MSFT_rigid_bodies"],
        "extensions": {"MSFT_collision_primitives": {"colliders": colliders},
                       "MSFT_rigid_bodies": {"physicsMaterials": [{"staticFriction": 0.5, "dynamicFriction": 0.5, "restitution": 0}]}},
        "scene": 0, "scenes": [{"name": "Scene", "nodes": list(range(len(nodes)))}],
        "nodes": nodes, "meshes": meshes, "accessors": accessors, "bufferViews": views,
        "buffers": [{"byteLength": len(blob), "uri": "data:application/octet-stream;base64," + base64.b64encode(blob).decode()}],
    }
    with open(path, "w") as f:
        json.dump(gltf, f, indent=1)


BOX_TRIS = [0, 1, 2, 1, 3, 2, 4, 6, 5, 5, 6, 7, 0, 4, 1, 1, 4, 5, 2, 3, 6, 3, 7, 6, 0, 2, 4, 2, 6, 4, 1, 5, 3, 3, 5, 7]


def box_shape(name, lo, hi):
    """A box: its corners (x, y, z each low/high) and outward triangles."""
    pts = [(x, y, z) for x in (lo[0], hi[0]) for y in (lo[1], hi[1]) for z in (lo[2], hi[2])]
    return name, pts, BOX_TRIS


def check_box_tris():
    """The box triangles all face out (their normals away from the centre)."""
    name, pts, tris = box_shape("t", (-1, -1, -1), (1, 1, 1))
    for k in range(0, len(tris), 3):
        a, b, c = (Vector(pts[i]) for i in tris[k:k + 3])
        n = (b - a).cross(c - a)
        if n.dot((a + b + c) / 3) <= 0:
            raise SystemExit(f"forge: box triangle {tris[k:k + 3]} faces in")


# ----------------------------------------------------------------------------------------------------------- the forge
check_box_tris()
cs = components()
names = {"base": "Teleporter", "fractured": "Teleporter_Fractured", "deformed": "Teleporter_Deformed"}
parts_by_kind, materials, triangles = {}, {}, {}
for kind, base_name in names.items():
    counts = [triangles_of(build_level(kind, level, cs)) for level in range(FAR + 1)]
    chosen, limits = lod_plan(kind, counts)
    for lod, level in enumerate(chosen):
        objs = build_level(kind, level, cs)
        materials.setdefault(kind, {})[str(lod)] = sorted({s.material.name for o in objs for s in o.material_slots})
        triangles.setdefault(kind, []).append(triangles_of(objs))
        if lod == 0:
            parts_by_kind[kind] = sorted({f"{o['Group']}-{s.material.name}" for o in objs for s in o.material_slots})
            if kind == "fractured":
                missing = set(PIECES) - {o["Group"] for o in objs}
                if missing:
                    raise SystemExit(f"forge: pieces with nothing in them: {sorted(missing)}")
        export_fbx(os.path.join(OUT, base_name + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"))
    for stale in range(len(chosen), 8):   # (detail levels a model had before and hasn't now)
        for ext in (".fbx", ".fbx.meta"):
            f = os.path.join(OUT, f"{base_name}_LOD{stale}{ext}")
            if os.path.exists(f):
                os.remove(f)
    print(f"forge: {kind}: levels {counts} triangles -> LODs {triangles[kind]} (the SDK's limits {[round(x) for x in limits]})")

# collision of the whole block: the cube, and its six faces as mount faces
shapes = [box_shape("Teleporter", (-H, -H, -H), (H, H, H))]
for name, quad in {
    "Bottom": [(-H, -H, -H), (H, -H, -H), (H, H, -H), (-H, H, -H)], "Top": [(-H, -H, H), (H, -H, H), (H, H, H), (-H, H, H)],
    "Right": [(H, -H, -H), (H, H, -H), (H, H, H), (H, -H, H)], "Left": [(-H, -H, -H), (-H, H, -H), (-H, H, H), (-H, -H, H)],
    "Front": [(-H, H, -H), (H, H, -H), (H, H, H), (-H, H, H)], "Back": [(-H, -H, -H), (H, -H, -H), (H, -H, H), (-H, -H, H)],
}.items():
    shapes.append((f"Mountpoints_Collider_{name}", quad, [0, 2, 1, 0, 3, 2]))
write_gltf(os.path.join(OUT, "Teleporter_collision.gltf"), shapes)
for kind in ("fractured", "deformed"):
    write_gltf(os.path.join(OUT, f"{names[kind]}_collision.gltf"), [box_shape(p, *PIECE_BOX[p]) for p in PIECES])


# ------------------------------------------------------------------------------------------------------------- icons
def render_icon():
    clear()
    for c in cs:
        if c.material != "WindowGlass" and not c.piece:   # (the glass left out, so the light in its housing shows)
            realise(c, LEVELS[0][0])
    scene = bpy.context.scene
    cam_data = bpy.data.cameras.new("Cam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = 4.3
    cam = bpy.data.objects.new("Cam", cam_data)
    scene.collection.objects.link(cam)
    target = Vector((0, 0, -0.1))
    cam.location = target + Vector((5.0, 6.5, 11.5))
    cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.camera = cam
    scene.render.engine = "BLENDER_WORKBENCH"
    scene.render.film_transparent = True
    sh = scene.display.shading
    sh.light = "STUDIO"
    sh.use_world_space_lighting = True
    sh.studiolight_rotate_z = -2.2   # (lit from the front and the right: both sides that show)
    sh.color_type = "MATERIAL"
    sh.show_cavity = True
    sh.show_shadows = True
    sh.show_specular_highlight = True
    scene.render.resolution_x = scene.render.resolution_y = 200   # (the game's own blocks use 200 px icons)
    scene.render.filepath = os.path.join(OUT, "Teleporter_200.png")
    bpy.ops.render.render(write_still=True)


render_icon()

layout = {
    # the point light and its flare in the middle of the tube
    "half": H, "window": WIN, "floor": FLOOR, "glass": GLASS_Z, "light": [0, 0, LIGHT_Z], "flare": [0, 0, LIGHT_Z],
    "intact_group": INTACT, "pieces": PIECES, "critical": CRITICAL,
    "parts": parts_by_kind, "materials": materials, "triangles": triangles,
}
with open(LAYOUT, "w") as f:
    json.dump(layout, f, indent=1)
print("forged teleporter: %d components, %d pieces, triangles %s -> %s" % (len(cs), len(PIECES), triangles, OUT))
