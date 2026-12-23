#!/usr/bin/env python3
"""tools/theme_split.py — разделение Theme.xaml на палитру и стили (одноразовая правка 18.12).

Делает три вещи, иначе живая смена темы невозможна:
1) вырезает из Theme.xaml секцию цветов/кистей (она переехала в Palette.Dark.xaml/Palette.Light.xaml);
2) `{StaticResource XxxBrush}` -> `{DynamicResource XxxBrush}`: StaticResource связывается один раз
   при разборе словаря, и после подмены словаря палитры интерфейс остался бы тёмным;
3) заменяет hex-литералы, которые остались внутри шаблонов (текст на акценте, неактивный текст,
   чётные строки таблицы, дорожка и ручки прокрутки и ползунка), на ключи палитры.
Запуск: python tools/theme_split.py
"""
import re

SRC = r"src/IrisPanel/Theme.xaml"
t = open(SRC, encoding="utf-8-sig").read()

# 1) вырезаем палитру: от первого <Color до последней <SolidColorBrush ... /> включительно
start = t.index('<Color x:Key="Bg">')
m = list(re.finditer(r'<SolidColorBrush x:Key="LogFgBrush"[^>]*/>', t))
end = m[-1].end()
t = t[:start] + "<!-- палитра — в Palette.Dark.xaml и Palette.Light.xaml (ключи обязан совпадать: " \
    "python tools/theme_check.py) -->\n" + t[end:]
t = re.sub(r"\n\s*\n\s*<!-- палитра[^\n]*-->\n\s*\n", "\n\n<!-- палитра — в Palette.Dark.xaml и "
           "Palette.Light.xaml; ключи проверяет tools/theme_check.py -->\n", t, count=1)

BRUSHES = ["BgBrush", "FgBrush", "FieldBrush", "ButtonBrush", "ButtonActiveBrush", "BorderBrush2",
           "AccentBrush", "OkBrush", "BadBrush", "SubtleBrush", "MetricTitleBrush", "LogBgBrush",
           "LogFgBrush"]
for b in BRUSHES:
    t = t.replace("{StaticResource %s}" % b, "{DynamicResource %s}" % b)

LITERALS = {
    "#0FFFFFFF": "{DynamicResource HairlineBrush}",
    "#7A7F85": "{DynamicResource DisabledFgBrush}",
    "#0B0D10": "{DynamicResource OnAccentBrush}",
    "#6FB2FF": "{DynamicResource AccentHoverBrush}",
    "#24FFFFFF": "{DynamicResource ProgressTrackBrush}",
    "#24262A": "{DynamicResource AltRowBrush}",
    "#334C9EFF": "{DynamicResource AccentHaloBrush}",
    "#5A6068": "{DynamicResource ThumbHoverBrush}",
    "#4A4E53": "{DynamicResource ThumbBrush}",
    "#333538": "{DynamicResource ThumbDisabledBrush}",
    "#26272A": "{DynamicResource TroughBrush}",
}
for k, v in LITERALS.items():
    t = t.replace('Value="%s"' % k, 'Value="%s"' % v)
    t = t.replace('Background="%s"' % k, 'Background="%s"' % v)

open(SRC, "w", encoding="utf-8").write(t)

left = re.findall(r"\{StaticResource ([A-Za-z0-9]*Brush[2]?)\}", t)
lit = [h for h in re.findall(r"#\h{6,8}", t) if h.upper() not in ("#CDCDCD", "#01000000")]
print("осталось StaticResource на кисти:", len(left), set(left))
print("осталось литералов цвета в стилях:", len(lit), sorted(set(lit))[:8])
print("строк в Theme.xaml:", t.count("\n") + 1)
