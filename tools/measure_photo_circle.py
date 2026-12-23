#!/usr/bin/env python3
"""measure_photo_circle.py — измерение видимого круга панели по ФОТО (уровень EYE+измерение).

Зачем: screencap читает прямоугольный фреймбуфер и край круглого стекла не показывает вообще.
Единственный способ измерить стекло — фотография экрана с тест-паттерном.

Что считаем:
  1. яркое пятно (само стекло) → граница → подгонка окружности: центр, радиус в пикселях фото, RMS;
  2. радиальный профиль яркости → пики = концентрические кольца паттерна; шаг колец известен
     (= `--ring-step` пикселей кадра) → независимый масштаб фото↔кадр;
  3. стекло в пикселях кадра = радиус_фото / масштаб;
  4. проверка углов кадра: есть ли красный в углах ограничивающего квадрата (наши UL/UR/LL/LR).

Использование:
    python tools/measure_photo_circle.py evidence/2026-12-13_EYE_calibrate-photo.jpg \
        --ring-step 10 --json evidence/2026-12-13_EYE_photo-measure.json
"""
import argparse
import json

import numpy as np
from PIL import Image


def load_gray(path, max_side=1400):
    img = Image.open(path).convert("RGB")
    w, h = img.size
    scale = max_side / max(w, h)
    if scale < 1:
        img = img.resize((int(w * scale), int(h * scale)))
    arr = np.asarray(img).astype(np.float32)
    lum = arr.max(axis=2)
    return arr, lum


def largest_bright_mask(lum):
    hi = np.percentile(lum, 99.5)
    thr = max(40.0, hi * 0.35)
    mask = lum > thr
    # самый большой объект — простой проход по строкам (без scipy)
    labels = np.zeros(mask.shape, dtype=np.int32)
    lab = 0
    sizes = {}
    stack = []
    for y in range(mask.shape[0]):
        for x in range(mask.shape[1]):
            if mask[y, x] and labels[y, x] == 0:
                lab += 1
                stack.append((y, x))
                labels[y, x] = lab
                n = 0
                while stack:
                    cy, cx = stack.pop()
                    n += 1
                    for dy, dx in ((1, 0), (-1, 0), (0, 1), (0, -1)):
                        ny, nx = cy + dy, cx + dx
                        if 0 <= ny < mask.shape[0] and 0 <= nx < mask.shape[1] and mask[ny, nx] and labels[ny, nx] == 0:
                            labels[ny, nx] = lab
                            stack.append((ny, nx))
                sizes[lab] = n
    if not sizes:
        return mask
    biggest = max(sizes, key=sizes.get)
    return labels == biggest


def fit_circle(points):
    P = np.asarray(points, float)
    x, y = P[:, 0], P[:, 1]
    A = np.column_stack([x, y, np.ones_like(x)])
    b = x ** 2 + y ** 2
    sol, *_ = np.linalg.lstsq(A, b, rcond=None)
    cx, cy = sol[0] / 2, sol[1] / 2
    r = np.sqrt(sol[2] + cx * cx + cy * cy)
    d = np.sqrt((x - cx) ** 2 + (y - cy) ** 2) - r
    return cx, cy, r, float(np.sqrt((d ** 2).mean()))


def boundary_points(mask, cx, cy, r_max, steps=720):
    import math
    pts = []
    for i in range(steps):
        a = 2 * math.pi * i / steps
        ca, sa = math.cos(a), math.sin(a)
        last = None
        run = 0
        for r in range(5, r_max):
            x = int(round(cx + r * ca))
            y = int(round(cy + r * sa))
            if 0 <= x < mask.shape[1] and 0 <= y < mask.shape[0] and mask[y, x]:
                run += 1
                if run >= 4:
                    last = r
            else:
                run = 0
        if last:
            pts.append((cx + last * ca, cy + last * sa))
    return pts


def radial_peaks(lum, cx, cy, r_max, steps=720):
    prof = np.zeros(r_max)
    cnt = np.zeros(r_max)
    import math
    for i in range(steps):
        a = 2 * math.pi * i / steps
        ca, sa = math.cos(a), math.sin(a)
        for r in range(2, r_max):
            x = int(round(cx + r * ca))
            y = int(round(cy + r * sa))
            if 0 <= x < lum.shape[1] and 0 <= y < lum.shape[0]:
                prof[r] += lum[y, x]
                cnt[r] += 1
    prof = prof / np.maximum(cnt, 1)
    return prof


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("photo")
    ap.add_argument("--ring-step", type=int, default=10, help="шаг колец паттерна в пикселях кадра")
    ap.add_argument("--json", help="куда сохранить результат")
    args = ap.parse_args()

    arr, lum = load_gray(args.photo)
    mask = largest_bright_mask(lum)
    ys, xs = np.nonzero(mask)
    cx, cy = xs.mean(), ys.mean()
    r_guess = int(0.6 * max(xs.max() - xs.min(), ys.max() - ys.min()) / 2)
    pts = boundary_points(mask, cx, cy, min(lum.shape[0], lum.shape[1]) // 2 + 200)
    cx, cy, r_photo, rms = fit_circle(pts)
    print(f"фото: {args.photo}  ({lum.shape[1]}x{lum.shape[0]})")
    print(f"стекло (яркая область): центр=({cx:.1f},{cy:.1f}) радиус={r_photo:.1f} px фото, точек={len(pts)}, RMS={rms:.2f}")

    prof = radial_peaks(lum, cx, cy, int(r_photo * 1.02))
    # сглаживание и поиск пиков
    k = np.ones(5) / 5
    sm = np.convolve(prof, k, mode="same")
    peaks = []
    for r in range(5, len(sm) - 5):
        if sm[r] > 60 and sm[r] >= sm[r - 3] and sm[r] > sm[r + 3]:
            if not peaks or r - peaks[-1] > 4:
                peaks.append(r)
    diffs = np.diff(peaks) if len(peaks) > 2 else np.array([])
    step_photo = float(np.median(diffs)) if len(diffs) else 0.0
    print(f"пиков колец найдено: {len(peaks)}  позиции(первые 8): {peaks[:8]}")
    if step_photo:
        scale = args.ring_step / step_photo          # px кадра на px фото
        print(f"шаг колец: {step_photo:.2f} px фото = {args.ring_step} px кадра → масштаб {scale:.5f}")
        print(f"радиус СТЕКЛА в пикселях кадра: {r_photo * scale:.1f} (центр ≈ ({cx*scale:.1f}, {cy*scale:.1f}) в системе фото)")
    else:
        scale = None

    # углы: красный в углах ограничивающего квадрата круга
    corners = {}
    half = r_photo
    for tag, (px, py) in {
        "UL": (cx - half * 0.72, cy - half * 0.72), "UR": (cx + half * 0.72, cy - half * 0.72),
        "LL": (cx - half * 0.72, cy + half * 0.72), "LR": (cx + half * 0.72, cy + half * 0.72),
    }.items():
        x0, y0 = int(px) - 8, int(py) - 8
        patch = arr[max(0, y0):y0 + 16, max(0, int(px) - 8):int(px) + 8]
        if patch.size:
            red = patch[..., 0].mean() - max(patch[..., 1].mean(), patch[..., 2].mean())
            corners[tag] = round(float(red), 1)
    print("краснота в углах кадра (>|15| = красный квадрат виден):", corners)

    res = {
        "photo": args.photo,
        "photo_size": [int(lum.shape[1]), int(lum.shape[0])],
        "disc_center_photo": [round(float(cx), 1), round(float(cy), 1)],
        "disc_radius_photo": round(float(r_photo), 1),
        "fit_rms_photo": round(rms, 2),
        "ring_peaks_photo": peaks[:40],
        "ring_step_photo": round(step_photo, 3),
        "frame_px_per_photo_px": None if scale is None else round(float(scale), 6),
        "glass_radius_frame_px": None if scale is None else round(float(r_photo * scale), 1),
        "corner_red_delta": corners,
    }
    if args.json:
        with open(args.json, "w", encoding="utf-8") as f:
            json.dump(res, f, ensure_ascii=False, indent=2)
        print("сохранено:", args.json)


if __name__ == "__main__":
    main()
