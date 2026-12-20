#!/usr/bin/env python3
"""Builds the Grid Robotics SDK project (the grid NPCs' puppet, the orbital beacon, the NPC Spawner; sdkmod/GridRobotics) with the
Mod SDK's own content builder.

The builder finds the game's Vanilla project through the project's search directories, so the build runs on a
staging copy (in %LOCALAPPDATA%\\SE2GridRobotics\\sdkbuild on Windows, ~/.cache/se2gridrobotics/sdkbuild elsewhere) whose project file
lists the SDK's GameData folder (its Vanilla project finds the game's assemblies); the repo copy keeps no
machine-specific path. --publish <folder> also validates, generates the content caches and copies the finished mod
there (what the game and the Workshop load).

The content builder is a Windows .NET program. On Linux it is started through dotnet (it may still need Windows-only
native libraries; then build the content on Windows and copy dist/SE2GridRobotics/SdkMods over).

Usage:  python tools/robot/build_robot_mod.py [--dry-run] [--publish <folder>] [--with-scripts] [--sdk <Mod SDK>] [--game <SpaceEngineers2>]
"""
import argparse
import datetime
import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from rmtools import (ROOT, WINDOWS, Fail, compile_cs, find_dotnet, find_game2, find_sdk, link_dir, mirror, put, read_json,  # noqa: E402
                     read_text, remove, run_main, tool_cache)

# Model warnings accepted on purpose: the puppet uses five of the game's materials (one mesh part each) and the beacon two
# (glass and bulb) where the builder's size guideline expects one. They are marked Suppressed in the model's meta, as
# the SDK editor does.
ACCEPTED = ("Model exceeded material limit", "Model exceeded mesh part limit")


def build(publish=None, dry_run=False, with_scripts=False, sdk=None, game=None) -> int:
    sdk = find_sdk(sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    game = Path(game) if game else find_game2().parent
    src = ROOT / "sdkmod" / "GridRobotics"
    stage_root = tool_cache() / "sdkbuild"
    stage = stage_root / "GridRobotics"
    editor = sdk / "Editor"
    builder_exe = editor / "VRage.ContentPipeline.Builder.exe"
    builder_dll = editor / "VRage.ContentPipeline.Builder.dll"
    if not builder_exe.exists() and not builder_dll.exists():
        raise Fail(f"Mod SDK content builder not found in {editor}")
    dotnet = find_dotnet()
    builder = [str(builder_exe)] if WINDOWS else [dotnet, str(builder_dll)]

    # mirror: files removed from the project go from the stage too. Scripts stay out (the SDK builder compiles scripts
    # without the game's own assemblies, so it rejects any that use them; the game compiles them itself).
    mirror(src, stage, exclude_dirs=("Content", "Scripts"))
    for x in ("Scripts", "Scripts.meta"):
        remove(stage / x)
    proj_file = stage / "GridRobotics.vrgproj"

    # The SDK's GameData holds the Vanilla sources the partial definitions copy from; its Vanilla project looks for the
    # game's assemblies at ../../Game2. Folder links put both side by side without touching either install.
    # (Vanilla looks at ../../Game2 = sdk/Game2, Engine at ../../../Game2 = sdkbuild/Game2, editor extensions at sdk/Editor)
    link = stage_root / "sdk"
    link.mkdir(parents=True, exist_ok=True)
    for rel, target in (("sdk/GameData", sdk / "GameData"), ("sdk/Game2", game / "Game2"),
                        ("sdk/Editor", editor), ("Game2", game / "Game2")):
        link_dir(stage_root / rel, target)
    game_data = json.dumps(str(link / "GameData"))
    put(proj_file, read_text(proj_file).replace('"ProjectDirectories": []', f'"ProjectDirectories": [ {game_data} ]'))

    # The builder runs with tools/SdkBuild as a .NET startup hook, which makes it ignore loose metafiles (the SDK's
    # Vanilla project ships some .meta files without their source images, which the plain builder rejects).
    # (compiled with the game's own C# compiler, like the plugin; Harmony beside it, where the hook looks for it)
    tool = stage_root / "tool" / "SdkBuild.dll"
    tool.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(ROOT / "lib" / "0Harmony.dll", tool.parent / "0Harmony.dll")
    if not compile_cs(dotnet, game / "Game2", ROOT / "tools" / "SdkBuild", tool, "SdkBuild", refs=[ROOT / "lib" / "0Harmony.dll"]):
        raise Fail("could not build tools/SdkBuild")
    env = dict(os.environ, DOTNET_STARTUP_HOOKS=str(tool))

    args = ["-p", str(proj_file), "-v"] + (["-d"] if dry_run else [])
    log = stage_root / "build.log"

    def run_builder(extra=()):
        with open(log, "w", encoding="utf-8", errors="replace") as out, open(str(log) + ".err", "w", encoding="utf-8", errors="replace") as err:
            return subprocess.run(builder + args + list(extra), cwd=editor, env=env, stdout=out, stderr=err).returncode

    def suppress_accepted() -> bool:
        changed = False
        for m in (stage / "Assets").rglob("*.model.meta"):
            j = read_json(m)
            hit = False
            for item in j["$Value"].get("InternalItems") or []:
                for pr in item.get("Problems") or []:
                    if pr and not pr.get("Suppressed") and any(str(pr.get("Summary", "")).startswith(a) for a in ACCEPTED):
                        pr["Suppressed"] = True
                        hit = True
            if hit:
                put(m, json.dumps(j, indent=2))
                changed = True
        return changed

    for _ in range(2):
        code = run_builder()
        if code == 0 or dry_run or not suppress_accepted():
            break
        print("accepted model warnings marked as suppressed; building again")

    # processed metas (hashes, suppressed warnings) go back to the repo copy, as the SDK editor keeps them with the
    # project; so do models, which the builder rewrites in its own layout (their hashes are of that layout)
    for f in list(stage.rglob("*.meta")) + list(stage.rglob("*.model")):
        dst = src / f.relative_to(stage)
        if dst.parent.exists() and f.read_bytes() != (dst.read_bytes() if dst.exists() else None):
            dst.write_bytes(f.read_bytes())

    if publish and code == 0:
        # publishing only validates and copies, so assets are always processed by the build above first; the builder
        # publishes only into a folder that does not exist yet, and the result is mirrored to --publish afterwards
        fresh = stage_root / ("publish-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
        code = run_builder(["--prepareForPublish", str(fresh)])
        if not (fresh / "GridRobotics.vrgproj").exists():
            for line in [l for l in read_text(log).splitlines() if "Publish preparation" in l or "Validation" in l][-6:]:
                print(line)
            raise Fail(f"publishing failed (log: {log})")
        # the published project file must not carry this machine's SDK path
        pf = fresh / "GridRobotics.vrgproj"
        import re
        put(pf, re.sub(r'"ProjectDirectories":\s*\[[^\]]*\]', '"ProjectDirectories": []', read_text(pf)))
        mirror(fresh, publish)
        remove(fresh)
        # the game compiles a mod's Scripts/Simulation and Scripts/Client from its project folder (-loadScripts); the
        # builder's publish step leaves them out, so they are copied over as they are. Off by default: the plugin runs the
        # waves itself, as the script director was laggier in play; --with-scripts ships the script again.
        if with_scripts and (src / "Scripts").exists():
            mirror(src / "Scripts", Path(publish) / "Scripts", exclude_ext=(".meta",))
        print(f"published to {publish}")

    keys = ("error", "warn", "problem", "fail", "exception", "Exiting")
    lines = []
    for f in (log, Path(str(log) + ".err")):
        if f.exists():
            lines += [l for l in read_text(f).splitlines() if "loose metafile" not in l and any(k in l for k in keys)]
    for l in lines[:60]:
        print(l)
    print(f"content builder exit code {code} (log: {log})")
    return code


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--publish", help="folder to publish the finished mod into")
    ap.add_argument("--with-scripts", action="store_true", help="ship the Workshop scripts in the published mod")
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    ap.add_argument("--game", help="SpaceEngineers2 folder (the one holding Game2; default: found through Steam)")
    a = ap.parse_args()
    return build(a.publish, a.dry_run, a.with_scripts, a.sdk, a.game)


if __name__ == "__main__":
    run_main(main)
