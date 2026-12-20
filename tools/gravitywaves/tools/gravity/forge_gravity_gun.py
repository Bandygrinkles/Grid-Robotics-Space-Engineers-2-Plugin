# Forges the Gravity Wave Gun's own model: the game's assault rifle (CharacterTools/Rifle, RifleIronSight) in a
# futuristic housing, the small gyroscope's orb (Blocks/Gyroscopes/Gyroscopes/50, its S3 sphere) for its barrel
# (sdkmod/GravityWaves/Assets/GravityWaveGun).
#
#   blender --background --factory-startup --python tools/gravity/forge_gravity_gun.py -- <out folder> [--sdk <Mod SDK folder>] [--preview <folder>]
#
# The rifle's stock, grip, trigger, magazine and its well, the drums at its sides and the hanger under its handguard
# are the game's own (their meshes, UVs, normals and the rifle's material, from the Mod SDK's copy of the game's
# content). Its long upper body, barrel, iron sights, rail and what was inside the upper are gone; in their place:
#   - a housing from the stock to the front, shorter than the rifle's upper (its lower rail cut behind a chin under the
#     housing's nose), built as the rifle's stock and magazine well are (v4: thinner and squared off as the rifle's upper,
#     from side-by-side screenshots; v5; v6): it starts where the stock's cheek rest ends, as high and wide as it and in its
#     polymer (an end cap, the stock's crown carried on, grip grooves across it, a seam), and grows to its full width with
#     its bottom following the stock's front slope; over the receiver it is as wide as the rifle's lower receiver, flush
#     with it; upright sides, a small rounded chamfer each side up to a wide flat top deck; the rifle's own gunmetal coat
#     (its texture: the old upper's clean patches); rows of long round-ended slots cut high on its sides with a short
#     upright groove under each gap and chrome screws in counterbores, each in the rifle's red ring (its texture's), the
#     rifle's barcode label behind them; on the deck two raised cover plates in the stock's polymer, chamfered all round,
#     their ends cut back at an angle, the glowing line set in the channel between their halves, chrome screws at their
#     corners in counterbores; the rear plate toothed as the rifle's rail, the front one with rows of chevron vents pointing
#     forward, a long slot cut in the deck either side of each, a clamp with two screws across the deck between them;
#     cooling ports across the nose's top, small slots low on its sides; light armour panels on its sides (PaintedMetalGrey)
#     with a long slot along each and screws at their ends, louvred vents behind them, a glowing cell window in a chrome
#     frame on each side, its seams grooves round it, a glowing strip along each side and three glowing coil bands round its
#     front between chrome rims (GravityGlow: the mod's own glowing material, the gravity wave beam's green); the chin under
#     its nose in the handguard's polymer. The recesses, screws, teeth and markings are in its first level only (Blender's
#     exact boolean cuts them; the farther levels are at the SDK's limits). No sight: it can't be aimed down (its aim button
#     is its wind);
#   - at its front a collar with a chrome socket, and four struts to a ring (a gimbal) round the orb, glowing within;
#   - the orb: the gyroscope's own (its mesh, its chrome windows and decals), at 0.34 its size, its axle along the
#     barrel; its painted shell light grey (a hand tool has no paint of its own), the trims round its windows glowing.
#     In the hand it is a part of its own that spins about its axle (make_gravity_gun.py: the game's own rotation
#     animation, as the gyroscope's orb and the paint gun's canisters spin), so it is a model of its own here.
# Each model in as many detail levels as the Mod SDK asks for (ModelLimitsChecker); the gun's first level is the
# rifle's own detail, over the SDK's suggestion for its size, as the rifle's is (make_gravity_gun.py unlocks that limit
# in the model's settings); its second is the rifle's own simpler level with a simpler housing, under the SDK's limit;
# its last the rifle's own outline.
#
# Writes:
#   GravityWaveGun.fbx, _LOD1, _LOD2        the gun in the hand (without its orb, and without its lights: Gravity Waves,
#                                           They're a model of their own, shown in the wielder's suit colour)
#   GravityWaveGun_Glow.fbx, _LOD1, _LOD2   the gun's lights alone (its coils, strips, cells, plates' lines, the gimbal's
#                                           ring; its last level the side strips only): make_gravity_gun.py makes one copy
#                                           per colour of the palette, the mod's script shows the one nearest the suit's
#   GravityWaveGun_Orb.fbx, _LOD1, _LOD2    the orb, about its own middle, its axle along the barrel (its last level a
#                                           plain ball: the gyroscope's own is a text FBX Blender can't read)
#   GravityWaveGun_Item.fbx, _LOD1, _LOD2   the gun dropped (a floating object: the orb in place, still)
#   GravityWaveGun_collision.gltf           a convex outline of the gun (what the dropped gun collides with)
#   GravityWaveGun_800.png                  the gun's icon (a render of it, as the game's are: transparent)
#   tools/gravity/layout.json               what make_gravity_gun.py needs (the orb's place, the barrel, materials,
#                                           triangles, the SDK's plans)
# Coordinates: Blender Z up, +Y the gun's front (its muzzle), metres; FBX written with the axes the game reads (model
# space is (x, z, -y)). The origin is the rifle's (the hand holds it there).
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
STEM = "GravityWaveGun"
OUT = os.path.abspath(argv[0] if argv else ".")
LAYOUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "layout.json")
os.makedirs(OUT, exist_ok=True)

RIFLE = ("CharacterTools", "Rifle", "Models", "RifleIronSight")
RIFLE_TEXTURE = ("CharacterTools", "Rifle", "Materials", "LOD0", "Rifle_Albedo.png")   # (the icon's render only)
ORB = ("Blocks", "Gyroscopes", "Gyroscopes", "50", "Models", "NonFractured", "S3 - Sphere")

# The rifle's parts left out (its first level's objects, by name): the long upper body and what was inside it, the
# barrel, the sights and the rail, the charging handle and ejection port on the upper.
DROP0 = ("Main_1_low.007", "Main_1_low.008", "Main_1_low.009", "Barrel_low", "IronSight", "Rail_low", "Topconnection_low",
         "Charging Handle", "EjectionPort", "Parts_low.014", "Parts_low.015", "Parts_low.020", "Hammer", "Cylinder_",
         "Gear_", "Connection_", "Front Hanger_low", "Parts_low.019")
KEEP0 = ("Back Stock_1_low", "Back Stock_2_low", "backpart_low", "Core_low", "MagRelease_low",
         "Main_2_low", "Parts_low.016", "Parts_low.017", "Parts_low.018", "RifleMagazine", "Trigger_low")
CUT0 = "Main_2_low"   # (its lower rail: cut at CUT_Y, its end in the chin)
# its second level's: the same parts (that level merges them differently); the upper and lower body are one object
# there, cut below the housing and at CUT_Y (CUT1)
DROP1 = ("RifleBody_LOD1.005", "RifleBody_LOD1.006", "RifleBody_LOD1.007", "RifleBody_LOD1.008", "RifleBody_LOD1.012",
         "RifleBody_LOD1.014", "RifleChargingHandle", "RifleGear", "RifleIronSight")
CUT1 = "RifleBody_LOD1.003"

# the orb: the gyroscope's at this size (9 cm across), its middle here (its axle on the barrel's line, the housing's
# middle height)
ORB_SCALE = 0.34
ORB_AT = Vector((0.0, 0.350, 0.010))
ORB_R, AXLE = 0.136 * ORB_SCALE, 0.161 * ORB_SCALE   # its ball's radius, its axle's half length
# the housing: (y, half width, bottom, top) along the gun, rear to front. v6, fitted to the rifle's own parts by slicing
# them (its old upper sat on them exactly):
#   - its rear starts where the stock's cheek rest ends (y -0.255, its top 48.5 mm, 17.3 mm half wide, an elliptic crown
#     16.5 mm tall), inside the stock's front face, and grows as the rifle's upper did: as high and wide as the stock's top
#     at first, to its full width (27 mm) by y -0.21, its bottom following the stock's front slope down to the receiver's;
#   - over the receiver as wide as the rifle's lower receiver under it (27.2 mm: flush with it in front of the magazine
#     well, no ledge; v4/v5 were 25.7), its bottom on the lower's top (-27.6 mm).
SHELL = [(-0.2565, 0.0160, 0.0120, 0.0460), (-0.2500, 0.0186, -0.0030, 0.0488), (-0.2400, 0.0222, -0.0050, 0.0505),
         (-0.2300, 0.0252, -0.0080, 0.0525), (-0.2200, 0.0268, -0.0150, 0.0545), (-0.2100, 0.0272, -0.0260, 0.0560),
         (-0.2000, 0.0272, -0.0285, 0.0570), (0.040, 0.0272, -0.0285, 0.0570), (0.140, 0.0272, -0.0285, 0.0565),
         (0.205, 0.0271, -0.0283, 0.0550), (0.240, 0.0266, -0.0280, 0.0520), (0.264, 0.0240, -0.0220, 0.0470),
         (0.278, 0.0212, -0.0170, 0.0400), (0.284, 0.0195, -0.0120, 0.0340)]
SIMPLE_SHELL = (0, 2, 5, 8, 10, 13)   # the stations its second level keeps (the same count as v5's: its triangles too)
FRONT = SHELL[-1][0]
# its crown: at the rear the stock's own (a wide elliptic round, 16.5 mm tall), by the full section a small rounded chamfer
# up to a wide flat deck (as v4's): (where it is the stock's, where it is the deck's) along y
CROWN_Y = (-0.252, -0.205)
CROWN_REAR = (0.83, 0.0165)           # its width (of the half width) and height (m) at the rear
CROWN_BODY = (0.10, 0.08)             # ... over the body: width (of the half width), height (of the housing's height)
BOTTOM_CHAMFER = (0.0040, 0.0024)     # its bottom edges: a small chamfer (in, up), as the rifle's upper's
CAP = -0.206                          # the polymer end cap behind this (the stock's polymer carried on to the seam here)
CUT_Y = 0.258                         # the rifle's lower rail cut here (its end in the chin)
CHIN = (0.250, 0.266, 0.0277, -0.073)  # the chin under the nose: from, to (y), half width (over the lower's 27.2 mm: its
#                                        cut end hidden), bottom (its top: the housing's)
COILS = (0.163, 0.186, 0.209)         # glowing coil bands round the housing's front (their middles)
COIL_LEN, COIL_OUT = 0.0075, 0.0014   # their length, how far they stand out of it
RIM_LEN, RIM_OUT = 0.0018, 0.0009     # the chrome rims either side of each
RING_R_GIMBAL, RING_T = 0.054, 0.006  # the gimbal ring round the orb (its radius, its tube's)
GLOW_R, GLOW_T = 0.0485, 0.0020       # the glowing ring within it
COLLAR = (0.019, 0.010, 0.010)        # the collar on the housing's front (outer, inner radius, depth)
SOCKET = (0.0080, 0.026)              # the chrome socket for the orb's rear axle (radius, length)
PLATES = [(-0.198, -0.046), (-0.036, 0.146)]   # the raised cover plates on the deck (from, to: on its flat, v6)
PLATE_W, PLATE_T = 0.42, 0.0030       # each plate's half width (of the housing's), its thickness
CHANNEL = 0.0016                      # half the channel between a plate's halves (the glowing line in it)
SEAMS = (CAP, -0.041)                 # panel seams round the housing (the end cap's, between the plates)
PANEL = (-0.010, 0.128)               # the light armour panels on the sides (from, to)
CELL = (-0.122, -0.074)               # the glowing cell windows on the sides (from, to: ahead of the stock, behind the drums)
VENTS = [(-0.196 + 0.012 * k) for k in range(5)]   # louvred vents behind the cells
# the top (v6), all at the first level:
CAP_GROOVES = (-0.2445, -0.2365, -0.2285, -0.2205)   # grip grooves across the end cap's crown (the stock's carried on)
CAP_GROOVE = (0.0007, 0.0008)          # their half width and depth
CLAMP = (-0.044, -0.038, 0.80, 0.0024)   # a clamp across the deck between the plates: from, to, half width (of the
#                                          housing's), height; two chrome screws in it
CHEVRONS = (0.026, 0.009, 35.0, 0.0010, 0.0014)   # the front plate's vents: clear of its ends by, pitch, angle back from
#                                                   across (degrees: chevrons pointing forward), half width, depth
# the rifle's own markings on it (its texture's, as decals of its own material): a red ring round each plate screw (the
# rifle's ringed screws), its barcode label on each side behind the slots
RING_UV = (0.6830, 0.2164, 0.0081)    # the ring's middle and radius in the rifle's texture
RING_R = (0.0025, 0.0036)             # the decal's inner and outer radius round a screw (m); the ring line between
BARCODE_UV = (0.4288, 0.0341, 0.4796, 0.0480)   # the label in the rifle's texture (u0, v0, u1, v1)
BARCODE = (-0.193, -0.165, 0.585)     # on the sides: from, to (y), its middle's height (of the wall)
# the rifle's own finish on the housing (v6): its material ("Rifle"), each part's faces mapped into clean patches of the
# rifle's texture (no labels, edges or baked bevels: rifle_tex analysis), by the way they face: the old upper's dark
# gunmetal coat (its sides' patch for faces looking sideways or along, its deck's for faces looking up or down) and the
# stock's mottled polymer (its cheek rest's top). (u0, v0, u1, v1) in the rifle's texture.
COAT_SIDE = (0.070, 0.033, 0.325, 0.077)
COAT_TOP = (0.128, 0.315, 0.413, 0.343)
POLY = (0.008, 0.503, 0.158, 0.572)
LOOKS = {"RifleCoat": (COAT_SIDE, COAT_SIDE, COAT_TOP), "RiflePolymer": (POLY, POLY, POLY)}   # (by x, y, z facing)
# the rifle's own precision (v5), cut into the housing at its first level as the rifle's upper's are (real recesses,
# Blender's exact boolean): rows of long round-ended slots high on its sides (the rifle's "- - -"), a short upright
# groove under each gap (its "|"), the seams real grooves round it, a toothed rail on the rear plate (its rail) with long
# slots in the deck beside it, screws sunk in counterbores with hex sockets, a long slot along each armour panel, small
# slots low on the nose (its small front slot)
SLOTS = [(-0.196, -0.166), (-0.154, -0.124), (-0.112, -0.074), (-0.020, 0.018), (0.036, 0.074), (0.092, 0.130)]
SLOT_Z, SLOT_DEPTH = (0.735, 0.825), 0.0016        # (fractions of the wall's height; how deep: their inner walls, lit
#                                                    and in shadow, are what shows them on the dark paint)
GROOVES = (-0.160, -0.118, 0.027, 0.083)           # the short upright grooves (under the slots' gaps)
GROOVE_Z, GROOVE_W = (0.50, 0.68), 0.0026
SEAM_W, SEAM_DEPTH = 0.0012, 0.0009                # the seams (SEAMS) as grooves round the housing
SCREWS = (-0.052, -0.030, 0.143)                   # screws in the slots' row (in counterbores), each side
RAIL = (0.024, 0.0060, 0.0028, 0.0012)             # the rear plate's teeth: clear of its ends by, pitch, slot width, depth
DECK_SLOT = (0.0172, 0.0015, 0.0008)               # the long slots in the deck beside the rail: |x|, half width, depth
NOSE_SLOTS = [(0.224, 0.244), (0.250, 0.264)]      # small slots low on the nose's sides
NOSE_Z = (0.40, 0.47)
PORTS = ((0.2235, 0.2310, 0.2385, 0.2460), 0.0090, 0.0012, 0.0012)   # cooling ports across the nose's top: y, half length, half width, depth
GLOW = "GravityGlow"                  # the mod's own glowing material (make_gravity_gun.py)
# the thin lights (v9): the side strips, the cover plates' lines and the cell windows read dimmer than the coils, seen
# mostly at a slant, down in their channels (their walls hiding much of them) and through more of the glass; the coils,
# round the housing, face the eye. Their own slot (the same material: make_gravity_gun.py gives both slots each palette
# colour's glow), and lifted to just under their glass, filling their channels (at the first level; the farther levels
# have no glass)
GLOW_LINE = "GravityGlowLine"
LINE_SINK = 0.0007                    # their glow's face below the housing's: just under the glass (0.6 mm)
# the lights sunk behind glass (v7; at the first level): each light in a recess cut into the housing, its glow down in
# it, a pane of the game's window glass over it flush with the housing (as the Plasma Cannon's coil glows inside its
# glass barrel): the side strips in channels, the cell windows in pockets behind a chrome bezel square with them (the old
# frame, its ends cut back, sat askew behind the window), the coils in grooves round the housing, the cover plates' lines
# under glass flush with the plates' tops
GLASS = "WindowGlass"                 # the panes' slot: the game's ClearGlass since v10 (make_gravity_gun.py MATERIAL_FILES)
GLASS_T = 0.0006                      # the panes' thickness (their outer faces flush with the housing)
LIGHT_DEPTH, LIGHT_SINK = 0.0022, 0.0012   # the strips' channels and the coils' grooves: how deep; the glow's face below
#                                            the housing's
SIDE_GLOW = (-0.200, COILS[0] - COIL_LEN, 0.385, 0.445)   # the side strips' channels: from, to, heights (of the wall)
CELL_POCKET = (0.23, 0.35, 0.0030, 0.0020)   # the cell windows' pockets: heights, depth, (v7's glow face: since v9 LINE_SINK)
BEZEL = (0.004, 0.025, 0.0004)        # the cell windows' chrome bezels: their width along the gun, height (of the wall),
#                                       how far they stand out (below the side strip's channel)

COLOURS = {   # (the preview and icon renders only: the game's look is the game's materials)
    "PaintedMetalDarker": (0.07, 0.075, 0.085, 1), "PaintedMetalGrey": (0.42, 0.44, 0.47, 1), "Chrome": (0.86, 0.87, 0.9, 1),
    "RifleCoat": (0.2, 0.21, 0.24, 1), "RiflePolymer": (0.2, 0.21, 0.24, 1), "RifleDecal": (0.2, 0.21, 0.24, 1),
    "WindowGlass": (0.70, 0.85, 0.90, 0.22),
    GLOW: (0.34, 1.0, 0.02, 1), GLOW_LINE: (0.34, 1.0, 0.02, 1), "AtlasDecal_Parts01": (0.55, 0.56, 0.58, 1), "Rifle": (0.2, 0.21, 0.24, 1),
    "RifleIronSight_LOD1": (0.2, 0.21, 0.24, 1), "RifleIronSight_LastLOD": (0.2, 0.21, 0.24, 1),
}


def find_sdk_folder():
    if SDK_ARG:
        return SDK_ARG
    sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
    try:
        from gwtools import find_sdk
        p = find_sdk(None)
        return str(p) if p else None
    except Exception as e:
        print("forge: can't look for the Mod SDK:", e)
        return None


SDK = find_sdk_folder()
if not SDK:
    raise SystemExit("forge: the Mod SDK wasn't found (its copy of the game's rifle and gyroscope is needed): pass --sdk <folder>")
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


def meshes():
    return [o for o in bpy.context.scene.objects if o.type == "MESH"]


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


# --------------------------------------------------------------------------------------------- the game's own meshes
def import_game(parts, name, rename=None):
    """A model of the game's into the scene (its objects as they are: the importer bakes their placement, normals kept),
    its material slots renamed (rename: game name -> ours), the empty ones gone."""
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=game_file(parts, name))
    bpy.context.view_layer.update()
    objs = []
    for o in set(bpy.data.objects) - before:
        if o.type != "MESH" or not len(o.data.vertices):
            bpy.data.objects.remove(o)
            continue
        if o.matrix_world != Matrix.Identity(4):   # (the game's are placed in their meshes; keep it so)
            o.data.transform(o.matrix_world)
            o.matrix_world = Matrix.Identity(4)
        for s in o.material_slots:
            if s.material:
                base = s.material.name.split(".")[0]
                s.material = mat((rename or {}).get(base, base))
        objs.append(o)
    return objs


def pick(objs, drop, keep=None, what=""):
    """The objects without those named in drop (by the start of their names); every name in drop (and keep) must be
    found, so a changed game model is noticed."""
    for d in drop:
        if not any(o.name.startswith(d) for o in objs):
            raise SystemExit(f"forge: the game's {what} has no part named {d}... any more: look at it")
    for k in keep or ():
        if not any(o.name.startswith(k) for o in objs):
            raise SystemExit(f"forge: the game's {what} has no part named {k}... any more: look at it")
    out = []
    for o in objs:
        if any(o.name.startswith(d) for d in drop):
            bpy.data.objects.remove(o)
        else:
            out.append(o)
    return out


def rifle(level):
    """The rifle's parts kept, at its level 0, 1 or 2."""
    if level == 0:
        objs = pick(import_game(RIFLE, "RifleIronSight.fbx"), DROP0, KEEP0, "rifle")
        for o in objs:
            if o.name.startswith(CUT0):   # (its lower rail ahead of the chin: gone)
                bm = bmesh.new()
                bm.from_mesh(o.data)
                bmesh.ops.bisect_plane(bm, geom=bm.verts[:] + bm.edges[:] + bm.faces[:], plane_co=(0, CUT_Y, 0), plane_no=(0, 1, 0),
                                       clear_outer=True)
                bm.to_mesh(o.data)
                bm.free()
        left = materials_of(objs)
        if left != ["Rifle"]:
            raise SystemExit(f"forge: the rifle's parts kept should all be on its own material, not {left}")
        return objs
    if level == 1:
        objs = pick(import_game(RIFLE, "RifleIronSight_LOD1.fbx"), DROP1, (CUT1,), "rifle (its second level)")
        for o in objs:
            if o.name.startswith(CUT1):   # (its upper body, under the housing, and anything ahead of the housing: gone)
                bm = bmesh.new()
                bm.from_mesh(o.data)
                for co, no in (((0, 0, min(s[2] for s in SHELL) + 0.004), (0, 0, 1)), ((0, CUT_Y, 0), (0, 1, 0))):
                    bmesh.ops.bisect_plane(bm, geom=bm.verts[:] + bm.edges[:] + bm.faces[:], plane_co=co, plane_no=no,
                                           clear_outer=True)
                bm.to_mesh(o.data)
                bm.free()
        return objs
    return import_game(RIFLE, "RifleIronSight_LOD2.fbx")


ORB_PAINT = {"PaintedMetalColorable": "PaintedMetalGrey", "AtlasDecal_Trims01": GLOW}


def orb(level, at=Vector((0, 0, 0))):
    """The gyroscope's orb at its level 0 or 1 (2: a plain ball), at our size, its axle (the gyroscope's X) along the
    barrel (+Y), its middle at at."""
    place = Matrix.Translation(at) @ Matrix.Rotation(math.radians(90), 4, "Z") @ Matrix.Scale(ORB_SCALE, 4)
    if level < 2:
        objs = import_game(ORB, "Gyroscope50_S3_Sphere.fbx" if level == 0 else "Gyroscope50_S3_Sphere_LOD1.fbx", ORB_PAINT)
        for o in objs:
            o.data.transform(place)
            o.name = "Orb"
        return objs
    bm = bmesh.new()
    bmesh.ops.create_icosphere(bm, subdivisions=1, radius=0.136 * ORB_SCALE)   # (20 triangles)
    bmesh.ops.translate(bm, vec=at, verts=bm.verts)
    return [make("Orb", bm, "PaintedMetalGrey", smooth=True)]


# ---------------------------------------------------------------------------------------------------- our own shapes
def box_uv(bm, scale=2.0):
    """UVs projected from the box's sides (the game's painted metals tile: 0.5 m a repeat)."""
    uv = bm.loops.layers.uv.verify()
    for f in bm.faces:
        n = f.normal
        ax = max(range(3), key=lambda i: abs(n[i]))
        for l in f.loops:
            co = l.vert.co
            u, v = [(co.y, co.z), (co.x, co.z), (co.x, co.y)][ax]
            l[uv].uv = (u * scale, v * scale)


# the lights' UVs: a light's glow can be the game's light-bulb glow (a lamp's:
# BlockMaterials/PBRLightBulbColorIndicator_NoShadow), whose texture (EmissiveOff_albedo.png, its colour and its
# extensions map, so how much each spot glows) is a bulb's glow: bright in its middle (0.6), dark to its edges and corners
# (0.13). Mapped from their places as the paints are (box_uv, 0.5 m a repeat), each light fell somewhere else on it: the
# coils on bright, the side strips and the cell windows on dark, four times dimmer. Now all of them in its middle: a small
# projection round (0.5, 0.5), a few texels across (not one point, so the game can still work out their tangents)
GLOW_UV = (0.5, 0.5, 0.02)   # the middle of the texture, and the UV units a metre round it


def glow_uv(bm):
    """A light's UVs: projected as box_uv's, but all within a few texels of the light-bulb glow texture's bright middle."""
    uv = bm.loops.layers.uv.verify()
    cu, cv, s = GLOW_UV
    for f in bm.faces:
        n = f.normal
        ax = max(range(3), key=lambda i: abs(n[i]))
        for l in f.loops:
            co = l.vert.co
            u, v = [(co.y, co.z), (co.x, co.z), (co.x, co.y)][ax]
            l[uv].uv = (cu + u * s, cv + v * s)


RIFLE_DENSITY = 5900 / 4096   # (the rifle's own texel density: its texture's UV units a metre)


def rifle_uv(bm, look):
    """UVs into the rifle's own texture (its "Rifle" material, look: LOOKS' patches by facing): each face by the way it
    faces (x, y or z) projected (y z, x z, y x), the part's faces of a facing fitted together, at one scale (no more than
    the rifle's own density), into the middle of their patch."""
    uv = bm.loops.layers.uv.verify()
    groups = {0: [], 1: [], 2: []}
    for f in bm.faces:
        n = f.normal
        groups[max(range(3), key=lambda i: abs(n[i]))].append(f)
    for ax, faces in groups.items():
        if not faces:
            continue
        u0, v0, u1, v1 = look[ax]
        a, b = ((1, 2), (0, 2), (1, 0))[ax]
        ps = [l.vert.co for f in faces for l in f.loops]
        amin, amax = min(p[a] for p in ps), max(p[a] for p in ps)
        bmin, bmax = min(p[b] for p in ps), max(p[b] for p in ps)
        s = min((u1 - u0) / max(amax - amin, 1e-6), (v1 - v0) / max(bmax - bmin, 1e-6), RIFLE_DENSITY)
        cu = (u0 + u1) / 2 - (amin + amax) / 2 * s
        cv = (v0 + v1) / 2 - (bmin + bmax) / 2 * s
        for f in faces:
            for l in f.loops:
                l[uv].uv = (cu + l.vert.co[a] * s, cv + l.vert.co[b] * s)


def make(name, bm, material, smooth=False):
    """A part as an object: smooth True or False for all its faces, or a set of the faces (by index) smooth. Material
    RifleCoat or RiflePolymer: the rifle's own material, its faces mapped into that look's patches of its texture
    (rifle_uv); RifleDecal: the rifle's own material, its UVs and its faces' facing its own (one of its markings)."""
    if material != "RifleDecal":
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    bm.normal_update()
    if material in LOOKS:
        rifle_uv(bm, LOOKS[material])
    elif material in (GLOW, GLOW_LINE):
        glow_uv(bm)   # (the lights: on the light-bulb glow's bright middle)
    elif material != "RifleDecal":
        box_uv(bm)
    if material in ("RifleCoat", "RiflePolymer", "RifleDecal"):
        material = "Rifle"
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    for p in me.polygons:
        p.use_smooth = (p.index in smooth) if isinstance(smooth, (set, frozenset)) else bool(smooth)
    o = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(o)
    o.data.materials.append(mat(material))
    return o


def loft(stations, caps=True):
    """Rings of points (each a profile of the same count) joined into a tube, its ends closed."""
    bm = bmesh.new()
    rings = [[bm.verts.new(p) for p in ring] for ring in stations]
    n = len(rings[0])
    for a, b in zip(rings, rings[1:]):
        for i in range(n):
            j = (i + 1) % n
            bm.faces.new((a[i], a[j], b[j], b[i]))
    if caps:
        bm.faces.new(rings[0])
        bm.faces.new(rings[-1][::-1])
    return bm


def wall_at(y):
    """The housing at y: (half width, bottom, top), between its stations."""
    for (y0, *a), (y1, *b) in zip(SHELL, SHELL[1:]):
        if y0 <= y <= y1:
            k = (y - y0) / (y1 - y0)
            return tuple(u + (v - u) * k for u, v in zip(a, b))
    return tuple(SHELL[0][1:] if y < SHELL[0][0] else SHELL[-1][1:])


def crown(y, w, h):
    """The housing's crown at y: its width (m, in from its side) and height (m, down from its top): the stock's wide
    elliptic round at the rear (CROWN_REAR), easing (smoothstep over CROWN_Y) to the body's small rounded chamfer."""
    t = min(1.0, max(0.0, (y - CROWN_Y[0]) / (CROWN_Y[1] - CROWN_Y[0])))
    k = 1.0 - t * t * (3 - 2 * t)   # (1 at the rear, 0 on the body)
    cw = w * (CROWN_BODY[0] + (CROWN_REAR[0] - CROWN_BODY[0]) * k)
    ch = CROWN_BODY[1] * h + (CROWN_REAR[1] - CROWN_BODY[1] * h) * k
    return cw, ch


def shell_profile(y, w, zb, zt, simple, out=0.0):
    """The housing's cross-section at y: a flat bottom with small chamfers at its edges (the rifle's upper's), upright
    sides, a rounded crown (crown(): the stock's at the rear, a small rounded chamfer on the body) up to a flat deck; out:
    that much bigger all round (for the bands on it). Seven points a side (five, simple), the same at every y."""
    h = zt - zb
    cw, ch = crown(y, w, h)
    bi, bu = BOTTOM_CHAMFER
    angles = (45,) if simple else (22.5, 45, 67.5)
    right = ([(w - bi, zb), (w, zb + bu), (w, zt - ch)]
             + [(w - cw + cw * math.cos(math.radians(a)), zt - ch + ch * math.sin(math.radians(a))) for a in angles]
             + [(w - cw, zt)])
    pts = right + [(-x, z) for x, z in reversed(right)]
    if out:
        cz = zb + 0.45 * h
        pts = [(x + math.copysign(out, x), z + math.copysign(out, z - cz)) for x, z in pts]
    return [(x, y, z) for x, z in pts]


def arch_flags(simple):
    """Which points of shell_profile's ring have smooth faces between them: none (its facets are flat, as the rifle's
    chamfers are)."""
    right = [False] * (5 if simple else 7)
    return right + right[::-1]


def crown_faces(bm):
    """The faces of a housing part on its rounded crown (by the way they face: up and out, not along the gun): shaded
    smooth, so the crown reads round as the stock's cheek rest does (the deck, the walls and the cuts stay crisp)."""
    bm.faces.index_update()
    bm.normal_update()
    return {f.index for f in bm.faces if abs(f.normal.y) < 0.25 and 0.10 < f.normal.z < 0.99 and abs(f.normal.x) > 0.08}


def moulded_faces(bm):
    """The end cap's faces shaded smooth: its crown and its flaring sides (a moulded piece, as the stock is); its bottom,
    its end and the grooves cut in it stay crisp."""
    bm.faces.index_update()
    bm.normal_update()
    return {f.index for f in bm.faces if abs(f.normal.y) < 0.6 and -0.3 < f.normal.z < 0.99}


def smooth_faces(flags, stations):
    """The faces of a loft of rings (stations of them, flags for each ring's points) between two flagged points."""
    n = len(flags)
    return {s * n + i for s in range(stations - 1) for i in range(n) if flags[i] and flags[(i + 1) % n]}


def top_at(y, x):
    """The height of the housing's top at y, x across (on its fine profile: its flat deck, then down its crown)."""
    w, zb, zt = wall_at(y)
    right = [(px, pz) for px, _, pz in shell_profile(y, w, zb, zt, False)[:7]]
    top = sorted(right[2:], key=lambda p: p[0])   # (the crown, from the deck's edge out)
    a = abs(x)
    if a <= top[0][0]:
        return zt
    for (x0, z0), (x1, z1) in zip(top, top[1:]):
        if a <= x1:
            return z0 + (z1 - z0) * (a - x0) / (x1 - x0)
    return top[-1][1]


def plate(y0, y1, simple):
    """A raised cover plate on the deck from y0 to y1: two halves either side of a channel (one piece, simple),
    chamfered along their edges, their ends cut back at an angle (as the rifle's stock plates are); its glowing line in
    the channel and a glass strip over it (None, simple). Returns (plate, line, glass).

    The glass runs the plate's whole length, its top flush with the halves' tops at every station, down their ends'
    slopes to their end faces, and the line dips under it there. (v7's glass, its own straight strip, stopped 10 mm
    short of each end: the line's ends showed past it and the glass ended in a step.)"""
    ys = [y0, y0 + 0.008, y1 - 0.008, y1] if simple else [y0, y0 + 0.004, y0 + 0.010] + \
        [y0 + 0.010 + (y1 - y0 - 0.020) * i / 6 for i in range(1, 6)] + [y1 - 0.010, y1 - 0.004, y1]
    halves = [[], []]
    line, glass = [], []
    for i, y in enumerate(ys):
        w, zb, zt = wall_at(y)
        base = top_at(y, 0.0) - 0.0004
        end = min(y - y0, y1 - y) / 0.010   # (0 at its ends: cut back at an angle there)
        th = PLATE_T * (0.3 + 0.7 * min(1.0, end))
        a = PLATE_W * w
        c = 0.0016 * min(1.0, 0.4 + end)
        if simple:
            halves[0].append([(-a, y, base), (a, y, base), (a - c, y, base + th), (-(a - c), y, base + th)])
            continue
        g = CHANNEL
        halves[0].append([(g, y, base), (a, y, base), (a - c, y, base + th), (g + 0.0005, y, base + th)])
        halves[1].append([(-(g + 0.0005), y, base + th), (-(a - c), y, base + th), (-a, y, base), (-g, y, base)])
        x, top = g + 0.0005, base + th   # (the halves' inner top edges)
        glass.append([(-x, y, top - GLASS_T), (x, y, top - GLASS_T), (x, y, top), (-x, y, top)])
        if 0 < i < len(ys) - 1:
            lt = top - GLASS_T - 0.0001   # (to just under the glass, down where its ends slope: v9)
            line.append([(-g, y, base + 0.0003), (g, y, base + 0.0003), (g, y, lt), (-g, y, lt)])
    bm = loft(halves[0])
    if not simple:
        other = loft(halves[1])
        me = bpy.data.meshes.new("tmp")
        other.to_mesh(me)
        other.free()
        bm.from_mesh(me)
        bpy.data.meshes.remove(me)
    return bm, (loft(line) if line else None), (loft(glass) if glass else None)


def slat(x, y, z, length, width, out, tilt):
    """A louvre on the housing's side: a thin plate standing out of it (x: its middle, out: how far), length up and
    down, width along the gun, tilted back by tilt (radians) about the gun's cross axis."""
    bm = bmesh.new()
    geom = bmesh.ops.create_cube(bm, size=1.0)
    vs = geom["verts"]
    bmesh.ops.scale(bm, vec=Vector((out, width, length)), verts=vs)
    bmesh.ops.rotate(bm, cent=(0, 0, 0), matrix=Matrix.Rotation(tilt, 3, "X"), verts=vs)
    bmesh.ops.translate(bm, vec=Vector((x, y, z)), verts=vs)
    return bm


def on_wall(y0, y1, z0, z1, out, side, n=4, chamfer=0.0):
    """A strip on the housing's side (side +1 right, -1 left) from y0 to y1, between heights z0..z1 of its upright wall
    (fractions of the housing's height), standing out of it by out; chamfer: its ends cut that much (fraction) back."""
    rings = []
    for i in range(n):
        y = y0 + (y1 - y0) * i / (n - 1)
        w, zb, zt = wall_at(y)
        h = zt - zb
        a, b = z0, z1
        if chamfer and i in (0, n - 1):
            a, b = (z0 + chamfer, z1) if i == 0 else (z0, z1 - chamfer)
        xi, xo = side * (w - 0.0005), side * (w + out)
        rings.append([(xi, y, zb + a * h), (xo, y, zb + a * h), (xo, y, zb + b * h), (xi, y, zb + b * h)])
    return loft(rings)


def in_wall(y0, y1, f0, f1, face, back, side, n=2):
    """A box sunk into the housing's upright side (side +1 right, -1 left) from y0 to y1, between heights f0..f1 of its
    wall (fractions), from `face` to `back` below its face (m): a light down in its recess, a pane flush with the wall
    (face 0), or (face below 0) a bar standing out of it."""
    rings = []
    for i in range(n):
        y = y0 + (y1 - y0) * i / (n - 1)
        w, zb, zt = wall_at(y)
        h = zt - zb
        xi, xo = side * (w - back), side * (w - face)
        rings.append([(xi, y, zb + f0 * h), (xo, y, zb + f0 * h), (xo, y, zb + f1 * h), (xi, y, zb + f1 * h)])
    return loft(rings)


def wall_rect(y0, y1, f0, f1):
    """A rectangle on the housing's wall ((y, z) points: a recess's outline, wall_cut) from y0 to y1, heights f0..f1."""
    return [(y0, wall_z(y0, f0)), (y1, wall_z(y1, f0)), (y1, wall_z(y1, f1)), (y0, wall_z(y0, f1))]


def bezel(y0, y1, f0, f1, side):
    """A chrome bezel square round a window in the housing's side (its opening y0..y1, heights f0..f1): four bars round
    it (BEZEL: their width along the gun, their height of the wall, how far they stand out), sunk a little into the wall."""
    width, hf, proud = BEZEL
    return join([in_wall(y0 - width, y1 + width, f1, f1 + hf, -proud, 0.0004, side),   # (above)
                 in_wall(y0 - width, y1 + width, f0 - hf, f0, -proud, 0.0004, side),   # (below)
                 in_wall(y0 - width, y0, f0, f1, -proud, 0.0004, side),                 # (behind)
                 in_wall(y1, y1 + width, f0, f1, -proud, 0.0004, side)])                # (ahead)


def prism(poly, axis, a0, a1):
    """A flat shape extruded: poly (2D) in the plane across axis ("X": (y, z); "Y": (x, z)), from a0 to a1 along it."""
    def p3(u, v, a):
        return (a, u, v) if axis == "X" else (u, a, v)
    return loft([[p3(u, v, a0) for u, v in poly], [p3(u, v, a1) for u, v in poly]])


def tube_y(centre, r_out, r_in, y0, y1, segs):
    """A ring about the barrel's line (centre: its x, z), from y0 to y1; r_in 0: a solid cylinder."""
    bm = bmesh.new()
    cx, cz = centre

    def circle(r, y):
        return [bm.verts.new((cx + r * math.cos(2 * math.pi * i / segs), y, cz + r * math.sin(2 * math.pi * i / segs)))
                for i in range(segs)]
    o0, o1 = circle(r_out, y0), circle(r_out, y1)
    for i in range(segs):
        j = (i + 1) % segs
        bm.faces.new((o0[i], o0[j], o1[j], o1[i]))
    if r_in <= 0:
        bm.faces.new(o0)
        bm.faces.new(o1[::-1])
        return bm
    i0, i1 = circle(r_in, y0), circle(r_in, y1)
    for i in range(segs):
        j = (i + 1) % segs
        bm.faces.new((i0[j], i0[i], i1[i], i1[j]))
        bm.faces.new((o0[j], o0[i], i0[i], i0[j]))
        bm.faces.new((o1[i], o1[j], i1[j], i1[i]))
    return bm


def torus_y(centre, R, r, segs, sides):
    """A ring round the barrel's line (in the plane across it) at centre."""
    bm = bmesh.new()
    rings = []
    for i in range(segs):
        a = 2 * math.pi * i / segs
        ring = []
        for j in range(sides):
            b = 2 * math.pi * j / sides
            rad = R + r * math.cos(b)
            ring.append(bm.verts.new((centre.x + rad * math.cos(a), centre.y + r * math.sin(b), centre.z + rad * math.sin(a))))
        rings.append(ring)
    for i in range(segs):
        a, b = rings[i], rings[(i + 1) % segs]
        for j in range(sides):
            k = (j + 1) % sides
            bm.faces.new((a[j], a[k], b[k], b[j]))
    return bm


def strut(p0, p1, width, depth, caps=True):
    """A bar from p0 to p1 (its section width across, depth the other way)."""
    p0, p1 = Vector(p0), Vector(p1)
    d = (p1 - p0).normalized()
    side = d.cross(Vector((0, 1, 0))) if abs(d.y) < 0.99 else Vector((1, 0, 0))
    side.normalize()
    up = side.cross(d).normalized()
    sec = [side * sx * width / 2 + up * sz * depth / 2 for sx, sz in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
    return loft([[tuple(p0 + s) for s in sec], [tuple(p1 + s) for s in sec]], caps=caps)


# ------------------------------------------------------------- the rifle's precision: real recesses cut in (level 0)
def join(bms):
    """One bmesh of several (used up): the small parts of a kind as one object."""
    out = bmesh.new()
    me = bpy.data.meshes.new("join")
    for b in bms:
        b.to_mesh(me)
        b.free()
        out.from_mesh(me)
    bpy.data.meshes.remove(me)
    return out


def carve(bm, cutters):
    """bm with cutters (closed bmeshes) cut out of it (both used up): real recesses, as the rifle's slots, grooves and
    counterbores are cut into its upper (Blender's exact boolean, each cutter an operand of its own)."""
    if not cutters:
        return bm
    scene = bpy.context.scene
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    me = bpy.data.meshes.new("carve")
    bm.to_mesh(me)
    bm.free()
    before = len(me.polygons)
    target = bpy.data.objects.new("carve", me)
    scene.collection.objects.link(target)
    coll = bpy.data.collections.new("carvers")
    scene.collection.children.link(coll)
    tools = []
    for i, c in enumerate(cutters):
        bmesh.ops.recalc_face_normals(c, faces=c.faces[:])
        cm = bpy.data.meshes.new(f"carver{i}")
        c.to_mesh(cm)
        c.free()
        t = bpy.data.objects.new(f"carver{i}", cm)
        coll.objects.link(t)
        tools.append(t)
    mod = target.modifiers.new("carve", "BOOLEAN")
    mod.operation = "DIFFERENCE"
    mod.operand_type = "COLLECTION"
    mod.collection = coll
    mod.solver = "EXACT"
    dg = bpy.context.evaluated_depsgraph_get()
    ev = target.evaluated_get(dg)
    em = ev.to_mesh()
    out = bmesh.new()
    out.from_mesh(em)
    ev.to_mesh_clear()
    for t in tools:
        m = t.data
        bpy.data.objects.remove(t)
        bpy.data.meshes.remove(m)
    bpy.data.collections.remove(coll)
    bpy.data.objects.remove(target)
    bpy.data.meshes.remove(me)
    if len(out.faces) <= before:
        raise SystemExit(f"forge: a cut didn't take (Blender's boolean: {before} faces before, {len(out.faces)} after)")
    return out


def stadium(cu, cv, half_len, half_w, segs=8):
    """A round-ended slot's outline (u along it, v across): its middle, half its length and width (half_len > half_w),
    segs edges round each end."""
    a = half_len - half_w
    pts = [(cu + a + half_w * math.cos(-math.pi / 2 + math.pi * i / segs), cv + half_w * math.sin(-math.pi / 2 + math.pi * i / segs))
           for i in range(segs + 1)]
    return pts + [(cu - a + half_w * math.cos(math.pi / 2 + math.pi * i / segs), cv + half_w * math.sin(math.pi / 2 + math.pi * i / segs))
                  for i in range(segs + 1)]


def wall_cut(outline, side, depth, at=0.0):
    """A cutter for a recess depth into the housing's upright side (side +1 right, -1 left; at: a face standing that
    far out of it, a panel's), following its taper: outline (y, z) points."""
    outer, inner = [], []
    for y, z in outline:
        w = wall_at(y)[0] + at
        outer.append((side * (w + 0.003), y, z))
        inner.append((side * (w - depth), y, z))
    bm = loft([outer, inner])
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    return bm


def wall_z(y, f):
    """The height f (a fraction) up the housing's wall at y."""
    w, zb, zt = wall_at(y)
    return zb + f * (zt - zb)


def slot_outline(y0, y1, f0, f1, segs=8):
    """A long slot along the wall from y0 to y1, between heights f0..f1 of it (round ended): (y, z) points."""
    ym = (y0 + y1) / 2
    z0, z1 = wall_z(ym, f0), wall_z(ym, f1)
    return stadium(ym, (z0 + z1) / 2, (y1 - y0) / 2, (z1 - z0) / 2, segs)


def groove_outline(y, f0, f1, width, segs=6):
    """A short upright groove at y from height f0 to f1 (round ended): (y, z) points."""
    z0, z1 = wall_z(y, f0), wall_z(y, f1)
    return [(v, u) for u, v in stadium((z0 + z1) / 2, y, (z1 - z0) / 2, width / 2, segs)]


def seam_cut(yc, width, depth):
    """A cutter for a groove round the housing at yc (its seams): the housing's outline grown and shrunk, width long."""
    bm = bmesh.new()

    def ring(y, grow):
        w, zb, zt = wall_at(y)
        cz = zb + 0.45 * (zt - zb)
        return [bm.verts.new((x + math.copysign(1.0, x) * grow, y, z + math.copysign(1.0, z - cz) * grow))
                for x, _, z in shell_profile(y, w, zb, zt, False)]
    rings = [ring(yc - width / 2, 0.003), ring(yc + width / 2, 0.003), ring(yc + width / 2, -depth), ring(yc - width / 2, -depth)]
    n = len(rings[0])
    for a, b in zip(rings, rings[1:] + rings[:1]):
        for i in range(n):
            j = (i + 1) % n
            bm.faces.new((a[i], a[j], b[j], b[i]))
    return bm


def top_cut(outline, z_face, depth):
    """A cutter for a recess depth into a flat top at z_face (None: the housing's deck, following its slope): outline
    (x, y) points."""
    def z(y):
        return wall_at(y)[2] if z_face is None else z_face
    bm = loft([[(x, y, z(y) + 0.003) for x, y in outline], [(x, y, z(y) - depth) for x, y in outline]])
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    return bm


def box_at(centre, size):
    bm = bmesh.new()
    g = bmesh.ops.create_cube(bm, size=1.0)
    bmesh.ops.scale(bm, vec=Vector(size), verts=g["verts"])
    bmesh.ops.translate(bm, vec=Vector(centre), verts=g["verts"])
    return bm


def bore(p, axis, side, r, depth, segs=16):
    """A cutter for a round counterbore depth into a face at p looking along X (side +-1) or up (axis "Z")."""
    bm = bmesh.new()
    g = bmesh.ops.create_cone(bm, cap_ends=True, cap_tris=False, segments=segs, radius1=r, radius2=r, depth=depth + 0.003)
    bmesh.ops.translate(bm, vec=Vector((0, 0, (0.003 - depth) / 2)), verts=g["verts"])
    if axis != "Z":
        bmesh.ops.rotate(bm, cent=(0, 0, 0), matrix=Matrix.Rotation(side * math.pi / 2, 3, "Y"), verts=g["verts"])
    bmesh.ops.translate(bm, vec=Vector(p), verts=g["verts"])
    return bm


def screw(p, axis, side, r=0.0015, h=0.0012, segs=12):
    """A screw's head standing out of a counterbore's floor at p (along X, side +-1, or up, axis "Z"), and the cutter of
    the hex socket in it: (head, socket)."""
    head, sock = bmesh.new(), bmesh.new()
    g = bmesh.ops.create_cone(head, cap_ends=True, cap_tris=False, segments=segs, radius1=r, radius2=0.86 * r, depth=h)
    gs = bmesh.ops.create_cone(sock, cap_ends=True, cap_tris=False, segments=6, radius1=0.42 * r, radius2=0.42 * r, depth=0.0016)
    bmesh.ops.translate(head, vec=Vector((0, 0, h / 2)), verts=g["verts"])
    bmesh.ops.translate(sock, vec=Vector((0, 0, h + 0.0003)), verts=gs["verts"])   # (0.5 mm deep)
    rot = Matrix.Identity(3) if axis == "Z" else Matrix.Rotation(side * math.pi / 2, 3, "Y")
    for b, gg in ((head, g), (sock, gs)):
        bmesh.ops.rotate(b, cent=(0, 0, 0), matrix=rot, verts=gg["verts"])
        bmesh.ops.translate(b, vec=Vector(p), verts=gg["verts"])
    return head, sock


def screws(heads):
    """Screw heads (from screw()) as one part, their hex sockets cut in."""
    return carve(join([h for h, s in heads]), [s for h, s in heads])


def split_at(bm, y):
    """bm cut in two by the faces' middles: (those behind y, those ahead of it); bm used up."""
    me = bpy.data.meshes.new("split")
    bm.to_mesh(me)
    bm.free()
    halves = []
    for behind in (True, False):
        b = bmesh.new()
        b.from_mesh(me)
        gone = [f for f in b.faces if (f.calc_center_median().y < y) != behind]
        bmesh.ops.delete(b, geom=gone, context="FACES")
        halves.append(b)
    bpy.data.meshes.remove(me)
    return halves


def wall_decal(side, rows, uvs):
    """A decal of the rifle's own texture on the housing's upright side (side +1 right, -1 left): faces of (y, z) points
    (rows), a hair out of the wall, each point with its UV (uvs alike); its faces looking out, so it reads from outside
    (the left side's winding reversed)."""
    bm = bmesh.new()
    uvl = bm.loops.layers.uv.new()
    for ring, ring_uv in zip(rows, uvs):
        vs = [bm.verts.new((side * (wall_at(y)[0] + 0.00025), y, z)) for y, z in ring]
        order = list(range(len(vs))) if side > 0 else list(reversed(range(len(vs))))
        f = bm.faces.new([vs[i] for i in order])
        for l, i in zip(f.loops, order):
            l[uvl].uv = ring_uv[i]
    return bm


def ring_decal(side, y, z):
    """The rifle's red screw ring (its texture's: RING_UV) round a screw in the housing's side at y, z: an annulus a hair
    out of the wall (RING_R), the texture's ring line between its edges."""
    cu, cv, ruv = RING_UV
    r0, r1 = RING_R
    k = ruv / ((r0 + r1) / 2)   # (the texture's ring on the annulus' middle)
    segs = 16
    rows, uvs = [], []
    for i in range(segs):
        a0, a1 = 2 * math.pi * i / segs, 2 * math.pi * (i + 1) / segs
        quad = [(r0, a0), (r1, a0), (r1, a1), (r0, a1)]   # (counter-clockwise in (y, z): looking out of the right side)
        rows.append([(y + r * math.cos(a), z + r * math.sin(a)) for r, a in quad])
        uvs.append([(cu + k * r * math.cos(a), cv + k * r * math.sin(a)) for r, a in quad])
    return wall_decal(side, rows, uvs)


def barcode_decal(side):
    """The rifle's barcode label (its texture's: BARCODE_UV) on the housing's side (BARCODE), reading from outside."""
    u0, v0, u1, v1 = BARCODE_UV
    y0, y1, f = BARCODE
    zc = wall_z((y0 + y1) / 2, f)
    hz = (y1 - y0) * (v1 - v0) / (u1 - u0) / 2   # (its own proportions)
    quad = [(y0, zc - hz), (y1, zc - hz), (y1, zc + hz), (y0, zc + hz)]
    tex = [(u0, v0), (u1, v0), (u1, v1), (u0, v1)] if side > 0 else [(u1, v0), (u0, v0), (u0, v1), (u1, v1)]
    return wall_decal(side, [quad], [tex])


def slot2d(cx, cy, dx, dy, half_len, half_w, segs=4):
    """A round-ended slot's outline (x, y) about (cx, cy), along the unit way (dx, dy)."""
    nx, ny = -dy, dx
    return [(cx + u * dx + v * nx, cy + u * dy + v * ny) for u, v in stadium(0.0, 0.0, half_len, half_w, segs)]


def housing(level):
    """The housing at level 0 (fine), 1 (simple) or 2 (an outline, for a model the SDK wants four levels of):
    [(name, bmesh, material, optional)]; below level 0 the optional parts are added while the level stays under the
    SDK's triangle limit (the most telling first)."""
    simple = level > 0
    parts = []
    if level >= 2:
        parts.append(("Housing", loft([shell_profile(y, w, zb, zt, True)[::2] for y, w, zb, zt in (SHELL[0], SHELL[6], SHELL[-1])]),
                      "RifleCoat", False))
        parts.append(("GimbalRing", torus_y(ORB_AT, RING_R_GIMBAL, RING_T, 8, 3), "RifleCoat", True))
        return parts
    stations = SHELL if not simple else [SHELL[i] for i in SIMPLE_SHELL]
    shell = loft([shell_profile(y, w, zb, zt, simple) for y, w, zb, zt in stations])
    if not simple:   # (the rifle's precision: its slots, grooves, seams, the deck's slots and the screws' counterbores cut in)
        shell = carve(shell, housing_cuts())
    # the rifle's own finish: the end cap behind the seam in the stock's polymer (carried on from it), the rest in the old
    # upper's gunmetal coat
    cap, body = split_at(shell, CAP)
    parts.append(("Housing", body, "RifleCoat", False, set() if simple else crown_faces(body)))
    parts.append(("HousingCap", cap, "RiflePolymer", False, set() if simple else moulded_faces(cap)))
    heads = []   # (the chrome screws, in counterbores, their hex sockets cut: one part, at the end)
    # the chin under its nose, round the end of the rifle's lower rail (cut there): the handguard's polymer
    y0, y1, cw, cb = CHIN

    def chin_ring(y, k, lift):
        zt = wall_at(y)[1] + 0.004
        w, b = cw * k, cb + lift
        right = [(w, zt), (w, b + 0.016), (w * 0.92, b + 0.007), (w * 0.72, b + 0.0015), (w * 0.42, b)]
        return [(x, y, z) for x, z in right + [(-x, z) for x, z in reversed(right)]]
    chin_rings = [chin_ring(y0, 1.0, 0.0), chin_ring(y0 + 0.6 * (y1 - y0), 1.0, 0.0), chin_ring(y1, 0.80, 0.009)]
    parts.append(("Chin", loft(chin_rings), "RiflePolymer", False,
                  smooth_faces([False, True, True, True, True, True, True, True, True, False], len(chin_rings))))
    # a glowing strip along each side, to the coils: on the wall at the farther levels; at the first sunk in a channel
    # behind a glass pane flush with the wall (v7)
    for s in (1, -1):
        n = "R" if s > 0 else "L"
        y0, y1, f0, f1 = SIDE_GLOW
        if simple:
            parts.append((f"SideGlow{n}", on_wall(y0, y1, 0.38, 0.43, 0.0012, s, n=2), GLOW, False))
        else:
            parts.append((f"SideGlow{n}", in_wall(y0 + 0.0008, y1 - 0.0008, f0 + 0.002, f1 - 0.002, LINE_SINK, LIGHT_DEPTH - 0.0002, s, n=4),
                          GLOW_LINE, False))
            parts.append((f"SideGlass{n}", in_wall(y0, y1, f0, f1, 0.0, GLASS_T, s, n=4), GLASS, False))
    # the gimbal ring round the orb, glowing within
    parts.append(("GimbalRing", torus_y(ORB_AT, RING_R_GIMBAL, RING_T, 12 if simple else 48, 4 if simple else 8), "RifleCoat", False))
    parts.append(("GimbalGlow", torus_y(ORB_AT, GLOW_R, GLOW_T, 12 if simple else 48, 3 if simple else 6), GLOW, simple))
    # glowing coil bands round the housing's front, a chrome rim either side of each
    flags = arch_flags(simple)
    for k, yc in enumerate(COILS):
        if simple:
            band = [shell_profile(y, *wall_at(y), True, out=COIL_OUT) for y in (yc - COIL_LEN / 2, yc + COIL_LEN / 2)]
            parts.append((f"Coil{k}", loft(band), GLOW, True, smooth_faces(flags, 2)))
        else:   # (v7: down in a groove round the housing, a glass ring over it flush with the housing)
            ends = (yc - COIL_LEN / 2 + 0.0004, yc + COIL_LEN / 2 - 0.0004)
            parts.append((f"Coil{k}", loft([shell_profile(y, *wall_at(y), False, out=-LIGHT_SINK) for y in ends], caps=False), GLOW, False))
            ends = (yc - COIL_LEN / 2, yc + COIL_LEN / 2)
            parts.append((f"CoilGlass{k}", loft([shell_profile(y, *wall_at(y), False) for y in ends], caps=False), GLASS, False))
        if not simple:
            for j, d in enumerate((-1, 1)):
                ym = yc + d * (COIL_LEN / 2 + RIM_LEN / 2)
                rim = [shell_profile(y, *wall_at(y), False, out=RIM_OUT) for y in (ym - RIM_LEN / 2, ym + RIM_LEN / 2)]
                parts.append((f"CoilRim{k}{j}", loft(rim), "Chrome", False, smooth_faces(arch_flags(False), 2)))
    # the collar on the housing's front, the orb's chrome socket in it, four struts from it to the ring
    cxz = (ORB_AT.x, ORB_AT.z)
    parts.append(("Collar", tube_y(cxz, COLLAR[0], COLLAR[1], FRONT - 0.002, FRONT + COLLAR[2], 8 if simple else 24), "PaintedMetalGrey", simple))
    parts.append(("Socket", tube_y(cxz, SOCKET[0], 0, FRONT, FRONT + SOCKET[1], 6 if simple else 16), "Chrome", simple))
    for k in range(4):
        a = math.radians(45 + 90 * k)
        c, s = math.cos(a), math.sin(a)
        p0 = (ORB_AT.x + 0.015 * c, FRONT + 0.006, ORB_AT.z + 0.015 * s)
        p1 = (ORB_AT.x + (RING_R_GIMBAL - 0.001) * c, ORB_AT.y, ORB_AT.z + (RING_R_GIMBAL - 0.001) * s)
        parts.append((f"Strut{k}", strut(p0, p1, 0.0055, 0.0045, caps=not simple), "PaintedMetalGrey", simple))
    # the top: two raised cover plates on the deck in the stock's polymer, the glowing line set in the channel between
    # their halves, chrome screws at their corners (sunk in counterbores); the rear plate toothed as the rifle's rail, the
    # front one with rows of chevron vents (v6) cut into its halves, pointing forward; a clamp across the deck between them
    for k, (y0, y1) in enumerate(PLATES):
        bm, line, glass = plate(y0, y1, simple)
        if not simple:
            bolts = [(s * (PLATE_W * wall_at(y)[0] - 0.0042), y, top_at(y, 0.0) - 0.0004 + PLATE_T)
                     for y in (y0 + 0.016, y1 - 0.016) for s in (1, -1)]
            cuts = [bore(p, "Z", 1, 0.0024, 0.0006) for p in bolts]
            if k == 0:
                clear, pitch, width, depth = RAIL
                a = PLATE_W * wall_at((y0 + y1) / 2)[0] + 0.002
                top = top_at((y0 + y1) / 2, 0.0) - 0.0004 + PLATE_T
                for i in range(int(round((y1 - y0 - 2 * clear) / pitch)) + 1):
                    cuts.append(box_at((0.0, y0 + clear + i * pitch, top - depth + 0.002), (2 * a, width, 0.004)))
            else:
                clear, pitch, angle, half_w, depth = CHEVRONS
                n = int((y1 - y0 - 2 * clear) / pitch) + 1
                for i in range(n):
                    y = y0 + clear + i * pitch
                    a = PLATE_W * wall_at(y)[0]
                    xi, xo = CHANNEL + 0.0012, a - 0.0016 - 0.0010   # (on the half's flat, clear of the channel and chamfer)
                    half_len = (xo - xi) / 2 / math.cos(math.radians(angle))
                    for s in (1, -1):   # (the inner end forward: a chevron, pointing ahead)
                        dx, dy = -s * math.cos(math.radians(angle)), math.sin(math.radians(angle))
                        outline = slot2d(s * (xi + xo) / 2, y, dx, dy, half_len, half_w)
                        cuts.append(top_cut(outline, top_at(y, 0.0) - 0.0004 + PLATE_T, depth))
            bm = carve(bm, cuts)
            heads += [screw((x, y, z - 0.0006), "Z", 1, r=0.0017, h=0.0011) for x, y, z in bolts]
        parts.append((f"Plate{k}", bm, "RiflePolymer", simple))
        if line is not None:
            parts.append((f"PlateGlow{k}", line, GLOW_LINE, False))
            parts.append((f"PlateGlass{k}", glass, GLASS, False))   # (v7: the line under glass, flush, end to end)
    if not simple:
        c0, c1, cwf, ch = CLAMP
        yc = (c0 + c1) / 2
        w = wall_at(yc)[0]
        z = top_at(yc, 0.0)
        a = cwf * w
        bm = prism([(-a, z - 0.0006), (a, z - 0.0006), (a, z + ch - 0.0010), (a - 0.0010, z + ch), (-(a - 0.0010), z + ch),
                    (-a, z + ch - 0.0010)], "Y", c0, c1)
        bolts = [(s * (a - 0.0055), yc, z + ch) for s in (1, -1)]
        bm = carve(bm, [bore(p, "Z", 1, 0.0019, 0.0006) for p in bolts])
        heads += [screw((x, y, zz - 0.0006), "Z", 1, r=0.0013, h=0.0010) for x, y, zz in bolts]
        parts.append(("Clamp", bm, "RifleCoat", False))
    # (the panel seams round the housing, the end cap's grip grooves: cut into it, housing_cuts)
    # light armour panels on the sides, ahead of the drums and behind the coils: chrome screws at their ends (sunk in
    # counterbores) and a long slot along each (as the rifle's receiver plate has)
    for s in (1, -1):
        bm = on_wall(PANEL[0], PANEL[1], 0.18, 0.36, 0.0022, s, n=2 if simple else 4, chamfer=0.06)
        if not simple:
            bolts = [(s * (wall_at(y)[0] + 0.0022), y, wall_z(y, f))
                     for y, f in ((PANEL[0] + 0.012, 0.265), (PANEL[0] + 0.012, 0.325), (PANEL[1] - 0.012, 0.215), (PANEL[1] - 0.012, 0.275))]
            cuts = [bore(p, "X", s, 0.0023, 0.0006) for p in bolts]
            cuts.append(wall_cut(slot_outline(PANEL[0] + 0.022, PANEL[1] - 0.022, 0.25, 0.29), s, 0.0011, at=0.0022))
            bm = carve(bm, cuts)
            heads += [screw((x - s * 0.0006, y, z), "X", s, r=0.0016, h=0.0012) for x, y, z in bolts]
        parts.append((f"Panel{'R' if s > 0 else 'L'}", bm, "PaintedMetalGrey", simple))
    if not simple:
        # a glowing cell window on each side, behind the drums
        for s in (1, -1):
            n = "R" if s > 0 else "L"
            # (v7: down in a pocket behind a glass pane flush with the wall, in a chrome bezel square with it)
            f0, f1, depth, face = CELL_POCKET
            y0, y1 = CELL[0] + BEZEL[0], CELL[1] - BEZEL[0]
            parts.append((f"CellFrame{n}", bezel(y0, y1, f0, f1, s), "Chrome", False))
            parts.append((f"Cell{n}", in_wall(y0 + 0.0006, y1 - 0.0006, f0 + 0.003, f1 - 0.003, LINE_SINK, depth - 0.0002, s), GLOW_LINE, False))
            parts.append((f"CellGlass{n}", in_wall(y0, y1, f0, f1, 0.0, GLASS_T, s), GLASS, False))
            # louvred vents behind them
            for k, y in enumerate(VENTS):
                w, zb, zt = wall_at(y)
                h = zt - zb
                parts.append((f"Vent{n}{k}", slat(s * (w + 0.0008), y, zb + 0.29 * h, 0.18 * h, 0.0045, 0.0018, math.radians(-28)),
                              "PaintedMetalGrey", False))
        # screws in the slots' row on each side (sunk in counterbores cut into the housing, housing_cuts), each in the
        # rifle's red ring; the rifle's barcode label behind the slots
        decals = []
        for s in (1, -1):
            for y in SCREWS:
                z = wall_z(y, sum(SLOT_Z) / 2)
                heads.append(screw((s * (wall_at(y)[0] - 0.0006), y, z), "X", s, r=0.0014, h=0.0011))
                decals.append(ring_decal(s, y, z))
            decals.append(barcode_decal(s))
        parts.append(("Markings", join(decals), "RifleDecal", False))
        parts.append(("Screws", screws(heads), "Chrome", False))
    return parts


def housing_cuts():
    """The recesses cut into the housing at its first level (v5, as the rifle's upper's): rows of long slots high on
    its sides with a short upright groove under each gap, small slots low on its nose, the counterbores of the screws
    in the slots' rows, long slots in the deck beside the rail (the rear plate), cooling ports across the nose's top,
    the seams as grooves round it."""
    cuts = []
    for s in (1, -1):
        for y0, y1 in SLOTS:
            cuts.append(wall_cut(slot_outline(y0, y1, *SLOT_Z), s, SLOT_DEPTH))
        for y in GROOVES:
            cuts.append(wall_cut(groove_outline(y, *GROOVE_Z, GROOVE_W), s, 0.9 * SLOT_DEPTH))
        for y0, y1 in NOSE_SLOTS:
            cuts.append(wall_cut(slot_outline(y0, y1, *NOSE_Z, segs=6), s, 0.8 * SLOT_DEPTH))
        for y in SCREWS:
            cuts.append(bore((s * wall_at(y)[0], y, wall_z(y, sum(SLOT_Z) / 2)), "X", s, 0.0021, 0.0006))
        for p0, p1 in PLATES:   # (beside the rail, and beside the front plate, v6)
            y0, y1 = p0 + RAIL[0], p1 - RAIL[0]
            x, half, depth = s * DECK_SLOT[0], DECK_SLOT[1], DECK_SLOT[2]
            outline = [(x + v, u) for u, v in stadium((y0 + y1) / 2, 0.0, (y1 - y0) / 2, half)]
            cuts.append(top_cut(outline, wall_at((y0 + y1) / 2)[2], depth))
    ys, half_len, half_w, depth = PORTS
    for y in ys:
        cuts.append(top_cut([(u, v) for u, v in stadium(0.0, y, half_len, half_w, 6)], None, depth))
    for y in SEAMS:
        cuts.append(seam_cut(y, SEAM_W, SEAM_DEPTH))
    for s in (1, -1):   # (v7: the lights' recesses: the side strips' channels, the cell windows' pockets)
        y0, y1, f0, f1 = SIDE_GLOW
        cuts.append(wall_cut(wall_rect(y0, y1, f0, f1), s, LIGHT_DEPTH))
        f0, f1, depth, _ = CELL_POCKET
        cuts.append(wall_cut(wall_rect(CELL[0] + BEZEL[0], CELL[1] - BEZEL[0], f0, f1), s, depth))
    for yc in COILS:   # (the coils' grooves round the housing)
        cuts.append(seam_cut(yc, COIL_LEN, LIGHT_DEPTH))
    for y in CAP_GROOVES:   # (grip grooves across the end cap's crown, as the stock's front; they fade out down its round)
        half_w, depth = CAP_GROOVE
        cuts.append(top_cut([(u, v) for u, v in stadium(0.0, y, 0.7 * wall_at(y)[0], half_w, 4)], None, depth))
    return cuts


# --------------------------------------------------------------------------------------------- the SDK's limits (exact)
ROWS = [(0.25, [4000, 700, 32]), (0.5, [12000, 2000, 400, 32]), (2.5, [24000, 7000, 3000, 400, 32]), (5.0, [40000, 14000, 6000, 800, 32])]
STEPS = [(6 * s * s, v) for s, v in ROWS]


def sdk_plan(lo, hi, lod0):
    """The Mod SDK's LOD count and per-level triangle limits for a model this size with lod0 triangles first
    (ModelLimitsChecker, decompiled; see tools/tractor/forge_tractor_turret.py)."""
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


# ------------------------------------------------------------------------------------------------------- the levels
LIT = (GLOW, GLOW_LINE)   # the lights' slots


def glow_outline():
    """The lights' last level (one material, a few triangles): the glowing strips along the sides."""
    y0, y1, f0, f1 = SIDE_GLOW
    return [make(f"SideGlow{'R' if s > 0 else 'L'}", on_wall(y0, y1, 0.38, 0.43, 0.0012, s, n=2), GLOW) for s in (1, -1)]


def gun(level, count, with_orb, budget=None, glow="all"):
    """The gun at a level of count (the last the rifle's own outline; a third of four: the rifle's outline with a plain
    housing and ring), its orb in place or not; budget: the level's triangle limit (its optional housing parts added
    while under it). glow: "all" (its lights on it: the dropped gun, the icon), "none" (the gun in the hand: its lights
    are a model of their own), "only" (the lights alone: that model; its last level the side strips)."""
    clear()
    if glow == "only":
        if level == count - 1:
            return glow_outline()
        objs = []
        for part in housing(min(level, 1)):
            name, bm, material, optional = part[:4]
            if material not in LIT:
                bm.free()
                continue
            o = make(name, bm, material, part[4] if len(part) > 4 else False)
            if level > 0 and optional and budget is not None and triangles_of(objs + [o]) > budget:
                bpy.data.objects.remove(o)
                continue
            objs.append(o)
        return objs
    if level == count - 1:
        return rifle(2)
    objs = rifle(min(level, 2))
    reserve = (20 if level > 0 else 0) if with_orb else 0   # (the orb below the first level: a plain ball)
    for part in housing(level):
        name, bm, material, optional = part[:4]
        if glow == "none" and material in LIT:
            bm.free()
            continue
        o = make(name, bm, material, part[4] if len(part) > 4 else False)
        if level > 0 and optional and budget is not None and triangles_of(objs + [o]) + reserve > budget:
            bpy.data.objects.remove(o)
            continue
        objs.append(o)
    if with_orb:
        objs += orb(0 if level == 0 else 2, ORB_AT)
    return objs


def write_level(path, objs):
    export_fbx(path)
    return triangles_of(objs), materials_of(objs)


report = {}
plans = {}
mats = {}
tris = {}


def forge_model(key, fname, build):
    """build(level, count, budget) -> objects; the levels the SDK asks for, each under its limit (the first's limit
    unlocked for the gun's: the rifle's own detail)."""
    objs = build(0, 3, None)
    lo, hi = bounds(objs)
    count, limits, surface = sdk_plan(lo, hi, triangles_of(objs))
    t0, m0 = write_level(os.path.join(OUT, fname + ".fbx"), objs)
    levels_t, levels_m = [t0], {"0": m0}
    for lod in range(1, count):
        objs = build(lod, count, limits[lod])
        t, m = write_level(os.path.join(OUT, f"{fname}_LOD{lod}.fbx"), objs)
        if t > limits[lod]:
            raise SystemExit(f"forge: {fname} level {lod} has {t} triangles, over the SDK's {limits[lod]}")
        if lod == count - 1 and len(m) != 1:
            raise SystemExit(f"forge: {fname}'s last level should be one material, not {m}")
        levels_t.append(t)
        levels_m[str(lod)] = m
    for stale in range(count, 6):
        p = os.path.join(OUT, f"{fname}_LOD{stale}.fbx")
        if os.path.exists(p):
            os.remove(p)
    plans[key] = {"count": count, "limits": limits, "surface": round(surface, 4), "size": [round(v, 4) for v in (hi - lo)]}
    tris[key] = levels_t
    mats[key] = levels_m
    report[key] = f"{fname}: {levels_t} triangles (the SDK's limits {limits}, first {'unlocked' if levels_t[0] > limits[0] else 'kept'})"
    return lo, hi


def build_gun(level, count, budget):
    return gun(level, count, with_orb=False, budget=budget, glow="none")


def build_glow(level, count, budget):
    return gun(level, count, with_orb=False, budget=budget, glow="only")


def build_item(level, count, budget):
    return gun(level, count, with_orb=True, budget=budget)


def build_orb(level, count, budget):
    clear()
    return orb(2 if level == count - 1 else level)


gun_lo, gun_hi = forge_model("gun", STEM, build_gun)
forge_model("glow", STEM + "_Glow", build_glow)
forge_model("orb", STEM + "_Orb", build_orb)
item_lo, item_hi = forge_model("item", STEM + "_Item", build_item)
if plans["orb"]["count"] != 3 or any(plans[k]["count"] not in (3, 4) for k in ("gun", "item", "glow")):
    raise SystemExit(f"forge: the SDK would want other LOD counts than this forge makes (three, or four for the gun): {plans}")


# --------------------------------------------------------------------------------------------------------- collision
def write_gltf(path, shapes):
    """shapes: (name, points (Blender space), triangles). Convex colliders (MSFT_collision_primitives) with the buffers
    inline, Y up (as tools/tractor/forge_tractor_turret.py writes them)."""
    blob = b""
    views, accessors, meshes_, nodes, colliders = [], [], [], [], []
    for i, (name, pts, tri) in enumerate(shapes):
        verts = [(x, z, -y) for x, y, z in pts]
        pos = b"".join(struct.pack("<3f", *v) for v in verts)
        idx = b"".join(struct.pack("<H", t) for t in tri)
        for data, target in ((pos, 34962), (idx, 34963)):
            blob += bytes((4 - len(blob) % 4) % 4)
            views.append({"buffer": 0, "byteLength": len(data), "byteOffset": len(blob), "target": target})
            blob += data
        accessors.append({"bufferView": 2 * i, "componentType": 5126, "count": len(verts), "type": "VEC3",
                          "min": [min(v[j] for v in verts) for j in range(3)], "max": [max(v[j] for v in verts) for j in range(3)]})
        accessors.append({"bufferView": 2 * i + 1, "componentType": 5123, "count": len(tri), "type": "SCALAR"})
        meshes_.append({"name": name, "primitives": [{"attributes": {"POSITION": 2 * i}, "indices": 2 * i + 1}]})
        colliders.append({"collisionSystems": ["System_0"], "collideWithSystems": ["System_0"], "convex": {"mesh": i}})
        nodes.append({"extensions": {"MSFT_rigid_bodies": {"rigidBody": {"inverseMass": 1}, "collider": i, "physicsMaterial": 0}},
                      "mesh": i, "name": name})
    gltf = {
        "asset": {"generator": "Gravity Waves forge_gravity_gun.py", "version": "2.0"},
        "extensionsUsed": ["MSFT_collision_primitives", "MSFT_rigid_bodies"],
        "extensions": {"MSFT_collision_primitives": {"colliders": colliders},
                       "MSFT_rigid_bodies": {"physicsMaterials": [{"staticFriction": 0.5, "dynamicFriction": 0.5, "restitution": 0}]}},
        "scene": 0, "scenes": [{"name": "Scene", "nodes": list(range(len(nodes)))}],
        "nodes": nodes, "meshes": meshes_, "accessors": accessors, "bufferViews": views,
        "buffers": [{"byteLength": len(blob), "uri": "data:application/octet-stream;base64," + base64.b64encode(blob).decode()}],
    }
    with open(path, "w") as f:
        json.dump(gltf, f, indent=1)


def hull(pts):
    """A convex hull: its points and triangles (outward)."""
    bm = bmesh.new()
    for p in pts:
        bm.verts.new(p)
    res = bmesh.ops.convex_hull(bm, input=bm.verts[:])
    for g in res["geom_interior"] + res["geom_unused"]:
        if isinstance(g, bmesh.types.BMVert) and g.is_valid:
            bm.verts.remove(g)
    bmesh.ops.triangulate(bm, faces=bm.faces[:])
    bm.normal_update()
    vs = list(bm.verts)
    index = {v: i for i, v in enumerate(vs)}
    out_pts = [tuple(v.co) for v in vs]
    tri = []
    centre = sum((v.co for v in vs), Vector()) / max(1, len(vs))
    for f in bm.faces:
        a, b, c = (index[v] for v in f.verts)
        n = (f.verts[1].co - f.verts[0].co).cross(f.verts[2].co - f.verts[0].co)
        if n.dot(f.verts[0].co - centre) < 0:
            b, c = c, b
        tri += [a, b, c]
    bm.free()
    return out_pts, tri


# The outline: the housing and stock as a box, the grip's and the magazine's feet, the ring round the orb.
W_MAX, Z_LO, Z_HI = max(s[1] for s in SHELL), min(s[2] for s in SHELL), max(s[3] for s in SHELL)
outline = [(x, y, z) for x in (-W_MAX - 0.002, W_MAX + 0.002) for y in (gun_lo.y, FRONT) for z in (Z_LO, Z_HI + 0.008)]
outline += [(x, y, z) for x in (-0.016, 0.016) for y, z in ((-0.30, -0.145), (-0.09, -0.162), (0.07, -0.160))]
outline += [(x, y, z) for x in (-RING_R_GIMBAL - RING_T, RING_R_GIMBAL + RING_T) for y in (ORB_AT.y - RING_T, ORB_AT.y + AXLE)
            for z in (ORB_AT.z - RING_R_GIMBAL - RING_T, ORB_AT.z + RING_R_GIMBAL + RING_T)]
pts, tri = hull(outline)
write_gltf(os.path.join(OUT, STEM + "_collision.gltf"), [("Outline", pts, tri)])
collider_points = len(pts)


# --------------------------------------------------------------------------------------------- the icon (and preview)
def look_materials():
    """The materials as they look in the game, near enough for the icon: the rifle's own texture on its parts."""
    tex = bpy.data.images.load(game_file(RIFLE_TEXTURE[:-1], RIFLE_TEXTURE[-1]))
    for m in bpy.data.materials:
        m.use_nodes = True
        nt = m.node_tree
        b = nt.nodes.get("Principled BSDF") or nt.nodes.new("ShaderNodeBsdfPrincipled")
        col = COLOURS.get(m.name, (0.5, 0.5, 0.5, 1))
        b.inputs["Base Color"].default_value = col
        b.inputs["Metallic"].default_value = {"Chrome": 1.0, "PaintedMetalGrey": 0.4, "PaintedMetalDarker": 0.5}.get(m.name, 0.6)
        b.inputs["Roughness"].default_value = {"Chrome": 0.12, "PaintedMetalGrey": 0.45, "PaintedMetalDarker": 0.38}.get(m.name, 0.45)
        if m.name == "Rifle":
            t = nt.nodes.new("ShaderNodeTexImage")
            t.image = tex
            nt.links.new(t.outputs["Color"], b.inputs["Base Color"])
        if m.name in (GLOW, GLOW_LINE):
            b.inputs["Emission Color"].default_value = col
            b.inputs["Emission Strength"].default_value = 2.2


def render(path, size, cam_from, target, ortho, transparent=True):
    scene = bpy.context.scene
    cam = scene.camera
    if cam is None:
        cam = bpy.data.objects.new("Cam", bpy.data.cameras.new("Cam"))
        scene.collection.objects.link(cam)
        scene.camera = cam
        for name, rot, energy in (("Key", (50, 10, 140), 4.5), ("Fill", (60, -10, -40), 2.0), ("Rim", (-30, 0, 90), 2.5)):
            sun = bpy.data.objects.new(name, bpy.data.lights.new(name, "SUN"))
            sun.data.energy = energy
            sun.rotation_euler = tuple(math.radians(a) for a in rot)
            scene.collection.objects.link(sun)
        world = bpy.data.worlds.new("World")
        world.color = (0.18, 0.19, 0.21)
        scene.world = world
    cam.data.type = "ORTHO"
    cam.data.ortho_scale = ortho
    cam.location = target + Vector(cam_from)
    cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.render.engine = "BLENDER_EEVEE"
    scene.render.film_transparent = transparent
    scene.render.resolution_x = scene.render.resolution_y = size
    scene.render.filepath = path
    bpy.ops.render.render(write_still=True)


gun(0, 3, with_orb=True)
look_materials()
centre = Vector((0, 0.0, -0.03))
# as the game's rifle icon: from its left, ahead and above, the muzzle low on the left
render(os.path.join(OUT, STEM + "_800.png"), 800, (-1.35, 1.2, 0.8), centre, 0.92)
if PREVIEW:
    os.makedirs(PREVIEW, exist_ok=True)
    for name, frm, tgt, ortho in (("side", (2, 0, 0), centre, 1.05), ("front34", (0.9, 1.4, 0.5), Vector((0, 0.3, 0.01)), 0.32),
                                  ("firstperson", (0.18, -0.9, 0.32), Vector((0, 0.2, 0.02)), 0.5),
                                  ("top", (0.001, 0, 2), centre, 1.05),
                                  ("top34", (-0.55, 0.35, 0.6), Vector((0, -0.05, 0.05)), 0.42),
                                  ("rear34", (-0.6, -0.55, 0.45), Vector((0, -0.26, 0.03)), 0.26)):
        render(os.path.join(PREVIEW, f"gwg_{name}.png"), 900, frm, tgt, ortho, transparent=False)
    # close up on the cover plates' ends, where their glass meets them
    for k, (y0, y1) in enumerate(PLATES):
        for end, y, frm in (("rear", y0, (-0.45, -0.6, 0.5)), ("front", y1, (-0.45, 0.6, 0.5))):   # (from 0.9 m: the
            #                                                                    camera clips what is nearer than 0.1 m)
            render(os.path.join(PREVIEW, f"gwg_plate{k}_{end}.png"), 700, frm, Vector((0, y, top_at(y, 0.0))), 0.04,
                   transparent=False)

layout = {
    "orb": [round(v, 5) for v in (ORB_AT.x, ORB_AT.z, -ORB_AT.y)],             # game model space (x, z, -y)
    "barrel": [round(v, 5) for v in (ORB_AT.x, ORB_AT.z, -(ORB_AT.y + AXLE))], # the beam leaves from the orb's front axle
    "orb_scale": ORB_SCALE, "orb_axis": [0, 0, 1],
    "materials": mats, "triangles": tris, "plans": plans, "collider_points": collider_points,
}
with open(LAYOUT, "w") as f:
    json.dump(layout, f, indent=1)
for line in report.values():
    print("forge:", line)
print(f"forged gravity wave gun: orb at {layout['orb']}, barrel {layout['barrel']}, collider points {collider_points} -> {OUT}")
