"""The warp portal's picture: a picture of a ring nebula cut to a square round the nebula, its oval ring drawn round into a
circle, and a round alpha mask (solid inside, fading out at its rim). Writes tools/warp/WarpDisc_Color.png and
WarpDisc_Alpha.png, which make_warp_fx.py puts in the portal's effect (WarpDisc).

Usage:  blender --background --factory-startup --python tools/warp/make_portal_texture.py -- <234.jpg>
"""
import math
import os
import sys

import bpy
import numpy as np

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
if not argv:
    raise SystemExit("give the picture: -- <234.jpg>")
SRC = os.path.abspath(argv[0])
OUT = os.path.dirname(os.path.abspath(__file__))
N = 1024
CROP = (0.144, 0.856, 0.0, 1.0)   # (x from, x to, y from, y to) of the picture: round the nebula; its oval ring made round
SOLID, EDGE = 0.80, 0.99          # the mask: solid out to SOLID of the radius, faded to nothing at EDGE
GAIN = 1.25                       # (a little brighter: it is drawn blended, not added)

img = bpy.data.images.load(SRC)
w, h = img.size
px = np.array(img.pixels[:], dtype=np.float32).reshape(h, w, img.channels)[:, :, :3]   # (rows bottom-up)

# sample the crop at N x N (bilinear)
ys = (CROP[2] + (np.arange(N) + 0.5) / N * (CROP[3] - CROP[2])) * h - 0.5
xs = (CROP[0] + (np.arange(N) + 0.5) / N * (CROP[1] - CROP[0])) * w - 0.5
y0 = np.clip(np.floor(ys).astype(int), 0, h - 2); x0 = np.clip(np.floor(xs).astype(int), 0, w - 2)
fy = np.clip(ys - y0, 0, 1)[:, None, None]; fx = np.clip(xs - x0, 0, 1)[None, :, None]
a = px[y0][:, x0]; b = px[y0][:, x0 + 1]; c = px[y0 + 1][:, x0]; d = px[y0 + 1][:, x0 + 1]
col = (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy
col = np.clip(col * GAIN, 0, 1)

# the round mask
u = (np.arange(N) + 0.5) / N * 2 - 1
r = np.sqrt(u[None, :] ** 2 + u[:, None] ** 2)
t = np.clip((r - SOLID) / (EDGE - SOLID), 0, 1)
alpha = 1 - t * t * (3 - 2 * t)


def save(name, rgb):
    out = bpy.data.images.new(name, N, N, alpha=True)
    rgba = np.concatenate([rgb, np.ones((N, N, 1), np.float32)], axis=2)
    out.pixels[:] = rgba.ravel()
    out.filepath_raw = os.path.join(OUT, name)
    out.file_format = "PNG"
    out.save()
    print("wrote", out.filepath_raw)


save("WarpDisc_Color.png", col.astype(np.float32))
save("WarpDisc_Alpha.png", np.repeat(alpha[:, :, None], 3, axis=2).astype(np.float32))
