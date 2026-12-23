#!/usr/bin/env python3
"""Сравнение стоковых и наших полотен `dial_bg_N` (картинки-фона под числами).

Зачем: полотно кольца — это НЕ кольцо, а фон-мойринг под цифрами. Если залить его палитрой по
всему квадрату, на стекле диск становится пёстрым пятном, а числа нечитаемы (фото человека
17.12 23:13, «экран поломал»). Эта проверка показывает, что яркость нашего кадра совпадает со
штатной, а цвета меняются: `яркость средняя` и `доля ярких` должны быть близки к стоковым.

Запуск:
    python tools/canvas_cmp.py                                # собранный artifacts/apk-work/…
    python tools/canvas_cmp.py --apk artifacts/apk/presets/ring-rainbow.apk
"""
import argparse
import zipfile
from io import BytesIO

from PIL import Image

STOCK = 'artifacts/apk/app_pd12.apk'
ENTRY = 'res/mipmap-mdpi-v4/dial_bg_{i}.png'
OUT = 'artifacts/canvas_cmp.png'


def stats(img):
    px = img.convert('RGB').load()
    w, h = img.size
    lum = [(sum(px[x, y]) / 3.0) for y in range(0, h, 3) for x in range(0, w, 3)]
    return sum(lum) / len(lum), sum(1 for v in lum if v > 96) / len(lum) * 100, max(lum)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--apk', default='artifacts/apk-work/app_pd12.iris.apk')
    a = ap.parse_args()

    stock, mine = zipfile.ZipFile(STOCK), zipfile.ZipFile(a.apk)
    tiles = []
    bad = 0
    for i in range(1, 8):
        name = ENTRY.format(i=i)
        if name not in stock.namelist() or name not in mine.namelist():
            print(f'dial_bg_{i}: нет записи в одном из APK')
            continue
        si = Image.open(BytesIO(stock.read(name)))
        mi = Image.open(BytesIO(mine.read(name)))
        sm, sb, sp = stats(si)
        mm, mb, mp = stats(mi)
        # яркость у нашего кадра обязана быть в пределах ±25% штатной
        drift = abs(mm - sm) / max(1.0, sm)
        mark = '' if drift <= 0.25 else '   ← яркость ушла от штатной на {:.0%}'.format(drift)
        if drift > 0.25:
            bad += 1
        print(f'dial_bg_{i}: сток  средняя {sm:5.1f}  ярких {sb:5.1f}%  peak {sp:5.1f}   │   '
              f'наша  средняя {mm:5.1f}  ярких {mb:5.1f}%  peak {mp:5.1f}{mark}')
        t = (si.convert('RGB').resize((200, 200)), mi.convert('RGB').resize((200, 200)))
        tiles.append(t)

    if tiles:
        sheet = Image.new('RGB', (200 * 2 * len(tiles) + 30 * len(tiles), 200), (20, 20, 20))
        for k, (s, m) in enumerate(tiles):
            x = k * 430
            sheet.paste(s, (x, 0))
            sheet.paste(m, (x + 210, 0))
        sheet.save(OUT)
        print(f'полотна рядом (сток | наша): {OUT}')
    print(f'полотен проверено {len(tiles)}, с ушедшей яркостью {bad}')
    return 1 if bad else 0


if __name__ == '__main__':
    raise SystemExit(main())
