# Forges the Ship Warper: a 0.5 m block of Grid Robotics' own design (sdkmod/GridRobotics/Assets/ShipWarper), the warp
# anchor of a ship (the Ship Warp beacons call the ship it is on: Game/ShipWarp.cs).
#
#   blender --background --factory-startup --python tools/shipwarper/forge_ship_warper.py -- sdkmod/GridRobotics/Assets/ShipWarper
#
# A small Teleporter in its style: a painted base with chamfered top edges and a dark band round it, a dark deck on top,
# chrome bolts in its corners; on the deck a glowing emitter ring between chrome rims, four chrome coil posts round it with
# glowing tips, and in the middle a glass dome over a glowing core. Its glow is the light block's (EmissiveColorable: the
# block underneath is the game's Interior Light, make_ship_warper.py) and takes the colour set on its control panel. Its
# top (+Z here, the block's up) is the way the ship faces up when it warps in.
#
# Detail levels: the Mod SDK's limits for a 0.5 m model (TRI_LIMITS; the broken and damaged models' FRACTURED_LIMITS times
# as high), each LOD the most detailed of the forge's levels under its limit.
#
# Writes:
#   ShipWarper*.fbx            the block's own model -> ShipWarper_collision.gltf (the whole cube, its faces mount faces)
#   ShipWarper_Fractured*.fbx, ShipWarper_Deformed*.fbx  in 2 pieces: Fracture_01 the base, Fracture_02 the emitter
#   ShipWarper_200.png         the build menu icon
#   tools/shipwarper/layout.json  what make_ship_warper.py needs
# Coordinates: Blender Z up, +Y the block's front, metres, the block's centre at the origin; block space is (x, z, -y).
import bpy, bmesh, sys, os, json, math, struct, base64
from mathutils import Vector, Matrix, noise

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
OUT = os.path.abspath(argv[0] if argv else ".")
LAYOUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "layout.json")
os.makedirs(OUT, exist_ok=True)
STEM = "ShipWarper"

H = 0.25                  # half the block (0.5 m: 2 cells of the 0.25 m grid each way)
DECK = -0.04              # the base's top: the dark deck from here
DECK_T = 0.012
RING = (0.165, 0.016)     # the emitter ring: its radius, its tube's radius
RING_Z = DECK + DECK_T + 0.018
DOME_R = 0.105            # the glass dome over the core
CORE = (0.045, 0.10)      # the glowing core: radius, height
POST = (0.205, 0.012, 0.17)   # the coil posts: how far out (diagonal), radius, height over the deck
LIGHT_Z = DECK + DECK_T + 0.06   # the point light: in the dome
INTACT = "Fracture_03"
PIECES = ["Fracture_01", "Fracture_02"]
CRITICAL = ["Fracture_01", "Fracture_02"]
PIECE_BOX = {"Fracture_01": ((-H, -H, -H), (H, H, DECK + DECK_T)), "Fracture_02": ((-0.23, -0.23, DECK + DECK_T), (0.23, 0.23, H))}
LEVELS = [(32, 0), (16, 1), (8, 2), (6, 3)]   # (round segments, what's kept: 0 all, 1 no bolts or coils, 2 no vents or feet, 3 the base,
#                                               ring, core and dome)
FAR = len(LEVELS)                             # (and after them, the plain cube)
TRI_LIMITS = [12000, 2000, 400, 32]           # the Mod SDK's triangle limits for a 0.5 m model (ModelLimitsChecker)
FRACTURED_LIMITS = 1.834
P, D, CH, GLOW, GLASS = "PaintedMetalColorable", "PaintedMetalDarker", "Chrome", "EmissiveColorable", "WindowGlass"
COLOURS = {P: (0.46, 0.48, 0.50, 1), D: (0.12, 0.125, 0.13, 1), CH: (0.8, 0.8, 0.82, 1), GLOW: (0.35, 0.75, 1.0, 1), GLASS: (0.6, 0.8, 0.9, 0.3)}


def mat(name):
    m = bpy.data.materials.get(name)
    if m is None:
        m = bpy.data.materials.new(name)
        m.diffuse_color = COLOURS.get(name, (0.5, 0.5, 0.5, 1))
    return m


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


def bolt(center, r=0.008, h=0.005):
    def b(bm, segs):
        geom = bmesh.ops.create_cone(bm, cap_ends=True, cap_tris=False, segments=6, radius1=r, radius2=r, depth=h)
        bmesh.ops.translate(bm, vec=Vector(center) + Vector((0, 0, h / 2)), verts=geom["verts"])
    return b


# ------------------------------------------------------------------------------------------------------------ the design
class C:
    def __init__(self, name, build, material, piece, keep):
        self.name, self.build, self.material, self.piece, self.keep = name, build, material, piece, keep


def parts():
    top = DECK + DECK_T
    cs = [C("Base", chamfer_box((-H, -H, -H), (H, H, DECK), 0.025), P, "Fracture_01", 9),
          C("Band", box((-H - 0.002, -H - 0.002, -0.17), (H + 0.002, H + 0.002, -0.12)), D, "Fracture_01", 2),
          C("Deck", box((-H + 0.035, -H + 0.035, DECK - 0.002), (H - 0.035, H - 0.035, top)), D, "Fracture_01", 2)]
    for s in (-1, 1):   # (dark vents on the sides, under the band)
        cs.append(C(f"VentX{s}", box((s * H - 0.004, -0.12, -0.225), (s * H + 0.004, 0.12, -0.19)), D, "Fracture_01", 1))
        cs.append(C(f"VentY{s}", box((-0.12, s * H - 0.004, -0.225), (0.12, s * H + 0.004, -0.19)), D, "Fracture_01", 1))
    for i, (x, y) in enumerate(((1, 1), (-1, 1), (-1, -1), (1, -1))):
        cs.append(C(f"Bolt{i}", bolt((x * (H - 0.022), y * (H - 0.022), top)), CH, "Fracture_01", 0))
    # the emitter
    cs.append(C("RingRimOut", tube((0, 0, RING_Z - 0.004), RING[0] + RING[1] + 0.012, RING[0] + RING[1] - 0.002, 0.016), CH, "Fracture_02", 2))
    cs.append(C("RingRimIn", tube((0, 0, RING_Z - 0.004), RING[0] - RING[1] + 0.002, RING[0] - RING[1] - 0.012, 0.016), CH, "Fracture_02", 2))
    cs.append(C("Ring", torus((0, 0, RING_Z), RING[0], RING[1]), GLOW, "Fracture_02", 3))
    cs.append(C("DomeSeat", tube((0, 0, top + 0.006), DOME_R + 0.012, DOME_R - 0.01, 0.012), CH, "Fracture_02", 2))
    cs.append(C("Core", cyl((0, 0, top + CORE[1] / 2), CORE[0], CORE[1], r2=CORE[0] * 0.7, k=0.5), GLOW, "Fracture_02", 3))
    cs.append(C("Dome", dome((0, 0, top + 0.004), DOME_R), GLASS, "Fracture_02", 3))
    d = POST[0] / math.sqrt(2)
    for i, (x, y) in enumerate(((d, d), (-d, d), (-d, -d), (d, -d))):
        cs.append(C(f"Post{i}", cyl((x, y, top + POST[2] / 2), POST[1], POST[2], k=0.25), CH, "Fracture_02", 2))
        cs.append(C(f"PostTip{i}", cyl((x, y, top + POST[2] + 0.012), POST[1] * 1.4, 0.024, k=0.25), GLOW, "Fracture_02", 2))
        cs.append(C(f"PostFoot{i}", cyl((x, y, top + 0.008), POST[1] * 2.0, 0.016, k=0.25), D, "Fracture_02", 1))
        for j in range(3):   # (its coil: rings up the post)
            cs.append(C(f"PostCoil{i}_{j}", torus((x, y, top + 0.05 + 0.035 * j), POST[1] * 1.5, 0.004, k=0.25), CH, "Fracture_02", 0))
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
            if glow:   # (the light bulb's glow texture: lit evenly in its middle)
                l[uv].uv = (0.5 + 0.02 * l.vert.co.x, 0.5 + 0.02 * l.vert.co.y)
                continue
            co = l.vert.co
            u, v = [(co.y, co.z), (co.x, co.z), (co.x, co.y)][ax]
            l[uv].uv = (u * 2 + 0.5, v * 2 + 0.5)


def realise(c, segs, group, suffix="", dent=0.0):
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
    box_uv(bm, c.material == GLOW)
    bm.to_mesh(me)
    bm.free()
    o = bpy.data.objects.new(c.name, me)
    bpy.context.scene.collection.objects.link(o)
    o.data.materials.append(mat(c.material + suffix))
    tag(o, group)
    return o


def clear():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def export_fbx(path):
    bpy.ops.export_scene.fbx(filepath=path, use_selection=False, object_types={"MESH"}, mesh_smooth_type="FACE",
                             use_tspace=True, path_mode="STRIP", use_triangles=True, bake_anim=False, use_custom_props=True,
                             global_scale=0.01)   # Blender writes FBX in centimetres; the SDK reads the raw numbers as metres


CS = parts()


def build_level(kind, level):
    """kind: base (the whole, group INTACT), fractured, deformed (in its pieces)."""
    clear()
    pieces = kind != "base"
    if level == FAR:   # (the plain cube, one material)
        c = C("Far", box((-H, -H, -H), (H, H, H * 0.6)), P, "Fracture_01", 9)
        return [realise(c, 8, INTACT if not pieces else "Fracture_01")]
    segs, left_out = LEVELS[level]
    out = []
    for c in CS:
        if c.keep < left_out:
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
        "asset": {"generator": "Grid Robotics forge_ship_warper.py", "version": "2.0"},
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
    print(f"forge: {kind}: levels {counts} -> LODs {triangles[kind]} (the SDK's {[int(x) for x in limits]})")
write_gltf(os.path.join(OUT, f"{STEM}_collision.gltf"), [box_shape(STEM, (-H, -H, -H), (H, H, H))])
for kind in ("fractured", "deformed"):
    write_gltf(os.path.join(OUT, f"{names[kind]}_collision.gltf"), [box_shape(p, *PIECE_BOX[p]) for p in PIECES])


def render_icon():
    clear()
    for c in CS:
        realise(c, 48, INTACT)
    scene = bpy.context.scene
    cam_data = bpy.data.cameras.new("Cam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = 0.95
    cam = bpy.data.objects.new("Cam", cam_data)
    scene.collection.objects.link(cam)
    target = Vector((0, 0, -0.02))
    cam.location = target + Vector((1.4, -1.1, 1.0))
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
layout = {"half": H, "light": [0, 0, LIGHT_Z], "flare": [0, 0, LIGHT_Z], "intact_group": INTACT, "pieces": PIECES, "critical": CRITICAL,
          "parts": parts_by_kind, "materials": materials, "triangles": triangles}
with open(LAYOUT, "w") as f:
    json.dump(layout, f, indent=1)
print(f"forged {STEM}: triangles {triangles}, materials {materials['base']['0']} -> {OUT}")
