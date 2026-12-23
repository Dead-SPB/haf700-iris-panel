#!/usr/bin/env python3
"""Карта картинок APK: что там непрозрачного и какого цвета (по сетке 24x24).

Нужно понять, какой слой рисует чёрный круг на экране часов: `dial`, `dial_min_*`,
`dial_hr_*` или `line_*`. Уровень: SHOT-разбор по файлам APK.
"""
import sys
import zipfile
from collections import Counter
from io import BytesIO
from PIL import Image

NAMES = sys.argv[2:] or ["dial", "dial_min_1", "dial_hr_4", "line_01", "dial_bg_3", "logo"]
GRID = 24


def cell(px, x0, y0, x1, y1):
    op = 0
    cols = Counter()
    for y in range(y0, y1, 2):
        for x in range(x0, x1, 2):
            r, g, b, a = px[x, y]
            if a > 40:
                op += 1
                cols[(r // 32 * 32, g // 32 * 32, b // 32 * 32)] += 1
    if op == 0:
        return "."
    c, n = cols.most_common(1)[0]
    return "#" if n / max(1, op) > 0.6 else "+"


def main(apk):
    z = zipfile.ZipFile(apk)
    for name in NAMES:
        path = next((n for n in z.namelist() if n.endswith("/" + name + ".png")), None)
        if path is None:
            print("нет записи", name)
            continue
        im = Image.open(BytesIO(z.read(path))).convert("RGBA")
        w, h = im.size
        px = im.load()
        print("== %s  %s  %dx%d" % (name, path, w, h))
        alphas = Counter(px[x, y][3] for y in range(0, h, 7) for x in range(0, w, 7))
        print("   альфа (выборка):", alphas.most_common(4))
        cols = Counter(px[x, y][:3] for y in range(0, h, 7) for x in range(0, w, 7) if px[x, y][3] > 200)
        print("   частые цвета непрозрачных:", cols.most_common(5))
        step_x, step_y = w // GRID, h // GRID
        for gy in range(GRID):
            row = "".join(cell(px, gx * step_x, gy * step_y, (gx + 1) * step_x, (gy + 1) * step_y)
                          for gx in range(GRID))
            print("   " + row)


if __name__ == "__main__":
    main(sys.argv[1])
