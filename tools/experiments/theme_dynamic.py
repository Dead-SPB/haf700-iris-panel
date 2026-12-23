#!/usr/bin/env python3
"""tools/theme_dynamic.py — все ссылки на кисти в разметке окон становятся DynamicResource.

Почему: `{StaticResource BgBrush}` связывается ОДИН раз при разборе XAML окна. Тема переключается
подменой словаря палитры (ThemeManager), и после клика «светлая» перекрашивались только те элементы,
чьи стили уже использовали DynamicResource, а фон самих окон оставался тёмным — именно это показал
человек 18.12 16:47 (скриншот: кнопка «светлая» подсвечена, окно тёмное). В палитрах (Palette.*.xaml)
StaticResource остаётся: там ключи ссылаются друг на друга внутри одного словаря.

Запуск: python tools/theme_dynamic.py            — правит src/IrisPanel/*.xaml, кроме Palette.*
"""
import glob
import re

BRUSH = re.compile(r"\{StaticResource ([A-Za-z0-9]*Brush[2]?)\}")

total = 0
for path in sorted(glob.glob("src/IrisPanel/*.xaml")):
    if "Palette." in path:
        continue
    t = open(path, encoding="utf-8-sig").read()
    new, n = BRUSH.subn(lambda m: "{DynamicResource %s}" % m.group(1), t)
    if n:
        open(path, "w", encoding="utf-8").write(new)
        print(f"{path}: {n}")
        total += n
print("всего заменено:", total)
