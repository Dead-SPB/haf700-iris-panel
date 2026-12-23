#!/usr/bin/env python3
"""tools/theme_keys.py — что именно нужно вынести в палитру перед тем, как делать светлую тему.

Показывает: ключи цветов/кистей в Theme.xaml, все hex-литералы вне палитры и сколько раз стили
ссылаются на кисти через StaticResource (для живой смены темы нужно DynamicResource).
Запуск: python tools/theme_keys.py [путь к Theme.xaml]
"""
import re
import sys
import collections

path = sys.argv[1] if len(sys.argv) > 1 else r"src/IrisPanel/Theme.xaml"
t = open(path, encoding="utf-8-sig").read()

keys = re.findall(r'x:Key="([A-Za-z0-9]+)"\s*(?:\s*\(.*?\))?\s*>', t)
colors = re.findall(r'<Color x:Key="([^"]+)"\s+Color="([^"]+)"', t)
brushes = re.findall(r'<SolidColorBrush x:Key="([^"]+)"\s+Color="([^"]+)"', t)
print("Color-ключи:", ", ".join(f"{k}={v}" for k, v in colors))
print("Brush-ключи:", ", ".join(f"{k}->{v}" for k, v in brushes))

hexes = collections.Counter(re.findall(r'#[0-9A-Fa-f]{6,8}', t))
in_palette = {v for _, v in colors} | {v for _, v in brushes}
print("\nhex-литералы вне палитры (нужно вынести ключами):")
for h, n in hexes.most_common():
    if h.upper() not in {x.upper() for x in in_palette}:
        print(f"  {h}  ×{n}")

static = collections.Counter(re.findall(r"\{StaticResource ([A-Za-z0-9]*Brush[2]?)\}", t))
print("\nStaticResource-ссылки на кисти (для смены темы на DynamicResource):")
for name, n in static.most_common():
    print(f"  {name} ×{n}")
print("\nвсего StaticResource на кисти:", sum(static.values()))
