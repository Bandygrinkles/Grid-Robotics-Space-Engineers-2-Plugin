# Forges the Mech Command Pad's model: the game's pistol grip (CharacterTools/Pistol: its frame below the slide, trigger,
# grip panels; their meshes, UVs and the pistol's material) carrying a small tablet tilted back toward the holder's eyes: a
# dark body with rounded edges, a black screen with a green radar and order list glowing on it, status lights under it, an
# antenna, ribs on its back, on a hinge over the frame. --warp: the Grid Warp Remote instead: the same pad glowing red, a
# warp portal for the radar, the list its grids; and its ammo's icon, a Grid Warp Charge (a cell with glowing bands).
#
#   blender --background --factory-startup --python tools/commandpad/forge_command_pad.py -- sdkmod/GridRobotics/Assets/CommandPad [--sdk <Mod SDK>] [--preview <folder>]
#   blender --background --factory-startup --python tools/commandpad/forge_command_pad.py -- sdkmod/GridRobotics/Assets/WarpRemote --warp
#
# Writes CommandPad.fbx, _LOD1, _LOD2 (in the hand and dropped: one model), CommandPad_collision.gltf, CommandPad_800.png
# (its icon) and tools/commandpad/layout.json (materials, triangles, the SDK's plan) for make_command_pad.py (--warp:
# WarpRemote*, WarpCharge_200.png and layout_warp.json).
# Coordinates: Blender Z up, +Y the pistol's front, metres; the origin the pistol's (where the hand holds it).
import bpy, bmesh, sys, os, json, math, struct, base64
from mathutils import Vector, Matrix

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []


def option(name):
    if name in argv:
        i = argv.index(name)
        value = argv[i + 1]
        del argv[i:i + 2]
        return value
    return None


SDK_ARG = option("--sdk")
PREVIEW = option("--preview")
WARP = "--warp" in argv
if WARP:
    argv.remove("--warp")
REMOTE = "--remote" in argv  # (the Grid Remote, the pad glowing white, the radar as the pad's)
if REMOTE:
    argv.remove("--remote")
TELEPORT = "--teleport" in argv  # (the Teleport Pad)
if TELEPORT:
    argv.remove("--teleport")
STEM = "GridRemote" if REMOTE else "WarpRemote" if WARP else "TeleportPad" if TELEPORT else "CommandPad"
OUT = os.path.abspath(argv[0] if argv else ".")
LAYOUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "layout_remote.json" if REMOTE else "layout_warp.json" if WARP else "layout_teleport.json" if TELEPORT else "layout.json")
os.makedirs(OUT, exist_ok=True)

PISTOL = ("CharacterTools", "Pistol", "Models")
# the pistol's parts left out (its first level): the slide and everything on or ahead of it
DROP0 = ("button_low", "front_rack_low", "front_railing1_low", "front_railing2_low", "frontfire_low", "frontslot_low",
         "railling_low", "shell_casing_low", "upperpart_low", "visor_low")
FRAME0 = "Pistol_Warfare"          # its frame: cut below the slide
FRAME1 = "Pistol_LOD1"             # its second level's body: cut the same way
DROP1 = ("Pistol.001",)            # (its second level's front sight block)
CUT_Z = 0.074                      # the frame cut here (the slide above it gone); the pad's base covers the cut

GLOW, SCREEN, BODY, FRAME = "EmissiveWhite" if REMOTE else "EmissiveRed" if WARP else "EmissiveGreen", "BlackScreen", "PaintedMetalDarker", "Pistol"
COLOURS = {BODY: (0.07, 0.075, 0.085, 1), SCREEN: (0.01, 0.01, 0.012, 1), GLOW: (0.8, 0.92, 1.0, 1) if REMOTE else (1.0, 0.13, 0.08, 1) if WARP else (0.34, 1.0, 0.02, 1),
           FRAME: (0.25, 0.26, 0.28, 1)}

# the tablet: its middle, how far it leans back from upright (its top away from the holder), its size
PAD_AT = Vector((0.0, 0.006, 0.136))
LEAN = math.radians(35)
PAD_W, PAD_H, PAD_T = 0.124, 0.084, 0.013
BEVEL = 0.0028
SCREEN_IN = 0.0075                 # the screen's edge in from the body's
U = Vector((1, 0, 0))                                   # across the pad
V = Vector((0, math.sin(LEAN), math.cos(LEAN)))         # up the pad
N = U.cross(V)                                          # out of its screen (toward the holder's eyes)
BASE = (-0.058, 0.080, 0.0255, CUT_Z - 0.004, CUT_Z + 0.010)   # the base over the frame's cut: y from, to, half width, z from, to
HINGE_R, HINGE_L = 0.0075, 0.050  # the hinge behind the pad's lower part: its radius, length (across)
HINGE_AT = PAD_AT + V * -0.012 + N * -(PAD_T / 2 + HINGE_R * 0.6)   # (its middle: touching the pad's back)


def find_sdk_folder():
    if SDK_ARG:
        return SDK_ARG
    sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
    try:
        from rmtools import find_sdk
        p = find_sdk(None)
        return str(p) if p else None
    except Exception as e:
        print("forge: can't look for the Mod SDK:", e)
        return None


SDK = find_sdk_folder()
if not SDK:
    raise SystemExit("forge: the Mod SDK wasn't found (its copy of the game's pistol is needed): pass --sdk <folder>")
VANILLA = os.path.join(SDK, "GameData", "Vanilla", "Assets")


def game_file(parts, name):
    p = os.path.join(VANILLA, *parts, name)
    if not os.path.exists(p):
        raise SystemExit(f"forge: {p} isn't there (the Mod SDK's copy of the game's content)")
    return p


def mat(name):
    m = bpy.data.materials.get(name)
    if m is None:
        m = bpy.data.materials.new(name)
        m.diffuse_color = COLOURS.get(name, (0.5, 0.5, 0.5, 1))
    return m


def clear():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def export_fbx(path):
    bpy.ops.export_scene.fbx(filepath=path, use_selection=False, object_types={"MESH"}, mesh_smooth_type="FACE",
                             use_tspace=True, path_mode="STRIP", use_triangles=True, bake_anim=False, use_custom_props=True,
                             global_scale=0.01)   # Blender writes FBX in centimetres; the SDK reads the raw numbers as metres


def triangles_of(objs):
    return sum(len(p.vertices) - 2 for o in objs for p in o.data.polygons)


def bounds(objs):
    lo = Vector((1e9,) * 3); hi = Vector((-1e9,) * 3)
    for o in objs:
        for v in o.data.vertices:
            w = o.matrix_world @ v.co
            lo = Vector(map(min, lo, w)); hi = Vector(map(max, hi, w))
    return lo, hi


def materials_of(objs):
    return sorted({s.material.name for o in objs for s in o.material_slots if s.material})


def import_game(parts, name):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=game_file(parts, name))
    bpy.context.view_layer.update()
    objs = []
    new = list(set(bpy.data.objects) - before)
    # every part its own object, at the top: a part left parented to the pistol's frame was written with its own scale
    # on top of the frame's, a hundred times too big (the grip panels, the trigger guard: held in the third-person
    # view they stood metres tall)
    worlds = {o: o.matrix_world.copy() for o in new}
    for o in new:
        o.parent = None
    for o in new:
        if o.type != "MESH" or not len(o.data.vertices):
            bpy.data.objects.remove(o)
            continue
        if worlds[o] != Matrix.Identity(4):
            o.data.transform(worlds[o])
        o.matrix_world = Matrix.Identity(4)
        for s in o.material_slots:
            if s.material:
                s.material = mat(s.material.name.split(".")[0])
        objs.append(o)
    return objs


def cut_top(o):
    bm = bmesh.new()
    bm.from_mesh(o.data)
    bmesh.ops.bisect_plane(bm, geom=bm.verts[:] + bm.edges[:] + bm.faces[:], plane_co=(0, 0, CUT_Z), plane_no=(0, 0, 1), clear_outer=True)
    bm.to_mesh(o.data)
    bm.free()


def pistol(level):
    """The pistol's grip and frame at its level 0 or 1 (cut below the slide)."""
    if level == 0:
        objs = import_game(PISTOL, "Pistol.fbx")
        drop, frame = DROP0, FRAME0
    else:
        objs = import_game(PISTOL, "Pistol_LOD1.fbx")
        drop, frame = DROP1, FRAME1
    for d in drop + (frame,):
        if not any(o.name.startswith(d) for o in objs):
            raise SystemExit(f"forge: the game's pistol has no part named {d}... any more: look at it")
    out = []
    for o in objs:
        if any(o.name.startswith(d) for d in drop):
            bpy.data.objects.remove(o)
            continue
        if o.name.startswith(frame) or level > 0:
            cut_top(o)
        out.append(o)
    if materials_of(out) != [FRAME]:
        raise SystemExit(f"forge: the pistol's parts kept should all be on its own material, not {materials_of(out)}")
    return out


# ------------------------------------------------------------------------------------------------- our own shapes
def box_uv(bm, scale=2.0):
    uv = bm.loops.layers.uv.verify()
    for f in bm.faces:
        n = f.normal
        ax = max(range(3), key=lambda i: abs(n[i]))
        for l in f.loops:
            co = l.vert.co
            u, v = [(co.y, co.z), (co.x, co.z), (co.x, co.y)][ax]
            l[uv].uv = (u * scale, v * scale)


def glow_uv(bm):
    """The glow's UVs: all within a few texels of its texture's middle (its brightest)."""
    uv = bm.loops.layers.uv.verify()
    for f in bm.faces:
        for l in f.loops:
            co = l.vert.co
            l[uv].uv = (0.5 + co.x * 0.02, 0.5 + (co.y + co.z) * 0.02)


def make(name, bm, material, smooth=False):
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    bm.normal_update()
    (glow_uv if material == GLOW else box_uv)(bm)
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    for p in me.polygons:
        p.use_smooth = smooth
    o = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(o)
    o.data.materials.append(mat(material))
    return o


def pad_point(u, v, n):
    """A point in the pad's frame (across, up, out of the screen) about its middle."""
    return PAD_AT + U * u + V * v + N * n


def pad_box(u0, u1, v0, v1, n0, n1, bevel=0.0, segs=1):
    bm = bmesh.new()
    vs = [bm.verts.new(pad_point(u, v, n)) for u in (u0, u1) for v in (v0, v1) for n in (n0, n1)]
    for f in ((0, 1, 3, 2), (4, 6, 7, 5), (0, 4, 5, 1), (2, 3, 7, 6), (0, 2, 6, 4), (1, 5, 7, 3)):
        bm.faces.new([vs[i] for i in f])
    bm.normal_update()
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    if bevel > 0:
        bmesh.ops.bevel(bm, geom=bm.edges[:], offset=bevel, segments=segs, affect="EDGES", profile=0.5)
    return bm


def world_box(lo, hi):
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    for v in bm.verts:
        v.co = Vector(((lo[i] + hi[i]) / 2 + v.co[i] * (hi[i] - lo[i]) for i in range(3)))
    return bm


def flat_quads(quads, lift):
    """Flat quads on the screen (each (u0, v0, u1, v1)), lift above its face."""
    bm = bmesh.new()
    for u0, v0, u1, v1 in quads:
        vs = [bm.verts.new(pad_point(u, v, lift)) for u, v in ((u0, v0), (u1, v0), (u1, v1), (u0, v1))]
        bm.faces.new(vs)
    return bm


def ring(bm, cu, cv, r, w, segs, lift, a0=0.0, a1=2 * math.pi):
    full = abs(a1 - a0 - 2 * math.pi) < 1e-6
    n = segs if full else segs + 1
    outer, inner = [], []
    for k in range(n):
        a = a0 + (a1 - a0) * k / segs
        d = (math.cos(a), math.sin(a))
        outer.append(bm.verts.new(pad_point(cu + d[0] * (r + w / 2), cv + d[1] * (r + w / 2), lift)))
        inner.append(bm.verts.new(pad_point(cu + d[0] * (r - w / 2), cv + d[1] * (r - w / 2), lift)))
    for k in range(segs):
        j = (k + 1) % n
        bm.faces.new((inner[k], outer[k], outer[j], inner[j]))


def line(u0, v0, u1, v1, w):
    """A thin line as a quad (u, v)."""
    du, dv = u1 - u0, v1 - v0
    l = math.hypot(du, dv) or 1.0
    pu, pv = -dv / l * w / 2, du / l * w / 2
    return [(u0 + pu, v0 + pv), (u1 + pu, v1 + pv), (u1 - pu, v1 - pv), (u0 - pu, v0 - pv)]


def poly(bm, pts, lift):
    bm.faces.new([bm.verts.new(pad_point(u, v, lift)) for u, v in pts])


FRONT = PAD_T / 2                  # the body's screen face (out of the screen)
SW, SH = PAD_W / 2 - SCREEN_IN, PAD_H / 2 - SCREEN_IN   # the screen's half size
SCREEN_V = 0.004                   # the screen sits a little high (status lights under it)
RADAR = (-0.026, SCREEN_V, 0.0235)  # its middle (u, v) and radius


def screen_ui(level):
    """The screen's glow (level 0: all of it; 1: its frame and the dropdown's box): a small UI screen, as the tool's own
    panel shows it with Alt held: a title bar, a dropdown box with its arrow, the list open under it (its first row
    picked), and two pips (its two shots: pick, then confirm)."""
    bm = bmesh.new()
    lift = FRONT + 0.0009
    top, bottom = SCREEN_V + SH - 0.002, SCREEN_V - SH + 0.008
    left, right = -SW + 0.004, SW - 0.004
    f = 0.0009

    def box(u0, v0, u1, v1, w=f):
        for p in (line(u0, v0, u1, v0, w), line(u1, v0, u1, v1, w), line(u1, v1, u0, v1, w), line(u0, v1, u0, v0, w)):
            poly(bm, p, lift)

    def bar(u0, v, length, h):
        poly(bm, [(u0, v - h / 2), (u0 + length, v - h / 2), (u0 + length, v + h / 2), (u0, v + h / 2)], lift)

    # the dropdown's box, its picked line and its arrow
    d_top, d_bot = top - 0.0125, top - 0.0245
    box(left + 0.002, d_bot, right - 0.002, d_top)
    au, av = right - 0.0095, (d_top + d_bot) / 2
    poly(bm, [(au - 0.0035, av + 0.0018), (au - 0.0035 + 0.007, av + 0.0018), (au, av - 0.0022)][::-1], lift)
    if level == 0:
        # the title (a short bar) under the top edge
        bar(left + 0.003, top - 0.0055, 0.034, 0.0028)
        bar(left + 0.006, av, 0.052, 0.0024)   # (the pick's name)
        # the list under it: three rows, the first picked (a filled bar and a marker)
        l_top, row = d_bot - 0.003, 0.0075
        box(left + 0.002, l_top - 3 * row - 0.002, right - 0.002, l_top)
        for k in range(3):
            v = l_top - row * (k + 0.5) - 0.001
            bar(left + 0.009, v, 0.058 - 0.008 * k, 0.0022 if k else 0.0030)
            if k == 0:
                poly(bm, [(left + 0.004, v - 0.0022), (left + 0.0072, v), (left + 0.004, v + 0.0022)], lift)
        # its two shots: two pips at the bottom right
        for k in range(2):
            ring(bm, right - 0.006 - k * 0.0075, l_top - 3 * row - 0.0055, 0.0022, 0.0012, 16, lift)
    # the screen's frame (thin glowing lines across its top and bottom)
    for p in (line(-SW + 0.002, SCREEN_V + SH - 0.002, SW - 0.002, SCREEN_V + SH - 0.002, f),
              line(-SW + 0.002, SCREEN_V - SH + 0.002 + 0.006, SW - 0.002, SCREEN_V - SH + 0.002 + 0.006, f)):
        poly(bm, p, lift)
    return bm


def pad_parts(level):
    """The tablet, its base and hinge: (name, bmesh, material)."""
    parts = []
    body = pad_box(-PAD_W / 2, PAD_W / 2, -PAD_H / 2, PAD_H / 2, -PAD_T / 2, PAD_T / 2,
                   bevel=BEVEL if level < 2 else 0.0, segs=2 if level == 0 else 1)
    parts.append(("PadBody", body, BODY))
    if level == 2:
        return parts
    # the screen (a black pane, a hair above the body's face), raised a little toward the bottom for its lights
    scr = flat_quads([(-SW, SCREEN_V - SH + 0.006, SW, SCREEN_V + SH)], FRONT + 0.0004)
    parts.append(("Screen", scr, SCREEN if level == 0 else BODY))
    parts.append(("ScreenUI", screen_ui(level), GLOW))
    # status lights under the screen
    lights = bmesh.new()
    for k in range(3):
        u = -0.018 + k * 0.018
        v = -PAD_H / 2 + 0.0045
        s = 0.0016
        poly(lights, [(u - s, v - s * 0.6), (u + s, v - s * 0.6), (u + s, v + s * 0.6), (u - s, v + s * 0.6)], FRONT + 0.0004)
    parts.append(("StatusLights", lights, GLOW))
    # the base over the frame's cut, and the hinge
    y0, y1, w, z0, z1 = BASE
    base = world_box((-w, y0, z0), (w, y1, z1))
    if level == 0:
        bmesh.ops.bevel(base, geom=base.edges[:], offset=0.002, segments=1, affect="EDGES", profile=0.5)
    parts.append(("Base", base, BODY))
    centre, r, length = HINGE_AT, HINGE_R, HINGE_L
    hinge = bmesh.new()
    bmesh.ops.create_cone(hinge, cap_ends=True, segments=16 if level == 0 else 8, radius1=r, radius2=r, depth=length)
    bmesh.ops.transform(hinge, matrix=Matrix.Translation(centre) @ Matrix.Rotation(math.radians(90), 4, "Y"), verts=hinge.verts)
    parts.append(("Hinge", hinge, BODY))
    # a block from the base up to the hinge
    parts.append(("Neck", world_box((-0.011, centre.y - 0.009, z1 - 0.001), (0.011, centre.y + 0.009, centre.z)), BODY))
    if level == 0:
        # the antenna on its top right corner (its tip glowing) and ribs across its back
        ant = bmesh.new()
        bmesh.ops.create_cone(ant, cap_ends=True, segments=10, radius1=0.0028, radius2=0.0020, depth=0.026)
        top = pad_point(PAD_W / 2 - 0.012, PAD_H / 2 + 0.013, -0.002)
        rot = Vector((0, 0, 1)).rotation_difference(V).to_matrix().to_4x4()
        bmesh.ops.transform(ant, matrix=Matrix.Translation(top) @ rot, verts=ant.verts)
        parts.append(("Antenna", ant, BODY))
        tip = bmesh.new()
        bmesh.ops.create_icosphere(tip, subdivisions=1, radius=0.0032)
        bmesh.ops.translate(tip, vec=pad_point(PAD_W / 2 - 0.012, PAD_H / 2 + 0.0275, -0.002), verts=tip.verts)
        parts.append(("AntennaTip", tip, GLOW))
        for k, v in enumerate((-0.022, 0.0, 0.022)):
            parts.append((f"Rib{k}", pad_box(-PAD_W / 2 + 0.012, PAD_W / 2 - 0.012, v - 0.003, v + 0.003, -PAD_T / 2 - 0.0022, -PAD_T / 2 + 0.0005,
                                             bevel=0.0008), BODY))
        # grips at its sides
        for s in (1, -1):
            parts.append((f"SideGrip{'R' if s > 0 else 'L'}", pad_box(s * PAD_W / 2 - 0.0016, s * PAD_W / 2 + 0.0016, -0.026, 0.026, -0.004, 0.004,
                                                                  bevel=0.0007), BODY))
    return parts


def grip_outline():
    """The pistol's grip as one slanted block (the last level)."""
    pts = [(x, y, z) for x in (-0.016, 0.016) for y, z in ((-0.104, -0.042), (-0.062, -0.042), (-0.040, CUT_Z), (0.075, CUT_Z))]
    pts += [(x, 0.075, 0.035) for x in (-0.016, 0.016)]
    bm = bmesh.new()
    for p in pts:
        bm.verts.new(p)
    bmesh.ops.convex_hull(bm, input=bm.verts[:])
    return bm


def pad(level):
    clear()
    objs = pistol(level) if level < 2 else [make("Grip", grip_outline(), BODY)]
    for name, bm, material in pad_parts(level):
        objs.append(make(name, bm, material, smooth=name in ("Hinge", "Antenna", "AntennaTip")))
    return objs


# ------------------------------------------------------------------------------------------------ the SDK's limits
ROWS = [(0.25, [4000, 700, 32]), (0.5, [12000, 2000, 400, 32]), (2.5, [24000, 7000, 3000, 400, 32]), (5.0, [40000, 14000, 6000, 800, 32])]
STEPS = [(6 * s * s, v) for s, v in ROWS]


def sdk_plan(lo, hi, lod0):
    """The Mod SDK's LOD count and per-level triangle limits (ModelLimitsChecker; as forge_gravity_gun.py's)."""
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
        limits.append(int(STEPS[li][1][-1]) if (ratio < 25 / 74 and idx == len(STEPS[li][1]) - 1) else int(data[idx]))
    return count, limits, surface


MAX_MATERIALS = (4, 3, 1)   # (an under-0.5 m model: 4, then 3; the last level 1)

objs = pad(0)
lo, hi = bounds(objs)
count, limits, surface = sdk_plan(lo, hi, triangles_of(objs))
if count != 3:
    raise SystemExit(f"forge: the SDK would want {count} levels, not the 3 this forge makes ({limits}, surface {surface:.3f})")
tris, mats = [], {}
for lod in range(count):
    objs = pad(lod)
    export_fbx(os.path.join(OUT, STEM + ("" if lod == 0 else f"_LOD{lod}") + ".fbx"))
    t, m = triangles_of(objs), materials_of(objs)
    if lod > 0 and t > limits[lod]:
        raise SystemExit(f"forge: level {lod} has {t} triangles, over the SDK's {limits[lod]}")
    if len(m) > MAX_MATERIALS[lod]:
        raise SystemExit(f"forge: level {lod} has {len(m)} materials ({m}), over the SDK's {MAX_MATERIALS[lod]}")
    if t == 0:
        raise SystemExit(f"forge: level {lod} is empty")
    tris.append(t)
    mats[str(lod)] = m
print(f"forge: {STEM}: {tris} triangles (the SDK's limits {limits}, first {'unlocked' if tris[0] > limits[0] else 'kept'}), materials {mats}")


# --------------------------------------------------------------------------------------------------------- collision
def write_gltf(path, pts, tri):
    """One convex collider (MSFT_collision_primitives), the buffers inline, Y up."""
    verts = [(x, z, -y) for x, y, z in pts]
    pos = b"".join(struct.pack("<3f", *v) for v in verts)
    idx = b"".join(struct.pack("<H", t) for t in tri)
    blob = pos + bytes((4 - len(pos) % 4) % 4)
    views = [{"buffer": 0, "byteLength": len(pos), "byteOffset": 0, "target": 34962},
             {"buffer": 0, "byteLength": len(idx), "byteOffset": len(blob), "target": 34963}]
    blob += idx
    gltf = {
        "asset": {"generator": "Grid Robotics forge_command_pad.py", "version": "2.0"},
        "extensionsUsed": ["MSFT_collision_primitives", "MSFT_rigid_bodies"],
        "extensions": {"MSFT_collision_primitives": {"colliders": [{"collisionSystems": ["System_0"], "collideWithSystems": ["System_0"], "convex": {"mesh": 0}}]},
                       "MSFT_rigid_bodies": {"physicsMaterials": [{"staticFriction": 0.5, "dynamicFriction": 0.5, "restitution": 0}]}},
        "scene": 0, "scenes": [{"name": "Scene", "nodes": [0]}],
        "nodes": [{"extensions": {"MSFT_rigid_bodies": {"rigidBody": {"inverseMass": 1}, "collider": 0, "physicsMaterial": 0}}, "mesh": 0, "name": "Outline"}],
        "meshes": [{"name": "Outline", "primitives": [{"attributes": {"POSITION": 0}, "indices": 1}]}],
        "accessors": [{"bufferView": 0, "componentType": 5126, "count": len(verts), "type": "VEC3",
                       "min": [min(v[j] for v in verts) for j in range(3)], "max": [max(v[j] for v in verts) for j in range(3)]},
                      {"bufferView": 1, "componentType": 5123, "count": len(tri), "type": "SCALAR"}],
        "bufferViews": views,
        "buffers": [{"byteLength": len(blob), "uri": "data:application/octet-stream;base64," + base64.b64encode(blob).decode()}],
    }
    with open(path, "w") as f:
        json.dump(gltf, f, indent=1)


def hull(points):
    bm = bmesh.new()
    for p in points:
        bm.verts.new(p)
    res = bmesh.ops.convex_hull(bm, input=bm.verts[:])
    for g in res["geom_interior"] + res["geom_unused"]:
        if isinstance(g, bmesh.types.BMVert) and g.is_valid:
            bm.verts.remove(g)
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    vs = list(bm.verts)
    index = {v: i for i, v in enumerate(vs)}
    centre = sum((v.co for v in vs), Vector()) / max(1, len(vs))
    tri = []
    for f in bm.faces:
        a, b, c = (index[v] for v in f.verts)
        n = (f.verts[1].co - f.verts[0].co).cross(f.verts[2].co - f.verts[0].co)
        if n.dot(f.verts[0].co - centre) < 0:
            b, c = c, b
        tri += [a, b, c]
    out = [tuple(v.co) for v in vs]
    bm.free()
    return out, tri


outline = [tuple(pad_point(u, v, n)) for u in (-PAD_W / 2, PAD_W / 2) for v in (-PAD_H / 2, PAD_H / 2) for n in (-PAD_T / 2, PAD_T / 2)]
outline += [(x, y, z) for x in (-0.018, 0.018) for y, z in ((-0.104, -0.042), (-0.062, -0.042), (0.080, CUT_Z), (-0.060, CUT_Z), (0.075, 0.03))]
pts, tri = hull(outline)
write_gltf(os.path.join(OUT, STEM + "_collision.gltf"), pts, tri)


# --------------------------------------------------------------------------------------------- the icon (and preview)
def look_materials():
    tex = None
    try:
        tex = bpy.data.images.load(game_file(("CharacterTools", "Pistol", "Materials"), "Pistol_albedo.png"))
    except SystemExit:
        pass
    for m in bpy.data.materials:
        m.use_nodes = True
        nt = m.node_tree
        b = nt.nodes.get("Principled BSDF") or nt.nodes.new("ShaderNodeBsdfPrincipled")
        col = COLOURS.get(m.name, (0.5, 0.5, 0.5, 1))
        b.inputs["Base Color"].default_value = col
        b.inputs["Metallic"].default_value = 0.5
        b.inputs["Roughness"].default_value = 0.4 if m.name != SCREEN else 0.15
        if m.name == FRAME and tex is not None:
            t = nt.nodes.new("ShaderNodeTexImage")
            t.image = tex
            nt.links.new(t.outputs["Color"], b.inputs["Base Color"])
        if m.name == GLOW:
            b.inputs["Emission Color"].default_value = col
            b.inputs["Emission Strength"].default_value = 3.0


def render(path, size, cam_from, target, ortho, transparent=True):
    scene = bpy.context.scene
    cam = scene.camera
    if cam is None:
        cam = bpy.data.objects.new("Cam", bpy.data.cameras.new("Cam"))
        scene.collection.objects.link(cam)
        scene.camera = cam
        for name, rot, energy in (("Key", (50, 10, 200), 4.5), ("Fill", (60, -10, -40), 2.0), ("Rim", (-30, 0, 90), 2.5)):
            sun = bpy.data.objects.new(name, bpy.data.lights.new(name, "SUN"))
            sun.data.energy = energy
            sun.rotation_euler = tuple(math.radians(a) for a in rot)
            scene.collection.objects.link(sun)
        world = bpy.data.worlds.new("World")
        world.color = (0.18, 0.19, 0.21)
        scene.world = world
    cam.data.type = "ORTHO"
    cam.data.ortho_scale = ortho
    cam.data.clip_start = 0.01
    cam.location = target + Vector(cam_from)
    cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.render.engine = "BLENDER_EEVEE"
    scene.render.film_transparent = transparent
    scene.render.resolution_x = scene.render.resolution_y = size
    scene.render.filepath = path
    bpy.ops.render.render(write_still=True)


pad(0)
look_materials()
centre = Vector((0, -0.01, 0.06))
# from behind and to the left, above: the screen toward the viewer, the grip below
render(os.path.join(OUT, STEM + "_800.png"), 800, (-0.7, -1.0, 0.75), centre, 0.30)
if PREVIEW:
    os.makedirs(PREVIEW, exist_ok=True)
    for name, frm, ortho in (("side", (1.2, 0, 0), 0.32), ("screen", tuple(N * 1.2), 0.2), ("front34", (0.8, 1.0, 0.6), 0.32),
                             ("firstperson", (0.15, -0.9, 0.35), 0.32), ("back34", (-0.7, 0.9, 0.5), 0.32)):
        render(os.path.join(PREVIEW, f"{'remote' if WARP else 'pad'}_{name}.png"), 700, frm, centre, ortho, transparent=False)


def charge_cell():
    """The Grid Warp Charge (only its icon: in the game it looks like the pistol's magazine dropped): a dark cell with two
    glowing bands, a cap at each end and a glowing contact on top."""
    clear()

    def cylinder(r0, r1, depth, z, segs=32):
        bm = bmesh.new()
        bmesh.ops.create_cone(bm, cap_ends=True, segments=segs, radius1=r0, radius2=r1, depth=depth)
        bmesh.ops.translate(bm, vec=(0, 0, z), verts=bm.verts)
        return bm
    make("Cell", cylinder(0.018, 0.018, 0.058, 0.0), BODY, smooth=True)
    for k, z in enumerate((-0.013, 0.011)):
        make(f"Band{k}", cylinder(0.0189, 0.0189, 0.006, z), GLOW, smooth=True)
    for k, z in enumerate((-0.0315, 0.0315)):
        make(f"Cap{k}", cylinder(0.0165, 0.0165, 0.005, z), SCREEN, smooth=True)
    make("Contact", cylinder(0.006, 0.005, 0.006, 0.037, segs=16), GLOW, smooth=True)


if WARP:
    charge_cell()
    look_materials()
    render(os.path.join(OUT, "WarpCharge_200.png"), 200, (0.45, -0.55, 0.42), Vector((0, 0, 0.002)), 0.105)

layout = {"materials": mats, "triangles": tris, "plans": {"count": count, "limits": limits, "surface": round(surface, 4),
                                                          "size": [round(v, 4) for v in (hi - lo)]}}
with open(LAYOUT, "w") as f:
    json.dump(layout, f, indent=1)
print(f"forged the {'Grid Remote' if REMOTE else 'Grid Warp Remote' if WARP else 'Teleport Pad' if TELEPORT else 'Mech Command Pad'} -> {OUT}")
