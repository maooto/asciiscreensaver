"""Sample frames of the original scene widened to 16:9 (one anemone, more columns, same camera).

Usage: python wide_preview.py <upstream_dir> <out_prefix> <t> [<t> ...]
"""
import sys

sys.path.insert(0, sys.argv[1])

from PIL import Image        # noqa: E402
import clownfish as cf       # noqa: E402

ROWS = cf.ROWS_FULL
# Keep the cell size and the 106 rows; add columns until the frame is 16:9.
cf.COLS = int(round(ROWS * cf.CH * 16 / 9 / cf.CW))
cf.W = cf.COLS * cf.CW

for t in map(float, sys.argv[3:]):
    chars, ink = cf.grid(t, ROWS)
    img = Image.fromarray(cf.paint(chars, ink))
    img.resize((1920, round(1920 * img.height / img.width)), Image.LANCZOS).save(f"{sys.argv[2]}_{t:g}.png")
    print(f"t={t}: {cf.COLS} cols x {ROWS} rows, {img.width}x{img.height} px")
