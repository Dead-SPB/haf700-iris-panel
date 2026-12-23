#!/usr/bin/env python3
"""Проверка таблицы переводов интерфейса (Localization.cs).

Три вещи, на которые человек жаловался трижды:
  1) ключ в таблице встречается дважды (Dictionary-инициализатор перезаписывает молча);
  2) код зовёт Loc.Tr("...")/Loc.T("...", ...) с ключом, которого в таблице нет
     (в EN/DE строка остаётся русской, и это не видно без снимка окна);
  3) в XAML есть Text=/Content= подписи, которых нет в таблице (то же самое).

Запуск: python tools/loc_check.py            — отчёт
        python tools/loc_check.py --used     — только несоответствия (для CI/прогона)
"""
import glob
import os
import re
import sys

# на Windows консоль по умолчанию cp866/cp1251 и падает на кириллице в выводе (23.12:
# UnicodeEncodeError в CI) — переключаем вывод в UTF-8. ВАЖНО: это должно стоять ДО всего
# вывода, иначе не помогает
for _s in (sys.stdout, sys.stderr):
    if hasattr(_s, 'reconfigure'):
        _s.reconfigure(encoding='utf-8', errors='replace')

# таблица переводов живёт в Core (`Texts.cs`), чтобы её видели эмиттеры журнала из Sensors/Core;
# старый `Localization.cs` оставлен как обход дерева — на всякий случай читаем оба
LOC = "src/IrisPanel.Core/Tooling/Texts.cs"
LOC_ALT = "src/IrisPanel/Localization.cs"
ENTRY = re.compile(r'^\s*\["(.*?)"\]\s*=', re.M)
CALL = re.compile(r'(?:Loc|Texts)\.(?:Tr|T)\(\s*(["“])(.*?)\1', re.S)
XAML_TEXT = re.compile(r'(?:Text|Content|Header|Title)="([^"]{2,})"')
# текст внутри элемента: <sys:String>, <TextBlock>текст</TextBlock>, <Run>. Так строка не должна
# проскакивать мимо таблицы (нашёл аудит --langcheck 18.12: «Сеанс не запущен…» лежал в
# Strings.ru.xaml и оставался русским в любом языке)
XAML_CONTENT = re.compile(
    r"<(?:sys:String|TextBlock|Run|Label|ToolTip)[^>]*>([^<>{}]{3,})</(?:sys:String|TextBlock|Run|Label|ToolTip)>")
# для строк внутри элемента требование одно: переводить надо только кириллицу
# («IRIS Panel — Cooler Master HAF 700 EVO» переводить не нужно)
CYR = re.compile(r"[А-Яа-яЁё]")
IGNORE_XAML = re.compile(r"^[\d\s.,:;%xX*/+\-°]+$|^\{|\$\{|\{Binding|http")
# то, что не переводят: имена источников, обозначения языка, serial-номер панели
NOT_TRANSLATED = {"RU", "EN", "DE", "composite", "hwinfo", "lhm", "demo", "auto",
                  "ADB serial  1234567890ABCDEF"}


def table_keys():
    text = ""
    for path in (LOC, LOC_ALT):
        if os.path.exists(path):
            with open(path, encoding="utf-8") as f:
                text += f.read()
    keys = ENTRY.findall(text)
    dup = {k for k in keys if keys.count(k) > 1}
    return keys, dup


def code_keys():
    out = []
    for path in (glob.glob("src/IrisPanel/**/*.cs", recursive=True) +
                 glob.glob("src/IrisPanel.Sensors/**/*.cs", recursive=True) +
                 glob.glob("src/IrisPanel.Core/**/*.cs", recursive=True)):
        if path.endswith(("Localization.cs", "Tooling/Texts.cs", "Tooling\\Texts.cs")):
            continue
        with open(path, encoding="utf-8") as f:
            text = f.read()
        for _, key in CALL.findall(text):
            if '"' in key or "\n" in key:
                continue
            out.append((path, key))
    return out


def xaml_keys():
    out = []
    for path in glob.glob("src/IrisPanel/**/*.xaml", recursive=True):
        with open(path, encoding="utf-8") as f:
            text = f.read()
        found = [(k, True) for k in XAML_TEXT.findall(text)] + [(k, False) for k in XAML_CONTENT.findall(text)]
        for key, from_attr in found:
            key = key.strip()
            if not from_attr and not CYR.search(key):
                continue
            if IGNORE_XAML.match(key.strip()):
                continue
            if key.strip() in NOT_TRANSLATED or key.startswith("ADB serial"):
                continue
            out.append((path, key))
    return out


def main():
    keys, dup = table_keys()
    known = set(keys)
    used = code_keys()
    in_xaml = xaml_keys()

    missing_code = [(p, k) for p, k in used if k not in known]
    missing_xaml = [(p, k) for p, k in in_xaml if k not in known]

    print(f"ключей в таблице: {len(keys)}, уникальных: {len(known)}")
    if dup:
        print("ДУБЛИ (первый перевод теряется молча):")
        for k in sorted(dup):
            print("   " + k)
    print(f"Loc.Tr/Loc.T в коде: {len(used)}, из них без перевода: {len(missing_code)}")
    for p, k in missing_code:
        print(f"   {p}: «{k}»")
    print(f"подписей в XAML: {len(in_xaml)}, из них без перевода: {len(missing_xaml)}")
    for p, k in missing_xaml:
        print(f"   {p}: «{k}»")
    unused = [k for k in keys if k not in {kk for _, kk in used} and k not in {kk for _, kk in in_xaml}]
    print(f"ключей таблицы, которые не встречаются ни в коде, ни в XAML: {len(unused)}")
    if "--used" in sys.argv:
        return 1 if (missing_code or dup) else 0
    return 0


if __name__ == "__main__":
    sys.exit(main())

