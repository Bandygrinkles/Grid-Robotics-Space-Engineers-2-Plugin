"""Shared block helpers (the teleporters'): mass and collision cells, definition deltas, neon colours, the light range."""
import base64
import colorsys
import math
import struct
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from rmtools import Fail, read_json  # noqa: E402

MIN_BLOCK_MASS = 5.0                                   # CubeBlockMassConfiguration


CELL = 0.25                                            # the block grid


NEON_HUE = 125 / 360                                       # (neon()'s hue when none is given)


def mass_of(cells: int, curve: float) -> float:
    """A block's mass, as the game works it out from its cells and its density's mass curve."""
    return curve * math.sqrt(cells) * math.log10(cells) + MIN_BLOCK_MASS


def collision_cells(gltf: Path) -> int:
    """The cells of the 0.25 m grid a block's collision (convex shapes, glTF) overlaps, as the game counts a block's
    cells (the mount faces, flat, overlap none). A cell counts unless it lies wholly outside a shape's bounds or beyond
    one of its faces."""
    g = read_json(gltf)
    bins = [base64.b64decode(b["uri"].split(",", 1)[1]) if b["uri"].startswith("data:") else (gltf.parent / b["uri"]).read_bytes()
            for b in g["buffers"]]

    def accessor(i):
        a = g["accessors"][i]
        v = g["bufferViews"][a["bufferView"]]
        off = v.get("byteOffset", 0) + a.get("byteOffset", 0)
        if a["type"] == "VEC3":
            return [struct.unpack_from("<3f", bins[v["buffer"]], off + 12 * k) for k in range(a["count"])]
        fmt = {5123: "<H", 5125: "<I"}[a["componentType"]]
        return [struct.unpack_from(fmt, bins[v["buffer"]], off + struct.calcsize(fmt) * k)[0] for k in range(a["count"])]

    cells, eps = set(), 1e-4
    for node in g["nodes"]:
        if "mesh" not in node or node.get("name", "").startswith("Mountpoints"):
            continue
        prim = g["meshes"][node["mesh"]]["primitives"][0]
        t = node.get("translation", [0, 0, 0])
        pts = [(p[0] + t[0], p[1] + t[1], p[2] + t[2]) for p in accessor(prim["attributes"]["POSITION"])]
        idx = accessor(prim["indices"])
        centre = [sum(p[i] for p in pts) / len(pts) for i in range(3)]
        planes = []
        for k in range(0, len(idx), 3):
            a, b, c = pts[idx[k]], pts[idx[k + 1]], pts[idx[k + 2]]
            u, w = [b[i] - a[i] for i in range(3)], [c[i] - a[i] for i in range(3)]
            n = [u[1] * w[2] - u[2] * w[1], u[2] * w[0] - u[0] * w[2], u[0] * w[1] - u[1] * w[0]]
            ln = math.sqrt(sum(x * x for x in n))
            if ln < 1e-9:
                continue
            n = [x / ln for x in n]
            d = sum(n[i] * a[i] for i in range(3))
            if sum(n[i] * centre[i] for i in range(3)) > d:   # (outward)
                n, d = [-x for x in n], -d
            planes.append((n, d))
        lo = [min(p[i] for p in pts) for i in range(3)]
        hi = [max(p[i] for p in pts) for i in range(3)]
        for ix in range(math.floor(lo[0] / CELL), math.ceil(hi[0] / CELL)):
            for iy in range(math.floor(lo[1] / CELL), math.ceil(hi[1] / CELL)):
                for iz in range(math.floor(lo[2] / CELL), math.ceil(hi[2] / CELL)):
                    c0 = (ix * CELL, iy * CELL, iz * CELL)
                    if any(c0[i] + CELL <= lo[i] + eps or c0[i] >= hi[i] - eps for i in range(3)):
                        continue
                    corners = [(c0[0] + x * CELL, c0[1] + y * CELL, c0[2] + z * CELL) for x in (0, 1) for y in (0, 1) for z in (0, 1)]
                    if any(all(sum(n[i] * p[i] for i in range(3)) - d >= -eps for p in corners) for n, d in planes):
                        continue
                    cells.add((ix, iy, iz))
    return len(cells)


def vec(x, y, z):
    return {"X": x, "Y": y, "Z": z}


def block_space(p, snap=0.125):
    """Blender (x, y, z) to block space (x, z, -y), on the block grid as the builder snaps the block's model."""
    x, y, z = p
    return vec(round(x + snap, 4), round(z + snap, 4), round(-y + snap, 4))


def override(target: str, definition_type: str, manipulator: dict) -> dict:
    """An Override partial definition: changes to one of the game's own definitions (here, additions to its tables)."""
    return {"$Bundles": {"Game2": "2.3.0.1847", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.1847"},
            "$Type": "VRage:Keen.VRage.ContentPipeline.Definitions.PartialDefinitionDiff",
            "$Value": {"BaseDefinition": target, "PartialDefinitionKind": "Override", "Manipulator": manipulator,
                       "DefinitionType": definition_type, "PriorityOverride": False}}


def added(entries) -> dict:
    """A dictionary's added (or replaced) entries [(key, value)], as a partial definition writes them."""
    return {"$DeltaEncoded": True, "RemovedKeys": [], "ModifiedKeys": [{"$Key": k, "$Value": v} for k, v in entries]}


def type_of(doc):
    t = doc["$Type"]
    return t[:-len("ObjectBuilder")] if t.endswith("ObjectBuilder") else t


def neon(doc, hue=NEON_HUE, white=False):
    """A particle emitter's or light's colours made plasma: every coloured one (the meteor's orange fire) a neon colour
    (green, unless another hue is given) at its own brightness, or white (white: for fire the plugin colours, its effects'
    colour multiplier tinting it); white, grey and black (the hot core, the smoke) as they are. An additive emitter recoloured so whose texture is coloured itself (the orange fire atlas) takes the texture as
    brightness only (TextureIsMonochromatic: the shader then reads its red as brightness and its green as alpha, which an
    additive emitter doesn't use), so the new colour shows; the others keep their textures as they are (smoke's alpha)."""
    changed = []

    def walk(o, colour=False):
        if isinstance(o, dict):
            if colour and all(isinstance(o.get(k), (int, float)) for k in "XYZ"):
                h, s, v = colorsys.rgb_to_hsv(o["X"], o["Y"], o["Z"])
                if s >= 0.18:
                    o["X"], o["Y"], o["Z"] = (round(c, 6) for c in colorsys.hsv_to_rgb(hue, 0.0 if white else max(s, 0.85), v))
                    changed.append(True)
                return
            for k, x in o.items():
                walk(x, colour or k == "Color")
        elif isinstance(o, list):
            for x in o:
                walk(x, colour)
    walk(doc)
    params = doc.get("$Value", {}).get("AnimationParameters")
    if changed and isinstance(params, dict) and params.get("TextureIsAdditive") and params.get("TextureIsMonochromatic") is False:
        params["TextureIsMonochromatic"] = True


ORB_SPIN, ORB_SPIN_FAST = 90, 540          # the orb's spin, degrees a second: working, and while the beam holds (the gun's)
ORB_SPINUP, ORB_SPINDOWN = 360, 180        # how fast it speeds up and slows down (degrees a second, a second)
LIGHT = "Blocks/Lights/Interior/50"
#                                                                          the block goes up)
# the light components the turret gains (their keys and types as the game's point lights have them: Templates/Blocks/
# Breakable/Lights(Point)_ServerComposition and _ClientComposition)
LIGHT_KEY, TOGGLE_KEY, RENDER_KEY, SWAPPER_KEY = ("569ce990-cb2b-47a0-abdd-19c462773bae", "00daada0-495a-46d5-8e4a-8156e4d63db6",
                                                  "a2aac52e-4be7-4158-80ae-6a36c3ad546e", "1bb0bc9a-352f-434f-85bb-8f141bb14bf0")
def light_range(vanilla: Path) -> tuple:
    """The mod's turrets' and teleporters' lights: the game's small (0.5 m) Interior Light's (before, the small Spotlight's
    200 up to 400, glow x2.25, and the 2.5 m Spotlight's 300 up to 700 on the Teleporter). Returns its (top, start,
    glow): its brightness slider's top (its point light's MaxLightBrightness, 100), the brightness it starts at (its
    prefab's LightBrightness, 60) and its glowing parts' brightness for each unit of the light's (its lit-material
    swap's BrightnessMultiplier, 2)."""
    top = read_json(vanilla / LIGHT / "InteriorLight50_PointLightDefinition.partialdef")["$Value"]["Manipulator"].get("MaxLightBrightness")
    start = found(read_json(vanilla / LIGHT / "InteriorLight50_Server.partialdef"), "LightBrightness")
    glow = read_json(vanilla / LIGHT / "InteriorLight50_ColoringMaterialSwapperDefinition.partialdef")["$Value"]["Manipulator"].get("BrightnessMultiplier")
    if not top or start is None or not glow:
        raise Fail(f"the game's small Interior Light ({LIGHT}) has no brightness range or glow any more: look at light_range()")
    return top, start, glow


def found(o, key):
    """The first value of key anywhere in a document."""
    if isinstance(o, dict):
        if key in o:
            return o[key]
        o = list(o.values())
    if isinstance(o, list):
        for x in o:
            v = found(x, key)
            if v is not None:
                return v
    return None
