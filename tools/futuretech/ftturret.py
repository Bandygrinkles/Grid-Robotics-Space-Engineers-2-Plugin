"""Blender-side parts shared by the mod's turret forges (they run inside Blender: tools/*/forge_*.py): the stand, the
rotating plate and the yoke every turret of the mod stands on, lifted from the Ion Cannon's forge. The camera is
tools/ftcamera.py's.

  - the stand (stand()): an octagonal plinth 1.5 m across, the game's small conveyor port in the middle of its underside
    (the 2.5 m Rocket Turret's, from the Mod SDK's copy of the game's content: all three of its meshes, its face flush
    with the underside as the game's own turret has it, in a pocket cut to its outline: before, only its frame ring was
    taken and it sat in a square recess bigger than it, the plinth's inside showing through it, "not flush with the bottom
    ... partially covered"); a dark trim with bolts; an octagonal pedestal with the game's small access terminal on its
    front (ftforge), recessed panels on its other sides, the game turrets' own decals on its faces (ftdecal);
  - the rotating plate (rotator()): a dark bearing ring with a glowing ring round its foot (base), the turntable on it with
    a chrome bar round it (S1);
  - the yoke (yoke()): as the game's Gatling Turret's mount is built: a deck over a dark bumper, shoulder blocks at its
    front corners and low blocks at its back ones, two arms each a pillar flaring at 45 degrees into an upright round the
    hub, chamfered, indented chrome panels, glowing strips down their fronts (the turret's own glow), chrome hubs flush
    on their tops over the elevation axis, the game's decals ("A2" tags, "MAINFRAME", chevrons). A head between the arms
    reaches to their inner faces (ARM_INNER: 0.295 m either side of the middle) with its pivot bosses or axle stubs.

The rotating plate and yoke go on top of whatever is under them: the pedestal's top (PED_TOP) on the cannons.
heights(z0) gives their heights from the bearing's foot z0;
the head's elevation axis is PIVOT_OVER over the turntable's top (1.62 m over the block's origin on the pedestal).

Each part function returns (name, build, material, part, piece, keep, props, first) tuples, as the forges' components
(build(bm, segs): the forges' builders; part: base, s1; keep: the last of the forge's levels it is in; first: the first);
the geometry in the forge's own space (Blender Z up, +Y the block's front, the block's origin the middle of the base's
underside). LEVELS are the forges' own (round things' segments at each level).
"""
import math
import os

import bmesh
import bpy
from mathutils import Matrix, Vector

import ftdecal
import ftforge

LEVELS = [48, 16, 10, 6]            # the forges' detail levels: round things' segments (a part is in levels <= its keep)
P, D, CH = "PaintedMetalColorable", "PaintedMetalDarker", "Chrome"
LIT = "EmissiveColorable"           # the base's glow: the game's colourable glow, lit by the game's light swap
# the glowing parts' UVs: a turret's glow is lit with the game's light-bulb glow
# (BlockMaterials/PBRLightBulbColorIndicator_NoShadow: the base's by the game's light swap), whose texture
# (EmissiveOff_albedo.png, both its colour and its extensions map, so how much each spot glows) is a bulb's glow: bright in
# its middle (0.6), dark to its edges and corners (0.13). Mapped from their places as the paints are (box_uv), each glowing
# part fell somewhere else on it, some four times dimmer than others. Every glowing part's UVs in its middle instead: a
# small projection round (0.5, 0.5), a few texels across (not one point, so the game can still work out their tangents)
GLOW_MATERIALS = {"EmissiveColorable", "EmissiveWhite", "PlasmaGlow", "GravityGlow"}   # (the turrets' glow slots)
GLOW_UV = (0.5, 0.5, 0.02)          # the texture's middle, and the UV units a metre round it

# ---- the stand
HALF, CHAMFER = 0.75, 0.22          # the plinth: an octagon 1.5 m across, its corners cut this far
PLINTH_TOP, TRIM_TOP = 0.18, 0.22   # the plinth, the dark trim on it
PED_HALF, PED_CHAMFER = 0.48, 0.15  # the pedestal
PED_TOP = 0.86
TERMINAL = (0.0, 0.50)              # the game's small access terminal on the pedestal's front: x, its middle's height
# its pocket (it stood on the face in a raised surround). In the Gatling Turret's model its terminal is sunk in by its
# whole depth, its case level with the stand's face (the case's own rim and inset screen give it its recessed look), with
# a 4 mm gap 9 cm deep at its side and a sill 3 cm tall sloping 7.7 cm in under it. Ours the same: its front level with
# the pedestal's face, in a pocket a few millimetres wider than it, a sill under it sloping in to the pocket's back
TERMINAL_POCKET = (0.003, 0.002, 0.025, 0.07)   # its gap at the terminal's sides and over its top, the sill's drop under
#                                               it at the face, the pocket's depth
CONVEYOR = (0.0, 0.0, 0.015)        # the conveyor port's dummy (the game's turret's: in the port, over the underside)

# ---- the rotating plate (from the bearing's foot up)
BEARING_H, BEARING_R = 0.08, 0.42
TURNTABLE_H, TURNTABLE_R = 0.08, 0.478   # (under the deck's widest corners, r 0.474)
TABLE_BAR = 0.024                   # the chrome bar round the turntable: its bar's radius (sunk 16 mm into the turntable)

# ---- the yoke (the Gatling Turret's mount, about a third its size; heights over the turntable's top)
DECK = (0.43, 0.30, 0.07)            # the deck: half width, half depth, height (its height only since it is round)
DECK_R = TURNTABLE_R - 0.015  # the deck: a disc on the turntable, a 1.5 cm square step round its edge (
#                                     angle around the circles edge"; it was an octagon, 0.86 x 0.60, its corners cut 0.10;
#                                     the shoulders, rear blocks and hips stay inside it: their farthest corner 0.458 out)
SHOULDER = (0.31, 0.40, 0.02, 0.22, 0.17)   # the front shoulder blocks: |x| from, to; y from, to; height over the deck
REAR = (0.31, 0.40, -0.215, -0.12, 0.10)    # the rear blocks: |x| from, to; y from, to; height over the deck
ARM_X, ARM_T = 0.345, 0.10           # the arms: middle, thickness
ARM_INNER = ARM_X - ARM_T / 2        # their inner faces (|x|): a head's bosses or stubs reach to here
PILLAR = (-0.17, 0.05)               # a pillar's back and front (y)

PIVOT_OVER = 0.60                    # the elevation axis over the turntable's top
FLARE_UNDER = 0.22                   # where a pillar flares into its upright: this far under the axis
FINGER = (0.122, 0.122, 0.055, 0.03)  # the upright round the hub: half depth (y), its top over the axis, its top's front and back cuts
EDGE = (0.012, 0.005)                # the arms' upright edges chamfered, outside and inside (the nearest level)
HUB_R = 0.105                        # the hub's dark ring (its chrome bearing inside)
ARM_D = -2 * PILLAR[0]               # (the arms' depth about the axis: the far outline's)


def heights(z0=PED_TOP):
    """The rotating plate's and the yoke's heights from the bearing's foot z0: bearing_top, table_top, deck_top, pivot (the
    head's elevation axis), arm_b0 (where the pillars flare), arm_top."""
    bearing = z0 + BEARING_H
    table = bearing + TURNTABLE_H
    pivot = table + PIVOT_OVER
    return {"z0": z0, "bearing_top": bearing, "table_top": table, "deck_top": table + DECK[2], "pivot": pivot,
            "arm_b0": pivot - FLARE_UNDER, "arm_top": pivot + FINGER[1]}


# ------------------------------------------------------------------------------------------- the game's conveyor port
def load_port(sdk):
    """The game's small conveyor port (the 2.5 m Rocket Turret's, from the Mod SDK's copy of the game's content), where it
    sits in that model (the same place on ours: the middle of the underside, its face flush with it), at two detail
    levels: every one of its meshes on the game's conveyor atlas (its frame, its inner face, its plate with the conveyor
    mark) as one: points, faces, the faces' UVs, smooth or not; and its outline (the convex hull of its points seen from
    below, counter-clockwise) and its top (how far it goes up into the plinth)."""
    if not sdk:
        raise SystemExit("forge: the Mod SDK wasn't found (its copy of the game's conveyor port is needed): pass --sdk <folder>")
    folder = os.path.join(sdk, "GameData", "Vanilla", "Assets", "Blocks", "RocketTurret", "250", "Models", "NonFractured", "Base")
    levels = []
    for f in ("RocketTurret250_Base.fbx", "RocketTurret250_Base_LOD2.fbx"):
        bpy.ops.wm.read_factory_settings(use_empty=True)
        bpy.ops.import_scene.fbx(filepath=os.path.join(folder, f))
        bpy.context.view_layer.update()
        verts, faces, uvs, smooth = [], [], [], []
        meshes = 0
        for o in bpy.data.objects:
            if o.type != "MESH":
                continue
            slots = [i for i, s in enumerate(o.material_slots) if s.material and s.material.name.startswith("ConveyorsAtlas")]
            if not slots:
                continue
            meshes += 1
            me, m = o.data, o.matrix_world
            uv = me.uv_layers[0]
            flip = m.to_3x3().determinant() < 0
            used = sorted({v for p in me.polygons if p.material_index in slots for v in p.vertices})
            base = len(verts)
            remap = {v: base + i for i, v in enumerate(used)}
            verts += [tuple(m @ me.vertices[v].co) for v in used]
            for p in me.polygons:
                if p.material_index not in slots:
                    continue
                idx, t = [remap[v] for v in p.vertices], [tuple(uv.data[li].uv) for li in p.loop_indices]
                if flip:
                    idx.reverse(); t.reverse()
                faces.append(idx); uvs.append(t); smooth.append(p.use_smooth)
        if not verts:
            raise SystemExit(f"forge: no conveyor port in {f}")
        lo = [min(v[i] for v in verts) for i in range(3)]
        hi = [max(v[i] for v in verts) for i in range(3)]
        if lo[2] < -0.005 or hi[2] > 0.08 or max(-lo[0], -lo[1], hi[0], hi[1]) > 0.26:
            raise SystemExit(f"forge: the game's small conveyor port isn't where it was ({lo} .. {hi}): look at {f}")
        print(f"forge: the game's conveyor port from {f}: {meshes} meshes, {len(verts)} points, {len(faces)} faces, "
              f"{[round(x, 3) for x in lo]} .. {[round(x, 3) for x in hi]}")
        levels.append({"verts": verts, "faces": faces, "uvs": uvs, "smooth": smooth})
    pts = [(v[0], v[1]) for lv in levels for v in lv["verts"]]
    return {"levels": levels, "outline": convex_hull_2d(pts), "top": max(v[2] for lv in levels for v in lv["verts"])}


def convex_hull_2d(pts):
    """The convex hull of (x, y) points, counter-clockwise (Andrew's monotone chain)."""
    pts = sorted(set((round(x, 5), round(y, 5)) for x, y in pts))

    def cross(o, a, b):
        return (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0])
    lower, upper = [], []
    for p in pts:
        while len(lower) >= 2 and cross(lower[-2], lower[-1], p) <= 0:
            lower.pop()
        lower.append(p)
    for p in reversed(pts):
        while len(upper) >= 2 and cross(upper[-2], upper[-1], p) <= 0:
            upper.pop()
        upper.append(p)
    return lower[:-1] + upper[:-1]


def grown(poly, d):
    """A convex polygon (counter-clockwise) grown outward by d along its corners' bisectors (about d all round)."""
    n = len(poly)
    out = []
    for i in range(n):
        p, a, b = Vector(poly[i]), Vector(poly[i - 1]), Vector(poly[(i + 1) % n])
        e1, e2 = (p - a).normalized(), (b - p).normalized()
        n1, n2 = Vector((e1.y, -e1.x)), Vector((e2.y, -e2.x))   # (outward: the polygon's on the left)
        m = (n1 + n2)
        m = m / max(1e-9, m.length)
        k = d / max(0.2, m.dot(n1))
        out.append(tuple(p + m * k))
    return out


# ---------------------------------------------------------------------------------------------------------------- shapes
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


def rivet(angle, z, radius=0.010, height=0.006, ring_r=None, ring_scale=0.75, ring_min=8):
    """A chrome rivet's round head on the side of a round_prism (its radius ring_r, its segs_scale ring_scale): a low dome
    facing out along the horizontal angle, the middle of its foot sunk 0.5 mm into the flat face there (put it where a
    face's middle is at each level it is in: its foot then lies flat on the face); shaded smooth. Finer at the nearest
    level (8 sides, 3 rings) than after (6, 2)."""
    def b(bm, segs):
        n_ring = max(ring_min, int(segs * ring_scale))
        face = (DECK_R if ring_r is None else ring_r) * math.cos(math.pi / n_ring)   # (a face's middle's distance out)
        n, rings = (8, 3) if segs >= LEVELS[0] else (6, 2)
        loops = []
        for k in range(rings):   # (its foot, then rings up its curve, made along +X)
            t = k / rings * math.pi / 2
            r, h = radius * math.cos(t), height * math.sin(t)
            loops.append([bm.verts.new((h, r * math.cos(2 * math.pi * i / n), r * math.sin(2 * math.pi * i / n))) for i in range(n)])
        top = bm.verts.new((height, 0.0, 0.0))
        smooth = []
        for a, c in zip(loops, loops[1:]):
            for i in range(n):
                j = (i + 1) % n
                smooth.append(bm.faces.new([a[i], a[j], c[j], c[i]]))
        for i in range(n):
            smooth.append(bm.faces.new([loops[-1][i], loops[-1][(i + 1) % n], top]))
        vs = [v for loop in loops for v in loop] + [top]
        bmesh.ops.rotate(bm, cent=(0, 0, 0), matrix=Matrix.Rotation(angle, 3, "Z"), verts=vs)
        d = face - 0.0005
        bmesh.ops.translate(bm, vec=Vector((d * math.cos(angle), d * math.sin(angle), z)), verts=vs)
        return smooth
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


def annulus(center, r_out, r_in, segs_scale=1.0, min_segs=8):
    """A flat ring facing up (a glowing ring round a foot)."""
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


def round_prism(radius, z0, z1, bottom=True, segs_scale=0.75, min_segs=8):
    """A prism over a circle about the vertical axis (as many sides as the level's round things have, times segs_scale),
    its side shaded smooth, its top's edge square; bottom: with its underside."""
    def b(bm, segs):
        n = max(min_segs, int(segs * segs_scale))
        ring = [(radius * math.cos(2 * math.pi * k / n), radius * math.sin(2 * math.pi * k / n)) for k in range(n)]
        lo = [bm.verts.new((x, y, z0)) for x, y in ring]
        hi = [bm.verts.new((x, y, z1)) for x, y in ring]
        if bottom:
            bm.faces.new(list(reversed(lo)))
        bm.faces.new(hi)
        return [bm.faces.new([lo[i], lo[(i + 1) % n], hi[(i + 1) % n], hi[i]]) for i in range(n)]
    return b


def around(poly, hole):
    """A convex polygon less a convex hole inside it (both counter-clockwise), as convex pieces: for each of the hole's
    edges, what of the polygon is outside that edge and inside the edges before it."""
    pieces = []
    m = len(hole)
    for i in range(m):
        a, b = hole[i], hole[(i + 1) % m]
        q = clip(poly, lambda x, y, a=a, b=b: -((b[0] - a[0]) * (y - a[1]) - (b[1] - a[1]) * (x - a[0])))
        for j in range(i):
            c, d = hole[j], hole[(j + 1) % m]
            q = clip(q, lambda x, y, c=c, d=d: (d[0] - c[0]) * (y - c[1]) - (d[1] - c[1]) * (x - c[0]))
        if area(q) > 1e-6:
            pieces.append(q)
    return pieces


def loft(poly0, z0, poly1, z1):
    """A solid from one convex polygon at z0 to another (as many corners, in step) at z1: a bevel, a taper."""
    def b(bm, segs):
        n = len(poly0)
        lo = [bm.verts.new((x, y, z0)) for x, y in poly0]
        hi = [bm.verts.new((x, y, z1)) for x, y in poly1]
        faces = [bm.faces.new(lo), bm.faces.new(hi)]
        for i in range(n):
            j = (i + 1) % n
            faces.append(bm.faces.new([lo[i], lo[j], hi[j], hi[i]]))
        bmesh.ops.recalc_face_normals(bm, faces=faces)
        return []
    return b


def prism_x(poly, x0, x1):
    """A prism along X over a convex polygon in the side plane ((y, z) points), from x0 to x1."""
    def b(bm, segs):
        n = len(poly)
        lo = [bm.verts.new((x0, y, z)) for y, z in poly]
        hi = [bm.verts.new((x1, y, z)) for y, z in poly]
        faces = [bm.faces.new(lo), bm.faces.new(hi)]
        for i in range(n):
            j = (i + 1) % n
            faces.append(bm.faces.new([lo[i], lo[j], hi[j], hi[i]]))
        bmesh.ops.recalc_face_normals(bm, faces=faces)
        return []
    return b


def torus(center, R, r, axis="Z", sides=8, segs_scale=1.0, min_segs=8):
    """A ring of round bar about an axis through center (R its radius, r its bar's), its faces smooth and facing out."""
    def b(bm, segs):
        n = max(min_segs, int(segs * segs_scale))
        k = sides if segs >= LEVELS[0] else min(sides, 4)
        rings = []
        for i in range(n):
            a = 2 * math.pi * i / n
            rings.append([bm.verts.new(((R + r * math.cos(2 * math.pi * j / k)) * math.cos(a), (R + r * math.cos(2 * math.pi * j / k)) * math.sin(a),
                                        r * math.sin(2 * math.pi * j / k))) for j in range(k)])
        smooth = []
        for i in range(n):
            ra, rb = rings[i], rings[(i + 1) % n]
            for j in range(k):
                smooth.append(bm.faces.new((ra[j], rb[j], rb[(j + 1) % k], ra[(j + 1) % k])))
        place(bm, [v for ring in rings for v in ring], center, axis)
        return smooth
    return b


GLOW_UV_REACH = 0.01                 # (a glow face's UVs at most this far from the middle)


def glow_uv(bm):
    """A glowing part's UVs: projected by its faces' facing (as the forges' box_uv), but all within a few texels of the
    light-bulb glow texture's bright middle (GLOW_UV): each face about its own middle, held within GLOW_UV_REACH of it."""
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
            l[uv].uv = (cu + max(-GLOW_UV_REACH, min(GLOW_UV_REACH, (u - mu) * s)), cv + max(-GLOW_UV_REACH, min(GLOW_UV_REACH, (v - mv) * s)))


def is_glow(material_name):
    """Is a material (its name in Blender: the slot, a suffix after '_' or '.' allowed) one of the glowing slots?"""
    base = material_name.split(".")[0]
    return any(base == g or base.startswith(g + "_") for g in GLOW_MATERIALS)


def glow_uv_object(o):
    """An imported object's glowing faces (the game's gyroscope's trims, painted glow) mapped as glow_uv: their own
    UVs were into the game's decal atlas. Returns how many faces."""
    slots = {i for i, sl in enumerate(o.material_slots) if sl.material and is_glow(sl.material.name)}
    if not slots or not o.data.uv_layers:
        return 0
    uv = o.data.uv_layers.active or o.data.uv_layers[0]
    cu, cv, s = GLOW_UV
    n = 0
    for p in o.data.polygons:
        if p.material_index not in slots:
            continue
        ax = max(range(3), key=lambda i: abs(p.normal[i]))
        for li in p.loop_indices:
            co = o.data.vertices[o.data.loops[li].vertex_index].co
            u, v = [(co.y, co.z), (co.x, co.z), (co.x, co.y)][ax]
            uv.data[li].uv = (cu + u * s, cv + v * s)
        n += 1
    return n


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


def decal_mesh(faces):
    """One of the game's decal pieces laid on a face (ftdecal.lay: its corners and their atlas UVs), with its own UVs."""
    def b(bm, segs):
        uv = bm.loops.layers.uv.verify()
        for poly in faces:
            f = bm.faces.new([bm.verts.new(p) for p, _ in poly])
            for l, (_, t) in zip(f.loops, poly):
                l[uv].uv = t
        return []
    b.own_uv = True
    return b


def level_of(segs):
    """Which of the game's terminal's levels a forge level shows (by its round things' segments)."""
    return LEVELS.index(segs) if segs in LEVELS else len(LEVELS)


def _decal(decals, out, name, key, at, normal, right=None, part="base", piece="Fracture_02", scale=1.0):
    """One of the game's decals on a face at at, facing normal, its print's right along right (None: upright, read from
    outside): the nearest level only."""
    n = Vector(normal)
    p = ftdecal.get(decals, key)
    out.append((name, decal_mesh(ftdecal.lay(p, at, n, Vector(right) if right is not None else Vector((0, 0, 1)).cross(n), scale)),
                p["mat"], part, piece, 0, None, 0))


def housing_decals(decals, r, specs, part="s2", piece="Fracture_04"):
    """The game's decals round a round housing r round, along the Y axis (a cannon's head). specs: (name, key, angle, y)
    each: the piece's middle at y along the housing, angle degrees round it (0: +x, 90: the crown, +z), laid flat on it,
    its long side along the housing (a flat piece on a curve: the narrow side across it keeps its edges within a couple
    of millimetres of the surface), its print upright seen from that side (its right toward +y on the +x side, -y on the
    -x side; a fifth item overrides it: chevrons pointing ahead on both sides). The nearest level only. Returns the
    parts, as _decal makes them."""
    out = []
    for spec in specs:
        name, key, angle, y = spec[:4]
        a = math.radians(angle)
        n = (math.cos(a), 0.0, math.sin(a))
        right = spec[4] if len(spec) > 4 else (0.0, 1.0 if n[0] >= 0 else -1.0, 0.0)
        _decal(decals, out, name, key, (r * n[0], y, r * n[2]), n, right, part, piece)
    return out


# (round a barrel between its rings: at each angle (0: +x, 90: the crown) the first of its decals that fits the stretch)
BARREL_KIT = ((90, ("chevrons",)),
              (40, ("label_hv_hazard", "label_serial", "label_barcode", "label_mainframe_small", "plate_metal")),
              (140, ("label_serial", "label_caution", "label_barcode", "slot_dark", "screw")),
              (0, ("slot_dark", "screw")), (180, ("slot_dark", "screw")),
              (320, ("label_barcode", "label_mainframe_small", "screw")),
              (220, ("label_mainframe_small", "label_barcode", "plate_metal")))


def barrel_decals(decals, r, stretches, scale=1.0, prefix="DecalBarrel", part="s2", piece_at=lambda y: "Fracture_04", kit=BARREL_KIT,
                  sag=0.0023, margin=0.004):
    """The game's decals round a barrel r round along the Y axis: in each free stretch along it ((from, to), between its
    rings), at each of the kit's angles (every other stretch mirrored), the first decal whose long side fits along it
    (margin clear at each end) and whose short side lies within sag of the curve (both times scale: a barrel built small
    and scaled up after keeps the game's sizes); its long side along the barrel, its print upright from outside, chevrons
    pointing ahead. The nearest level only. Returns the parts, as _decal makes them."""
    out = []
    for i, (y0, y1) in enumerate(stretches):
        y, room = (y0 + y1) / 2, y1 - y0 - 2 * margin
        for j, (angle, keys) in enumerate(kit):
            a = math.radians(angle if i % 2 == 0 else 180 - angle)
            n = (math.cos(a), 0.0, math.sin(a))
            for key in keys:
                w, h = ftdecal.get(decals, key)["size"]
                tall = h > w
                along, across = (h, w) if tall else (w, h)
                if along * scale > room or (across * scale / 2) ** 2 / (2 * r) > sag * scale:
                    continue
                right = (math.sin(a), 0.0, -math.cos(a)) if tall else (0.0, 1.0, 0.0) if key == "chevrons" else (0.0, 1.0 if n[0] >= 0 else -1.0, 0.0)
                _decal(decals, out, f"{prefix}{i}_{j}", key, (r * n[0], y, r * n[2]), n, right, part, piece_at(y), scale)
                break
    return out


# ------------------------------------------------------------------------------------------------------------- the stand
def stand(port, terminal, decals, pieces=("Fracture_01", "Fracture_02")):
    """The stand: the plinth with the game's conveyor port flush in its underside, its trim and bolts; the pedestal with
    its panels, the game's access terminal on its front and the game turrets' decals (the Ion Cannon's). Its top is
    PED_TOP (the rotating plate's or a pillar's foot). pieces: the plinth's and the pedestal's fracture pieces."""
    plinth_piece, ped_piece = pieces
    out = []

    def add(name, build, material, piece, keep, props=None, first=0):
        out.append((name, build, material, "base", piece, keep, props, first))

    # the plinth: its pocket cut to the port's outline (0.5 mm round it), up to just over the port's top; the port's face
    # flush with the underside, as the game's turret has it (from afar the plinth whole: no port, no pocket)
    hole = grown(port["outline"], 0.0005)
    top = port["top"] + 0.001
    for k, poly in enumerate(around(octagon(HALF, CHAMFER), hole)):
        add(f"Plinth{k}", prism(poly, 0.0, PLINTH_TOP), P, plinth_piece, 1)
    add("PlinthRoof", prism(hole, top, PLINTH_TOP), P, plinth_piece, 1)
    add("PlinthSolid", prism(octagon(HALF, CHAMFER), 0.0, PLINTH_TOP), P, plinth_piece, 3, first=2)
    add("Port", mesh_data(port["levels"]), "ConveyorsAtlas", plinth_piece, 1, props={"SECTION": "ConveyorBottom01"})
    add("PlinthTrim", prism(octagon(HALF - 0.05, CHAMFER - 0.02), PLINTH_TOP, TRIM_TOP, bottom=False), D, plinth_piece, 2)
    for k in range(8):   # (bolts round the trim)
        a = 2 * math.pi * k / 8
        add(f"PlinthBolt{k}", cyl((0.62 * math.cos(a), 0.62 * math.sin(a), TRIM_TOP + 0.006), 0.018, 0.012, segs_scale=0.0, min_segs=6), CH, plinth_piece, 0)

    # the pedestal, its corners dark, its top bevelled over a dark seam (as the Gatling Turret's stand's), a dark notched
    # band round its foot, recessed panels on its sides and back, chrome trims at the top of its corners
    add("Pedestal", pedestal(TRIM_TOP, PED_TOP - 0.055), P, ped_piece, 2)   # (under its bevel; the terminal's pocket in its front)
    add("PedestalSolid", prism(octagon(PED_HALF, PED_CHAMFER), TRIM_TOP, PED_TOP - 0.055, bottom=False), P, ped_piece, 3,
        first=3)   # (from afar: whole, as the terminal isn't there)
    for k in range(4):
        a = math.pi / 4 + k * math.pi / 2
        d = (PED_HALF - PED_CHAMFER / 2) * math.sqrt(2) + 0.012   # (on the corner's cut face)
        add(f"PedestalCorner{k}", obox((d * math.cos(a), d * math.sin(a), (TRIM_TOP + PED_TOP) / 2 - 0.02),
                                       (0.04, PED_CHAMFER * 1.2, PED_TOP - TRIM_TOP - 0.12), a), D, ped_piece, 1)
    add("PedestalSeam", prism(octagon(PED_HALF + 0.006, PED_CHAMFER + 0.0025), PED_TOP - 0.07, PED_TOP - 0.055), D, ped_piece, 1)
    add("PedestalBevel", loft(octagon(PED_HALF, PED_CHAMFER), PED_TOP - 0.055, octagon(PED_HALF - 0.045, PED_CHAMFER - 0.019), PED_TOP),
        P, ped_piece, 2)
    add("PedestalFoot", prism(octagon(PED_HALF + 0.01, PED_CHAMFER + 0.004), TRIM_TOP, TRIM_TOP + 0.05), D, ped_piece, 1)

    def on_face(face, t_, z, w, h, proud, out_=0.0):
        """A box on one of the pedestal's flat faces (+x, -x, +y, -y; out_: how far out its face is): t_ along it, z up."""
        n = PED_HALF + out_ + proud / 2
        return {"+x": box((n, t_, z), (proud, w, h)), "-x": box((-n, t_, z), (proud, w, h)),
                "+y": box((t_, n, z), (w, proud, h)), "-y": box((t_, -n, z), (w, proud, h))}[face]
    along = PED_HALF - PED_CHAMFER   # (each flat face: |t| up to this)
    zp0, zp1 = TRIM_TOP + 0.11, PED_TOP - 0.15   # (its recessed panels: their bottom and top)
    zm, hp = (zp0 + zp1) / 2, zp1 - zp0
    for f in ("+x", "-x", "+y", "-y"):
        for j, s in enumerate((-1, 1)):
            add(f"FootNotch{f}{j}", on_face(f, s * 0.16, TRIM_TOP + 0.025, 0.07, 0.022, 0.003, out_=0.01), P, ped_piece, 0)
            add(f"CornerSeam{f}{j}", on_face(f, s * (along - 0.025), (TRIM_TOP + 0.06 + PED_TOP - 0.08) / 2, 0.008, PED_TOP - 0.14 - TRIM_TOP, 0.003),
                D, ped_piece, 0)
        if f == "+y":   # (the front: the game's terminal; the game's decals round it)
            continue
        w = 0.40   # (a recessed panel: a raised frame in the block's paint round a dark plate)
        for j, (tt, zz, ww, hh) in enumerate(((0, zp1 - 0.007, w, 0.014), (0, zp0 + 0.007, w, 0.014),
                                              (-w / 2 + 0.007, zm, 0.014, hp), (w / 2 - 0.007, zm, 0.014, hp))):
            add(f"PanelFrame{f}{j}", on_face(f, tt, zz, ww, hh, 0.008), P, ped_piece, 0)
        add(f"PanelPlate{f}", on_face(f, 0, zm, w - 0.028, hp - 0.028, 0.003), D, ped_piece, 0)
    for k in range(4):   # (chrome trims at the top of its corners)
        a = math.pi / 4 + k * math.pi / 2
        dd = (PED_HALF - PED_CHAMFER / 2) * math.sqrt(2) + 0.016
        add(f"CornerTrim{k}", obox((dd * math.cos(a), dd * math.sin(a), PED_TOP - 0.10), (0.012, PED_CHAMFER * 0.9, 0.025), a), CH, ped_piece, 0)

    # the game's own decals (the Rocket and Gatling Turrets'), the nearest level only
    def stick(name, key, at, normal, right=None, piece=ped_piece, scale=1.0):
        _decal(decals, out, name, key, at, normal, right, "base", piece, scale)

    def ped(face, t_, z, out_=0.0):
        """A point on one of the pedestal's flat faces (+x, -x, +y, -y; t_ along it as on_face, z up) and its normal."""
        d = PED_HALF + out_
        return {"+x": ((d, t_, z), (1, 0, 0)), "-x": ((-d, t_, z), (-1, 0, 0)),
                "+y": ((t_, d, z), (0, 1, 0)), "-y": ((t_, -d, z), (0, -1, 0))}[face]
    # its front, round the terminal: "MAINFRAME" up its right, a barcode and an info plate on its left, the serial along
    # its foot, screws at its top corners, chevrons down at its bottom ones
    stick("DecalMainframe", "label_mainframe_tall", *ped("+y", -0.118, TERMINAL[1]))
    stick("DecalBarcode", "label_barcode", *ped("+y", 0.155, 0.625))
    stick("DecalPlate", "label_plate", *ped("+y", 0.155, 0.43))
    stick("DecalSerial", "label_serial", *ped("+y", 0.0, 0.295))   # (under the terminal's sill: 0.305 before the pocket)
    for j, s in enumerate((-1, 1)):
        stick(f"DecalScrewFront{j}", "screw", *ped("+y", s * 0.27, 0.765))
        for i, z in enumerate((0.335, 0.37)):
            stick(f"DecalChevron{j}{i}", "chevrons", *ped("+y", s * 0.255, z), right=(0, 0, -1))
    # its back: a vent grille on the recessed panel's plate, the high voltage warning over it, screws at the panel's
    # corners, the remote-operation label at its foot
    stick("DecalGrille", "grille", *ped("-y", 0.0, zm, out_=0.003))
    stick("DecalVoltage", "label_hv_supply", *ped("-y", 0.0, 0.755))
    stick("DecalRemote", "label_remote", *ped("-y", 0.0, 0.30))
    for j, (t_, z) in enumerate(((-0.245, 0.35), (0.245, 0.35), (-0.245, 0.69), (0.245, 0.69))):
        stick(f"DecalScrewBack{j}", "screw", *ped("-y", t_, z))
    # its sides: a dark polymer inset on each recessed panel's plate, a latch either side of it, a warning over it, a
    # marked strip under it
    for f, label in (("+x", "label_caution"), ("-x", "label_hv_hazard")):
        stick(f"DecalInset{f}", "inset_big", *ped(f, 0.0, zm, out_=0.003), scale=0.88)
        stick(f"DecalLabel{f}", label, *ped(f, 0.0, 0.755))
        stick(f"DecalStrip{f}", "strip_marked", *ped(f, 0.0, 0.30), scale=0.8)
        for j, s in enumerate((-1, 1)):
            stick(f"DecalLatch{f}{j}", "latch", *ped(f, s * 0.2525, zm))
    # the plinth: hazard stripes along the middle of each flat face, screws near its ends, a barcode on its back
    for f, n in (("+y", (0, 1, 0)), ("-y", (0, -1, 0)), ("+x", (1, 0, 0)), ("-x", (-1, 0, 0))):
        def plinth(t_, z, f=f, n=n):
            return ((t_, HALF, z) if f == "+y" else (t_, -HALF, z) if f == "-y" else (HALF, t_, z) if f == "+x" else (-HALF, t_, z)), n
        stick(f"DecalStripes{f}", "hazard_stripes", *plinth(0.0, PLINTH_TOP / 2), piece=plinth_piece)
        for j, s in enumerate((-1, 1)):
            stick(f"DecalScrewPlinth{f}{j}", "screw", *plinth(s * 0.45, PLINTH_TOP / 2), piece=plinth_piece)
        if f == "-y":
            stick("DecalBarcodePlinth", "label_barcode", *plinth(0.27, PLINTH_TOP / 2), piece=plinth_piece)
    # the game's own terminal (its case, trim and screen), sunk into its pocket in the pedestal's front: its front level
    # with the face (as the Gatling Turret's; it stood on the face in a raised surround)
    tx, tz = TERMINAL
    for k, (name, levels) in enumerate(sorted(terminal.items())):
        add(f"Terminal{k}", ftforge.mesh_levels(ftforge.placed(levels, (tx, PED_HALF - ftforge.TERMINAL_SIZE[2], tz)), level_of),
            name, ped_piece, 2, props={"SECTION": ftforge.TERMINAL_SECTION})
    return out


def terminal_pocket():
    """The terminal's pocket in the pedestal's front: x from, to; the sill's lip at the face (z), its foot at the
    pocket's back (z), the pocket's top (z); its depth from the face."""
    gap, over, drop, deep = TERMINAL_POCKET
    (tx, tz), (tw, th) = TERMINAL, ftforge.TERMINAL_SIZE[:2]
    return tx - tw / 2 - gap, tx + tw / 2 + gap, tz - th / 2 - drop, tz - th / 2 - 0.005, tz + th / 2 + over, deep


def terminal_middle():
    """The middle of the game's access terminal in the pedestal's front (its dummy's place): sunk in, its front level
    with the face."""
    return TERMINAL[0], PED_HALF - ftforge.TERMINAL_SIZE[2] / 2, TERMINAL[1]


def pedestal(z0, z1):
    """The pedestal's octagon from z0 to z1 (open below, as it stands on the trim), the terminal's pocket cut into its
    front (+y) face: the face round the pocket's mouth, the pocket's sides, the sill sloping in from its lip at the face
    to its foot at the pocket's back, its top and back. One mesh, its corners shared (no cracks)."""
    x0, x1, lip, foot, top, deep = terminal_pocket()

    def b(bm, segs):
        poly = octagon(PED_HALF, PED_CHAMFER)
        n = len(poly)
        lo = [bm.verts.new((x, y, z0)) for x, y in poly]
        hi = [bm.verts.new((x, y, z1)) for x, y in poly]
        y, yb = PED_HALF, PED_HALF - deep

        def v(x, yy, z):
            return bm.verts.new((x, yy, z))
        bl, br, tl, tr = v(x0, y, z0), v(x1, y, z0), v(x0, y, z1), v(x1, y, z1)          # (the face's edges, under and over the mouth)
        m00, m10, m01, m11 = v(x0, y, lip), v(x1, y, lip), v(x0, y, top), v(x1, y, top)   # (the pocket's mouth)
        b00, b10, b01, b11 = v(x0, yb, foot), v(x1, yb, foot), v(x0, yb, top), v(x1, yb, top)   # (its back)
        front = 4   # (octagon()'s edge from (h - c, h) to (-h + c, h): the +y face, x from +a to -a)
        bm.faces.new(hi[:front + 1] + [tr, tl] + hi[front + 1:])   # (its top under the bevel, the face's corners on its edge)
        for i in range(n):
            if i != front:
                j = (i + 1) % n
                bm.faces.new([lo[i], lo[j], hi[j], hi[i]])
        # the face round the mouth (each piece clockwise seen from the front: facing +y)
        bm.faces.new([tr, hi[front], lo[front], br, m10, m11])           # (+x of the mouth)
        bm.faces.new([hi[front + 1], tl, m01, m00, bl, lo[front + 1]])   # (-x of the mouth)
        bm.faces.new([m00, m10, br, bl])                                 # (under it)
        bm.faces.new([tl, tr, m11, m01])                                 # (over it)
        # the pocket, each face facing into it: its sides, its sill (up and out), its top (down), its back (out)
        bm.faces.new([m00, m01, b01, b00])
        bm.faces.new([m10, b10, b11, m11])
        bm.faces.new([m00, b00, b10, m10])
        bm.faces.new([m01, m11, b11, b01])
        bm.faces.new([b00, b01, b11, b10])
        return []
    return b


# ------------------------------------------------------------------------------------------------- the rotating plate
def rotator(z0=PED_TOP, pieces=("Fracture_02", "Fracture_03"), glow_foot=True):
    """The rotating plate from z0 (the pedestal's top, or a pillar's): a dark bearing ring (base), a glowing ring round
    its foot (the base's glow, lit by the game; glow_foot), the turntable on it with a chrome bar round it (S1). pieces:
    the bearing's and the turntable's fracture pieces."""
    h = heights(z0)
    bp, tp = pieces
    out = [("Bearing", tube((0, 0, (z0 + h["bearing_top"]) / 2), BEARING_R, 0.20, BEARING_H), D, "base", bp, 2, None, 0)]
    if glow_foot:
        out.append(("BearingGlow", annulus((0, 0, z0 + 0.001), BEARING_R + 0.035, BEARING_R + 0.005), LIT, "base", bp, 1, None, 0))
    out.append(("Turntable", cyl((0, 0, (h["bearing_top"] + h["table_top"]) / 2), TURNTABLE_R, TURNTABLE_H, segs_scale=0.75), P, "s1", tp, 3, None, 0))
    out.append(("TurntableBar", torus((0, 0, (h["bearing_top"] + h["table_top"]) / 2), TURNTABLE_R + 0.008, TABLE_BAR, sides=8, segs_scale=1.0),
                CH, "s1", tp, 1, None, 0))
    return out


# ------------------------------------------------------------------------------------------------------------- the yoke
def arm_profile(h):
    """An arm's side outline ((y, z), round it): its pillar from the deck, flaring forward and back at 45 degrees into the
    upright round the hub, the upright's top cut back at the front and the back (the Gatling's arms' angular steps)."""
    f, up, cf, cr = FINGER
    top = h["pivot"] + up
    b0, deck = h["arm_b0"], h["deck_top"]
    return [(PILLAR[0], deck), (PILLAR[1], deck), (PILLAR[1], b0 - 0.03), (f, b0 - 0.03 + f - PILLAR[1]),
            (f, top - cf), (f - 0.8 * cf, top), (-f + cr, top), (-f, top - cr), (-f, b0 + 0.01),
            (PILLAR[0], b0 + 0.01 - (-PILLAR[0] - f))]


def arm_body(side, h):
    """An arm (side +-1) as one solid, its side outline (arm_profile) through its thickness; at the nearest level its
    upright edges chamfered (EDGE), outside and in, as the Gatling's arms' are: it reads angular, not a box."""
    prof = arm_profile(h)
    xi, xo = side * (ARM_X - ARM_T / 2), side * (ARM_X + ARM_T / 2)

    def b(bm, segs):
        if segs < LEVELS[0]:
            lo, hi = sorted((xi, xo))
            return prism_x(prof, lo, hi)(bm, segs)
        front = [prof[i] for i in (1, 2, 3, 4, 5)]   # (its front and back edges, bottom to top)
        back = [prof[i] for i in (0, 9, 8, 7, 6)]

        def at(chain, z):
            # (the rings' heights are rounded to 6 places, the chain's aren't: the deck's height a hair over its rounded
            # one fell through every span to the top's corner, so the pillar's foot was its top's width, its front and
            # back slanting up from it, the X-braces and the chrome panel past its back. Heights within a hair of a
            # span's end now count as in it, and under the chain's foot as its foot)
            if z <= chain[0][1] + 1e-6:
                return chain[0][0]
            for (ya, za), (yb, zb) in zip(chain, chain[1:]):
                if za - 1e-6 <= z <= zb + 1e-6:
                    return ya if zb - za < 1e-9 else ya + (yb - ya) * min(1.0, max(0.0, (z - za) / (zb - za)))
            return chain[-1][0]
        co, ci = EDGE
        rings = []
        for z in sorted({round(z, 6) for _, z in prof}):
            r, f = at(back, z), at(front, z)
            pts = [(xi, r + ci), (xi + side * ci, r), (xo - side * co, r), (xo, r + co), (xo, f - co), (xo - side * co, f),
                   (xi + side * ci, f), (xi, f - ci)]
            rings.append([bm.verts.new((x, y, z)) for x, y in pts])
        faces = [bm.faces.new(rings[0]), bm.faces.new(rings[-1])]
        n = len(rings[0])
        for a, c in zip(rings, rings[1:]):
            for i in range(n):
                j = (i + 1) % n
                faces.append(bm.faces.new((a[i], a[j], c[j], c[i])))
        bmesh.ops.recalc_face_normals(bm, faces=faces)
        return []
    return b


def yoke(decals, glow, z0=PED_TOP, piece="Fracture_03"):
    """The yoke on the turntable (S1), as the game's Gatling Turret's mount is built: a deck in the block's paint over a
    dark bumper, a dark floor between the arms, chamfered shoulder blocks at its front corners and low blocks at its back
    ones; two arms (arm_body), the turret's glow (glow: its turning
    parts' glowing material) down its front; a chrome hub flush on each upright's top over the axis; finer pieces and the
    game's decals at the nearest level. z0: the rotating plate's foot (heights)."""
    h = heights(z0)
    out = []
    tt, deck_top, pivot, b0, b1 = h["table_top"], h["deck_top"], h["pivot"], h["arm_b0"], h["arm_top"]

    def add(name, build, material, keep, props=None, first=0):
        out.append((name, build, material, "s1", piece, keep, props, first))

    def stick(name, key, at, normal, right=None, scale=1.0):
        _decal(decals, out, name, key, at, normal, right, "s1", piece, scale)



    # the deck over a dark bumper band round its foot, the two flush: a disc on the turntable, round as it is, 1.5 cm in
    # from its edge (a square step round it)
    add("Deck", round_prism(DECK_R, tt + 0.038, deck_top, bottom=False), P, 3)
    add("Bumper", round_prism(DECK_R, tt - 0.004, tt + 0.038), D, 3)
    add("Floor", box((0, 0.02, deck_top + 0.003), (2 * ARM_INNER - 0.02, 0.36, 0.006)), D, 1)
    # the shoulder blocks at the deck's front corners, their front-top cut
    x0, x1, y0, y1, hh = SHOULDER
    top = deck_top + hh
    shoulder = [(y0, deck_top), (y1, deck_top), (y1, top - 0.07), (y1 - 0.07, top), (y0 + 0.03, top), (y0, top - 0.03)]
    rx0, rx1, ry0, ry1, rh = REAR
    rtop = deck_top + rh
    rear = [(ry0, deck_top), (ry1, deck_top), (ry1, rtop), (ry0 + 0.035, rtop), (ry0, rtop - 0.035)]
    f, _, cf, cr = FINGER
    for side in (-1, 1):
        x, out_x = side * ARM_X, side * (ARM_X + ARM_T / 2)
        lo, hi = sorted((side * x0, side * x1))
        add(f"Shoulder{side}", prism_x(shoulder, lo, hi), P, 2)
        for j, by in enumerate((y0 + 0.06, y1 - 0.11)):
            add(f"ShoulderBolt{side}{j}", cyl((side * (x0 + x1) / 2, by, top + 0.003), 0.011, 0.008, segs_scale=0.0, min_segs=6), CH, 0)
        lo, hi = sorted((side * rx0, side * rx1))
        add(f"Rear{side}", prism_x(rear, lo, hi), P, 2)
        # the arm, one piece from the deck to the hub (its glowing strip down its front, and the glowing slits on its
        # shoulders, gone)
        add(f"Arm{side}", arm_body(side, h), P, 3)
        # its hub flush on the upright's top: a dark ring round a chrome bearing, a dark collar round the spindle
        add(f"HubRing{side}", tube((out_x + side * 0.015, 0, pivot), HUB_R, HUB_R - 0.028, 0.03, axis="X", inner=False, segs_scale=0.5), D, 1)
        add(f"HubBearing{side}", cyl((out_x + side * 0.01, 0, pivot), HUB_R - 0.026, 0.02, axis="X", segs_scale=0.5), CH, 1)
        add(f"HubCollar{side}", tube((out_x + side * 0.023, 0, pivot), 0.038, 0.022, 0.026, axis="X", inner=False, segs_scale=0.25), D, 0)
        add(f"HubSpindle{side}", cyl((out_x + side * 0.026, 0, pivot), 0.02, 0.04, axis="X", segs_scale=0.25), CH, 0)
        # finer, cut away (the nearest level only): hips round the pillar's foot, chrome bolts round the hub's ring, a dark
        # seam across the upright where it flares and small dark plates under the hub, a dark plate on its inside round a
        # head's boss, a dark channel down the pillar's front, a seam on its top and vents on its back, a chrome panel on
        # the rear block (the bolts at the pillar's panel's corners gone)
        hip = [(PILLAR[0] - 0.035, deck_top), (PILLAR[1] + 0.035, deck_top), (PILLAR[1] + 0.035, deck_top + 0.07),
               (PILLAR[1] - 0.005, deck_top + 0.12), (PILLAR[0] + 0.005, deck_top + 0.12), (PILLAR[0] - 0.035, deck_top + 0.07)]
        lo, hi = sorted((side * (ARM_X - ARM_T / 2), side * (ARM_X + ARM_T / 2 + 0.015)))
        add(f"Hip{side}", prism_x(hip, lo, hi), P, 0)
        for j in range(6):
            a = math.pi / 6 + j * math.pi / 3
            add(f"HubBolt{side}{j}", cyl((out_x + side * 0.032, 0.091 * math.cos(a), pivot + 0.091 * math.sin(a)), 0.007, 0.004, axis="X",
                                         segs_scale=0.0, min_segs=6), CH, 0)
        add(f"FlareSeam{side}", box((out_x + side * 0.0015, 0.0, b0 + 0.06), (0.003, 2 * (f - EDGE[0]) - 0.012, 0.006)), D, 0)
        # the game's own decals on the arm: dark polymer insets on the upright under the hub, the "A2" tag on the hip (as on
        # the Gatling's yoke), "MAINFRAME" up the pillar's front, chevrons on the shoulder's front, a slot across the rear
        # block's back
        for j, yy in enumerate((-0.07, 0.07)):
            stick(f"DecalArmInset{side}{j}", "inset_small", (out_x, yy, b0 + 0.088), (side, 0, 0), scale=0.85)
        stick(f"DecalA2{side}", "label_a2", (side * (ARM_X + ARM_T / 2 + 0.015), -0.06, deck_top + 0.035), (side, 0, 0))
        stick(f"DecalPillar{side}", "label_mainframe_small", (side * (ARM_X - 0.035), PILLAR[1], deck_top + 0.20), (0, 1, 0))
        stick(f"DecalShoulder{side}", "chevrons", (side * (x0 + x1) / 2, y1, deck_top + 0.035), (0, 1, 0), right=(0, 0, -1))
        stick(f"DecalRear{side}", "slot_dark", (side * (rx0 + rx1) / 2, ry0, deck_top + 0.03), (0, -1, 0), right=(0, 0, 1), scale=0.9)
        inner = side * ARM_INNER
        plate = [(-f + 0.02, b0 + 0.05), (f - 0.02, b0 + 0.05), (f - 0.02, b1 - cf - 0.01), (f - 0.8 * cf - 0.01, b1 - 0.02),
                 (-f + cr + 0.01, b1 - 0.02), (-f + 0.02, b1 - cr - 0.01)]
        lo, hi = sorted((inner, inner - side * 0.004))
        add(f"HeadPlateIn{side}", prism_x(plate, lo, hi), D, 0)
        add(f"PillarChannel{side}", box((x, PILLAR[1] + 0.002, (deck_top + 0.12 + b0 - 0.045) / 2), (0.04, 0.004, b0 - 0.045 - deck_top - 0.12)), D, 0)
        add(f"HeadTopSeam{side}", box((x, (f - 0.8 * cf - f + cr) / 2, b1 + 0.0015), (ARM_T - 0.03, (f - 0.8 * cf) - (cr - f) - 0.02, 0.003)), D, 0)
        add(f"RearChrome{side}", box((side * (rx1 + 0.001), (ry0 + ry1) / 2, deck_top + 0.05), (0.002, 0.065, 0.06)), CH, 0)
        # (no vents on the upright's back)
    # hazard stripes across the deck's front, between the shoulders (the game's own decal), read from in front
    stick("DecalDeckStripes", "hazard_stripes", (0.0, DECK[1] - 0.05, deck_top), (0, 0, 1), right=(-1, 0, 0))
    # chrome rivets round the bumper's middle, evenly spaced: 12, every 30 degrees from 15 (a pair either side of its
    # front), each on the middle of one of its flat faces at both levels they are in (36 faces up close, their middles at
    # 5 + 10k degrees; 12 after, at 15 + 30k). Bolts at the deck's corners
    for k in range(12):
        add(f"BumperRivet{k}", rivet(math.radians(15 + 30 * k), tt + 0.017), CH, 1)
    # (no bolts at the deck's corners, Screenshots/6785.jpg, with the upright's vents)
    return out


# ----------------------------------------------------------------------------------------------- outlines, checks, collision
def outline_stand():
    """The stand's last detail level: plain boxes (name, center, size): the plinth, the pedestal (to its top)."""
    return [("OutlinePlinth", (0, 0, TRIM_TOP / 2), (1.4, 1.4, TRIM_TOP)),
            ("OutlinePedestal", (0, 0, (TRIM_TOP + PED_TOP) / 2), (0.9, 0.9, PED_TOP - TRIM_TOP))]


def outline_yoke(z0=PED_TOP):
    """The rotating plate's and yoke's last detail level: plain boxes (name, center, size): the bearing (base), the
    turntable and the arms (S1)."""
    h = heights(z0)
    return {"bearing": ("OutlineBearing", (0, 0, (z0 + h["bearing_top"]) / 2), (0.84, 0.84, BEARING_H)),
            "turntable": ("OutlineTurntable", (0, 0, (h["bearing_top"] + h["table_top"]) / 2), (0.88, 0.88, TURNTABLE_H)),
            "yoke": ("OutlineYoke", (0, 0, (h["table_top"] + h["arm_top"]) / 2), (2 * ARM_X + ARM_T, ARM_D, h["arm_top"] - h["table_top"]))}


def below(z0=PED_TOP):
    """What a head tipping about its axis must clear (its turret's elevation limits: the forges' reach()): the turntable
    (radius, top: 0.5 cm round its edge) and the yoke's boxes under it (|x| from, to; y from, to; top): the deck, the
    shoulders, the rear blocks, the hips."""
    h = heights(z0)
    deck_top = h["deck_top"]
    disc = (TURNTABLE_R + 0.005, h["table_top"])
    boxes = [
        (0.0, DECK_R + 0.03, -DECK_R - 0.03, DECK_R + 0.03, deck_top),   # (the round deck, in its square)
        (SHOULDER[0] - 0.03, SHOULDER[1] + 0.03, SHOULDER[2] - 0.03, SHOULDER[3] + 0.03, deck_top + SHOULDER[4]),
        (REAR[0] - 0.03, REAR[1] + 0.03, REAR[2] - 0.03, REAR[3] + 0.03, deck_top + REAR[4]),
        (ARM_X - ARM_T / 2 - 0.03, ARM_X + ARM_T / 2 + 0.045, PILLAR[0] - 0.065, PILLAR[1] + 0.065, deck_top + 0.12),
    ]
    return disc, boxes


def stand_collision():
    """The stand's collision shapes: (name, polygon, z0, z1): the plinth to its trim's top, the pedestal to its top."""
    return [("Plinth", octagon(HALF, CHAMFER), 0.0, TRIM_TOP), ("Pedestal", octagon(PED_HALF, PED_CHAMFER), TRIM_TOP, PED_TOP)]


def layout_values():
    """What the turrets' layouts take from the stand: the conveyor port's dummy, the terminal's place and size, the half
    width the grid's cells are counted over."""
    return {"conveyor": list(CONVEYOR), "terminal": list(terminal_middle()),
            "terminal_size": list(ftforge.TERMINAL_SIZE[:2]), "half": HALF}


# ------------------------------------------------------------------------------------------------- the detail levels
def material_limit(edge, lod, lods, fractured):
    """The Mod SDK's most materials for a model's LOD by its longest edge (ModelLimitsChecker.GetMaxMaterialCount; as
    turretbase.material_limit): its last LOD 1, a fractured model 32, over 2 m 18/18/12/7, 0.5 to 2 m 8/8/6/4, smaller 4/3."""
    if lod == lods - 1:
        return 1
    if fractured:
        return 32
    row = (18, 18, 12, 7, 1) if edge > 2 else (8, 8, 6, 4, 1) if edge >= 0.5 else (4, 3, 1)
    return row[min(lod, len(row) - 1)]



NO_BOX_FLOOR = 120   # (the fewest triangles a last LOD without the outline box may have: fewer is a box of its own)

def no_box(chosen, counts, far):
    """A model's levels (indices into counts, far the outline) without the outline at the end: the coarsest real level coarser
    than the one before it there instead (or nothing, the one before the last). (the model's meta then unlocks the SDK's
    limits.) Returns the levels and whether they changed."""
    if len(chosen) < 2 or chosen[-1] != far:
        return chosen, False
    prev = chosen[-2]
    for level in range(far - 1, prev, -1):
        if 0 < counts[level] < counts[prev]:
            return chosen[:-1] + [level], True
    return chosen[:-1], True

def richer_levels(build, ranks, far, limits, size, fractured, extra=False, extra_materials=None, no_box=None):
    """Each LOD's level of a forged model: (rank, segs) pairs, rank the forge's level whose parts it has (a part is in the
    ranks up to its keep), segs the level whose round things' segments it takes (never finer than its rank's), (far, far)
    the outline. LOD0 is (0, 0); each further LOD the most triangles under the Mod SDK's limit for it (limits), fewer than
    the LOD before's, no more parts and no finer segments, its materials within the SDK's (material_limit); the last the
    outline when it fits. build(rank, segs): the level's objects. size: the model's (its longest edge: the materials).
    extra: one more LOD before the outline, at most a third of the last but one's limit (the game's turrets' last LOD but
    one: 84 to 246 triangles), its meta unlocking the SDK's LOD count and triangles: the outline twice as far off, as the
    game's own turrets' last LOD (a baked texture on a few triangles) is, unless no level fits it (a glow model, its parts
    at every level: as before); and from LOD2 on each LOD may keep up to 55% of the LOD before's (the SDK's limit for it,
    when more: the Gatling Turret's gun steps 11714, 3590, 1560, 246, 8; the Photon's could only go 2256 to 136 within the
    SDK's 552, its next level 878; the Railgun's 1900 to 104, its next 1010). extra_materials: the extra LOD's most
    materials, when it comes after the SDK's own last but one (a model with five LODs already, whose sixth row says 1: the
    5 m fixed guns); None: the SDK's row. no_box (with extra): no outline at all, the last LOD the fewest triangles of a
    real level (its meta unlocks the SDK's triangles and materials), so the model keeps its shape however far off. Returns
    the pairs and each level built's (triangles, materials)."""
    if no_box is None:
        no_box = extra
    stats = {}

    def stat(key):
        if key not in stats:
            objs = build(*key)
            stats[key] = (sum(len(p.vertices) - 2 for o in objs for p in o.data.polygons),
                          len({s.material.name for o in objs for s in o.material_slots if s.material}))
        return stats[key]
    keys = [(r, s) for r in range(ranks) for s in range(r, ranks)] + [(far, far)]
    lims = list(limits[1:])
    extra_at = None
    if extra and lims:
        lims.insert(len(lims) - 1, max(64, (limits[-2] if len(limits) > 1 else limits[0]) // 3))
        extra_at = len(lims) - 1   # (its LOD)
    edge = max(size)
    chosen = [(0, 0)]
    stat((0, 0))
    for lod, limit in enumerate(lims, 1):
        last = lod == len(lims)
        pr, ps = chosen[-1]
        before = stats[chosen[-1]][0]
        if extra and lod >= 2 and not last:
            limit = max(limit, int(before * 0.55))

        def fits(key):
            n, m = stat(key)
            mats = extra_materials if lod == extra_at and extra_materials else material_limit(edge, lod, len(lims) + 1, fractured)
            return 0 < n <= limit and n < before and m <= mats
        if last and no_box:   # (the coarsest real level, if any is coarser than the LOD before's: else that one is the last)
            real = [k for k in keys if k != (far, far) and k[0] >= pr and k[1] >= ps and k != (pr, ps) and NO_BOX_FLOOR <= stat(k)[0] < before]
            if real:   # (none of at least NO_BOX_FLOOR triangles: the LOD before stays the last - a coarser one was a box itself:
                #        the stand's 50, the Ion's and Railgun's guns' 92 and 96)
                chosen.append(min(real, key=lambda k: stats[k][0]))
            continue
        if last and fits((far, far)):
            chosen.append((far, far))
            continue
        best = None
        for key in keys:
            if key[0] < pr or key[1] < ps or key == (pr, ps) or (key == (far, far) and not last) or not fits(key):
                continue
            if best is None or stats[key][0] > stats[best][0]:
                best = key
        if best is None and lod == extra_at:   # (no level for the extra LOD: the outline next, as before)
            continue
        if best is None:
            raise SystemExit(f"forge: no level under {limit} triangles for LOD{lod} (levels built: {stats}; the SDK's {limits})")
        chosen.append(best)
    return chosen, stats
