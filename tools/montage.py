#!/usr/bin/env python3
"""montage.py — контактный лист скриншотов панели, чтобы смотреть их одним изображением.

Использование:
    python tools/montage.py evidence/2026-12-13_M2_mode*.png --out evidence/2026-12-13_M2_montage.png
Метки берутся из имён файлов (без расширения и префикса даты).
"""
import argparse
import glob
import os

from PIL import Image, ImageDraw


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("patterns", nargs="+")
    ap.add_argument("--out", required=True)
    ap.add_argument("--tile", type=int, default=240)
    ap.add_argument("--cols", type=int, default=0)
    args = ap.parse_args()

    files = []
    for p in args.patterns:
        files.extend(glob.glob(p))
    files = sorted(set(files))
    if not files:
        print("ничего не найдено")
        return 1

    cols = args.cols or int(-(-len(files) ** 0.5))          # потолок от корня
    rows = -(-len(files) // cols)
    pad, label_h = 8, 22
    tile = args.tile
    W = cols * (tile + pad) + pad
    H = rows * (tile + label_h + pad) + pad
    sheet = Image.new("RGB", (W, H), (22, 23, 26))
    dr = ImageDraw.Draw(sheet)

    for i, f in enumerate(files):
        r, c = divmod(i, cols)
        x = pad + c * (tile + pad)
        y = pad + r * (tile + label_h + pad)
        img = Image.open(f).convert("RGB")
        img.thumbnail((tile, tile))
        sheet.paste(img, (x, y))
        name = os.path.basename(f)
        dr.rectangle([x, y + tile, x + tile, y + tile + label_h], fill=(0, 0, 0))
        dr.text((x + 3, y + tile + 5), name[:44], fill=(235, 235, 235))

    sheet.save(args.out)
    print(f"контактный лист: {args.out}  ({len(files)} кадров, {W}×{H})")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
