#!/usr/bin/env python3
"""Tints the Gravity Wave Ammo's icon from the game's own: the rifle magazine's icon (CharacterTools/Rifle),
recoloured to the gun's green (its greys a cool green, anything warm, the magazine's brass rounds, a bright lime), so it
is told apart from the rifle's on the hotbar. (The gun's own icon is a render of its model: forge_gravity_gun.py.)
Plain Python: reads and writes 8-bit RGBA PNG.

Usage:  python tools/gravity/tint_icons.py [--sdk "<Space Engineers 2 - Mod SDK folder>"]
Writes sdkmod/GravityWaves/Assets/GravityWaveGun/GravityWaveAmmo_200.png.
"""
import argparse
import colorsys
import struct
import sys
import zlib
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from gwtools import ROOT, Fail, find_sdk, run_main  # noqa: E402

COOL = (0.78, 1.10, 0.66)   # the greys: a cool green (per channel)
CYAN_HUE = 0.235            # anything warm (saturated): this hue, brightened (the gravity generator's lime green)


def read_png(path: Path):
    data = path.read_bytes()
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise Fail(f"{path} isn't a PNG")
    pos, idat, w, h, ct, bd = 8, b"", 0, 0, 0, 0
    while pos < len(data):
        n, = struct.unpack(">I", data[pos:pos + 4]); t = data[pos + 4:pos + 8]; c = data[pos + 8:pos + 8 + n]; pos += 12 + n
        if t == b"IHDR":
            w, h, bd, ct = struct.unpack(">IIBB", c[:10])
        elif t == b"IDAT":
            idat += c
    if bd != 8 or ct not in (2, 6):
        raise Fail(f"{path}: only 8-bit RGB or RGBA PNGs (this one: depth {bd}, colour type {ct})")
    bpp = 4 if ct == 6 else 3
    raw, stride, rows, prev, i = zlib.decompress(idat), w * bpp, [], bytearray(w * bpp), 0
    for _ in range(h):
        f = raw[i]; i += 1
        line = bytearray(raw[i:i + stride]); i += stride
        for x in range(stride):
            a = line[x - bpp] if x >= bpp else 0
            b = prev[x]
            c = prev[x - bpp] if x >= bpp else 0
            if f == 1: line[x] = (line[x] + a) & 255
            elif f == 2: line[x] = (line[x] + b) & 255
            elif f == 3: line[x] = (line[x] + ((a + b) >> 1)) & 255
            elif f == 4:
                p = a + b - c; pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
                line[x] = (line[x] + (a if pa <= pb and pa <= pc else b if pb <= pc else c)) & 255
        rows.append(line); prev = line
    rgba = []
    for line in rows:
        for x in range(w):
            px = line[x * bpp:(x + 1) * bpp]
            rgba.append((px[0], px[1], px[2], px[3] if bpp == 4 else 255))
    return w, h, rgba


def write_png(path: Path, w: int, h: int, rgba):
    raw = bytearray()
    for y in range(h):
        raw.append(0)
        for x in range(w):
            raw.extend(rgba[y * w + x])

    def chunk(t, c):
        return struct.pack(">I", len(c)) + t + c + struct.pack(">I", zlib.crc32(t + c) & 0xffffffff)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0))
                     + chunk(b"IDAT", zlib.compress(bytes(raw), 9)) + chunk(b"IEND", b""))


def tint(px):
    r, g, b, a = px
    if a == 0:
        return px
    hue, light, sat = colorsys.rgb_to_hls(r / 255, g / 255, b / 255)
    if sat > 0.35 and light > 0.15 and (hue < 0.17 or hue > 0.9):   # warm (brass, orange): bright lime
        nr, ng, nb = colorsys.hls_to_rgb(CYAN_HUE, min(0.85, light * 1.25), min(1.0, sat + 0.2))
    else:                                                          # grey and the rest: cool green
        nr, ng, nb = (min(1.0, c * k) for c, k in zip((r / 255, g / 255, b / 255), COOL))
    return (round(nr * 255), round(ng * 255), round(nb * 255), a)


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sdk", help="Space Engineers 2 - Mod SDK folder (default: found through Steam)")
    a = ap.parse_args()
    sdk = find_sdk(a.sdk)
    if not sdk:
        raise Fail("Mod SDK not found. Pass --sdk or set SE2_MODSDK.")
    rifle = sdk / "GameData" / "Vanilla" / "Assets" / "CharacterTools" / "Rifle"
    out = ROOT / "sdkmod" / "GravityWaves" / "Assets" / "GravityWaveGun"
    for src, dst in (("RifleMagazine_Icon.png", "GravityWaveAmmo_200.png"),):
        w, h, px = read_png(rifle / src)
        write_png(out / dst, w, h, [tint(p) for p in px])
        print(f"tinted {src} -> {out / dst} ({w} x {h})")


if __name__ == "__main__":
    run_main(main)
