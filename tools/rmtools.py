"""Shared helpers for Grid Robotics's build and install scripts (Windows and Linux, Python 3.9+, standard library only).

Space Engineers 2 is a Windows game; on Linux it runs through Steam's Proton, and the plugin sees the Windows folders
of the game's Proton prefix (steamapps/compatdata/1133870/pfx). These helpers find the game, the Mod SDK, Steam and
.NET on either system and say where the plugin's own folder (%LOCALAPPDATA%\\SE2GridRobotics) is from the game's point of view.
"""
from __future__ import annotations

import filecmp
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import uuid
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
WINDOWS = os.name == "nt"
SE2_APP = "1133870"
UTF8 = "utf-8"


class Fail(Exception):
    """A problem to report to the user without a traceback."""


def run_main(main):
    try:
        sys.exit(main() or 0)
    except Fail as e:
        print(f"error: {e}", file=sys.stderr)
        sys.exit(1)


# ---------------------------------------------------------------- files
def put(path, text: str):
    """Writes UTF-8 (no BOM) with LF line ends."""
    Path(path).write_bytes(text.replace("\r\n", "\n").encode(UTF8))


def read_text(path) -> str:
    return Path(path).read_text(encoding="utf-8-sig")


def read_json(path):
    return json.loads(read_text(path))


def to_json(obj) -> str:
    return json.dumps(obj, indent=2, ensure_ascii=False)


def swap(text: str, mapping: dict) -> str:
    for k, v in mapping.items():
        text = text.replace(k, v)
    return text


def meta(file, asset_id: str, settings: dict | None = None):
    """The Mod SDK's metafile next to an asset. One the builder has already processed (it records hashes and
    suppressed warnings there) is kept. settings: the asset processor's settings, {settings type: {setting: value}}
    (as the game's own metas carry them, e.g. a model's ModelAssetSettings with its limits unlocked); a meta without
    them is written again."""
    m = Path(str(file) + ".meta")
    if not settings:
        if m.exists() and asset_id in read_text(m):
            return
        put(m, '{\n  "$Bundles": { "System.Runtime": "1.0.0.0", "VRage": "4.0.0.3165" },\n'
               '  "$Type": "VRage:Keen.VRage.ContentPipeline.Metafiles.MetaData",\n'
               f'  "$Value": {{ "AssetID": "{asset_id}", "InternalItems": [] }}\n}}\n')
        return
    item = {"$Type": "VRage:Keen.VRage.ContentPipeline.Project.Features.AssetProcessing.ProcessorSettingsMetadataItem",
            "Settings": {kind: {"$Type": kind, **values} for kind, values in settings.items()}}
    if m.exists() and asset_id in read_text(m):
        have = json.loads(read_text(m))["$Value"].get("InternalItems", [])
        if any(i.get("Settings") == item["Settings"] for i in have):
            return
    doc = {"$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "4.0.0.3165"},
           "$Type": "VRage:Keen.VRage.ContentPipeline.Metafiles.MetaData",
           "$Value": {"AssetID": asset_id, "InternalItems": [item]}}
    put(m, json.dumps(doc, indent=2) + "\n")


def straight(dummy: dict) -> dict:
    """A block model dummy turned straight (no turn of its own: facing the block's front), as the game's own terminal
    dummy on its small access terminal is (the large turret's TerminalFront, which the turrets' scripts copy, leans back
    18.5 degrees for its slanted display). Returned."""
    t = dummy["Transform"]
    t["Transform"]["Orientation"] = {"X": 0, "Y": 0, "Z": 0, "W": 1}
    t["EulerHint"] = {"X": 0, "Y": 0, "Z": 0}
    return dummy


def stable_id(s: str) -> str:
    """A fixed id from a name (the same as .NET's new Guid(MD5("RoboMod:" + s)))."""
    return str(uuid.UUID(bytes_le=hashlib.md5(("RoboMod:" + s).encode(UTF8)).digest()))


def num(x) -> str:
    """A number as .NET's invariant culture writes it (1 not 1.0)."""
    return str(int(x)) if float(x).is_integer() else repr(float(x))


def remove(path):
    p = Path(path)
    if p.is_symlink() or p.is_file():
        p.unlink()
    elif p.is_dir():
        if is_junction(p):
            os.rmdir(p)
        else:
            shutil.rmtree(p)


def is_junction(p: Path) -> bool:
    try:
        return p.is_junction()          # Python 3.12+
    except AttributeError:
        return False


def mirror(src, dst, exclude_dirs=(), exclude_ext=()):
    """Makes dst a copy of src (like robocopy /MIR): changed files are copied with their times, files and folders
    that src doesn't have are removed. Excluded folder names are neither copied nor removed."""
    src, dst = Path(src), Path(dst)
    dst.mkdir(parents=True, exist_ok=True)
    names = {p.name for p in src.iterdir()}
    for d in dst.iterdir():
        if d.name in exclude_dirs or d.suffix in exclude_ext:
            continue
        if d.name not in names or (d.is_dir() != (src / d.name).is_dir()):
            remove(d)
    for s in src.iterdir():
        if s.name in exclude_dirs or (s.is_file() and s.suffix in exclude_ext):
            continue
        t = dst / s.name
        if s.is_dir():
            mirror(s, t, exclude_dirs, exclude_ext)
        elif not t.exists() or s.stat().st_size != t.stat().st_size or int(s.stat().st_mtime) != int(t.stat().st_mtime):
            shutil.copy2(s, t)


def link_dir(link, target):
    """A folder link: a junction on Windows (no admin rights needed), a symlink elsewhere. A link to anywhere else (or
    to a folder that's gone) is replaced; removing a link never touches what it pointed to."""
    link, target = Path(link), Path(target)
    if is_junction(link) or link.is_symlink():
        if os.path.normcase(os.path.realpath(link)) == os.path.normcase(os.path.realpath(target)):
            return
        if is_junction(link):
            os.rmdir(link)   # (only the junction itself)
        else:
            link.unlink()
    elif link.exists():
        return
    link.parent.mkdir(parents=True, exist_ok=True)
    if WINDOWS:
        import _winapi
        _winapi.CreateJunction(str(target), str(link))
    else:
        os.symlink(target, link, target_is_directory=True)


# ---------------------------------------------------------------- Steam, the game, the Mod SDK
def steam_root() -> Path | None:
    if WINDOWS:
        import winreg
        for hive, key in ((winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam"),
                          (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam"),
                          (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Valve\Steam")):
            for value in ("SteamPath", "InstallPath"):
                try:
                    with winreg.OpenKey(hive, key) as k:
                        p = Path(winreg.QueryValueEx(k, value)[0])
                        if p.exists():
                            return p
                except OSError:
                    pass
        return None
    home = Path.home()
    for p in (home / ".steam/steam", home / ".local/share/Steam", home / ".var/app/com.valvesoftware.Steam/data/Steam"):
        if (p / "steamapps").exists():
            return p.resolve()
    return None


def steam_exe() -> str | None:
    if WINDOWS:
        import winreg
        try:
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam") as k:
                p = Path(winreg.QueryValueEx(k, "SteamExe")[0])
                return str(p) if p.exists() else None
        except OSError:
            return None
    return shutil.which("steam")


def steam_libraries() -> list[Path]:
    root = steam_root()
    if not root:
        return []
    libs = [root]
    vdf = root / "steamapps" / "libraryfolders.vdf"
    if vdf.exists():
        for m in re.finditer(r'"path"\s+"([^"]+)"', read_text(vdf)):
            libs.append(Path(m.group(1).replace("\\\\", "\\")))
    out = []
    for lib in libs:
        if lib.exists() and lib.resolve() not in out:
            out.append(lib.resolve())
    return out


def game_library() -> Path | None:
    """The Steam library Space Engineers 2 is installed in."""
    for lib in steam_libraries():
        if (lib / "steamapps" / f"appmanifest_{SE2_APP}.acf").exists():
            return lib
    return None


def modding_copy(name: str) -> Path | None:
    """An optional copy of the game or SDK kept for modding in a folder above this one (<folder>/<name>), so builds
    don't read the installed game."""
    for a in ROOT.parents:
        if (a / name).is_dir():
            return a / name
    return None


def find_game2(given: str | None = None) -> Path:
    """Space Engineers 2's Game2 folder: given, SE2_GAME2, the modding copy, or found through Steam."""
    for c in (given, os.environ.get("SE2_GAME2")):
        if c:
            p = Path(c)
            if (p / "SpaceEngineers2.exe").exists():
                return p
            raise Fail(f"Space Engineers 2 not found in {p} (no SpaceEngineers2.exe)")
    copy = modding_copy("Space Engineers 2 Game Data")
    if copy and (copy / "Game2" / "SpaceEngineers2.exe").exists():
        return copy / "Game2"
    lib = game_library()
    if lib:
        p = lib / "steamapps" / "common" / "SpaceEngineers2" / "Game2"
        if (p / "SpaceEngineers2.exe").exists():
            return p
    raise Fail("Space Engineers 2 not found. Pass --game2 <...>/SpaceEngineers2/Game2 or set SE2_GAME2.")


def find_sdk(given: str | None = None) -> Path | None:
    """The Space Engineers 2 Mod SDK (Steam tool): given, SE2_MODSDK, a modding copy, or found in a Steam library."""
    for c in (given, os.environ.get("SE2_MODSDK")):
        if c:
            return Path(c)
    copy = modding_copy("Space Engineers 2 - Mod SDK")
    if copy and (copy / "GameData").exists():
        return copy
    for lib in steam_libraries():
        p = lib / "steamapps" / "common" / "Space Engineers 2 - Mod SDK"
        if (p / "GameData").exists():
            return p
    return None


def find_dotnet() -> str:
    """A dotnet with the .NET 9 runtime: the one Space Engineers 2 itself needs (Steam installs it with the
    game). No SDK is needed: the mod is compiled with the game's own C# compiler (tools/Compiler)."""
    home = Path.home()
    cands = [shutil.which("dotnet")]
    if WINDOWS:
        cands += [os.path.join(os.environ.get("ProgramFiles", r"C:\Program Files"), r"dotnet\dotnet.exe"),
                  os.path.join(os.environ.get("LOCALAPPDATA", ""), r"Microsoft\dotnet\dotnet.exe"),
                  str(home / ".dotnet" / "dotnet.exe")]
    else:
        cands += [str(home / ".dotnet" / "dotnet"), "/usr/share/dotnet/dotnet", "/usr/lib/dotnet/dotnet", "/usr/local/share/dotnet/dotnet"]
    seen = set()
    for c in cands:
        if not c or c in seen or not Path(c).exists():
            continue
        seen.add(c)
        try:
            runtimes = subprocess.run([c, "--list-runtimes"], capture_output=True, text=True).stdout
        except OSError:
            continue
        if re.search(r"^Microsoft\.NETCore\.App 9\.", runtimes, re.M):
            return c
    raise Fail(".NET 9 runtime not found. It comes with Space Engineers 2 (run the game once through Steam), or get it from "
               "https://dotnet.microsoft.com/download/dotnet/9.0 (the runtime is enough)")


COMPILER = Path(__file__).resolve().parent / "Compiler" / "RoboModCompiler.dll"


def compile_cs(dotnet: str, game2, src, out, name: str, refs=(), game_refs=(), version=None, unsafe=False, x64=False,
               nowarn=(), pathmap=None) -> bool:
    """Compiles every .cs under src into the library out, with Space Engineers 2's own C# compiler (tools/Compiler)."""
    args = [dotnet, str(COMPILER), "--game2", str(game2), "--src", str(src), "--out", str(out), "--name", name]
    if version:
        args += ["--version", version]
    for r in refs:
        args += ["--ref", str(r)]
    for g in game_refs:
        args += ["--game-ref", g]
    if nowarn:
        args += ["--nowarn", ",".join(nowarn)]
    if unsafe:
        args.append("--unsafe")
    if x64:
        args.append("--x64")
    if pathmap:
        args += ["--pathmap", pathmap]
    return subprocess.run(args).returncode == 0


# ---------------------------------------------------------------- where the plugin's folder is
def game_local_appdata() -> Path:
    """%LOCALAPPDATA% as the game sees it: Windows' own, or inside the game's Proton prefix on Linux."""
    if WINDOWS:
        return Path(os.environ["LOCALAPPDATA"])
    lib = game_library()
    if not lib:
        raise Fail("Space Engineers 2 not found in any Steam library.")
    users = lib / "steamapps" / "compatdata" / SE2_APP / "pfx" / "drive_c" / "users" / "steamuser"
    if not users.exists():
        raise Fail(f"No Proton prefix for Space Engineers 2 yet ({users}). Start the game once through Steam, then run this again.")
    return users / "AppData" / "Local"


def windows_path_in_game(p: Path) -> str:
    """How the game (a Windows program) names a file: unchanged on Windows; C:\\... inside the Proton prefix on Linux."""
    if WINDOWS:
        return str(p)
    parts = Path(p).resolve().parts
    if "drive_c" in parts:
        i = parts.index("drive_c")
        return "C:\\" + "\\".join(parts[i + 1:])
    return "Z:" + str(Path(p).resolve()).replace("/", "\\")


def tool_cache() -> Path:
    """Where the scripts keep build scratch (the Mod SDK staging folder)."""
    if WINDOWS:
        return Path(os.environ["LOCALAPPDATA"]) / "SE2GridRobotics"
    return Path(os.environ.get("XDG_CACHE_HOME", Path.home() / ".cache")) / "se2gridrobotics"
