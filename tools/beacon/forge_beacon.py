# Forges the orbital beacon: a 0.5 m cube the engineer throws, with a small light on each face
# (sdkmod/GridRobotics/Assets/Beacon).
#
#   blender --background --factory-startup --python tools/beacon/forge_beacon.py -- <out folder>
#
# A bevelled cube of dark painted metal (the game's PaintedMetalDarker) with a small square light set into the middle of
# each of its six faces, in a raised chrome bezel: the light on the game's EmissiveColorable material, the one the game's
# light blocks swap to their lit, light-coloured emissive when the light is on (ColoringMaterialSwapper), so the six
# lights glow in the call's colour. The bezels are flush with the cube's 0.5 m bounds (the body sits a little inside
# them), so it rests on them and nothing of it sinks into the ground. (Before, the beacon was a 0.5 m glowing sphere:
# it stuttered as it broke apart; the cube is a few hundred triangles and two boxes of collision.)
#
# Like the game's Interior Light, it is a breakable block of two fracture pieces, Fracture_01 (top half) and
# Fracture_02 (bottom half): each render part carries the fracture it belongs to (custom property GROUP, the SDK's
# fracture tag) and the collision is one box per fracture, named after it. The game breaks blocks along those pieces,
# and a breakable block needs them (BreakableBlockModelValidator).
#
# Writes Beacon.fbx and the detail levels the Mod SDK asks of a 0.5 m model of its triangles (LOD_LIMITS: the last a
# plain cube in one material, the lit emissive, so a lit beacon still shows from afar), and Beacon_collision.gltf.
# The material names are the slot names of the game's Interior Light model; make_beacon_mod.py assigns them.
import bpy, bmesh, sys, os, json, struct, base64, math
from mathutils import Vector

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
OUT = os.path.abspath(argv[0] if argv else ".")
os.makedirs(OUT, exist_ok=True)

HALF = 0.25          # the cube's bounds: 0.5 m, exactly 2 x 2 x 2 cells of the 0.25 m block grid (and its collision)
BODY = 0.242         # the painted body's half size (inside the bezels, which reach the bounds)
BEVEL = 0.02         # its edges' bevel
LIGHT = 0.07         # each face's light: half its width
BEZEL = 0.095        # its bezel's outer edge: half its width
LIGHT_SET = 0.004    # the light below the bezel's top (set into it)
LOD_LIMITS = [12000, 2000, 400, 32]   # the Mod SDK's triangle limits for a 0.5 m model (ModelLimitsChecker)

FRACTURES = (("Fracture_01", 1), ("Fracture_02", -1))   # top half, bottom half
FACES = [(Vector(d), Vector(u)) for d, u in (((1, 0, 0), (0, 0, 1)), ((-1, 0, 0), (0, 0, 1)), ((0, 1, 0), (0, 0, 1)),
                                             ((0, -1, 0), (0, 0, 1)), ((0, 0, 1), (0, 1, 0)), ((0, 0, -1), (0, 1, 0)))]
COLOURS = {"PaintedMetalDarker": (0.12, 0.125, 0.13, 1.0), "Chrome": (0.8, 0.81, 0.82, 1.0), "EmissiveColorable": (1.0, 1.0, 1.0, 1.0)}


def material(name):
    m = bpy.data.materials.get(name)
    if m is None:
        m = bpy.data.materials.new(name)
        m.diffuse_color = COLOURS[name]
    return m


def quad(bm, pts, facing):
    f = bm.faces.new([bm.verts.new(p) for p in pts])
    f.normal_update()
    if f.normal.dot(facing) < 0:
        f.normal_flip()
    return f


def square(c, u, v, r):
    """The corners of a square at c, half size r, in the plane of u and v."""
    return [c + (u * sx + v * sy) * r for sx, sy in ((-1, -1), (1, -1), (1, 1), (-1, 1))]


def body(bm):
    geom = bmesh.ops.create_cube(bm, size=2 * BODY)
    bmesh.ops.bevel(bm, geom=geom["verts"] + bm.edges[:], offset=BEVEL, offset_type="OFFSET", segments=1, profile=0.5,
                    affect="EDGES")


def bezels(bm):
    """Each face's bezel: a raised square ring (its top flush with the cube's bounds), its walls in and out."""
    for d, up in FACES:
        side = d.cross(up)
        top, base = d * HALF, d * BODY
        outer_t, inner_t = square(top, side, up, BEZEL), square(top, side, up, LIGHT)
        outer_b = square(base, side, up, BEZEL)
        inner_b = square(top - d * LIGHT_SET, side, up, LIGHT)
        for k in range(4):
            j = (k + 1) % 4
            quad(bm, [outer_t[k], outer_t[j], inner_t[j], inner_t[k]], d)                              # its top
            mid = (outer_t[k] + outer_t[j]) / 2 - top
            quad(bm, [outer_b[k], outer_b[j], outer_t[j], outer_t[k]], mid)                            # out
            quad(bm, [inner_b[k], inner_b[j], inner_t[j], inner_t[k]], -((inner_t[k] + inner_t[j]) / 2 - top))   # in


def lights(bm):
    """Each face's light: a square set a little into its bezel."""
    for d, up in FACES:
        quad(bm, square(d * (HALF - LIGHT_SET), d.cross(up), up, LIGHT), d)


def far(bm):
    bmesh.ops.create_cube(bm, size=2 * HALF)


# the detail levels: (parts: (builder, material)); the last is the plain cube, all lit emissive
LEVELS = [
    [(body, "PaintedMetalDarker"), (bezels, "Chrome"), (lights, "EmissiveColorable")],
    [(far, "EmissiveColorable")],
]


def box_uv(bm, scale=2.0):
    """Texture coordinates (the SDK needs them on every mesh): each face projected on the plane it faces most."""
    uv = bm.loops.layers.uv.verify()
    for f in bm.faces:
        ax = max(range(3), key=lambda i: abs(f.normal[i]))
        for loop in f.loops:
            co = loop.vert.co
            u, v = [(co.y, co.z), (co.x, co.z), (co.x, co.y)][ax]
            loop[uv].uv = (u * scale + 0.5, v * scale + 0.5)


def halves(build, mat, level):
    """A part as the two fracture halves' meshes (cut across the middle), each tagged with its fracture."""
    objs = []
    for fracture, side in FRACTURES:
        bm = bmesh.new()
        build(bm)
        bmesh.ops.bisect_plane(bm, geom=bm.verts[:] + bm.edges[:] + bm.faces[:], dist=1e-6, plane_co=(0, 0, 0),
                               plane_no=(0, 0, side), clear_inner=True)
        if not bm.faces:
            bm.free()
            continue
        bm.normal_update()
        box_uv(bm)
        me = bpy.data.meshes.new(f"Beacon_{build.__name__}_{fracture}")
        bm.to_mesh(me)
        bm.free()
        o = bpy.data.objects.new(me.name, me)
        bpy.context.scene.collection.objects.link(o)
        o.data.materials.append(material(mat))
        o["GROUP"] = fracture                 # the fracture piece this part belongs to
        o["COLLIDERMESHGROUPS"] = fracture    # the collision piece that carries it
        objs.append(o)
    return objs


def build_level(level):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    objs = []
    for build, mat in LEVELS[level]:
        objs += halves(build, mat, level)
    return objs


def triangles(objs):
    return sum(len(p.vertices) - 2 for o in objs for p in o.data.polygons)


def export_fbx(path):
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.export_scene.fbx(filepath=path, use_selection=False, object_types={"MESH"}, mesh_smooth_type="FACE",
                             use_tspace=True, path_mode="STRIP", use_triangles=True, bake_anim=False, use_custom_props=True,
                             global_scale=0.01)   # Blender writes FBX in centimetres; the SDK reads the raw numbers as metres


# as many detail levels as the SDK asks for the cube's triangles: the full cube, then (if it asks for more) the far
# cube for each of the rest; the far cube always last (a last detail level has one material)
counts = [triangles(build_level(lv)) for lv in range(len(LEVELS))]
under = [i for i, x in enumerate(LOD_LIMITS) if x >= counts[0]]
lods = len(LOD_LIMITS) - max(under)
if lods != 2:
    raise SystemExit(f"forge: the beacon has {counts[0]} triangles, the SDK asks for {lods} detail levels: the forge makes 2")
if counts[1] > LOD_LIMITS[-1]:
    raise SystemExit(f"forge: the far cube has {counts[1]} triangles, over the SDK's {LOD_LIMITS[-1]}")
build_level(0); export_fbx(os.path.join(OUT, "Beacon.fbx"))
build_level(1); export_fbx(os.path.join(OUT, "Beacon_LOD1.fbx"))
for stale in ("Beacon_LOD2.fbx", "Beacon_LOD2.fbx.meta"):   # (the sphere had three)
    if os.path.exists(os.path.join(OUT, stale)):
        os.remove(os.path.join(OUT, stale))

# ---- collision: one box per fracture (the top half, the bottom half), named after it, as glTF with the buffers inline ----
BOX_TRIS = [0, 1, 2, 1, 3, 2, 4, 6, 5, 5, 6, 7, 0, 4, 1, 1, 4, 5, 2, 3, 6, 3, 7, 6, 0, 2, 4, 2, 6, 4, 1, 5, 3, 3, 5, 7]


def box(lo, hi):
    pts = [(x, y, z) for x in (lo[0], hi[0]) for y in (lo[1], hi[1]) for z in (lo[2], hi[2])]
    return [(x, z, -y) for x, y, z in pts], BOX_TRIS   # Blender Z-up -> glTF Y-up (the triangles still face out)


blob = b""
views, accessors, meshes, nodes, colliders = [], [], [], [], []
for i, (fracture, side) in enumerate(FRACTURES):
    lo, hi = ((-HALF, -HALF, 0.0), (HALF, HALF, HALF)) if side > 0 else ((-HALF, -HALF, -HALF), (HALF, HALF, 0.0))
    verts, tris = box(lo, hi)
    pos = b"".join(struct.pack("<3f", *v) for v in verts)
    idx = b"".join(struct.pack("<H", t) for t in tris)
    for data, target in ((pos, 34962), (idx, 34963)):
        blob += bytes((4 - len(blob) % 4) % 4)   # buffer views start on 4-byte boundaries
        views.append({"buffer": 0, "byteLength": len(data), "byteOffset": len(blob), "target": target})
        blob += data
    accessors.append({"bufferView": 2 * i, "componentType": 5126, "count": len(verts), "type": "VEC3",
                      "min": [min(v[j] for v in verts) for j in range(3)], "max": [max(v[j] for v in verts) for j in range(3)]})
    accessors.append({"bufferView": 2 * i + 1, "componentType": 5123, "count": len(tris), "type": "SCALAR"})
    meshes.append({"name": fracture, "primitives": [{"attributes": {"POSITION": 2 * i}, "indices": 2 * i + 1}]})
    colliders.append({"collisionSystems": ["System_0"], "collideWithSystems": ["System_0"], "convex": {"mesh": i}})
    nodes.append({"extensions": {"MSFT_rigid_bodies": {"rigidBody": {"inverseMass": 1}, "collider": i, "physicsMaterial": 0}},
                  "mesh": i, "name": fracture})
gltf = {
    "asset": {"generator": "Grid Robotics forge_beacon.py", "version": "2.0"},
    "extensionsUsed": ["MSFT_collision_primitives", "MSFT_rigid_bodies"],
    "extensions": {
        "MSFT_collision_primitives": {"colliders": colliders},
        "MSFT_rigid_bodies": {"physicsMaterials": [{"staticFriction": 0.5, "dynamicFriction": 0.5, "restitution": 0}]},
    },
    "scene": 0,
    "scenes": [{"name": "Scene", "nodes": list(range(len(nodes)))}],
    "nodes": nodes,
    "meshes": meshes,
    "accessors": accessors,
    "bufferViews": views,
    "buffers": [{"byteLength": len(blob), "uri": "data:application/octet-stream;base64," + base64.b64encode(blob).decode()}],
}
with open(os.path.join(OUT, "Beacon_collision.gltf"), "w") as f:
    json.dump(gltf, f, indent=1)
print("forged beacon: %.2f m cube, a light on each face, %d fracture halves; triangles %s (%d detail levels) -> %s"
      % (HALF * 2, len(FRACTURES), counts, lods, OUT))
