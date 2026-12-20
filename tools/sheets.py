#!/usr/bin/env python3
"""Design sheet preflight and code generator (design/sheets -> src/GridRobotics/Generated/Sheets.g.cs).

1) Every row x column cell must be filled (no null, no empty string), and rows have no unknown columns.
2) Every reference between sheets must resolve; the other checks below must pass.
3) Only when clean: writes one C# record type per sheet and one record per row into the generated file.

Usage:  python tools/sheets.py [<sheets dir> [<generated .cs>]]   (build.py runs it)
"""
import json
import os
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


class Num(str):
    """A JSON number as it is written in the sheet (so 3.0 stays 3.0 and 3 stays 3)."""


def load(path: Path) -> dict:
    return json.loads(path.read_text(encoding="utf-8-sig"), parse_float=Num, parse_int=Num)


def text(v) -> str:
    """A cell as text (as the sheet has it)."""
    if v is None:
        return ""
    if isinstance(v, bool):
        return "true" if v else "false"
    return str(v)


def pascal(s: str) -> str:
    parts = s.replace("-", "_").split("_")
    return "".join(p[:1].upper() + p[1:] for p in parts)


def cs_type(v) -> str:
    if isinstance(v, bool):
        return "bool"
    if isinstance(v, Num):
        return "double" if "." in v else "int"
    return "string"


def cs_lit(v) -> str:
    if isinstance(v, bool):
        return "true" if v else "false"
    if isinstance(v, Num):
        return str(v)
    return '@"' + text(v).replace('"', '""') + '"'


def run(sheets_dir: Path, out_path: Path) -> bool:
    sheets = {}
    for f in sorted(Path(sheets_dir).glob("*.json"), key=lambda p: str(p)):
        root = load(f)
        sheets[root["sheet"]] = (root["columns"], root["rows"])

    problems, cells = [], 0

    def key(sheet, row):
        first = next(iter(sheets[sheet][0]))
        return text(row.get(first)) or "?"

    # 1) unfilled cells, unknown columns
    for name, (cols, rows) in sheets.items():
        for row in rows:
            for col in cols:
                cells += 1
                v = row.get(col)
                if v is None or (isinstance(v, str) and not isinstance(v, Num) and not v.strip()):
                    problems.append(f"UNFILLED {name}[{key(name, row)}].{col}")
            for extra in (k for k in row if k not in cols):
                problems.append(f"UNKNOWN COLUMN {name}[{key(name, row)}].{extra}")

    # 2) references
    def ids(sheet, col="id"):
        return {text(r.get(col)) for r in sheets[sheet][1]} if sheet in sheets else set()

    def ref(sheet, col, *targets):
        if sheet not in sheets:
            problems.append(f"MISSING SHEET {sheet}")
            return
        for row in sheets[sheet][1]:
            for part in (p.strip() for p in text(row.get(col)).split(",")):
                if not part or part == "none":
                    continue
                ok = False
                for t in targets:
                    bits = t.split(".")
                    if len(bits) == 1 and part in ids(bits[0]):
                        ok = True
                    if len(bits) == 2 and part.startswith(bits[0] + ".") and part[len(bits[0]) + 1:] in ids(bits[0]):
                        ok = True
                if not ok:
                    problems.append(f"BROKEN REF {sheet}[{key(sheet, row)}].{col} -> '{part}' (expected {' or '.join(targets)})")

    ref("orbitals", "effect", "systems")
    ref("orbitals", "soundCall", "sounds")
    ref("orbitals", "soundImpact", "sounds")
    ref("systems", "hooks", "hooks")
    ref("systems", "reads", "sounds")

    # sounds: the game's own audio events only (the mod ships no sound files)
    for row in sheets["sounds"][1]:
        if not text(row.get("event")).startswith("event:/"):
            problems.append(f"BAD EVENT sounds[{key('sounds', row)}].event (expected a game audio event, event:/...)")

    # each orbital is its own beacon item (tools/orbitals/make_orbital_items.py): its own item name, and a beacon colour
    # of its own (RRGGBB) that tells its beacon and its item icon apart from the others
    seen_items, seen_colours = {}, {}
    for r in sheets["orbitals"][1]:
        i, item, colour = text(r["id"]), text(r["item"]).strip(), text(r["beaconColor"]).strip().upper()
        if item.lower() in seen_items:
            problems.append(f"ITEM CLASH orbitals[{i}].item '{item}' is orbitals[{seen_items[item.lower()]}]'s too")
        seen_items.setdefault(item.lower(), i)
        if len(colour) != 6 or any(ch not in "0123456789ABCDEF" for ch in colour):
            problems.append(f"BAD COLOUR orbitals[{i}].beaconColor '{colour}' (expected RRGGBB hex)")
        elif colour in seen_colours:
            problems.append(f"COLOUR CLASH orbitals[{i}].beaconColor is orbitals[{seen_colours[colour]}]'s too")
        seen_colours.setdefault(colour, i)

    # projectiles: the beacons (one for each orbital)
    if "projectiles" in sheets:
        ref("projectiles", "orbital", "orbitals")
        needs = {
            "beacon": [("speedMps", 0.1, 200), ("lob", 0, 2), ("lightBrightness", 0, 10000)],
        }
        beacons = {}
        for r in sheets["projectiles"][1]:
            i, t, orb = text(r["id"]), text(r["type"]), text(r["orbital"])
            if t not in needs:
                problems.append(f"BAD TYPE projectiles[{i}].type '{t}' (expected beacon)")
                continue
            if t == "beacon":
                if orb == "none":
                    problems.append(f"NO ORBITAL projectiles[{i}].orbital (a beacon calls an orbital)")
                elif orb in beacons:
                    problems.append(f"TWO BEACONS projectiles[{i}] and projectiles[{beacons[orb]}] both call orbitals[{orb}]")
                beacons.setdefault(orb, i)
            elif orb != "none":
                problems.append(f"NOT A BEACON projectiles[{i}].orbital (only a beacon calls an orbital: none)")
            for c, lo, hi in needs[t]:
                try:
                    v = float(text(r.get(c)))
                except ValueError:
                    v = None
                if v is None or not lo <= v <= hi:
                    problems.append(f"OUT OF RANGE projectiles[{i}].{c} = {text(r.get(c))} (a {t}'s: {lo:g} to {hi:g})")
        for o in ids("orbitals"):
            if o not in beacons:
                problems.append(f"NO BEACON orbitals[{o}] (no projectiles row of type beacon calls it)")

    print(f"Preflight: {len(sheets)} sheets, {sum(len(r) for _, r in sheets.values())} rows, {cells} cells checked.")
    if problems:
        for p in problems:
            print("  " + p)
        print(f"Preflight FAILED: {len(problems)} problem(s). Nothing generated.")
        return False
    print("Preflight clean.")

    # 3) generate (a column is double if any row has a decimal in it; mixed types are strings)
    def col_type(rows, col):
        ts = {cs_type(r.get(col)) for r in rows}
        if len(ts) == 1:
            return ts.pop()
        return "double" if ts <= {"int", "double"} else "string"

    lines = ["// <auto-generated> by tools/sheets.py from design/sheets. Edit the sheets, not this file. </auto-generated>",
             "namespace GridRobotics.Sheets;", ""]
    for name, (cols, rows) in sheets.items():
        fields = ", ".join(f"{col_type(rows, c)} {pascal(c)}" for c in cols)
        lines.append(f"public sealed record {pascal(name)}Row({fields});")
    lines += ["", "public static class Data", "{"]
    for name, (cols, rows) in sheets.items():
        typ = pascal(name) + "Row"
        types = [col_type(rows, c) for c in cols]
        lines += [f"    public static readonly {typ}[] {pascal(name)} =", "    {"]
        for row in rows:
            vals = []
            for c, t in zip(cols, types):
                lit = cs_lit(row.get(c))
                if t == "double" and "." not in lit:
                    lit += ".0"
                vals.append(lit)
            lines.append(f"        new {typ}(" + ", ".join(vals) + "),")
        lines.append("    };")
    lines.append("}")
    out_path = Path(out_path)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    with open(out_path, "w", encoding="utf-8", newline="") as f:
        f.write(os.linesep.join(lines) + os.linesep)
    print(f"Generated {out_path}")
    return True


if __name__ == "__main__":
    a = sys.argv[1:]
    ok = run(Path(a[0]) if a else ROOT / "design" / "sheets",
             Path(a[1]) if len(a) > 1 else ROOT / "src" / "GridRobotics" / "Generated" / "Sheets.g.cs")
    sys.exit(0 if ok else 1)
