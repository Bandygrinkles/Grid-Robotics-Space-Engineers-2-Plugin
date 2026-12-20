#!/usr/bin/env python3
"""Copies the scripted Workshop mods the plugin carries (Gravity Waves) into it: each mod's SDK content into
sdkmod/GridRobotics/Assets and its scripts into src/<Mod>, with ids of the plugin's own.

- Every id the mod made itself (any GUID in its content or scripts that isn't one of the game's own, read from the Mod
  SDK's GameData) gets a fixed new one (MD5 of the mod's seed + the old id), so the copy never clashes with the Workshop
  mod when both are loaded.
- The scripts' namespace becomes GridRobotics.<Short> and their log lines start "[GridRobotics.<Short>]".
- The copied .meta files lose their processing records (the SDK's builder processes the content afresh), and a Windows
  user name in a model's stored texture paths is blanked.
- Then the mod's patches (tools/<mod>_patches.py, if any) apply the plugin's own changes to the copied scripts.

    python tools/sync_script_mods.py [gravity_waves|tank_treads ...] [--from <workspace>] [--content-only] [--sdk <Mod SDK>]

The mod's workspace is found beside this one; without it (a copy of this repository on its own), the copy of Gravity
Waves' model tools in tools/gravitywaves is used (tools/gravitywaves/make_models.py makes its content first).
--content-only: the content folders only (the scripts in src/ are left as they are).
"""
import argparse
import hashlib
import importlib
import json
import re
import shutil
import sys
import uuid
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from rmtools import ROOT, Fail, find_sdk, run_main  # noqa: E402

GUID = re.compile(r"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")
ASSETS = ROOT / "sdkmod" / "GridRobotics" / "Assets"
BINARY = {".fbx", ".png", ".dds", ".tga", ".bank", ".vrb", ".bin"}
USER_PATH = re.compile(rb"([A-Za-z]:[\\/]Users[\\/])([^\\/\x00]+)")

# each mod: its SDK project's name, the content folders taken, its scripts' namespace and the plugin's for them (also
# the assembly name's prefix and the log prefix), where its scripts go, its patches module
MODS = {
    "gravity_waves": dict(project="GravityWaves", folders=("GravityWaveGun", "TractorTurret", "ShipGravityGun"), namespace="GravityWaves",
                          short="Gravity", src="GravityWaves", patches="gravity_patches"),
    "tank_treads": dict(project="TankTreads", folders=("TankTreads",), namespace="TankTreads",
                        short="Treads", src="TankTreads", patches=None),
}


def new_id(seed: str, old: str) -> str:
    return str(uuid.UUID(bytes_le=hashlib.md5((seed + old.lower()).encode("utf-8")).digest()))


def find_workspace(project: str, given):
    marker = Path("sdkmod") / project / f"{project}.vrgproj"
    if given:
        p = Path(given)
        if not (p / marker).exists():
            raise Fail(f"{p}: not the {project} workspace (no {marker})")
        return p
    for a in ROOT.parents:
        for p in list(a.glob(f"*/{marker.as_posix()}")) + list(a.glob(f"*/*/{marker.as_posix()}")):
            return p.parent.parent.parent
    # (none beside it: the copy of the mod's model tools this repository keeps)
    kept = ROOT / "tools" / project.lower()
    if (kept / marker).exists():
        return kept
    raise Fail(f"the {project} workspace isn't near this one: pass --from <its folder>")


def text_of(p: Path):
    if p.suffix.lower() in BINARY:
        return None
    try:
        return p.read_bytes().decode("utf-8-sig")
    except UnicodeDecodeError:
        return None


_game_ids = None


def game_ids(sdk: Path) -> set:
    """Every GUID in the Mod SDK's GameData (the game's own definitions and assets)."""
    global _game_ids
    if _game_ids is None:
        _game_ids = set()
        for p in (sdk / "GameData").rglob("*"):
            if p.is_file() and p.suffix.lower() in (".def", ".partialdef", ".meta", ".json", ".vrgproj", ".comptex"):
                try:
                    _game_ids.update(g.lower() for g in GUID.findall(p.read_text(encoding="utf-8-sig", errors="ignore")))
                except OSError:
                    pass
    return _game_ids


def strip_processing(meta_text: str) -> str:
    d = json.loads(meta_text)
    items = d.get("$Value", {}).get("InternalItems")
    if isinstance(items, list):
        d["$Value"]["InternalItems"] = [i for i in items if not str(i.get("$Type", "")).endswith("AssetProcessingMetaDataItem")]
    return json.dumps(d, indent=2)


def sync(key: str, given, sdk: Path, content_only=False):
    m = MODS[key]
    ws = find_workspace(m["project"], given)
    project = ws / "sdkmod" / m["project"]
    seed = f"GridRobotics.{m['short']}:"
    ns = f"GridRobotics.{m['short']}"
    print(f"{m['project']}: {ws}")
    vanilla = game_ids(sdk)

    sources = [p for f in m["folders"] for p in (project / "Assets" / f).rglob("*") if p.is_file()]
    sources += [project / "Assets" / (f + ".meta") for f in m["folders"]]
    scripts = [] if content_only else sorted((project / "Scripts").rglob("*.cs"))
    owned = set()
    for p in sources + scripts:
        t = text_of(p)
        if t:
            owned.update(g.lower() for g in GUID.findall(t) if g.lower() not in vanilla)
    print(f"  its own ids: {len(owned)} (each gets a new one)")

    def remap(t: str) -> str:
        return GUID.sub(lambda g: new_id(seed, g.group(0)) if g.group(0).lower() in owned else g.group(0), t)

    for f in m["folders"]:
        shutil.rmtree(ASSETS / f, ignore_errors=True)
    for p in sources:
        dst = ASSETS / p.relative_to(project / "Assets")
        dst.parent.mkdir(parents=True, exist_ok=True)
        t = text_of(p)
        if t is None:
            dst.write_bytes(USER_PATH.sub(lambda u: u.group(1) + b"x" * len(u.group(2)), p.read_bytes()))
            continue
        t = remap(t)
        if p.suffix.lower() == ".meta":
            t = strip_processing(t)
        dst.write_text(t, encoding="utf-8", newline="")

    if content_only:
        print(f"  copied {len(sources)} content files (its scripts in src/{m['src']} left as they are)")
        return
    out = ROOT / "src" / m["src"]
    shutil.rmtree(out, ignore_errors=True)
    old = m["namespace"]
    for p in scripts:
        dst = out / p.relative_to(project / "Scripts")
        dst.parent.mkdir(parents=True, exist_ok=True)
        t = remap(text_of(p))
        t = t.replace(f"namespace {old};", f"namespace {ns};").replace(f"using {old};", f"using {ns};")
        t = t.replace(f'"[{old}] "', f'"[{ns}] "').replace(f'"[{old}]', f'"[{ns}]')
        dst.write_text(t, encoding="utf-8", newline="")
    print(f"  copied {len(sources)} content files and {len(scripts)} scripts (src/{m['src']})")
    if m["patches"]:
        importlib.import_module(m["patches"]).apply(out)


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("mods", nargs="*", choices=list(MODS), help="which (default: all)")
    ap.add_argument("--from", dest="source", help="the mod's workspace (one mod only; default: found near this one)")
    ap.add_argument("--sdk", help="the Space Engineers 2 Mod SDK's folder (default: found through Steam)")
    ap.add_argument("--content-only", action="store_true", help="copy the content folders only, not the scripts")
    a = ap.parse_args()
    mods = a.mods or list(MODS)
    if a.source and len(mods) != 1:
        raise Fail("--from needs one mod named")
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found (its GameData tells the game's own ids from the mod's). Pass --sdk.")
    for key in mods:
        sync(key, a.source, sdk, a.content_only)


if __name__ == "__main__":
    run_main(main)
