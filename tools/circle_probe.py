#!/usr/bin/env python3
"""circle_probe.py — предварительный замер геометрии «тёмного диска» по screencap панели.

Зачем на M1: у нас ещё нет тест-паттерна калибровки (это M5), но уже есть первый снимок
буфера 480x480. Скрипт измеряет границу тёмного круга, который рисует само приложение
(поверх радужного фона-углов), и даёт стартовую гипотезу центр/радиус для calibration.json.

ВАЖНО: это измерение РИСУНКА в кадре, а не физического стекла. Стекло калибруется
тест-паттерном (M5). Уровень: SHOT (кадр) → вывод о геометрии = ГИПОТЕЗА.

Использование:
    python tools/circle_probe.py evidence/2026-12-13_M1_screencap-initial.png \
        --json evidence/2026-12-13_M1_circle-probe.json
"""
import argparse
import json
import math
import sys

import numpy as np
from PIL import Image


def load_rgb(path):
    img = Image.open(path).convert("RGB")
    return np.asarray(img).astype(np.int16), img.size


def is_dark(px):
    """Почти чёрный пиксель фона диска."""
    mx = px.max(axis=-1)
    mn = px.min(axis=-1)
    return (mx < 48) & ((mx - mn) < 24)


def boundary_radius(arr, cx, cy, angle_deg, r_max, r_min=20):
    """Идём с периферии к центру: первый устойчивый тёмный пиксель = край диска."""
    a = math.radians(angle_deg)
    hits = []
    run = 0
    for r in range(r_max, r_min, -1):
        x = int(round(cx + r * math.cos(a)))
        y = int(round(cy + r * math.sin(a)))
        if not (0 <= x < arr.shape[1] and 0 <= y < arr.shape[0]):
            run = 0
            continue
        if is_dark(arr[y, x]):
            run += 1
            if run >= 4:
                return r - 3
        else:
            run = 0
    return None


def fit_circle(points):
    """Алгебраическая подгонка окружности (Kasa). Возвращает (cx, cy, r, rms)."""
    P = np.asarray(points, dtype=float)
    x, y = P[:, 0], P[:, 1]
    A = np.column_stack([x, y, np.ones_like(x)])
    b = x ** 2 + y ** 2
    sol, *_ = np.linalg.lstsq(A, b, rcond=None)
    cx, cy = sol[0] / 2.0, sol[1] / 2.0
    r = math.sqrt(sol[2] + cx * cx + cy * cy)
    d = np.sqrt((x - cx) ** 2 + (y - cy) ** 2) - r
    return cx, cy, r, float(np.sqrt((d ** 2).mean()))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("png")
    ap.add_argument("--json", help="куда положить результат")
    ap.add_argument("--steps", type=int, default=360)
    args = ap.parse_args()

    arr, (w, h) = load_rgb(args.png)
    print(f"файл: {args.png}  кадр: {w}x{h}")
    if (w, h) != (480, 480):
        print("ВНИМАНИЕ: кадр не 480x480 — геометрия панели ожидалась другой")

    cx, cy = w / 2.0 - 0.5, h / 2.0 - 0.5
    r_max = int(min(w, h) / 2)

    # 1 прогон от предполагаемого центра, 2 — уточнение центра итерацией
    for it in range(3):
        pts = []
        for i in range(args.steps):
            ang = 360.0 * i / args.steps
            r = boundary_radius(arr, cx, cy, ang, r_max)
            if r is None:
                continue
            a = math.radians(ang)
            pts.append((cx + r * math.cos(a), cy + r * math.sin(a)))
        if len(pts) < 30:
            print("Недостаточно точек границы — кадр не похож на ожидаемый")
            sys.exit(2)
        ncx, ncy, nr, rms = fit_circle(pts)
        cx, cy = ncx, ncy
        print(f"итерация {it}: центр=({cx:.1f}, {cy:.1f}) радиус={nr:.1f} RMS={rms:.2f} точек={len(pts)}")

    # профиль по 16 направлениям — чтобы увидеть не-круглые сегменты
    print("\nпрофиль по направлениям (угол, радиус границы):")
    prof = []
    for i in range(16):
        ang = 22.5 * i
        r = boundary_radius(arr, cx, cy, ang, r_max)
        prof.append((ang, r))
        print(f"  {ang:6.1f}°  {r}")

    resid = [r for _, r in prof]
    print(f"\nразброс радиуса по направлениям: min={min(resid)} max={max(resid)} "
          f"delta={max(resid) - min(resid)}")

    result = {
        "source_png": args.png,
        "frame": [w, h],
        "center_x": round(cx, 2),
        "center_y": round(cy, 2),
        "radius_px": round(float(nr), 2),
        "fit_rms_px": round(rms, 2),
        "radius_profile_16": [{"angle_deg": a, "radius_px": r} for a, r in prof],
        "comment": ("Измерен тёмный диск, который рисует com.magic.box поверх радужного фона. "
                    "Это НЕ измерение стеклянной окружности: калибровка паттерном — этап M5."),
    }
    print("\nИТОГ:", json.dumps({k: v for k, v in result.items() if k != "radius_profile_16"},
                                ensure_ascii=False))
    if args.json:
        with open(args.json, "w", encoding="utf-8") as f:
            json.dump(result, f, ensure_ascii=False, indent=2)
        print("сохранено:", args.json)


if __name__ == "__main__":
    main()
