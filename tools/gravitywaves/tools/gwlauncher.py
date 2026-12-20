"""The game's 2 m Rocket Launcher's body (Blocks/RocketLauncher/200), as the Ship Gravity Wave Gun's.

Read from its models at their first three levels, its meshes, materials, UVs and decals as they are, in its own place (its
middle the block's, +Y its front): its back (the open cage round its tubes) and its sleeve (the underside's small conveyor port
in it) up to the front of the sleeve's collar (FRONT); its front box, its rockets' caps and its last level (one picture) left
out. Faces are kept whole: none of its runs across the cut (load() checks).
Coordinates: Blender Z up, +Y the block's front, metres (the launcher's import space is ours).
"""
import os
import bpy

LAUNCHER = ("Blocks", "RocketLauncher", "200", "Models", "NonFractured")
FILES = ("RocketLauncher200.fbx", "RocketLauncher200_LOD1.fbx", "RocketLauncher200_LOD2.fbx")
FRONT = 0.32                         # (its sleeve's collar ends at 0.319, its front box starts at 0.332)
PORT = "ConveyorsAtlas"              # (its underside port's face: the only faces on it)
PORT_SECTION = "ConveyorBottom01"    # (the port's highlight section, as the launcher's)


def load(sdk, levels=4, front=FRONT):
    """({material: [mesh data at our levels 0..levels-1 or None]}, the port's {material: [...]}) (mesh data: verts, faces, uvs,
    smooth): the launcher's LOD0..2 at our first three levels, what's behind front."""
    if not sdk:
        raise SystemExit("gwlauncher: the Mod SDK wasn't found (the launcher's body is read from it)")
    folder = os.path.join(sdk, "GameData", "Vanilla", "Assets", *LAUNCHER)
    body, port = {}, {}
    for lod, f in enumerate(FILES):
        path = os.path.join(folder, f)
        if not os.path.exists(path):
            raise SystemExit(f"gwlauncher: the game's 2 m Rocket Launcher has no {f} any more")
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
            for p in me.polygons:
                mat = o.material_slots[p.material_index].material
                name = mat.name.split(".")[0] if mat else ""
                if name.endswith("LastLOD"):
                    continue
                pts = [world[i] for i in p.vertices]
                c = m @ p.center
                if c.y >= front:
                    continue
                if max(q.y for q in pts) > front + (0.0 if name.startswith("AtlasDecal") else 0.002):
                    if name.startswith("AtlasDecal"):   # (a label across the cut: left out whole)
                        continue
                    raise SystemExit(f"gwlauncher: a face on {name} in {f} runs across the cut at {front} "
                                     f"({min(q.y for q in pts):.3f} to {max(q.y for q in pts):.3f})")
                d = (port if name == PORT else body).setdefault(name, [None] * levels)
                if d[lod] is None:
                    d[lod] = {"verts": [], "faces": [], "uvs": [], "smooth": []}
                lv = d[lod]
                base = len(lv["verts"])
                lv["verts"] += [tuple(q) for q in pts]
                idx = list(range(base, base + len(pts)))
                t = [tuple(uv.data[li].uv) for li in p.loop_indices] if uv else [(0.0, 0.0)] * len(idx)
                if flip:
                    idx.reverse(); t.reverse()
                lv["faces"].append(idx); lv["uvs"].append(t); lv["smooth"].append(p.use_smooth)
    for what, got in (("body", body), ("port", port)):
        if not got or any(d[0] is None for d in got.values()):
            raise SystemExit(f"gwlauncher: the launcher's {what} isn't as it was ({ {k: [bool(x) for x in v] for k, v in got.items()} })")
    print("gwlauncher: the launcher's body:", {k: [len(l["faces"]) if l else 0 for l in v] for k, v in sorted(body.items())},
          "its port:", {k: [len(l["faces"]) if l else 0 for l in v] for k, v in port.items()})
    return body, port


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
