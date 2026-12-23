#!/usr/bin/env python3
"""Смотрит картинки циферблата внутри APK (установленного или стокового) без распаковки apktool.

Показывает список записей dial*, а по имени — размер, альфу и цвет в центре/на радиусах.
Нужно отличить «чёрный круг рисует картинка» от «его красит кадр».
"""
import sys
import zipfile
from io import BytesIO
from PIL import Image

WANT = sys.argv[2] if len(sys.argv) > 2 else ""


def describe(name, data):
    try:
        im = Image.open(BytesIO(data)).convert("RGBA")
    except Exception as ex:            # не PNG (jpg/xml) — просто говорим размер
        print("  %-46s %8d байт, не читается как PNG: %s" % (name, len(data), ex))
        return
    w, h = im.size
    cx, cy = w // 2, h // 2
    pts = [("центр", cx, cy)]
    for r in (int(w * 0.15), int(w * 0.35), int(w * 0.45), int(w * 0.49)):
        if cx + r < w:
            pts.append(("r=%d" % r, cx + r, cy))
    alphas = set()
    px = im.load()
    for y in range(0, h, max(1, h // 40)):
        for x in range(0, w, max(1, w // 40)):
            alphas.add(px[x, y][3])
    out = ", ".join("%s(%d,%d)=%s" % (n, x, y, px[x, y]) for n, x, y in pts)
    print("  %-46s %8d байт, %dx%d, альфа в выборке: %s" % (name, len(data), w, h, sorted(alphas)[:8]))
    print("      " + out)


def main(path):
    z = zipfile.ZipFile(path)
    names = [n for n in z.namelist() if ("dial" in n or "line_" in n) and n.endswith(".png")]
    print("APK: %s — записей dial*/line_*: %d" % (path, len(names)))
    for n in sorted(names):
        if WANT and WANT not in n:
            continue
        describe(n, z.read(n))


if __name__ == "__main__":
    main(sys.argv[1])
