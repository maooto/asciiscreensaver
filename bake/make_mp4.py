"""Turn a baked frame file into a looping 1920x1080 MP4 wallpaper (e.g. for Lively Wallpaper).

Usage: python make_mp4.py <upstream_dir> <frames.bin.gz> <out.mp4> <ffmpeg.exe> [--seconds N]

Each baked frame is drawn with the original renderer's paint() (Consolas letters + glow) at the
original 12x18 px cell size, then scaled to 1080 px high and centred on a 1920x1080 black frame.
"""
import gzip
import struct
import subprocess
import sys
import time

sys.path.insert(0, sys.argv[1])

import numpy as np          # noqa: E402
import clownfish as cf      # noqa: E402

src, out, ffmpeg = sys.argv[2], sys.argv[3], sys.argv[4]
limit = float(sys.argv[sys.argv.index("--seconds") + 1]) if "--seconds" in sys.argv else None

with gzip.open(src, "rb") as f:
    magic = f.read(4)
    version, rows, cols, frames, fps = struct.unpack("<IIIIf", f.read(20))
    if magic != b"CFSH" or version != 1:
        raise SystemExit("not a baked frame file")
    data = f.read()

cells = rows * cols
cf.COLS, cf.W = cols, cols * cf.CW
w, h = cols * cf.CW, rows * cf.CH
count = frames if limit is None else min(frames, int(limit * fps))

cmd = [ffmpeg, "-v", "error", "-y",
       "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", f"{w}x{h}", "-r", f"{fps:g}", "-i", "-",
       "-vf", "scale=-2:1080:flags=lanczos,pad=1920:1080:(ow-iw)/2:0:black,setsar=1",
       # H.264 High@4.1, yuv420p: hardware-decoded by practically every GPU.
       "-c:v", "libx264", "-preset", "slow", "-crf", "18", "-tune", "animation",
       "-profile:v", "high", "-level", "4.1", "-pix_fmt", "yuv420p",
       "-g", str(int(fps * 2)), "-movflags", "+faststart", "-an", out]
ff = subprocess.Popen(cmd, stdin=subprocess.PIPE)
start = time.time()
for i in range(count):
    base = i * cells * 4
    chars = np.frombuffer(data, np.uint8, cells, base).reshape(rows, cols).astype(int)
    ink = np.frombuffer(data, np.uint8, cells * 3, base + cells).reshape(rows, cols, 3).astype(np.float32) / 255
    ff.stdin.write(cf.paint(chars, ink).tobytes())
    if i % 60 == 0:
        print(f"  frame {i}/{count}  {time.time() - start:.0f}s", flush=True)
ff.stdin.close()
if ff.wait():
    raise SystemExit(f"ffmpeg failed with exit code {ff.returncode}")
print(f"done: {count} frames at {fps:g} fps -> {out} in {time.time() - start:.0f}s", flush=True)
