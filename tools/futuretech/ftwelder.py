"""The game's small ship welder's body (Blocks/Welder/350) as the 5 m fixed guns' stand.

The welder's body (1.5 x 1.5 m, 2.25 m long: its back y -1.75 to its head at 0.5) read from its models at their first
levels, its meshes, materials, UVs and decals as they are, laid along our 2.5 m stand (its back at y -2.5, its front at 0):
from its back to its side ports' pockets as the welder's, the plain strip between them and its front band twice as long,
its front band as the welder's (night: its side ports 0.75 m from its back, on the grid, as the welder's own; the run
between the bands a quarter longer all along before, its ports' pockets 1/8 m off the grid). Left out: its head, its back
port (ours: the game's large port, the forge's own), its status light (dark). Its small side ports (side_ports(): their
frames, handles and faces, highlight sections ConveyorLeft and ConveyorRight) are the forges' to place (a plain painted
cover in each pocket before). Decals keep their size, moved with what they're on. Coordinates: Blender Z up, +Y the block's
front (the welder's import space is ours).
"""
import os
import bpy

WELDER = ("Blocks", "Welder", "350", "Models", "NonFractured")
FILES = ("Welder350.fbx", "Welder350_LOD1.fbx", "Welder350_LOD2.fbx")
HEAD_Y = 0.47                        # (the welder's: its head from 0.477)
DROP = ("PaintedMetalYellow", "ConveyorsAtlas")   # (its ports' frames, handles and faces)
RENAME = {"EmissiveOff": "PaintedMetalDarker"}    # (its status light: no lights on the stand)
SIDE_PORT = (0.66, -1.24, -0.76, 0.24)            # (its side ports' pockets: |x| over, y from, to, |z| under; decals there go)


PORT_END = -0.75                     # (the welder's: its side ports' pockets end here, -1.24 to -0.76; its ports at -1.0)


def y_of(wy):
    """Where a point of the welder along it (y) goes on ours: to its ports' pockets' end 0.75 m back (its ports at -1.75, on
    the grid as the welder's are: 0.75 m from its back), its front band 0.5 m back, the strip between twice as long."""
    if wy <= PORT_END:
        return wy - 0.75
    if wy >= -0.5:
        return wy - 0.5
    return PORT_END - 0.75 + (wy - PORT_END) * 2.0


FRONT = []   # (load(): its front band's points across it (x, z), for front_outline())
SIDE_PORTS = {}   # (load(): its side ports' meshes, {section: {material: [mesh data at each level]}})
PORT_SECTIONS = ("ConveyorLeft", "ConveyorRight")


def front_outline(inset=0.012):
    """The welder's front band seen face on (its convex hull, (x, z) counter-clockwise), this much in: the cap that closes
    its front (open on the welder: its head sits in it)."""
    import ftturret
    if not FRONT:
        raise SystemExit("ftwelder: front_outline() before load()")
    return ftturret.grown(ftturret.convex_hull_2d(FRONT), -inset)


def in_side_port(c):
    x0, y0, y1, z1 = SIDE_PORT
    return abs(c.x) > x0 and y0 < c.y < y1 and abs(c.z) < z1


def load(sdk, levels=4):
    """{material: [mesh data at our levels 0..levels-1 or None]} (mesh data: verts, faces, uvs, smooth), the welder's LOD0..2
    at our first three levels (none after)."""
    if not sdk:
        raise SystemExit("ftwelder: the Mod SDK wasn't found (the welder's body is read from it)")
    folder = os.path.join(sdk, "GameData", "Vanilla", "Assets", *WELDER)
    out = {}
    FRONT.clear()
    SIDE_PORTS.clear()
    for lod, f in enumerate(FILES):
        path = os.path.join(folder, f)
        if not os.path.exists(path):
            raise SystemExit(f"ftwelder: the game's welder has no {f} any more")
        bpy.ops.wm.read_factory_settings(use_empty=True)
        bpy.ops.import_scene.fbx(filepath=path)
        bpy.context.view_layer.update()
        for o in bpy.data.objects:
            if o.type != "MESH" or not o.material_slots:
                continue
            me, m = o.data, o.matrix_world
            uv = me.uv_layers[0] if me.uv_layers else None
            flip = m.to_3x3().determinant() < 0
            world = [m @ v.co for v in me.vertices]
            port = o.get("SECTION") if o.get("SECTION") in PORT_SECTIONS else None
            for p in me.polygons:
                mat = o.material_slots[p.material_index].material
                name = mat.name.split(".")[0] if mat else ""
                if port:   # (a side port's frame, handle or face: kept as it is, moved with its pocket)
                    lv = SIDE_PORTS.setdefault(port, {}).setdefault(name, [None] * levels)
                    if lv[lod] is None:
                        lv[lod] = {"verts": [], "faces": [], "uvs": [], "smooth": []}
                    d = lv[lod]
                    base = len(d["verts"])
                    d["verts"] += [(q.x, y_of(q.y), q.z) for q in (world[i] for i in p.vertices)]
                    idx = list(range(base, base + len(p.vertices)))
                    t = [tuple(uv.data[li].uv) for li in p.loop_indices] if uv else [(0.0, 0.0)] * len(idx)
                    if flip:
                        idx.reverse(); t.reverse()
                    d["faces"].append(idx); d["uvs"].append(t); d["smooth"].append(p.use_smooth)
                    continue
                if name in DROP or name.endswith("LastLOD"):
                    continue
                c = m @ p.center
                if c.y > HEAD_Y:
                    continue
                decal = name.startswith("AtlasDecal")
                if decal and in_side_port(c):
                    continue
                name = RENAME.get(name, name)
                d = out.setdefault(name, [None] * levels)
                if d[lod] is None:
                    d[lod] = {"verts": [], "faces": [], "uvs": [], "smooth": []}
                lv = d[lod]
                pts = [world[i] for i in p.vertices]
                if decal:   # (moved, not stretched: by where its middle goes)
                    dy = y_of(c.y) - c.y
                    pts = [(q.x, q.y + dy, q.z) for q in pts]
                else:
                    pts = [(q.x, y_of(q.y), q.z) for q in pts]
                    if lod == 0:
                        FRONT.extend((q[0], q[2]) for q in pts if q[1] > -0.012)
                base = len(lv["verts"])
                lv["verts"] += pts
                idx = list(range(base, base + len(pts)))
                t = [tuple(uv.data[li].uv) for li in p.loop_indices] if uv else [(0.0, 0.0)] * len(idx)
                if flip:
                    idx.reverse(); t.reverse()
                lv["faces"].append(idx); lv["uvs"].append(t); lv["smooth"].append(p.use_smooth)
    for name, d in out.items():
        if d[0] is None:
            raise SystemExit(f"ftwelder: the welder's {name} isn't in its first level")
    print("ftwelder: the welder's body:", {k: [len(l["faces"]) if l else 0 for l in v] for k, v in sorted(out.items())})
    if sorted(SIDE_PORTS) != sorted(PORT_SECTIONS) or any(not lv[0] for d in SIDE_PORTS.values() for lv in d.values()):
        raise SystemExit(f"ftwelder: the welder's side ports aren't as they were ({ {k: sorted(v) for k, v in SIDE_PORTS.items()} })")
    return out


def far_level(data, at, materials=("PaintedMetalColorable", "PaintedMetalDarker")):
    """Its last level's meshes in those materials again at a farther level (at), where it had none (a plain box there before).
    Changes data; the materials it gave."""
    done = []
    for name in materials:
        levels = data.get(name)
        if not levels or at >= len(levels) or levels[at]:
            continue
        src = next((d for d in reversed(levels[:at]) if d), None)
        if src:
            levels[at] = src
            done.append(name)
    print("ftwelder: its far level", at, {n: len(data[n][at]["faces"]) for n in done})
    return done


def side_ports():
    """Its two small side ports on ours (after load()): [(section, {material: mesh data at each level}, (x of its face, y, z of
    its middle))], each on the grid (its middle's y and z on the 0.25 m grid, its face on the stand's side)."""
    out = []
    for section in PORT_SECTIONS:
        mats = SIDE_PORTS[section]
        pts = [v for lv in mats.values() if lv[0] for v in lv[0]["verts"]]
        xs, ys, zs = [p[0] for p in pts], [p[1] for p in pts], [p[2] for p in pts]
        side = 1 if sum(xs) > 0 else -1
        at = (side * max(abs(x) for x in xs), round((min(ys) + max(ys)) / 2, 4), round((min(zs) + max(zs)) / 2, 4))
        if any(abs(c / 0.25 - round(c / 0.25)) > 0.004 for c in at[1:]):
            raise SystemExit(f"ftwelder: its {section} port's middle {at} isn't on the 0.25 m grid (a conveyor wouldn't meet it)")
        out.append((section, mats, at))
    return out


def side_port_pockets(sdk):
    """The welder's side ports' pockets on ours: [(side, (y0, y1), (z0, z1), x of the pocket's floor)] from its ports' frames."""
    folder = os.path.join(sdk, "GameData", "Vanilla", "Assets", *WELDER)
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=os.path.join(folder, FILES[0]))
    bpy.context.view_layer.update()
    got = []
    for o in bpy.data.objects:
        if o.type == "MESH" and o.get("SECTION") in ("ConveyorLeft", "ConveyorRight") and "Border" in o.name:
            pts = [o.matrix_world @ v.co for v in o.data.vertices]
            side = 1 if o.get("SECTION") == "ConveyorRight" else -1
            ys, zs = [p.y for p in pts], [p.z for p in pts]
            floor = min(abs(p.x) for p in pts)
            got.append((side, (y_of(min(ys)), y_of(max(ys))), (min(zs), max(zs)), floor))
    if len(got) != 2:
        raise SystemExit(f"ftwelder: the welder's side ports aren't as they were ({len(got)} frames)")
    return got


def split(data, key_of):
    """The body's meshes parted by where their faces' middles are (key_of(x, y, z) -> a key, None: left out):
    {(material, key): levels}."""
    out = {}
    for material, levels in data.items():
        for lod, d in enumerate(levels):
            if not d:
                continue
            for idx, t, sm in zip(d["faces"], d["uvs"], d["smooth"]):
                pts = [d["verts"][i] for i in idx]
                c = [sum(p[k] for p in pts) / len(pts) for k in range(3)]
                key = key_of(*c)
                if key is None:
                    continue
                lv = out.setdefault((material, key), [None] * len(levels))
                if lv[lod] is None:
                    lv[lod] = {"verts": [], "faces": [], "uvs": [], "smooth": []}
                base = len(lv[lod]["verts"])
                lv[lod]["verts"] += pts
                lv[lod]["faces"].append(list(range(base, base + len(pts))))
                lv[lod]["uvs"].append(t)
                lv[lod]["smooth"].append(sm)
    return out


def builder(levels, forge_levels):
    """A forge part's builder for one of them: at a forge level (its round things' segments in forge_levels), that level's mesh
    (none past them)."""
    def b(bm, segs):
        i = forge_levels.index(segs) if segs in forge_levels else len(forge_levels)
        d = levels[i] if i < len(levels) else None
        if not d:
            return []
        vs = [bm.verts.new(co) for co in d["verts"]]
        uv = bm.loops.layers.uv.verify()
        smooth = []
        for idx, t, sm in zip(d["faces"], d["uvs"], d["smooth"]):
            try:
                f = bm.faces.new([vs[i] for i in idx])
            except ValueError:
                continue
            for l, c in zip(f.loops, t):
                l[uv].uv = c
            if sm:
                smooth.append(f)
        return smooth
    b.own_uv = True
    return b
