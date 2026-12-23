#!/usr/bin/env python3
"""Разбор зонда по циферблату часов: какие слои рисуют круг.

Считает цвет в центре и на кольцах, сравнивает снимки по пикселям.
Уровень: SHOT (разбор снимка буфера панели).
"""
import sys
from PIL import Image

PTS = [
    ("центр", 240, 240),
    ("r=40", 280, 240),
    ("r=100", 340, 240),
    ("r=160", 400, 240),
    ("r=200", 440, 240),
    ("r=235", 475, 240),
    ("угол 135° r=170", 120, 120),
]


def px(im, x, y):
    p = im.getpixel((x, y))
    return p[:3] if isinstance(p, tuple) else (p, p, p)


def diff(a, b):
    wa, ha = a.size
    wb, hb = b.size
    if (wa, ha) != (wb, hb):
        return None
    pa, pb = a.load(), b.load()
    n = 0
    maxd = 0
    for y in range(ha):
        for x in range(wa):
            d = abs(pa[x, y][0] - pb[x, y][0]) + abs(pa[x, y][1] - pb[x, y][1]) + abs(pa[x, y][2] - pb[x, y][2])
            if d > 8:
                n += 1
            if d > maxd:
                maxd = d
    return n, maxd


def main(paths):
    ims = [(p, Image.open(p).convert("RGB")) for p in paths]
    for name, im in ims:
        print(name, im.size)
        for label, x, y in PTS:
            print("   %-16s (%3d,%3d) = %s" % (label, x, y, px(im, x, y)))
    base = ims[0][1]
    for name, im in ims[1:]:
        d = diff(base, im)
        print("diff %s vs %s: %s" % (ims[0][0], name, "размер не совпал" if d is None else "%d px differing, max %d" % d))


if __name__ == "__main__":
    main(sys.argv[1:])
