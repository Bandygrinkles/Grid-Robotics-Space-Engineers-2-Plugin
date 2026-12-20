# Forges the Energy Shield: the game's gravity generator at half size, a 1.25 x 1.25 x 2.5 m block
# (sdkmod/GridRobotics/Assets/EnergyShield).
#
#   blender --background --factory-startup --python tools/energyshield/forge_energy_shield.py -- sdkmod/GridRobotics/Assets/EnergyShield
#
# The game's own meshes (Blocks/GravityGenerator/GravityGenerator/500: its five levels and its two ring subparts) at half
# size, their materials, normals and UVs kept. Writes:
#   EnergyShield*.fbx                     the block's model (as the game's, ungrouped) -> EnergyShield_collision.gltf (its
#                                         base and its top half; mount faces on the bottom, the top and the base's sides)
#   EnergyShield_Fractured*.fbx, _Deformed*.fbx   in 3 pieces: Fracture_01 the base, 02 the frame, 03 the sphere with a still
#                                         copy of the rings (_subpart materials, hidden while the spinning rings show)
#   EnergyShield_RingsOut*.fbx, _RingsIn*.fbx     the spinning rings (the game's S1 and S2 subparts)
#   EnergyShield_Field_Opacity.png        the game's safe zone field's opacity, less see-through (OPACITY_FLOOR)
#   EnergyShield_200.png                  the build icon
#   tools/energyshield/layout.json        what make_energy_shield.py needs
# Coordinates: Blender Z up, +Y the block's front, metres, the block's middle at the origin; block space is (x, z, -y).
import bpy, bmesh, sys, os, json, math, struct, base64
from mathutils import Vector, Matrix

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
OUT = os.path.abspath(argv[0] if argv else ".")
HERE = os.path.dirname(os.path.abspath(__file__))
LAYOUT = os.path.join(HERE, "layout.json")
os.makedirs(OUT, exist_ok=True)
STEM = "EnergyShield"
K = 0.5                      # the game's block to ours
OPACITY_FLOOR = 0.2          # the field's opacity between its lines (the game's: near 0, clear)


def _find_sdk():
    if os.environ.get("SE2_MODSDK"):
        return os.environ["SE2_MODSDK"]
    sys.path.insert(0, os.path.dirname(HERE))
    from rmtools import find_sdk
    found = find_sdk()
    return str(found) if found else ""


VANILLA = os.path.join(_find_sdk(), "GameData", "Vanilla", "Assets")
GG = os.path.join(VANILLA, "Blocks", "GravityGenerator", "GravityGenerator", "500", "Models")
BASE_FBX = [os.path.join(GG, "Base", "NonFractured", f"LargeGravityGenerator{s}.fbx") for s in ("", "_LOD1", "_LOD2", "_LOD3", "_LOD4")]
RING_FBX = {"RingsOut": [os.path.join(GG, "SubpartClockWise", f"LargeGravityGenerator_RingSubpart_CW{s}.fbx") for s in ("", "_LOD1", "_LOD2", "_LOD3")],
            "RingsIn": [os.path.join(GG, "SubpartCounterClockwise", f"LargeGravityGenerator_RingSubpart_CCW{s}.fbx") for s in ("", "_LOD1", "_LOD2", "_LOD3")]}
OPACITY = os.path.join(VANILLA, "System", "SafeZones", "Materials", "SafeZoneMaterial_Lines", "SafeZoneMaterial_Lines_Opacity.png")

H = 1.25 * K                 # the block's half width
TOP = 2.5 * K                # its top (z); its bottom -TOP
# (1.25 m is five cells: the model moved half a cell along x and y so its faces lie on the cells' (whole quarters))
OFFSET = Vector((0.125, 0.125, 0.0))
X0, X1, Y0, Y1 = -H + OFFSET.x, H + OFFSET.x, -H + OFFSET.y, H + OFFSET.y
PIECES = ["Fracture_01", "Fracture_02", "Fracture_03"]
CRITICAL = ["Fracture_01", "Fracture_03"]
FRAME = ("GGTopFrame", "GG_Railing", "GG_RailingsGlass", "GGRailings", "GGPlateLocks")
SPHERE = ("GGSphereBase", "GGSphereMain", "GGSphereDecals")
SPHERE_MIDDLE = (0.125, 0.125, 1.25 * K)   # the generator's sphere: the bubble's middle (OFFSET in)
SUBPART = "_subpart"


def piece_of(name, z):
    if name.startswith(FRAME):
        return "Fracture_02"
    if name.startswith(SPHERE):
        return "Fracture_03"
    return "Fracture_01" if z < 0.0 else "Fracture_03"


# ------------------------------------------------------------------------------------------------------- game meshes
def load(path, transform):
    """A game FBX's meshes as chunks [(object name, material, data {verts, faces, uvs, normals}, props)] (Blender space,
    transform applied; their own UVs and normals)."""
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=path)
    out = []
    for o in [x for x in bpy.context.scene.objects if x.type == "MESH"]:
        me, mw = o.data, transform @ o.matrix_world
        nm = mw.to_3x3().inverted().transposed()
        flip = mw.to_3x3().determinant() < 0
        uv = me.uv_layers.active
        cn = me.corner_normals
        props = {k: o[k] for k in o.keys() if isinstance(o[k], str) and k.lower() == "section"}
        chunks = {}
        for f in me.polygons:
            slot = o.material_slots[f.material_index].material if f.material_index < len(o.material_slots) else None
            name = slot.name.split(".")[0] if slot else "PaintedMetalColorable"
            g = chunks.setdefault(name, {"verts": [], "faces": [], "uvs": [], "normals": [], "map": {}})
            idx, uvs, ns = [], [], []
            for vi, li in zip(f.vertices, f.loop_indices):
                if vi not in g["map"]:
                    g["map"][vi] = len(g["verts"])
                    g["verts"].append(tuple(mw @ me.vertices[vi].co))
                idx.append(g["map"][vi])
                uvs.append(tuple(uv.data[li].uv) if uv else (0.5, 0.5))
                ns.append(tuple((nm @ cn[li].vector).normalized()))
            if flip:
                idx.reverse(); uvs.reverse(); ns.reverse()
            g["faces"].append(idx)
            g["uvs"].append(uvs)
            g["normals"].append(ns)
        for name, g in chunks.items():
            del g["map"]
            out.append((o.name.split(".")[0], name, g, props))
    if not out:
        raise SystemExit(f"forge: nothing in {path}: look at it")
    return out


SCALE_M = Matrix.Translation(OFFSET) @ Matrix.Scale(K, 4)
BASE = [load(f, SCALE_M) for f in BASE_FBX]
# the spinning rings round their own axis (their pivot is their dummy, moved by OFFSET in make_energy_shield.py); the still
# copy and the icon's at OFFSET with the rest
RINGS = {k: [load(f, Matrix.Scale(K, 4)) for f in files] for k, files in RING_FBX.items()}


def placed(chunks):
    return [(n, m, dict(d, verts=[(x + OFFSET.x, y + OFFSET.y, z + OFFSET.z) for x, y, z in d["verts"]]), p) for n, m, d, p in chunks]


RINGS_AT = {k: [placed(c) for c in levels] for k, levels in RINGS.items()}
for lvl, chunks in enumerate(BASE):
    print(f"forge: the game's level {lvl}: {sum(len(c[2]['faces']) for c in chunks)} faces, {len(chunks)} parts")


def make_object(name, material, data, group=None, props=None):
    me = bpy.data.meshes.new(name)
    bm = bmesh.new()
    uvl = bm.loops.layers.uv.verify()
    vs = [bm.verts.new(v) for v in data["verts"]]
    used = []
    for fi, (f, cuv) in enumerate(zip(data["faces"], data["uvs"])):
        try:
            nf = bm.faces.new([vs[i] for i in f])
        except ValueError:
            continue   # (a face twice over)
        used.append(fi)
        nf.smooth = True
        for l, u in zip(nf.loops, cuv):
            l[uvl].uv = u
    bm.to_mesh(me)
    bm.free()
    me.normals_split_custom_set([n for fi in used for n in data["normals"][fi]])
    o = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(o)
    m = bpy.data.materials.get(material) or bpy.data.materials.new(material)
    o.data.materials.append(m)
    if group:
        o["Group"] = group
        o["ColliderMeshGroups"] = group
        o["ConstructionMeshPreset"] = "Default"
        o["ConstructionMeshType"] = "Default"
        o["ConstructionMeshVisibility"] = "AlwaysVisible"
    for k, v in (props or {}).items():
        o[k] = v
    return o


def clear():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def export_fbx(path):
    bpy.ops.export_scene.fbx(filepath=path, use_selection=False, object_types={"MESH"}, mesh_smooth_type="FACE",
                             use_tspace=True, path_mode="STRIP", use_triangles=True, bake_anim=False, use_custom_props=True,
                             global_scale=0.01)   # Blender writes FBX in centimetres; the SDK reads the raw numbers as metres


def centre_z(data):
    return sum(v[2] for v in data["verts"]) / max(1, len(data["verts"]))


def build(kind, level):
    """kind: base (the game's, ungrouped), fractured or deformed (in its pieces, the rings' still copy in the sphere's)."""
    clear()
    objs = []
    for k, (name, material, data, props) in enumerate(BASE[level]):
        group = None if kind == "base" else piece_of(name, centre_z(data))
        objs.append(make_object(f"{name}_{k}", material, data, group, props))
    if kind != "base":
        for ring, levels in RINGS_AT.items():
            for k, (name, material, data, _) in enumerate(levels[min(level, len(levels) - 1)]):
                objs.append(make_object(f"{ring}_{k}", material + SUBPART, data, "Fracture_03"))
    return objs


def triangles_of(objs):
    return sum(len(p.vertices) - 2 for o in objs for p in o.data.polygons)


names = {"base": STEM, "fractured": STEM + "_Fractured", "deformed": STEM + "_Deformed"}
parts, materials, triangles = {}, {}, {}
for kind, stem in names.items():
    for f in os.listdir(OUT):
        if f.startswith(stem + "_LOD") and f.endswith((".fbx", ".fbx.meta")):
            os.remove(os.path.join(OUT, f))
    for level in range(len(BASE)):
        objs = build(kind, level)
        used = sorted({s.material.name for o in objs for s in o.material_slots})
        if not used or triangles_of(objs) == 0:
            raise SystemExit(f"forge: the {kind} model's level {level} is empty")
        materials.setdefault(kind, {})[str(level)] = used
        triangles.setdefault(kind, []).append(triangles_of(objs))
        if level == 0:
            parts[kind] = sorted({(f"{o['Group']}-" if "Group" in o else "") + s.material.name for o in objs for s in o.material_slots})
        export_fbx(os.path.join(OUT, stem + ("" if level == 0 else f"_LOD{level}") + ".fbx"))
    print(f"forge: {kind}: LODs {triangles[kind]}, materials {[len(v) for v in materials[kind].values()]}")

ring_materials, ring_triangles = {}, {}
for ring, levels in RINGS.items():
    stem = f"{STEM}_{ring}"
    for level, chunks in enumerate(levels):
        clear()
        objs = [make_object(f"{name}_{k}", material, data) for k, (name, material, data, _) in enumerate(chunks)]
        ring_materials.setdefault(ring, {})[str(level)] = sorted({s.material.name for o in objs for s in o.material_slots})
        ring_triangles.setdefault(ring, []).append(triangles_of(objs))
        export_fbx(os.path.join(OUT, stem + ("" if level == 0 else f"_LOD{level}") + ".fbx"))
    print(f"forge: {ring}: LODs {ring_triangles[ring]}")


# --------------------------------------------------------------------------------------------------------- collision
BOX_TRIS = [0, 1, 2, 1, 3, 2, 4, 6, 5, 5, 6, 7, 0, 4, 1, 1, 4, 5, 2, 3, 6, 3, 7, 6, 0, 2, 4, 2, 6, 4, 1, 5, 3, 3, 5, 7]


def box_shape(name, lo, hi):
    return name, [(x, y, z) for x in (lo[0], hi[0]) for y in (lo[1], hi[1]) for z in (lo[2], hi[2])], BOX_TRIS


def quad_shape(name, pts):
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
        "asset": {"generator": "Grid Robotics forge_energy_shield.py", "version": "2.0"},
        "extensionsUsed": ["MSFT_collision_primitives", "MSFT_rigid_bodies"],
        "extensions": {"MSFT_collision_primitives": {"colliders": colliders},
                       "MSFT_rigid_bodies": {"physicsMaterials": [{"staticFriction": 0.5, "dynamicFriction": 0.5, "restitution": 0}]}},
        "scene": 0, "scenes": [{"name": "Scene", "nodes": list(range(len(nodes)))}],
        "nodes": nodes, "meshes": meshes, "accessors": accessors, "bufferViews": views,
        "buffers": [{"byteLength": len(blob), "uri": "data:application/octet-stream;base64," + base64.b64encode(blob).decode()}],
    }
    with open(path, "w") as f:
        json.dump(gltf, f, indent=1)


base_box = ((X0, Y0, -TOP), (X1, Y1, 0.0))
top_box = ((X0, Y0, 0.0), (X1, Y1, TOP))
I = 0.02
mounts = [quad_shape("Mountpoints_Bottom", [(X0 + I, Y0 + I, -TOP), (X1 - I, Y0 + I, -TOP), (X1 - I, Y1 - I, -TOP), (X0 + I, Y1 - I, -TOP)]),
          quad_shape("Mountpoints_Top", [(X0 + I, Y0 + I, TOP), (X1 - I, Y0 + I, TOP), (X1 - I, Y1 - I, TOP), (X0 + I, Y1 - I, TOP)])]
z0, z1 = -TOP + I, -I
for name, pts in (("Front", [(X0 + I, Y1, z0), (X1 - I, Y1, z0), (X1 - I, Y1, z1), (X0 + I, Y1, z1)]),
                  ("Back", [(X0 + I, Y0, z0), (X1 - I, Y0, z0), (X1 - I, Y0, z1), (X0 + I, Y0, z1)]),
                  ("Right", [(X1, Y0 + I, z0), (X1, Y1 - I, z0), (X1, Y1 - I, z1), (X1, Y0 + I, z1)]),
                  ("Left", [(X0, Y0 + I, z0), (X0, Y1 - I, z0), (X0, Y1 - I, z1), (X0, Y0 + I, z1)])):
    mounts.append(quad_shape(f"Mountpoints_{name}", pts))
for x in (X0, X1, Y0, Y1, -TOP, TOP):
    if abs(x / 0.25 - round(x / 0.25)) > 1e-6:
        raise SystemExit(f"forge: a face of the block ({x}) isn't on the cells' grid")
write_gltf(os.path.join(OUT, f"{STEM}_collision.gltf"), [box_shape("Base", *base_box), box_shape("Top", *top_box)] + mounts)
cx, cy, inner = OFFSET.x, OFFSET.y, 0.9 * H
piece_boxes = {"Fracture_01": base_box, "Fracture_02": ((X0, Y0, 0.8 * TOP), (X1, Y1, TOP)),
               "Fracture_03": ((cx - inner, cy - inner, 0.0), (cx + inner, cy + inner, 0.8 * TOP))}
for kind in ("fractured", "deformed"):
    write_gltf(os.path.join(OUT, f"{names[kind]}_collision.gltf"), [box_shape(p, *piece_boxes[p]) for p in PIECES])


# ------------------------------------------------------------------------------------------------- the field's opacity
def field_opacity(path):
    src = bpy.data.images.load(OPACITY)
    src.colorspace_settings.name = "Non-Color"
    w, h = src.size
    px = list(src.pixels[:])
    lo, hi, mean = 1.0, 0.0, 0.0
    out = [0.0] * len(px)
    for i in range(0, len(px), 4):
        v = px[i]
        lo, hi, mean = min(lo, v), max(hi, v), mean + v
        o = OPACITY_FLOOR + (1.0 - OPACITY_FLOOR) * v
        out[i] = out[i + 1] = out[i + 2] = o
        out[i + 3] = 1.0
    img = bpy.data.images.new("Field_Opacity", w, h, alpha=False, float_buffer=False, is_data=True)
    img.pixels[:] = out
    img.filepath_raw = path
    img.file_format = "PNG"
    img.save()
    print(f"forge: the field's opacity {w}x{h}: the game's from {lo:.2f} to {hi:.2f} (mean {mean / (w * h):.3f}), ours from {OPACITY_FLOOR}")


field_opacity(os.path.join(OUT, f"{STEM}_Field_Opacity.png"))


def render_icon(path):
    clear()
    cols = {"PaintedMetalColorable": (0.72, 0.74, 0.77, 1), "PaintedMetalDarker": (0.24, 0.25, 0.27, 1), "EmissiveOff": (0.3, 0.6, 1.0, 1),
            "WindowGlass": (0.5, 0.7, 0.9, 1), "Plastic": (0.15, 0.15, 0.16, 1), "Display01": (0.1, 0.12, 0.15, 1)}
    for k, (name, material, data, _) in enumerate(BASE[0]):
        if material.startswith(("AtlasDecal", "CustomDisplay")):
            continue
        make_object(f"{name}_{k}", material, data)
    for ring, levels in RINGS_AT.items():
        for k, (name, material, data, _) in enumerate(levels[0]):
            if not material.startswith("AtlasDecal"):
                make_object(f"{ring}_{k}", material, data)
    for m in bpy.data.materials:
        m.diffuse_color = cols.get(m.name.split(".")[0], (0.6, 0.6, 0.62, 1))
    # the bubble round it
    bpy.ops.mesh.primitive_uv_sphere_add(segments=48, ring_count=24, radius=1.55, location=SPHERE_MIDDLE)
    bubble = bpy.context.active_object
    bm_ = bpy.data.materials.new("Bubble")
    bm_.diffuse_color = (0.15, 0.6, 1.0, 0.3)
    bubble.data.materials.append(bm_)
    scene = bpy.context.scene
    cam_data = bpy.data.cameras.new("Cam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = 3.5
    cam = bpy.data.objects.new("Cam", cam_data)
    scene.collection.objects.link(cam)
    target = Vector((OFFSET.x, OFFSET.y, 0.1))
    cam.location = target + Vector((5.0, -6.0, 3.6))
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
    sh.show_xray = False
    sh.show_shadows = True
    sh.show_specular_highlight = True
    scene.render.resolution_x = scene.render.resolution_y = 200
    scene.render.filepath = path
    bpy.ops.render.render(write_still=True)


render_icon(os.path.join(OUT, f"{STEM}_200.png"))
layout = {"scale": K, "half": H, "top": TOP, "pieces": PIECES, "critical": CRITICAL, "parts": parts, "materials": materials,
          "triangles": triangles, "rings": {"materials": ring_materials, "triangles": ring_triangles},
          "middle": list(SPHERE_MIDDLE), "offset": list(OFFSET), "subpart": SUBPART, "rings_centred": True}
with open(LAYOUT, "w") as f:
    json.dump(layout, f, indent=1)
print(f"forged {STEM}: triangles {triangles['base']}, materials {materials['base']['0']} -> {OUT}")
