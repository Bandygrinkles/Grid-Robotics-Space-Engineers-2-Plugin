#!/usr/bin/env python3
"""Writes the Turret Teleporter block's Mod SDK content (sdkmod/GridRobotics/Assets/TurretTeleporter): a copy of the
Teleporter block (its definitions as tools/teleporter/make_teleporter_mod.py writes them, ids swapped, its models the
Teleporter's own for now) under another name, with an icon of its own (the Teleporter's, warm).

It is the Turret Warp's pad (Game/TurretWarp.cs): a turret built on it (in the cells over its window) on the Orbital
Relay's ship can be warped by the Turret Warp call to where its beacon lands, to fight there for the call's lifetime and
be warped back. Without a turret on it, the call can't be made. Everything else is the Teleporter's: a 2.5 m light
armor block with a window in its top over a light, its control panel's light menu, its cost (the large reactor's).

Usage:  python tools/teleporter/make_teleporter_mod.py      (the Teleporter first: this copies what it writes)
        python tools/teleporter/make_turret_teleporter.py
Then build with build.py.
"""
import colorsys
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import ROOT, Fail, meta, put, read_text, run_main, stable_id, swap, to_json  # noqa: E402
from rmpng import read_png, write_png  # noqa: E402

TP = lambda name: stable_id("teleporter:" + name)          # noqa: E731  (the Teleporter's ids)
S = lambda name: stable_id("turret-teleporter:" + name)    # noqa: E731  (the Turret Teleporter's)
NAME = "Turret Teleporter"
ICON_HUE = 0.07   # its icon: the Teleporter's, warm (orange)
# the Teleporter's own definitions, and the id each has (its key: make_teleporter_mod.py's V, and the rest)
FILES = {
    "Teleporter.partialdef": "Binding", "Teleporter_Server.partialdef": "ServerPrefab",
    "Teleporter_ServerComposition.partialdef": "ServerComp", "Teleporter_Client.partialdef": "ClientPrefab",
    "Teleporter_ClientComposition.partialdef": "ClientComp", "Teleporter_BlockModelDefinition.partialdef": "BlockModel",
    "Teleporter_BreakableBlockDefinition.partialdef": "Breakable",
    "Teleporter_ColoringMaterialSwapperDefinition.partialdef": "Swapper",
    "Teleporter_PowerableBlockDefinition.partialdef": "Powerable", "Teleporter_PointLightDefinition.partialdef": "PointLight",
    "Teleporter_RecipeDefinition.def": "Recipe", "Teleporter_Density.def": "Density",
    "TeleporterBlockGroupDefinition.def": "BlockGroup", "TeleporterBlockKindDefinition.def": "BlockKind",
}


def warm(rgba):
    r, g, b, a = rgba
    h, s, v = colorsys.rgb_to_hsv(r / 255, g / 255, b / 255)
    out = (min(1.0, v * 1.12), v * 0.86, v * 0.62) if s < 0.15 else colorsys.hsv_to_rgb(ICON_HUE, max(s, 0.65), min(1.0, v * 1.1))
    return tuple(round(c * 255) for c in out) + (a,)


def main():
    tp = ROOT / "sdkmod" / "GridRobotics" / "Assets" / "Teleporter"
    out = ROOT / "sdkmod" / "GridRobotics" / "Assets" / "TurretTeleporter"
    missing = [f for f in FILES if not (tp / f).exists()]
    if missing or not (tp / "Teleporter_200.png").exists():
        raise Fail(f"the Teleporter's content isn't written ({', '.join(missing) or 'its icon'}): run tools/teleporter/make_teleporter_mod.py first")
    out.mkdir(parents=True, exist_ok=True)
    meta(out, S("Folder"))
    mapping = {TP(k): S(k) for k in FILES.values()}
    mapping[TP("Teleporter_200.png")] = S("icon")
    w, h, px = read_png(tp / "Teleporter_200.png")
    write_png(out / "TurretTeleporter_200.png", w, h, [warm(p) for p in px])
    meta(out / "TurretTeleporter_200.png", S("icon"))
    written = {"TurretTeleporter_200.png", "TurretTeleporter_200.png.meta"}
    for src, key in FILES.items():
        text = read_text(tp / src)
        if TP(key) not in text:
            raise Fail(f"{src} isn't the Teleporter's as written (its id {TP(key)} isn't in it)")
        doc = json.loads(swap(text, mapping))
        v = doc["$Value"]
        m = v.get("Manipulator") or v
        if key == "Powerable":
            m["UIData"]["Name"] = NAME
        elif key == "BlockGroup":
            m.update({"Name": NAME, "Order": 1})
        elif key == "BlockKind":
            m.update({"Name": NAME, "Description": "A Teleporter for turrets: build a turret on it, over its window. On the Orbital "
                                                   "Relay's ship, the Turret Warp call warps that turret to its beacon to fight there, "
                                                   "then warps it back. Its control panel sets its light's colour and brightness."})
        dst = "TurretTeleporter" + src[len("Teleporter"):]
        put(out / dst, to_json(doc))
        meta(out / dst, S(key))
        written.update((dst, dst + ".meta"))
    for f in sorted(out.iterdir()):
        if f.is_file() and f.name not in written:
            f.unlink()
            print(f"  removed {f.name} (no longer written)")
    print(f"{NAME} written: {out} (block {S('Powerable')}): the Teleporter's copy, its models the Teleporter's")


if __name__ == "__main__":
    run_main(main)
