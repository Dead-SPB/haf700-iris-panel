#!/usr/bin/env python3
"""make-test-assets.py — производные и синтетические тестовые ассеты (tests/media/).

Делает из уже скачанного бесплатного файла:
  square.jpg    — центральный квадрат 1:1 из landscape.jpg
  portrait.jpg  — центральный вертикальный фрагмент 9:16 из landscape.jpg
и генерирует свои:
  corners.png   — важное содержание ПРЯМО в четырёх углах кадра (проверка маски круга)
  grid.png      — сетка 480x480 с подписями радиусов (черновой визуальный тест, не калибровка M5)

Лицензии производных файлов наследуются от источника (см. tests/media/SOURCES.md),
синтетика — наша, public domain.
"""
import argparse
import os

from PIL import Image, ImageDraw

MEDIA = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "tests", "media")


def crop_center(img: Image.Image, ratio: float) -> Image.Image:
    w, h = img.size
    if ratio >= 1:                      # ширина/высота
        nh = min(h, int(w / ratio))
        nw = int(nh * ratio)
    else:
        nw = min(w, int(h * ratio))
        nh = int(nw / ratio)
    x, y = (w - nw) // 2, (h - nh) // 2
    return img.crop((x, y, x + nw, y + nh))


def make_corners(size: int = 1024) -> Image.Image:
    img = Image.new("RGB", (size, size), (18, 18, 22))
    d = ImageDraw.Draw(img)
    s = size // 4
    colors = [(255, 40, 40), (40, 200, 80), (60, 120, 255), (250, 210, 40)]
    boxes = [(0, 0), (size - s, 0), (0, size - s), (size - s, size - s)]
    for (x, y), c in zip(boxes, colors):
        d.rectangle([x, y, x + s, y + s], fill=c)
        d.text((x + 6, y + 6), "corner", fill=(0, 0, 0))
    # крест в центре и диагонали — чтобы видеть смещение/поворот
    d.line([(size // 2, 0), (size // 2, size)], fill=(255, 255, 255), width=3)
    d.line([(0, size // 2), (size, size // 2)], fill=(255, 255, 255), width=3)
    d.ellipse([size // 2 - s, size // 2 - s, size // 2 + s, size // 2 + s], outline=(255, 255, 255), width=4)
    return img


def make_grid(size: int = 480) -> Image.Image:
    img = Image.new("RGB", (size, size), (0, 0, 0))
    d = ImageDraw.Draw(img)
    for x in range(0, size + 1, 30):
        d.line([(x, 0), (x, size)], fill=(70, 70, 70))
    for y in range(0, size + 1, 30):
        d.line([(0, y), (size, y)], fill=(70, 70, 70))
    c = size // 2
    for r in (60, 120, 180, 220, 234, 240):
        d.ellipse([c - r, c - r, c + r, c + r], outline=(0, 220, 255))
        d.text((c + 4, c - r + 2), f"r={r}", fill=(0, 220, 255))
    d.line([(c - 10, c), (c + 10, c)], fill=(255, 255, 0))
    d.line([(c, c - 10), (c, c + 10)], fill=(255, 255, 0))
    return img


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--from", dest="src", default=os.path.join(MEDIA, "landscape.jpg"))
    args = ap.parse_args()

    made = []
    if os.path.exists(args.src):
        src = Image.open(args.src).convert("RGB")
        sq = crop_center(src, 1.0)
        sq.save(os.path.join(MEDIA, "square.jpg"), quality=92)
        made.append(f"square.jpg  {sq.size[0]}x{sq.size[1]}  (из {os.path.basename(args.src)})")
        po = crop_center(src, 9 / 16)
        po.save(os.path.join(MEDIA, "portrait.jpg"), quality=92)
        made.append(f"portrait.jpg  {po.size[0]}x{po.size[1]}  (из {os.path.basename(args.src)})")
    else:
        print(f"источник не найден: {args.src} — сначала tools/fetch-test-media.ps1")

    make_corners().save(os.path.join(MEDIA, "corners.png"))
    made.append("corners.png  1024x1024  (синтетика: важное в углах)")
    make_grid().save(os.path.join(MEDIA, "grid.png"))
    made.append("grid.png  480x480  (синтетика: концентрические окружности r=60..240)")

    print("создано:")
    for m in made:
        print("  +", m)


if __name__ == "__main__":
    main()
