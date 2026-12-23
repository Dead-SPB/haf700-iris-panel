#!/usr/bin/env python3
"""tools/theme_check.py — палитры тёмной и светлой темы обязаны совпадать по ключам.

Зачем: тема разбита на стили (`Theme.xaml`) и две палитры (`Palette.Dark.xaml`,
`Palette.Light.xaml`). Если в одной палитре ключа нет, светлая тема молча получает
пустой ресурс — элемент рисуется без фона/текста, и это видно только на снимке окна.
Также следим, что стили ссылаются на кисти через DynamicResource: StaticResource
связывается один раз при разборе словаря, и живая смена темы не работала бы.

Запуск:  python tools/theme_check.py          — проверка (код 0 чисто, 1 есть проблемы)
Ключи:   --strict                             — пока что всегда strict; оставлен на будущее
"""
import re
import sys

# на Windows консоль по умолчанию cp866/cp1251 и падает на кириллице в выводе (23.12:
# UnicodeEncodeError в CI) — переключаем вывод в UTF-8. ВАЖНО: это должно стоять ДО всего
# вывода, иначе не помогает
for _s in (sys.stdout, sys.stderr):
    if hasattr(_s, 'reconfigure'):
        _s.reconfigure(encoding='utf-8', errors='replace')

APP = r"src/IrisPanel"
FILES = {
    "dark": f"{APP}/Palette.Dark.xaml",
    "light": f"{APP}/Palette.Light.xaml",
    "styles": f"{APP}/Theme.xaml",
    "app": f"{APP}/App.xaml",
}


def markup_files():
    """Вся разметка окон: в ней кисти обязаны быть только через DynamicResource."""
    import glob
    return [f for f in sorted(glob.glob(f"{APP}/*.xaml"))
            if "Palette." not in f and f != FILES["styles"] and f != FILES["app"]]


def read(p):
    return open(p, encoding="utf-8-sig").read()


def keys(t, kind):
    return set(re.findall(r'<%s x:Key="([^"]+)"' % kind, t))


def main():
    problems = []
    d, l, st, appx = (read(FILES[k]) for k in ("dark", "light", "styles", "app"))

    for kind in ("Color", "SolidColorBrush"):
        kd, kl = keys(d, kind), keys(l, kind)
        for miss in sorted(kd - kl):
            problems.append(f"{FILES['light']}: нет {kind} {{x:Key={miss}}} (есть в тёмной)")
        for miss in sorted(kl - kd):
            problems.append(f"{FILES['dark']}: нет {kind} {{x:Key={miss}}} (есть в светлой)")
        print(f"{kind}: тёмная {len(kd)}, светлая {len(kl)}")

    used = set(re.findall(r"\{(?:Static|Dynamic)Resource ([A-Za-z0-9]*Brush[2]?)\}", st))
    have = keys(d, "SolidColorBrush")
    for miss in sorted(used - have):
        problems.append(f"{FILES['styles']}: ссылка на несуществующую кисть {miss}")

    # 1) StaticResource на кисть где угодно в стилях и разметке окон: связывается один раз при
    #    разборе, и после подмены палитры элемент не перекрасится. Именно так 18.12 16:47 клик по
    #    «светлая» подсветил кнопку, но оставил окно тёмным: в 7 файлах окон было 39 таких мест.
    for path in [FILES["styles"]] + markup_files():
        statics = re.findall(r"\{StaticResource ([A-Za-z0-9]*Brush[2]?)\}", read(path))
        if statics:
            problems.append(f"{path}: {len(statics)}× StaticResource на кисть — живая смена темы "
                            "не работает (нужен DynamicResource): " + ", ".join(sorted(set(statics))))

    # 2) цвета, вписанные прямо в шаблоны/разметку, не участвуют в палитре вовсе
    literals = [h for h in re.findall(r'(?:Value|Background|Foreground|Fill|BorderBrush)="#[0-9A-Fa-f]{6,8}"', st)]
    allowed = {"#01000000"}                       # трюк с хиттестингом дорожки ползунка, он для обеих тем
    bad = [x for x in literals if x.split('"')[1] not in allowed]
    if bad:
        problems.append(f"{FILES['styles']}: цвет литералом в стиле ({len(bad)} мест) — "
                        "вынести ключом в обе палитры: " + ", ".join(sorted(set(bad))[:6]))

    # 3) кисти, на которые ссылается разметка, должны существовать в палитре
    have = keys(d, "SolidColorBrush")
    for path in markup_files():
        used = set(re.findall(r"\{DynamicResource ([A-Za-z0-9]*Brush[2]?)\}", read(path)))
        for miss in sorted(used - have):
            problems.append(f"{path}: ссылка на несуществующую кисть {miss}")

    m = re.search(r"<ResourceDictionary Source=\"(Palette\.[A-Za-z]+)\.xaml\"", appx)
    if not m:
        problems.append(f"{FILES['app']}: словарь палитры не подключён — ThemeManager не сможет его подменить")
    elif "Dark" not in m.group(1):
        problems.append(f"{FILES['app']}: первым должен идти Palette.Dark.xaml (индекс 0 меняет ThemeManager)")

    print("проверено:", ", ".join(FILES[k].split("/")[-1] for k in FILES))
    for p in problems:
        print("  ПРОБЛЕМА:", p)
    print("проблем", len(problems))
    return 1 if problems else 0


if __name__ == "__main__":
    raise SystemExit(main())

