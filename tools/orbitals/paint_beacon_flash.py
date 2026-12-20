# Paints the throwable beacons' pictures from the game's flashbang (CharacterTools/Grenades/Flash). Its yellow parts (the
# stripes, the ring) are found by colour, and for each listed orbital (design/sheets/orbitals.json, effects
# make_beacon_throwables.py lists) its colour pictures are written with those parts in the orbital's beacon colour (their
# grime and shading kept), and an icon likewise; once for all of them, each level's glow mask: those parts (and the level's
# own lit bits, where it has a glow picture of its own). The game's files are only read.
#
#   blender --background --factory-startup --python tools/orbitals/paint_beacon_flash.py -- [<Mod SDK folder>]
#
# Writes sdkmod/GridRobotics/Assets/BeaconThrowables/Pictures: <Orbital>_albedo.png, <Orbital>_LOD1_albedo.png,
# <Orbital>_LastLOD_albedo.png, <Orbital>_Icon_200.png, <Orbital>_Bundle_200.png per orbital; Flash_emissive.png,
# Flash_LOD1_emissive.png, Flash_LastLOD_emissive.png.
import bpy, sys, os, json
import numpy as np

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
sys.path.insert(0, HERE)
from beacon_list import LISTED  # noqa: E402

def _find_sdk():
    """The Space Engineers 2 Mod SDK (Steam tool): SE2_MODSDK, else found through Steam (tools/rmtools.py)."""
    if os.environ.get("SE2_MODSDK"):
        return os.environ["SE2_MODSDK"]
    try:
        here = os.path.dirname(os.path.abspath(__file__))
        sys.path.insert(0, os.path.dirname(here))
        from rmtools import find_sdk
        found = find_sdk()
        return str(found) if found else ""
    except Exception:
        return ""


SDK = argv[0] if argv else _find_sdk()
FLASH = os.path.join(SDK, "GameData", "Vanilla", "Assets", "CharacterTools", "Grenades", "Flash")
OUT = os.path.join(ROOT, "sdkmod", "GridRobotics", "Assets", "BeaconThrowables", "Pictures")
SHEET = os.path.join(ROOT, "design", "sheets", "orbitals.json")
os.makedirs(OUT, exist_ok=True)

# (colour picture, its own glow picture or None, what we call it)
LEVELS = [("Material/LOD0/FlashGrenade_albedo.png", None, ""),
          ("Material/LOD1/FlashGrenade_LOD1_albedo.png", "Material/LOD1/FlashGrenade_LOD1_emissive.png", "_LOD1"),
          ("Material/LastLOD/FlashGrenade_LastLOD_albedo.png", "Material/LastLOD/FlashGrenade_LastLOD_emissive.png", "_LastLOD")]
ICONS = [("Icons/FlashGrenade_Icon_200.png", "_Icon_200"), ("Icons/FlashGrenade_Icon_Bundle_200.png", "_Bundle_200")]


def pascal(s):
    return "".join(p[:1].upper() + p[1:] for p in s.split("_"))


def load(rel):
    im = bpy.data.images.load(os.path.join(FLASH, rel))
    w, h = im.size
    px = np.empty(w * h * 4, dtype=np.float32)
    im.pixels.foreach_get(px)   # (byte PNGs: their stored sRGB values)
    return px.reshape(h, w, 4), (w, h)


def save(px, size, name):
    w, h = size
    im = bpy.data.images.new(name, w, h, alpha=True)
    im.pixels.foreach_set(np.clip(px, 0, 1).astype(np.float32).ravel())
    im.filepath_raw = os.path.join(OUT, name)
    im.file_format = "PNG"
    im.save()
    bpy.data.images.remove(im)


def yellow(px, width=22, sat_from=0.35):
    """How much of each pixel is the flashbang's yellow-orange paint (0..1): its hue within width degrees of 40, saturated
    and lit (the icons' shading spreads it wider and paler: their call)."""
    r, g, b = px[..., 0], px[..., 1], px[..., 2]
    mx, mn = np.maximum(np.maximum(r, g), b), np.minimum(np.minimum(r, g), b)
    d = np.maximum(mx - mn, 1e-4)
    sat = np.where(mx > 1e-4, (mx - mn) / np.maximum(mx, 1e-4), 0)
    hue = np.where(mx == r, (60 * (g - b) / d) % 360,
                   np.where(mx == g, 60 * (b - r) / d + 120, 60 * (r - g) / d + 240))
    in_hue = np.clip(1 - np.abs(hue - 40) / width, 0, 1) * 2
    return np.clip(in_hue, 0, 1) * np.clip((sat - sat_from) / 0.2, 0, 1) * np.clip((mx - 0.25) / 0.15, 0, 1)


def recolour(px, mask, rgb):
    """Those parts in the colour rgb (0..1, sRGB), as light or dark as the paint was there (its grime kept)."""
    value = np.max(px[..., :3], axis=2)
    ref = np.median(value[mask > 0.9]) if np.any(mask > 0.9) else 0.85
    shade = np.clip(value / max(ref, 1e-3), 0, 1.25)[..., None]
    new = np.clip(np.array(rgb)[None, None, :] * shade, 0, 1)
    out = px.copy()
    out[..., :3] = px[..., :3] * (1 - mask[..., None]) + new * mask[..., None]
    return out


rows = [r for r in json.load(open(SHEET))["rows"] if r["effect"] in LISTED]
for rel, glow, tag in LEVELS:
    px, size = load(rel)
    mask = yellow(px)
    if glow:   # (its own lit bits stay lit)
        g, gsize = load(glow)
        if gsize == size:
            mask = np.maximum(mask, g[..., 0])
    m = np.ones_like(px)
    m[..., 0] = m[..., 1] = m[..., 2] = mask
    save(m, size, f"Flash{tag}_emissive.png")
    print(f"PAINT {rel}: {size[0]} px, {float(np.mean(mask > 0.5)) * 100:.1f}% lit")
    for r in rows:
        rgb = tuple(int(r["beaconColor"][i:i + 2], 16) / 255 for i in (0, 2, 4))
        save(recolour(px, yellow(px), rgb), size, f"{pascal(r['id'])}{tag}_albedo.png")
for rel, tag in ICONS:
    px, size = load(rel)
    for r in rows:
        rgb = tuple(int(r["beaconColor"][i:i + 2], 16) / 255 for i in (0, 2, 4))
        save(recolour(px, yellow(px, 34, 0.15), rgb), size, f"{pascal(r['id'])}{tag}.png")
print(f"PAINT done: {len(rows)} beacons -> {OUT}")
