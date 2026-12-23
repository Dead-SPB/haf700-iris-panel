#!/usr/bin/env python3
"""calibration_pattern.py — тест-паттерн для измерения видимого круга глазом (уровень EYE).

Почему глазом: screencap читает фреймбуфер 480×480, а он прямоугольный и полный — край
круглого стекла в нём не виден (доказано M1/M2: в углах кадра лежит контент). Поэтому
геометрию стекла измеряем так: показываем паттерн с подписанными окружностями и спрашиваем
человека, какая окружность совпадает с видимым краем.

Что рисуется (кадр 480×480, центр 240,240):
  - окружности каждые 10 px (r=40..240), подписи каждые 20 px («r=NNN») — жёлтым;
  - центральный крест + точка;
  - ярккие квадраты в четырёх углах (виден ли угол кадра на стекле);
  - метки сторон кадра (N/S/E/W) — проверить, где гаснет середина грани.

Использование:
    python tools/calibration_pattern.py --out tests/media/calibrate.png
"""
import argparse

from PIL import Image, ImageDraw

SIZE = 480
C = SIZE // 2


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", default="tests/media/calibrate.png")
    ap.add_argument("--step", type=int, default=10)
    ap.add_argument("--min-r", type=int, default=40)
    ap.add_argument("--max-r", type=int, default=240)
    ap.add_argument("--inverse", action="store_true",
                    help="белый фон + тёмные окружности: на фото граница светящейся области читаются прямо")
    args = ap.parse_args()

    bg = (255, 255, 255) if args.inverse else (0, 0, 0)
    ring = (0, 0, 0) if args.inverse else (255, 255, 255)
    ring_minor = (110, 110, 110) if not args.inverse else (150, 150, 150)
    label = (200, 120, 0) if args.inverse else (255, 230, 0)
    img = Image.new("RGB", (SIZE, SIZE), bg)
    d = ImageDraw.Draw(img)

    # углы кадра: видно ли их вообще
    s = 34
    for (x, y, tag) in [(0, 0, "UL"), (SIZE - s, 0, "UR"), (0, SIZE - s, "LL"), (SIZE - s, SIZE - s, "LR")]:
        d.rectangle([x, y, x + s, y + s], fill=(255, 60, 60))
        d.text((x + 4, y + 4), tag, fill=(0, 0, 0))

    # середины сторон
    for (x, y, tag) in [(C, 0, "N"), (C, SIZE - 12, "S"), (0, C, "W"), (SIZE - 8, C, "E")]:
        d.text((x, y + 1), tag, fill=(0, 255, 0))
    d.rectangle([C - 3, 0, C + 3, 8], fill=(0, 255, 0))
    d.rectangle([C - 3, SIZE - 8, C + 3, SIZE - 1], fill=(0, 255, 0))
    d.rectangle([0, C - 3, 8, C + 3], fill=(0, 255, 0))
    d.rectangle([SIZE - 8, C - 3, SIZE - 1, C + 3], fill=(0, 255, 0))

    # концентрические окружности
    r = args.min_r
    k = 0
    while r <= args.max_r:
        col = ring if r % 20 else ring_minor
        d.ellipse([C - r, C - r, C + r, C + r], outline=col)
        if r % 20 == 0:
            # подпись рисуем сверху, чередуя стороны, чтобы не сливались
            dx = 6 if k % 2 == 0 else -34
            d.text((C + dx, C - r + 1), f"r={r}", fill=label)
            k += 1
        r += args.step

    # центр
    d.line([(C - 14, C), (C + 14, C)], fill=(0, 200, 255))
    d.line([(C, C - 14), (C, C + 14)], fill=(0, 200, 255))
    d.ellipse([C - 2, C - 2, C + 2, C + 2], fill=(0, 200, 255))
    d.text((C - 8, C + 18), "C", fill=(0, 200, 255))

    img.save(args.out)
    print(f"сохранено: {args.out} ({SIZE}x{SIZE})")
    print("окружности: от r=%d до r=%d шаг %d, подписи каждые 20 px" % (args.min_r, args.max_r, args.step))


if __name__ == "__main__":
    main()
