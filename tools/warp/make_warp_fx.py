#!/usr/bin/env python3
"""Writes the warp portal's effects (sdkmod/GridRobotics/Assets/WarpPortal): copies of Future Tech's blue photon effects,
with ids of Grid Robotics' own, so Grid Robotics needs nothing of Future Tech's in the game. The plugin
(Game/WarpPortalFx.cs) rings a portal with the orb and flashes the burst as it opens and closes.

- WarpPortal: Future Tech's PhotonOrb (the Photon Autocannon's round: a boiling blue plasma ball with its halo, motes
  and trail; looping), with every emitter, light and texture it uses.
- WarpBurst: Future Tech's PhotonOrbBurst (the round's hit: a flash with a ring thrown out; once).
- WarpHaze, WarpStreak, WarpSpark: the orb's own emitters in other mixes (its halo and waves three times the size as a
  soft disc; its trail, wisps and motes alone as streamers; its core and plasma balls small as sparks): more of the
  portal, with nothing new drawn.
- WarpAura: the game's ion thruster flame round a part as it comes out of the portal and is welded on (parameter-driven
  as the flame is: the plugin's parameter is how hard the part is pulled in): a thin sparkle shell, so the part shows
  through (the plugin draws the aura's rings and glow itself). Not used by the plugin.
- WarpEdge: a solid neon bar along one edge of a part: one emitter of still axis billboards with its own picture,
  white-hot in an ion-blue glow; the plugin puts one on each edge, as long as it (its aspect ratio).
- WarpBubble: the orb's halo alone, one soft glowing bubble round each part, sized to it by the plugin.
- WarpDisc: the portal's face: one emitter of still quads lying in the effect's own plane (local rotation), blended, not
  added, with the ring nebula picture (make_portal_texture.py: WarpDisc_Color.png, WarpDisc_Alpha.png). A few identical
  quads overlap, so one fading out never shows. The plugin turns and sizes it.
The copies are recoloured (RECOLOUR): deep blue outside (the halo, waves, trails, wisps), light blue and white at the
cores (the orb's core and photons, its plasma balls).

Every id of a Future Tech file they use becomes stable_id("warp:" + its id); the game's own textures they use stay
the game's. Future Tech's files are found under "Workshop Mod Content/L.A.S.E.R/sdkmod" next to this project (or --ft).

Usage:  python tools/warp/make_warp_fx.py [--ft "<L.A.S.E.R sdkmod Assets folder>"]
Then build with build.py.
"""
import argparse
import json
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import ROOT, Fail, find_sdk, meta, put, read_json, run_main, stable_id, to_json  # noqa: E402

ION = ("System", "Particles", "Blocks", "Thrusters", "IonThruster")   # the game's ion thruster flame (the Mod SDK's copy)
VARIANTS = {   # from the orb's emitters: (emitter names, their scale)
    "WarpHaze": (("Halo", "Glow"), 2.2),  # (its waves and throbs at 3x were a plume boiling out of the face: left out)
    "WarpStreak": (("Trail", "TrailGlow", "WispsA", "WispsB", "Motes"), 2.0),
    "WarpSpark": (("Core", "Photon", "BallStart") + tuple(f"Ball{i:02d}" for i in range(12)), 0.5),
    "WarpBubble": (("Halo",), 1.0),   # (one bubble round a part: the plugin scales it to the part, the halo being 0.77 m)
}
DEEP = (0.03, 0.10, 0.72)     # the portal's deep blue: its halo, waves, trails and wisps
MID = (0.30, 0.62, 1.0)       # light blue: the orbs' plasma balls
LIGHT = (0.72, 0.88, 1.0)     # the photons
WHITE = (0.94, 0.97, 1.0)     # the cores
# each copied emitter: (its colour for keys that were blue, its colour for keys that were whitish), its emissivity times
RECOLOUR = {
    "Halo": (DEEP, DEEP, 1.0), "Glow": ((0.10, 0.28, 0.95), LIGHT, 1.0), "TrailGlow": (DEEP, DEEP, 1.0), "Throb": (DEEP, DEEP, 1.0),
    "Energy": ((0.12, 0.30, 0.95), LIGHT, 1.0), "Wave": (DEEP, DEEP, 1.0), "WispsA": (DEEP, DEEP, 1.0), "WispsB": (DEEP, DEEP, 1.0),
    "Trail": ((0.20, 0.45, 1.0), LIGHT, 1.0), "Motes": (DEEP, WHITE, 1.2), "Core": (WHITE, WHITE, 1.4), "Photon": (LIGHT, LIGHT, 1.7),
    "BallStart": (MID, MID, 1.1), "Light": ((0.05, 0.18, 1.0), (0.05, 0.18, 1.0), 1.0),
}
for _i in range(12):
    RECOLOUR[f"Ball{_i:02d}"] = (MID, MID, 1.1)
HAZE_DARK = set()  # (dark, non-additive copies of the haze's emitters drew as big flat blue boxes in game, none)
HAZE_COLOUR = (0.02, 0.06, 0.42)
AURA_EMITTERS = {
    # the ion flame's dense stream (B) all round the part, and its glow (A): both brighter and faster as the pull grows
    "AuraCore": dict(template="ParticleEmitter_Placeholder_ThrusterFlame_B.def",
                     pps=[(0, 30), (1, 90)], life=[(0, 0.3), (1, 0.45)], cone=180,
                     speed=[(0, 0.5), (1, 1.0)], speed_var=0.3,
                     color=[(0, [(0, (0.45, 0.78, 1, 0.6)), (0.3, (0.1, 0.4, 1, 0.4)), (1, (0, 0.3, 1, 0))]),
                            (1, [(0, (0.8, 0.93, 1, 0.75)), (0.3, (0.2, 0.6, 1, 0.5)), (1, (0, 0.35, 1, 0))])],
                     emissivity=[(0, [(0, 7), (1, 2)]), (1, [(0, 16), (1, 4)])],
                     radius=[(0, [(0, 0.07), (0.5, 0.1), (1, 0.03)]), (1, [(0, 0.1), (0.5, 0.14), (1, 0.04)])]),
    "AuraGlow": dict(template="ParticleEmitter_Placeholder_ThrusterFlame_A.def",
                     pps=[(0, 8), (1, 22)], life=[(0, 0.6), (1, 0.9)], cone=180,
                     speed=[(0, 0.15), (1, 0.5)], speed_var=0.15,
                     color=[(0, [(0, (0.1, 0.4, 1, 0)), (0.2, (0.05, 0.3, 1, 0.25)), (1, (0, 0.25, 1, 0))]),
                            (1, [(0, (0.3, 0.65, 1, 0)), (0.2, (0.12, 0.45, 1, 0.35)), (1, (0, 0.35, 1, 0))])],
                     emissivity=[(0, [(0, 3), (1, 1)]), (1, [(0, 8), (1, 2)])],
                     radius=[(0, [(0, 0.35), (1, 0.6)]), (1, [(0, 0.45), (1, 0.8)])]),
}
AURA_LIGHT = dict(range=[(0, 3.0), (1, 6.0)], intensity=[(0, 2.0), (1, 8.0)])
# the neon bar along a part's edge: ONE solid bar per edge. One emitter, its particles still in its own space, each an axis
# billboard from the effect's origin along -Z as long as the plugin's aspect ratio says (radius 0.5: the edge's length in
# m), drawn with the bar's own picture (WarpEdge_Bar.png: even along it, a white-hot core in an ion-blue glow across); a few
# overlapping, fading in and out: one steady bar.
EDGE_PNG = "WarpEdge_Bar.png"
# (about 24 alive at once, each fading in and out at its ends of life: a steady glow. Before, 5 short-lived ones at a time
# came and went)
EDGE = dict(pps=40, life=0.6, life_var=0.1, width=[(0, 0.2), (0.5, 0.22), (1, 0.2)],
            colour=(0.42, 0.72, 1.0), alpha=[(0, 0), (0.15, 1), (0.85, 1), (1, 0)], emissivity=[(0, 2.2), (1, 2.2)])
TEXTURE_TEMPLATE = ("System", "Particles", "Textures", "Monochrome", "Dot_C_Variant_A.comptex")
ROOTS = {"887063a9-5d49-2893-4a88-12e98340d3de": "WarpPortal",   # PhotonOrb
         "fc45885b-b391-4b2d-908e-9ae292c75047": "WarpBurst"}    # PhotonOrbBurst
RENAME = [("PhotonOrbBurst", "WarpBurst"), ("PhotonOrb", "WarpPortal"), ("Laser", "WarpFx")]
GUID = re.compile(r"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")
TEXT = {".def", ".comptex", ".partialdef"}


def new_id(old: str) -> str:
    return stable_id("warp:" + old.lower())


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--ft", help="Future Tech's sdkmod Assets folder (default: next to this project)")
    a = ap.parse_args()
    ft = Path(a.ft) if a.ft else ROOT.parent / "Workshop Mod Content" / "L.A.S.E.R" / "sdkmod" / "LASER" / "Assets"
    if not ft.is_dir():
        raise Fail(f"Future Tech's sdkmod assets not found at {ft} (pass --ft)")
    # every Future Tech asset by its id (its .meta)
    index = {}
    for m in ft.rglob("*.meta"):
        try:
            aid = json.loads(m.read_text(encoding="utf-8-sig"))["$Value"]["AssetID"].lower()
        except Exception:
            continue
        f = m.with_name(m.name[:-5])
        if f.is_file():
            index[aid] = f
    for r in ROOTS:
        if r not in index:
            raise Fail(f"Future Tech's effect {r} ({ROOTS[r]}) isn't there: build Future Tech's effects first")
    # what the two effects use, all the way down
    todo, take = list(ROOTS), {}
    while todo:
        aid = todo.pop()
        if aid in take:
            continue
        f = index[aid]
        take[aid] = f
        if f.suffix.lower() in TEXT:
            for g in GUID.findall(f.read_text(encoding="utf-8-sig")):
                g = g.lower()
                if g in index and g not in take:
                    todo.append(g)
    out = ROOT / "sdkmod" / "GridRobotics" / "Assets" / "WarpPortal"
    out.mkdir(parents=True, exist_ok=True)
    meta(out, stable_id("warp:Folder"))
    names, written = {}, set()
    for aid, f in sorted(take.items(), key=lambda kv: kv[1].name):
        stem = ROOTS.get(aid) or f.stem
        for a_, b_ in RENAME:
            stem = stem.replace(a_, b_)
        name = stem + f.suffix
        if name in names.values():
            raise Fail(f"two files would be {name}")
        names[aid] = name
    for aid, f in take.items():
        dst = out / names[aid]
        if f.suffix.lower() in TEXT:
            text = f.read_text(encoding="utf-8-sig")
            text = GUID.sub(lambda m: new_id(m.group(0)) if m.group(0).lower() in take else m.group(0), text)
            put(dst, text)
        else:
            data = f.read_bytes()
            if not dst.exists() or dst.read_bytes() != data:
                dst.write_bytes(data)
        meta(dst, new_id(aid))
        written.update((dst.name, dst.name + ".meta"))
    # the orb's emitters recoloured: deep blue outside, light blue and white at the cores
    byname = {names[aid].removesuffix(".def").removeprefix("WarpPortal_"): new_id(aid) for aid in take if names[aid].startswith("WarpPortal_") and names[aid].endswith(".def")}
    for ename in byname:
        f = out / f"WarpPortal_{ename}.def"
        if ename not in RECOLOUR or not f.exists():
            continue
        doc = json.loads(f.read_text(encoding="utf-8-sig"))
        recolour(doc["$Value"], *RECOLOUR[ename])
        put(f, to_json(doc))
    orb = json.loads((out / "WarpPortal.def").read_text(encoding="utf-8-sig"))
    for vname, (emitters, scale) in VARIANTS.items():
        doc = json.loads(json.dumps(orb))
        v = doc["$Value"]
        v["Guid"] = stable_id("warp:variant:" + vname.removeprefix("Warp"))
        want = {byname[e] for e in emitters if e in byname}
        if len(want) < len(emitters) - 1:
            raise Fail(f"{vname}: the orb's emitters aren't named as expected ({sorted(byname)})")
        kept = []
        for e in v["ParticleEmitters"]:
            if e["Value"]["Definition"] not in want:
                continue
            e["Value"]["Parameters"]["GlobalScaleFactor"] = e["Value"]["Parameters"].get("GlobalScaleFactor", 1) * scale
            # (the haze: its own copies of the soft emitters, dark and not additive, so its face reads against a bright wall)
            ename = next((k for k, g in byname.items() if g == e["Value"]["Definition"]), None)
            if vname == "WarpHaze" and ename in HAZE_DARK:
                edoc = json.loads((out / f"WarpPortal_{ename}.def").read_text(encoding="utf-8-sig"))
                ev = edoc["$Value"]
                ev["Guid"] = stable_id("warp:haze:" + ename)
                recolour(ev, HAZE_COLOUR, HAZE_COLOUR, 0.0)
                ev.setdefault("AnimationParameters", {})["TextureIsAdditive"] = False
                ev.setdefault("EmitterFlags", {})["EnableLighting"] = False
                hname = f"WarpHaze_{ename}.def"
                put(out / hname, to_json(edoc))
                meta(out / hname, ev["Guid"])
                written.update((hname, hname + ".meta"))
                e["Value"]["Definition"] = ev["Guid"]
            kept.append(e)
        v["ParticleEmitters"] = kept
        name = vname + ".def"
        put(out / name, to_json(doc))
        meta(out / name, v["Guid"])
        written.update((name, name + ".meta"))
        print(f"  {name}: {v['Guid']} ({len(kept)} emitter(s), x{scale})")
    # the aura: the ion thruster flame round a part
    sdk = find_sdk(None)
    if sdk:
        try:
            aura = write_aura(sdk / "GameData" / "Vanilla" / "Assets", out)
            written.update(aura)
            print(f"  WarpAura.def: {stable_id('warp:aura:Effect')}")
        except Fail as e:
            print(f"  WarpAura not written: {e}")
    else:
        print("  WarpAura not written: the Mod SDK wasn't found (the ion thruster flame it copies)")
    # the neon strip along a part's edge: the ion thruster flame again
    if sdk:
        try:
            written.update(write_edge(sdk / "GameData" / "Vanilla" / "Assets", out))
            print(f"  WarpEdge.def: {stable_id('warp:edge:Effect')}")
        except Fail as e:
            print(f"  WarpEdge not written: {e}")
    # the portal's face: one textured disc
    if sdk:
        written.update(write_disc(sdk / "GameData" / "Vanilla" / "Assets", out))
        print(f"  WarpDisc.def: {stable_id('warp:disc:Effect')}")
    # anything left from an earlier run that isn't written now
    for old in out.iterdir():
        if old.is_file() and old.name not in written:
            old.unlink()
    print(f"warp portal effects: {len(take)} file(s) from Future Tech into {out}")
    for aid in ROOTS:
        print(f"  {names[aid]}: {new_id(aid)}")


def recolour(v: dict, blue, white, emis_times: float):
    """An emitter's Color keys: whitish ones (red over 0.8) to `white`, the rest to `blue` (each key's alpha kept); its
    Emissivity keys times emis_times (0: none). A light's Color the same."""
    tl = v.get("TimeLines") or {}

    def paint(val):
        if isinstance(val, dict) and "X" in val:
            c = white if val.get("X", 0) >= 0.8 else blue
            return {"X": c[0], "Y": c[1], "Z": c[2], "W": val.get("W", 1)}
        if isinstance(val, dict) and "KeyFrames" in val:
            for k in val["KeyFrames"]["_data"]:
                k["Value"]["Value"] = paint(k["Value"]["Value"])
        return val

    if "Color" in tl:
        for k in tl["Color"]["KeyFrames"]["_data"]:
            k["Value"]["Value"] = paint(k["Value"]["Value"])
    if "Emissivity" in tl and emis_times != 1.0:
        def scale(val):
            if isinstance(val, (int, float)):
                return val * emis_times
            if isinstance(val, dict) and "KeyFrames" in val:
                for k in val["KeyFrames"]["_data"]:
                    k["Value"]["Value"] = scale(k["Value"]["Value"])
            return val
        for k in tl["Emissivity"]["KeyFrames"]["_data"]:
            k["Value"]["Value"] = scale(k["Value"]["Value"])


def write_aura(vanilla: Path, out: Path) -> set:
    """The ion thruster flame copied as an aura round a part (the teleporter's swirl's way, tools/teleporter): its two
    emitters all round, parameter-driven (the plugin's parameter: the pull on the part). The files written."""
    S = lambda name: stable_id("warp:aura:" + name)   # noqa: E731
    ion = vanilla.joinpath(*ION)
    if not (ion / "Thruster_ParticleEffectFlame.def").exists():
        raise Fail(f"the ion thruster flame isn't at {ion}")
    flame = read_json(ion / "Thruster_ParticleEffectFlame.def")
    if not flame["$Value"].get("IsParameterDriven"):
        raise Fail("the game's ion thruster flame isn't parameter-driven any more")
    written = set()

    def put_def(name, doc, guid):
        put(out / name, to_json(doc))
        meta(out / name, guid)
        written.update((name, name + ".meta"))

    def vec(*c):
        return dict(zip("XYZW", c))

    def frames(prefix, points, inner=None):
        res = []
        for i, (k, v) in enumerate(points):
            if inner:
                v = {"KeyFrames": {"_data": [{"Key": S(f"{prefix}:{i}:{j}"), "Value": {"Value": inner(x), "Key": at}}
                                             for j, (at, x) in enumerate(v)]}}
            res.append({"Key": S(f"{prefix}:{i}"), "Value": {"Value": v, "Key": k}})
        return {"KeyFrames": {"_data": res}}

    emitters = []
    for name, e in AURA_EMITTERS.items():
        doc = read_json(ion / e["template"])
        v = doc["$Value"]
        if not v.get("EmissionParameters", {}).get("IsParameterDriven"):
            raise Fail(f"the ion flame emitter {e['template']} isn't parameter-driven any more")
        v["Guid"] = S(name)
        tl = v["TimeLines"]
        p = name
        same = lambda x: x   # noqa: E731
        tl["ParticlesPerSecond"] = frames(p + ":pps", e["pps"])
        tl["ParticleLifeSpan"] = frames(p + ":life", e["life"])
        tl["EmitterSize"] = frames(p + ":size", [(0, vec(0.9, 0.9, 0.9))])
        tl["ConeAngle"] = frames(p + ":cone", [(0, e["cone"])])
        tl["LinearVelocity"] = frames(p + ":speed", e["speed"])
        tl["LinearVelocityVariance"] = frames(p + ":speedvar", [(0, e["speed_var"])])
        tl["Offset"] = frames(p + ":offset", [(0, vec(0, 0, 0))])
        tl["Color"] = frames(p + ":color", e["color"], inner=lambda c: vec(*c))
        tl["Emissivity"] = frames(p + ":emissivity", e["emissivity"], inner=same)
        tl["ParticleSize"] = frames(p + ":radius", e["radius"], inner=same)
        tl["ParticleThickness"] = frames(p + ":thickness", [(0, [(0, 1), (1, 1)])], inner=same)
        v["EmitterFlags"] = {k: False for k in v["EmitterFlags"]}
        v["EmissionParameters"].update({"ParticleLifeSpanVariance": 0.15, "Direction": vec(0, 0, 1)})
        v["SimulationParameters"]["EmitterMotionInheritance"] = 1
        v["RenderingParameters"].update({"SoftParticleDistanceScale": 0.5, "CameraBias": 0, "StreakMultiplier": 0})
        put_def(f"WarpAura_{name}.def", doc, v["Guid"])
        emitters.append(v["Guid"])
    light = read_json(ion / "ParticleLightDefinition.def")
    lv = light["$Value"]
    lv["Guid"] = S("Light")
    lv["TimeLines"]["Position"] = frames("light:position", [(0, vec(0, 0, 0))])
    lv["TimeLines"]["Range"] = frames("light:range", AURA_LIGHT["range"])
    lv["TimeLines"]["Intensity"] = frames("light:intensity", AURA_LIGHT["intensity"])
    lv["FlareDefinition"] = None
    put_def("WarpAura_Light.def", light, lv["Guid"])
    fv = flame["$Value"]
    fv.update({"Guid": S("Effect"), "IsLooping": True, "IsParameterDriven": True, "EffectMaxDistance": 500,
               "ParticleLight": [{"Key": S("effect:light"), "Value": lv["Guid"]}]})
    params = dict(fv["ParticleEmitters"][0]["Value"]["Parameters"])
    fv["ParticleEmitters"] = [{"Key": S(f"effect:{i}"), "Value": {"Definition": g, "Parameters": dict(params, GlobalScaleFactor=1)}}
                              for i, g in enumerate(emitters)]
    put_def("WarpAura.def", flame, fv["Guid"])
    return written


def bar_png(w=64, h=256) -> bytes:
    """The neon bar's picture, grey (monochrome: its brightness): across (u) a white-hot core in a soft glow; along (v) even,
    softened at its very ends."""
    import math, struct, zlib
    rows = []
    for y in range(h):
        v = (y + 0.5) / h
        ends = 1.0   # (full to both ends: the plugin runs each bar a little past its corners, so they join. Before, its ends faded
        # over 1.5 % of its length, 15 cm on a 10 m edge)
        row = bytearray([0])
        for x in range(w):
            u = (x + 0.5) / w - 0.5
            glow = math.exp(-3.0 * (u / 0.36) ** 2)
            core = math.exp(-3.0 * (u / 0.09) ** 2)
            g = int(round(255 * max(0.0, min(1.0, (0.45 * glow + 0.75 * core) * ends))))
            row += bytes((g, g, g, g))
        rows.append(bytes(row))

    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(b"".join(rows), 9)) + chunk(b"IEND", b""))


def write_edge(vanilla: Path, out: Path) -> set:
    """The neon bar: one emitter (the ion flame's, every field there, set as one still axis billboard), its picture. The
    files written."""
    S = lambda name: stable_id("warp:edge:" + name)   # noqa: E731
    ion = vanilla.joinpath(*ION)
    flame = read_json(ion / "Thruster_ParticleEffectFlame.def")
    written = set()

    def put_def(name, doc, guid):
        put(out / name, to_json(doc))
        meta(out / name, guid)
        written.update((name, name + ".meta"))

    def vec(*c):
        return dict(zip("XYZW", c))

    n = 0

    def frame(at, value):
        nonlocal n
        n += 1
        return {"Key": S(f"key:{n}"), "Value": {"Value": value, "Key": at}}

    def one(tl, t, value):
        tl[t] = {"KeyFrames": {"_data": [frame(0, value)]}}

    def life(tl, t, points):
        tl[t] = {"KeyFrames": {"_data": [frame(0, {"KeyFrames": {"_data": [frame(at, x) for at, x in points]}})]}}

    # its picture
    png = bar_png()
    f = out / EDGE_PNG
    if not f.exists() or f.read_bytes() != png:
        f.write_bytes(png)
    meta(f, S("BarImage"))
    written.update((EDGE_PNG, EDGE_PNG + ".meta"))
    tex = read_json(vanilla.joinpath(*TEXTURE_TEMPLATE))
    sources = tex["$Value"]["PresetModel"]["TextureSourceModels"]
    if not sources or not str(sources[0].get("Texture", "")).startswith("{G}"):
        raise Fail("the game's soft dot texture isn't as it was (its comptex)")
    sources[0]["Texture"] = "{G}" + S("BarImage")
    put_def("WarpEdge_Bar.comptex", tex, S("BarTexture"))

    doc = read_json(ion / "ParticleEmitter_Placeholder_ThrusterFlame_A.def")
    v = doc["$Value"]
    v["Guid"] = S("Bar")
    tl, e = v["TimeLines"], EDGE
    one(tl, "ParticlesPerSecond", e["pps"])
    one(tl, "ParticleLifeSpan", e["life"])
    one(tl, "EmitterSize", vec(0, 0, 0))
    one(tl, "EmitterShellThickness", 1)
    one(tl, "ConeAngle", 0)
    one(tl, "ConeInnerAngle", 0)
    one(tl, "LinearVelocity", 0)
    one(tl, "LinearVelocityVariance", 0)
    one(tl, "Offset", vec(0, 0, 0))
    life(tl, "AccelerationFactor", [(0, 0), (1, 0)])
    if "ScatteringIntensity" in tl:
        life(tl, "ScatteringIntensity", [(0, 0), (1, 0)])
    life(tl, "Color", [(at, vec(*e["colour"], a)) for at, a in e["alpha"]])
    life(tl, "Emissivity", e["emissivity"])
    life(tl, "ParticleSize", [(0, 0.5), (1, 0.5)])
    life(tl, "ParticleThickness", e["width"])
    v["EmitterFlags"] = {k: k in ("EnableAxisOrientedBillboard", "EnableLocalSpaceSimulation") for k in v["EmitterFlags"]}
    v["EmissionParameters"].update({"IsParameterDriven": False, "ParticleBurst": 0, "ParticleLifeSpanVariance": e["life_var"],
                                    "Direction": vec(0, 0, -1), "AngularVelocity": 0, "AngularVelocityVariance": 0,
                                    "RotationAngle": vec(0, 0, 0), "RotationAngleVariance": vec(0, 0, 0)})
    v["SimulationParameters"].update({"Bounciness": 0, "AngularVelocityCollisionMultiplier": 0, "CollisionCountToKill": 0,
                                      "EmitterMotionInheritance": 1})
    v["RenderingParameters"].update({"SoftParticleDistanceScale": 0.05, "StreakMultiplier": 0, "CameraBias": 0, "CameraSoftRadius": 0.25,
                                     "ParticleSizeVariance": 0, "DistanceScalingFactor": 0, "MaxDistanceScale": 1})
    v["AnimationParameters"].update({"NumFramesInAtlas": {"X": 1, "Y": 1}, "FirstFrameIndex": 0, "NumFramesInAnimation": 1,
                                     "AtlasTexture": "{G}" + S("BarTexture"), "TextureIsMonochromatic": True, "TextureIsAdditive": True})
    put_def("WarpEdge_Bar.def", doc, v["Guid"])
    fv = flame["$Value"]
    # (not parameter-driven: the effect and its emitter must agree, or the game's load check stops every world loading)
    fv.update({"Guid": S("Effect"), "IsLooping": True, "IsParameterDriven": False, "EffectMaxDistance": 300, "ParticleLight": []})
    params = dict(fv["ParticleEmitters"][0]["Value"]["Parameters"])
    fv["ParticleEmitters"] = [{"Key": S("effect:bar"), "Value": {"Definition": v["Guid"], "Parameters": dict(params, GlobalScaleFactor=1)}}]
    sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "assembly"))
    from make_assembly_fx import validate_effect   # noqa: E402  (the game's own load checks)
    validate_effect(fv, [], {v["Guid"]: v})
    put_def("WarpEdge.def", flame, fv["Guid"])
    return written


COLOUR_TEXTURE_TEMPLATE = ("System", "Particles", "Textures", "Color", "Pebbles.comptex")


def write_disc(vanilla: Path, out: Path) -> set:
    """The portal's face: its two pictures, their colour texture, one emitter of still quads in the effect's plane, the
    effect. The files written."""
    S = lambda name: stable_id("warp:disc:" + name)   # noqa: E731
    here = Path(__file__).resolve().parent
    written = set()

    def put_def(name, doc, guid):
        put(out / name, to_json(doc))
        meta(out / name, guid)
        written.update((name, name + ".meta"))

    def vec(*c):
        return dict(zip("XYZW", c))

    n = 0

    def frame(at, value):
        nonlocal n
        n += 1
        return {"Key": S(f"key:{n}"), "Value": {"Value": value, "Key": at}}

    def one(tl, t, value):
        tl[t] = {"KeyFrames": {"_data": [frame(0, value)]}}

    def life(tl, t, points):
        tl[t] = {"KeyFrames": {"_data": [frame(0, {"KeyFrames": {"_data": [frame(at, x) for at, x in points]}})]}}

    for png, key in (("WarpDisc_Color.png", "ColorImage"), ("WarpDisc_Alpha.png", "AlphaImage")):
        src = here / png
        if not src.exists():
            raise Fail(f"{png} missing: blender --background --factory-startup --python tools/warp/make_portal_texture.py -- <234.jpg>")
        data = src.read_bytes()
        if not (out / png).exists() or (out / png).read_bytes() != data:
            (out / png).write_bytes(data)
        meta(out / png, S(key))
        written.update((png, png + ".meta"))
    tex = read_json(vanilla.joinpath(*COLOUR_TEXTURE_TEMPLATE))
    sources = tex["$Value"]["PresetModel"]["TextureSourceModels"]
    if len(sources) != 4:
        raise Fail("the game's colour particle texture isn't as it was (Pebbles.comptex: three colour sources and an alpha one)")
    for k in range(3):
        sources[k]["Texture"] = "{G}" + S("ColorImage")
    sources[3]["Texture"] = "{G}" + S("AlphaImage")
    put_def("WarpDisc_Texture.comptex", tex, S("Texture"))

    ion = vanilla.joinpath(*ION)
    flame = read_json(ion / "Thruster_ParticleEffectFlame.def")
    doc = read_json(ion / "ParticleEmitter_Placeholder_ThrusterFlame_A.def")
    v = doc["$Value"]
    v["Guid"] = S("Face")
    tl = v["TimeLines"]
    one(tl, "ParticlesPerSecond", 4)
    one(tl, "ParticleLifeSpan", 1.5)
    one(tl, "EmitterSize", vec(0, 0, 0))
    one(tl, "EmitterShellThickness", 1)
    one(tl, "ConeAngle", 0)
    one(tl, "ConeInnerAngle", 0)
    one(tl, "LinearVelocity", 0)
    one(tl, "LinearVelocityVariance", 0)
    one(tl, "Offset", vec(0, 0, 0))
    life(tl, "AccelerationFactor", [(0, 0), (1, 0)])
    if "ScatteringIntensity" in tl:
        life(tl, "ScatteringIntensity", [(0, 0), (1, 0)])
    life(tl, "Color", [(0, vec(1, 1, 1, 1)), (1, vec(1, 1, 1, 1))])
    life(tl, "Emissivity", [(0, 1.6), (1, 1.6)])
    life(tl, "ParticleSize", [(0, 1.0), (1, 1.0)])
    life(tl, "ParticleThickness", [(0, 1.0), (1, 1.0)])
    v["EmitterFlags"] = {k: k in ("EnableLocalRotation", "EnableLocalSpaceSimulation") for k in v["EmitterFlags"]}
    v["EmissionParameters"].update({"IsParameterDriven": False, "ParticleBurst": 0, "ParticleLifeSpanVariance": 0,
                                    "Direction": vec(0, 0, 1), "AngularVelocity": 0, "AngularVelocityVariance": 0,
                                    "RotationAngle": vec(0, 0, 0), "RotationAngleVariance": vec(0, 0, 0)})
    v["SimulationParameters"].update({"Bounciness": 0, "AngularVelocityCollisionMultiplier": 0, "CollisionCountToKill": 0,
                                      "EmitterMotionInheritance": 1})
    v["RenderingParameters"].update({"SoftParticleDistanceScale": 0.5, "StreakMultiplier": 0, "CameraBias": 0, "CameraSoftRadius": 0,
                                     "ParticleSizeVariance": 0, "DistanceScalingFactor": 0, "MaxDistanceScale": 1})
    v["AnimationParameters"].update({"NumFramesInAtlas": {"X": 1, "Y": 1}, "FirstFrameIndex": 0, "NumFramesInAnimation": 1,
                                     "AtlasTexture": "{G}" + S("Texture"), "TextureIsMonochromatic": False, "TextureIsAdditive": False})
    put_def("WarpDisc_Face.def", doc, v["Guid"])
    fv = flame["$Value"]
    fv.update({"Guid": S("Effect"), "IsLooping": True, "IsParameterDriven": False, "EffectMaxDistance": 6000, "ParticleLight": []})
    params = dict(fv["ParticleEmitters"][0]["Value"]["Parameters"])
    fv["ParticleEmitters"] = [{"Key": S("effect:face"), "Value": {"Definition": v["Guid"], "Parameters": dict(params, GlobalScaleFactor=1)}}]
    sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "assembly"))
    from make_assembly_fx import validate_effect   # noqa: E402  (the game's own load checks)
    validate_effect(fv, [], {v["Guid"]: v})
    put_def("WarpDisc.def", flame, fv["Guid"])
    return written


if __name__ == "__main__":
    run_main(main)
