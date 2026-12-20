# Renders the orbital beacon items' icons: the forged beacon cube (sdkmod/GridRobotics/Assets/Beacon/Beacon.fbx) with its
# six face lights in each orbital's beacon colour (design/sheets/orbitals.json), one 200 px PNG per orbital on a
# transparent background, seen from above and to one side as the game's own item icons are. Each call has a beacon
# colour of its own, so the colour tells them apart on the hotbar.
#
#   blender --background --factory-startup --python tools/orbitals/render_beacon_icons.py -- <out folder>
#
# Writes <Orbital>Beacon_200.png per orbitals row (SentryDropBeacon_200.png ...); make_orbital_items.py names them.
import bpy, sys, os, json
from mathutils import Vector

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
OUT = os.path.abspath(argv[0] if argv else os.path.join(ROOT, "sdkmod", "GridRobotics", "Assets", "OrbitalItems"))
os.makedirs(OUT, exist_ok=True)
FBX = os.path.join(ROOT, "sdkmod", "GridRobotics", "Assets", "Beacon", "Beacon.fbx")
SHEET = os.path.join(ROOT, "design", "sheets", "orbitals.json")

BODY = (0.12, 0.125, 0.13)     # the cube's dark painted metal (as the forge colours it)
CHROME = (0.8, 0.81, 0.82)     # the bezels
GLOW = 1.6                     # the face lights a little brighter than their colour (they're lit)


def pascal(s):
    return "".join(p[:1].upper() + p[1:] for p in s.split("_"))


def linear(hex_rgb):
    """An sRGB hex colour as Blender's linear scene colour (so the render shows the hex colour)."""
    out = []
    for i in (0, 2, 4):
        c = int(hex_rgb[i:i + 2], 16) / 255
        out.append(c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4)
    return tuple(out)


with open(SHEET, encoding="utf-8-sig") as f:
    rows = json.load(f)["rows"]
colours = [r["beaconColor"].upper() for r in rows]
if len(set(colours)) != len(colours):
    raise SystemExit("render_beacon_icons: two orbitals share a beacon colour: their icons would look the same")

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=FBX, global_scale=100.0)   # (forged at 0.01: back to metres)
objs = [o for o in bpy.context.scene.objects if o.type == "MESH"]
if not objs:
    raise SystemExit("render_beacon_icons: no mesh in " + FBX)
lo = Vector((min(v[i] for o in objs for v in ((o.matrix_world @ p.co) for p in o.data.vertices)) for i in range(3)))
hi = Vector((max(v[i] for o in objs for v in ((o.matrix_world @ p.co) for p in o.data.vertices)) for i in range(3)))
centre = (lo + hi) / 2
size = max(hi - lo)

scene = bpy.context.scene
cam_data = bpy.data.cameras.new("Cam")
cam_data.type = "ORTHO"
cam_data.ortho_scale = size * 1.95
cam = bpy.data.objects.new("Cam", cam_data)
scene.collection.objects.link(cam)
cam.location = centre + Vector((1.0, -1.25, 0.95)) * (size * 4)
cam.rotation_euler = (centre - cam.location).to_track_quat("-Z", "Y").to_euler()
scene.camera = cam
scene.render.engine = "BLENDER_WORKBENCH"
scene.render.film_transparent = True
scene.view_settings.view_transform = "Standard"
sh = scene.display.shading
sh.light = "STUDIO"
sh.use_world_space_lighting = True
sh.studiolight_rotate_z = -0.6
sh.color_type = "MATERIAL"
sh.show_cavity = True
sh.show_shadows = False
sh.show_specular_highlight = True
scene.render.resolution_x = scene.render.resolution_y = 200   # (the game's item icons are 200 px)

mats = {m.name.split(".")[0]: m for m in bpy.data.materials}
for name, colour in (("PaintedMetalDarker", BODY), ("Chrome", CHROME)):
    if name in mats:
        mats[name].diffuse_color = (*colour, 1.0)
light = mats.get("EmissiveColorable")
if light is None:
    raise SystemExit("render_beacon_icons: the beacon has no EmissiveColorable material (its lights)")
for row in rows:
    lit = linear(row["beaconColor"])
    k = min(GLOW, 1.0 / max(max(lit), 1e-6))   # (brighter, its hue kept: no channel past full)
    light.diffuse_color = (*(c * k for c in lit), 1.0)
    scene.render.filepath = os.path.join(OUT, pascal(row["id"]) + "Beacon_200.png")
    bpy.ops.render.render(write_still=True)
    print("render_beacon_icons: " + scene.render.filepath)
