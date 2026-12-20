"""Blender: the rig editor's backdrop's shell (sdkmod/GridRobotics/Assets/RigStage/RigStage.fbx).

A cube's six faces, each cut into SEGMENTS x SEGMENTS quads and blown out onto a sphere RADIUS wide, seen from inside (its
faces look inward), one smooth skin, all of one plain material (make_rig_stage.py).

Usage:  blender --background --factory-startup --python tools/rigstage/forge_rig_stage.py -- <the RigStage assets folder>
"""
import math
import sys
from pathlib import Path

import bpy

sys.path.insert(0, str(Path(__file__).resolve().parent))
from faces import FACES, RADIUS, SEGMENTS, frame  # noqa: E402

out = Path(sys.argv[sys.argv.index("--") + 1])
bpy.ops.wm.read_factory_settings(use_empty=True)

# (one skin: the corners the faces share are one vertex, so its shading runs smooth over every seam)
verts, polys, seen = [], [], {}


def vert(p):
    key = tuple(round(c, 3) for c in p)
    if key not in seen:
        seen[key] = len(verts)
        verts.append(p)
    return seen[key]


for name in FACES:
    n, u, v = frame(name)
    grid = {}
    for j in range(SEGMENTS + 1):
        for i in range(SEGMENTS + 1):
            a, b = i * 2 / SEGMENTS - 1, j * 2 / SEGMENTS - 1
            d = [n[k] + a * u[k] + b * v[k] for k in range(3)]
            r = math.sqrt(sum(c * c for c in d))
            # (the editor's space: Y up, -Z ahead; the FBX carries Blender's axes turned to Y up on export, so the mesh
            # is built in Blender's own: x, -z, y)
            grid[i, j] = vert((d[0] / r * RADIUS, -d[2] / r * RADIUS, d[1] / r * RADIUS))
    for j in range(SEGMENTS):
        for i in range(SEGMENTS):
            # seen from inside: bottom left, bottom right, top right, top left (counter-clockwise: it faces inward)
            polys.append((grid[i, j + 1], grid[i + 1, j + 1], grid[i + 1, j], grid[i, j]))

mesh = bpy.data.meshes.new("RigStage")
mesh.from_pydata(verts, [], polys)
layer = mesh.uv_layers.new(name="UVMap")
for k in range(len(layer.data)):
    layer.data[k].uv = (0.25 + 0.5 * (k % 4 in (1, 2)), 0.25 + 0.5 * (k % 4 in (2, 3)))   # (one plain colour: anywhere)
mesh.materials.append(bpy.data.materials.new("RigStage_plain"))
for poly in mesh.polygons:
    poly.use_smooth = True   # (flat faces showed as big panels, each lit its own way)
mesh.update()
obj = bpy.data.objects.new("RigStage", mesh)
bpy.context.scene.collection.objects.link(obj)

# does it face inward? (a face's normal against the way out from the middle)
outward = sum(1 for p in mesh.polygons if p.normal.dot(p.center) > 0)
if outward:
    raise SystemExit(f"{outward} of {len(mesh.polygons)} faces look outward")

out.mkdir(parents=True, exist_ok=True)
bpy.ops.export_scene.fbx(filepath=str(out / "RigStage.fbx"), use_selection=False, object_types={"MESH"}, mesh_smooth_type="OFF",
                         use_tspace=True, path_mode="STRIP", use_triangles=True, bake_anim=False, use_custom_props=True,
                         global_scale=0.01)   # Blender writes FBX in centimetres; the SDK reads the raw numbers as metres
print(f"RigStage.fbx: {len(mesh.polygons) * 2} triangles, 1 material, radius {RADIUS} m")
