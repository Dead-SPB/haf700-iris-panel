#!/usr/bin/env python3
"""tools/frames.py — машинный поиск наезжающих друг на друга рамок в снимке окна.

Рамки (`GroupBox` в Theme.xaml, карточки метрик, границы таблиц) рисуются цветом BorderBrush2
(#44474B). Если две параллельные рамки идут почти в одном месте, глаз читает это как «рамки
налезают друг на друга»: замечания человека 18.12 18:41 (журнал: три концентрических рамки) и
18.12 21:07 («Живые показатели»: рамка секции и рамка карточки в 13 px).

Как это отличается от заливки: фон карточки (#14FFFFFF поверх поля) по цвету близок к рамке, поэтому
полоса из такого цвета тянется на десятки строк. Настоящая линия тонкая — 1..3 строки (столбца).
Скрипт сначала собирает ПОЛОСЫ цвета рамки, потом из тонких полос делает линии и ищет пары с
зазором 1..9 px и общим участком > 40 px.

Запуск: python tools/frames.py <снимок.png> [x0 y0 x1 y1]
"""
import sys
from PIL import Image

path = sys.argv[1]
im = Image.open(path).convert('RGB')
W, H = im.size
box = tuple(map(int, sys.argv[2:6])) if len(sys.argv) >= 6 else (0, 0, W, H)
x0, y0, x1, y1 = box
x1, y1 = min(x1, W), min(y1, H)
px = im.load()

BORDER = (0x44, 0x47, 0x4B)
TOL = 6          # жёстко: фон карточки (#14FFFFFF поверх поля) иначе считается рамкой
MAX_THICK = 3    # тоньше — линия, толще — заливка


def is_border(c):
    return all(abs(c[i] - BORDER[i]) <= TOL for i in range(3))


def best_run(line, along, sideways):
    """Самый длинный непрерывный прогон цвета рамки. sideways=True: line — это y, along — x."""
    best = best_start = run = run_start = 0
    prev = None
    for t in range(*along):
        x, y = (t, line) if sideways else (line, t)
        if is_border(px[x, y]):
            run = run + 1 if prev == t - 1 else 1
            run_start = t if run == 1 else run_start
            if run > best:
                best, best_start = run, run_start
        prev = t
    return best, best_start


def lines_from(orientation, lo, hi, span):
    """Тонкие полосы цвета рамки → линии (позиция, начало прогона, длина)."""
    out = []
    side = range(*span)
    t = lo
    while t < hi:
        ln, st = best_run(t, span, orientation == "h")
        if ln < (span[1] - span[0]) * 0.3:
            t += 1
            continue
        # толщина: сколько соседних полос подряд дают прогон там же
        thick = 1
        u = t + 1
        while u < hi:
            l2, s2 = best_run(u, span, orientation == "h")
            if l2 >= ln * 0.7 and abs(s2 - st) <= 2:
                thick += 1
                u += 1
            else:
                break
        if thick <= MAX_THICK:
            out.append((t, st, ln))
        t = max(u, t + 1)
    return out


rows = lines_from("h", y0, y1, (x0, x1))
cols = lines_from("v", x0, x1, (y0, y1))
print(f"снимок {W}x{H}, область {box}")
print(f"линий-рамок: горизонтальных {len(rows)}, вертикальных {len(cols)}")


def tight(lines, axis, limit=10):
    """Пара «впритык» — это ВЛОЖЕННЫЕ рамки: длинная линия (рамка секции) накрывает короткую
    (рамка карточки/списка) с зазором 1..limit px. Две линии одинаковой длины рядом — это соседние
    карточки в ряду (штатный зазор 8 px), их не считаем."""
    hits = []
    for a in range(len(lines) - 1):
        p1, s1, l1 = lines[a]
        p2, s2, l2 = lines[a + 1]
        gap = p2 - p1
        if not 1 <= gap <= limit:
            continue
        overlap = min(s1 + l1, s2 + l2) - max(s1, s2)
        nested = abs(l1 - l2) > 40 and overlap > 40 and min(l1, l2) > 40
        if nested:
            hits.append((axis, p1, p2, gap, overlap))
    return hits


hits = tight(rows, "горизонтальные", limit=16) + tight(cols, "вертикальные", limit=16)
print("\nрамки впритык (вложенные, зазор 1..16 px):")
for axis, a, b, gap, ov in hits:
    print(f"  {axis} линии {a} и {b}: зазор {gap} px, общий участок {ov} px")
print("ИТОГ налезаний:", len(hits))
