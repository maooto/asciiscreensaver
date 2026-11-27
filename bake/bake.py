"""Bake the ASCII Lab clownfish scene into a compact frame file for the screensaver.

Usage:
  python bake.py <upstream_dir> center <out.bin.gz>        the original scene (fish, camera that follows it)
  python bake.py <upstream_dir> still  <out.bin.gz>        the same reef with no fish and a fixed camera
  python bake.py <upstream_dir> preview <t> <out_prefix>   PNG of both views at time t, for tuning

The simulation code in <upstream_dir>/clownfish.py is used unmodified; the "still" view
reuses its anemone physics, reef and lighting, with the fish moved far out of the water.

File format (gzip-compressed, little endian):
  b"CFSH", u32 version=1, u32 rows, u32 cols, u32 frames, f32 fps
  then per frame: rows*cols u8 glyph ids (ASCII code - 32), rows*cols*3 u8 RGB ink
"""
import gzip
import struct
import sys
import time

UPSTREAM = sys.argv[1]
sys.path.insert(0, UPSTREAM)

import numpy as np          # noqa: E402
import clownfish as cf      # noqa: E402

ROWS = cf.ROWS_FULL         # the full-height frame, without the code panel
WIDE_COLS = 274             # columns for the 16:9 "wide" bake

# Fixed camera for the fish-less side panels: centred on the anemone, a little zoomed out.
STILL_CAM = dict(x=0.05, y=-0.05, z=0.30, zoom=0.82)


def make_still():
    """Take the fish out of the water and return a grid() that draws only the reef."""
    far = np.array([60.0, 60.0, 60.0])
    cf.fish_pose = lambda t: (far, 0.0, 0.0)     # the anemone and plankton never feel a fish
    cf.FX["prey"] = False
    look = dict(cf.LAYOUT)

    def grid_still(t, rows):
        scale, mid_y = look["scale"][1], look["mid"][1]
        chars = np.zeros((rows, cf.COLS), int)
        ink = np.zeros((rows, cf.COLS, 3))
        owner = np.zeros((rows, cf.COLS), int)
        cam_x, cam_y, cam_z = STILL_CAM["x"], STILL_CAM["y"], STILL_CAM["z"]
        scale = scale * STILL_CAM["zoom"]
        swing, tilt = cf.ORBIT * (cam_x - cf.PIVOT[0]), -cf.TILT * (cam_y - 0.15)
        aim = np.array([cam_x, cam_y, cam_z])

        def view(v):
            if swing == 0.0 and tilt == 0.0:
                return v
            return cf.rot_x(cf.rot_y(v - cf.PIVOT, swing), tilt) + cf.PIVOT

        centre = view(aim[None])[0]
        near = view(np.array([[cam_x, cam_y, cam_z]]))[0, 2]
        scale = scale * ((cf.CAM_D + near) / cf.CAM_D) ** 0.85

        def project(v):
            shrink = scale * cf.CAM_D / (cf.CAM_D + v[:, 2])
            return cf.W / 2 + shrink * (v[:, 0] - centre[0]), mid_y - shrink * (v[:, 1] - centre[1]), shrink

        cf.water(t, chars, ink, rows, slide=(cam_x * scale / cf.CW, cam_y * scale / cf.CH))
        cf.sand(chars, ink, rows, lambda v: project(view(v)), cam_x, t)
        for x, y, z, size, tone, seed in cf.CORALS:
            bx, by, shrink = project(view(np.array([[x, y, z]])))
            if -300 < bx[0] < cf.W + 300:
                cf.coral(chars, ink, owner, rows, bx[0], by[0], size * shrink[0], tone * np.clip(0.75 - 0.12 * z, 0.3, 0.7), seed, t, bend=1.0)
        p, q, col, lum, kind, ray = cf.ROCK_POINTS
        p = view(p)
        sx, sy, _ = project(p)
        g = cf.ROCK_G[np.clip((lum * len(cf.ROCK_G)).astype(int), 0, len(cf.ROCK_G) - 1)]
        c, r = np.floor(sx / cf.CW).astype(int), np.floor(sy / cf.CH).astype(int)
        ok = (c >= 0) & (c < cf.COLS) & (r >= 0) & (r < rows)
        order = np.argsort(-p[ok, 2], kind="stable")
        c, r, g, col, depth = c[ok][order], r[ok][order], g[ok][order], col[ok][order], p[ok, 2][order]
        zbuf = np.full((rows, cf.COLS), 99.0)
        chars[r, c], ink[r, c], zbuf[r, c] = g, col, depth
        if "reef" not in look:
            look["reef"] = cf.Anemone(look["weed"])
        arms = look["reef"].at(t)
        cf.draw_arms(chars, ink, zbuf, (view(arms[0]),) + arms[1:], project)
        if cf.FX["plankton"]:
            cf.draw_motes(chars, ink, zbuf, look["reef"], t, lambda v: project(view(v)))
        if cf.FX["shafts"]:
            cf.shafts(chars, ink, t, scale, cam_x + 1.6 * swing, mid_y)
        return chars, ink

    return grid_still


def bake(grid, out):
    frames = int(round(cf.LOOP * cf.FPS))
    start = time.time()
    with gzip.open(out, "wb", compresslevel=9) as f:
        f.write(b"CFSH" + struct.pack("<IIIIf", 1, ROWS, cf.COLS, frames, float(cf.FPS)))
        for i in range(frames):
            # Play the second time round, so the anemone has settled into the loop and the seam is clean.
            chars, ink = grid(cf.LOOP + i / cf.FPS, ROWS)
            chars = np.clip(chars, 0, 94).astype(np.uint8)
            rgb = (np.clip(ink, 0, 1) * 255 + 0.5).astype(np.uint8)
            rgb[chars == 0] = 0
            f.write(chars.tobytes())
            f.write(rgb.tobytes())
            if i % 30 == 0:
                print(f"  frame {i}/{frames}  {time.time() - start:.0f}s", flush=True)
    print(f"done: {frames} frames, loop {cf.LOOP:.3f}s, {time.time() - start:.0f}s", flush=True)


def preview(t, prefix):
    from PIL import Image
    chars, ink = cf.grid(t, ROWS)
    Image.fromarray(cf.paint(chars, ink)).save(prefix + "_center.png")
    still = make_still()
    chars, ink = still(t, ROWS)
    Image.fromarray(cf.paint(chars, ink)).save(prefix + "_still.png")


if __name__ == "__main__":
    mode = sys.argv[2]
    if mode == "center":
        bake(lambda t, rows: cf.grid(t, rows), sys.argv[3])
    elif mode == "wide":
        # The original scene with more columns: same cells, camera and zoom, a wider view.
        # 274 columns of 7 px cells fill 1920 px when the 106 rows fill 1080 px.
        cf.COLS = WIDE_COLS
        cf.W = cf.COLS * cf.CW
        bake(lambda t, rows: cf.grid(t, rows), sys.argv[3])
    elif mode == "still":
        bake(make_still(), sys.argv[3])
    elif mode == "preview":
        preview(float(sys.argv[3]), sys.argv[4])
    else:
        raise SystemExit("mode must be center, still or preview")
