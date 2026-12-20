"""Blender-side helpers shared by the mod's block forges (they run inside Blender: tools/*/forge_*.py).

The game's own small access terminal: the device the game's turrets wear (the Gatling Turret's, the 7.5 m Rocket
Turret's: a dark case 15 cm wide, 30 cm tall and 4 cm deep, a chrome trim round its screen), taken from the Mod SDK's
copy of the game's models in its four detail levels, so the mod's turrets wear the very same one and don't look out
of place beside the game's. A forge stands it on one of its block's faces and builds it per level; its make script
puts the block's terminal dummy (where the control panel is opened: F) on its screen, the size of the game's own
terminal dummy for it (TERMINAL_SIZE: 0.15 x 0.3).
"""
import math
import os

import bpy
from mathutils import Matrix, Vector

TERMINAL_MODEL = ("Blocks", "GatlingTurret", "600", "Models", "NonFractured", "Base")
TERMINAL_FILES = ("GatlingTurret600_Base.fbx", "GatlingTurret600_Base_LOD1.fbx", "GatlingTurret600_Base_LOD2.fbx",
                  "GatlingTurret600_Base_LOD3.fbx")
TERMINAL_SIZE = (0.15, 0.30, 0.04)   # its width, height and depth (the game's terminal dummy on it: 0.15 x 0.3)
TERMINAL_SECTION = "TerminalFront"   # the highlight section the mod's blocks' terminal dummies name (lit when looked at)


def load_terminal(sdk):
    """The game's small access terminal as mesh data, {material: [level 0, 1, 2, 3]} (each {verts, faces, uvs,
    smooth}, as the forges' mesh data), in its own frame: the middle of its back at the origin, its screen facing +Y,
    up +Z. From the Gatling Turret's base model in its four detail levels (its object named Terminal..., the one with the
    game's Terminal screen material: 603, 151, 79 and 4 faces). Each level read into a fresh scene: call it before a
    forge builds anything."""
    folder = os.path.join(sdk, "GameData", "Vanilla", "Assets", *TERMINAL_MODEL)
    out = {}
    for level, f in enumerate(TERMINAL_FILES):
        bpy.ops.wm.read_factory_settings(use_empty=True)
        bpy.ops.import_scene.fbx(filepath=os.path.join(folder, f))
        bpy.context.view_layer.update()
        o = next((o for o in bpy.data.objects if o.type == "MESH" and o.name.startswith("Terminal")
                  and any(s.material and s.material.name.startswith("Terminal") for s in o.material_slots)), None)
        if o is None:
            raise SystemExit(f"forge: the game's {f} has no terminal any more: look at it")
        me, m = o.data, o.matrix_world
        pts = [m @ v.co for v in me.vertices]
        lo = Vector([min(p[i] for p in pts) for i in range(3)])
        hi = Vector([max(p[i] for p in pts) for i in range(3)])
        size = hi - lo
        if abs(size.x - TERMINAL_SIZE[0]) > 0.02 or abs(size.z - TERMINAL_SIZE[1]) > 0.02 or size.y > 0.06:
            raise SystemExit(f"forge: the game's terminal isn't the size it was ({tuple(round(v, 3) for v in size)}): look at {f}")
        # (in the game's model its screen faces -Y, its back against the turret's side at +Y: turned to face +Y, the
        # middle of its back at the origin)
        back = Vector(((lo.x + hi.x) / 2, hi.y, (lo.z + hi.z) / 2))
        turn = Matrix.Rotation(math.pi, 4, "Z")
        flip = m.to_3x3().determinant() < 0
        uv = me.uv_layers[0]
        for si, s in enumerate(o.material_slots):
            if not s.material:
                continue
            name = s.material.name.split(".")[0]
            used = sorted({v for p in me.polygons if p.material_index == si for v in p.vertices})
            if not used:
                continue
            remap = {v: i for i, v in enumerate(used)}
            verts = [tuple(turn @ (m @ me.vertices[v].co - back)) for v in used]
            faces, uvs, smooth = [], [], []
            for p in me.polygons:
                if p.material_index != si:
                    continue
                idx, t = [remap[v] for v in p.vertices], [tuple(uv.data[li].uv) for li in p.loop_indices]
                if flip:
                    idx.reverse()
                    t.reverse()
                faces.append(idx)
                uvs.append(t)
                smooth.append(p.use_smooth)
            out.setdefault(name, [None] * len(TERMINAL_FILES))[level] = {"verts": verts, "faces": faces, "uvs": uvs, "smooth": smooth}
    for levels in out.values():   # (a material a level hasn't: none of it there)
        for i, d in enumerate(levels):
            if d is None:
                levels[i] = {"verts": [], "faces": [], "uvs": [], "smooth": []}
    counts = [sum(len(levels[i]["faces"]) for levels in out.values()) for i in range(len(TERMINAL_FILES))]
    print(f"forge: the game's small access terminal from {TERMINAL_FILES[0]}: {counts} faces at its levels, materials {sorted(out)}")
    return out


def placed(levels, at, turn=0.0):
    """A terminal's levels stood on a face: turned about the vertical by turn (0: its screen facing +Y, the block's
    front), the middle of its back at at."""
    rot = Matrix.Rotation(turn, 4, "Z")
    off = Vector(at)
    return [{"verts": [tuple(rot @ Vector(v) + off) for v in d["verts"]], "faces": d["faces"], "uvs": d["uvs"], "smooth": d["smooth"]}
            for d in levels]


def mesh_levels(levels, level_of):
    """A forge component's builder for mesh data in levels: level_of(segs) says which (past the last: the last)."""
    def b(bm, segs):
        d = levels[min(level_of(segs), len(levels) - 1)]
        uv = bm.loops.layers.uv.verify()
        vs = [bm.verts.new(co) for co in d["verts"]]
        smooth = []
        for idx, t, sm in zip(d["faces"], d["uvs"], d["smooth"]):
            try:
                f = bm.faces.new([vs[i] for i in idx])
            except ValueError:   # (a face twice over)
                continue
            for lp, c in zip(f.loops, t):
                lp[uv].uv = c
            if sm:
                smooth.append(f)
        return smooth
    b.own_uv = True
    return b


def cell_islands(cells) -> list:
    """A block's cells ((ix, iy, iz) on the 0.25 m grid) in their 6-connected islands, the biggest first. Its cells must be
    one island: the game splits a block whose cells form two off its grid into a grid of its own, finds two islands there
    again, and splits it again, forever (BlockOctreeComponent.CollectDisconnectedBlocks; a stack overflow when such a
    block was placed, a lone corner cell keeping a block its full height)."""
    left, out = set(cells), []
    while left:
        seed = left.pop()
        stack, part = [seed], [seed]
        while stack:
            x, y, z = stack.pop()
            for q in ((x + 1, y, z), (x - 1, y, z), (x, y + 1, z), (x, y - 1, z), (x, y, z + 1), (x, y, z - 1)):
                if q in left:
                    left.remove(q)
                    stack.append(q)
                    part.append(q)
        out.append(part)
    return sorted(out, key=len, reverse=True)


def one_island(cells, what="the block"):
    """Stops the forge if a block's cells aren't one island (cell_islands)."""
    parts = cell_islands(cells)
    if len(parts) > 1:
        raise SystemExit(f"forge: {what}'s cells form {len(parts)} islands ({[len(p) for p in parts]} cells): the game splits such a "
                         "block off its grid forever (join every occupancy shape to the rest)")
