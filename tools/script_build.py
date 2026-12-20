"""Compiles the plugin's copies of scripted Workshop mods (src/GravityWaves, src/HostileShips) into
GridRobotics.<Short>.Simulation.dll and .Client.dll each, the way the game compiles a mod's scripts (tools/ScriptsCompile:
its compiler, the mod whitelist and its source generators). build.py runs it before the plugin, which references them."""
import os
import subprocess
from pathlib import Path

from rmtools import ROOT, Fail, compile_cs

# (the plugin feature, its scripts' folder under src, the assembly names' prefix)
MODS = [("gravity_waves", "GravityWaves", "GridRobotics.Gravity"), ("hostile_ships", "HostileShips", "GridRobotics.Ships"),
        ("tank_treads", "TankTreads", "GridRobotics.Treads")]
TOOL = ROOT / "tools" / "ScriptsCompile"
TOOL_DLL = TOOL / "bin" / "ScriptsCompile.dll"
COMPILER = ROOT / "tools" / "Compiler" / "RoboModCompiler.dll"
# the game's assemblies the compile tool names (the scripting compiler, the mod descriptor and whitelist, the types the
# game's own setup names, Roslyn)
GAME_REFS = ["VRage.Scripting", "Game2.Simulation", "Game2.Client", "VRage.Core", "VRage.Library", "VRage.DCS", "VRage.Core.Game",
             "VRage.Physics", "VRage.Multiplayer", "Microsoft.CodeAnalysis", "Microsoft.CodeAnalysis.CSharp"]


def dlls(name: str, out: Path, src: Path = None):
    """The DLLs a folder makes: its Simulation's, and its Client's when it has client scripts."""
    parts = ["Simulation"] + ([] if src is not None and not (src / "Client").exists() else ["Client"])
    return [out / f"{name}.{p}.dll" for p in parts]


def build_tool(dotnet: str, game2: Path):
    src = TOOL / "Program.cs"
    if not TOOL_DLL.exists() or TOOL_DLL.stat().st_mtime < src.stat().st_mtime:
        if not compile_cs(dotnet, game2, TOOL, TOOL_DLL, "ScriptsCompile", game_refs=GAME_REFS, nowarn=("CS1701", "CS1702")):
            raise Fail("tools/ScriptsCompile didn't build (above)")


def build_one(dotnet: str, game2: Path, src: Path, name: str, out: Path):
    if not src.exists():
        raise Fail(f"no {src}: run python tools/sync_script_mods.py first")
    out.mkdir(parents=True, exist_ok=True)
    for d in dlls(name, out):
        d.unlink(missing_ok=True)
    want = dlls(name, out, src)
    args = ["--game2", str(game2), "--src", str(src), "--name", name, "--out", str(out)]
    # (a library: run as a startup hook in the compiler's process, which it leaves before that process's own Main)
    env = dict(os.environ, DOTNET_STARTUP_HOOKS=str(TOOL_DLL), SCRIPTSCOMPILE_ARGS=chr(10).join(args))
    code = subprocess.run([dotnet, str(COMPILER)], env=env).returncode
    missing = [d.name for d in want if not d.exists()]
    if code != 0 or missing:
        raise Fail(f"{src.name}'s scripts didn't compile (exit {code}; missing {missing})")
    return want


def build(dotnet: str, game2: Path):
    """Every copied mod's two DLLs (compiled afresh, into src/<Mod>/bin; a folder without client scripts makes no Client DLL). Returns their paths."""
    build_tool(dotnet, game2)
    out = []
    for _, folder, name in MODS:
        src = ROOT / "src" / folder
        out += build_one(dotnet, game2, src, name, src / "bin")
    return out
