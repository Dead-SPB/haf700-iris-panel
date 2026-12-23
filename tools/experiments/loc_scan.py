#!/usr/bin/env python3
"""tools/loc_scan.py — русские подписи в коде, которые идут в интерфейс мимо таблицы переводов.

loc_check.py проверяет XAML и вызовы Loc.Tr/Loc.T. Но подпись можно собрать и простой строкой:
`options.Add(new PackageOption(f, $"сток прошивка (оригинал) — {Size(f)}"))` — при английском
интерфейсе такой пункт списка остаётся русским (так и было в окне «APK панели», 18.12 17:00).
Скрипт ищет кириллицу в строковых литералах и показывает те, что попадают в UI-контекст
(combo/Item/Text/Content/Header/Title/ToolTip/MessageBox/Tray), а журнал (Log) не трогает:
журнал программы по-русски — это норма.

Запуск: python tools/loc_scan.py [папка]
"""
import re
import sys
import glob

root = sys.argv[1] if len(sys.argv) > 1 else "src/IrisPanel"
UI = re.compile(r"(Content\s*=|Header\s*=|\.Text\s*=|ToolTip|Title|Items\.Add|options\.Add|new ComboBoxItem"
                r"|MessageBox|AppendText|Relabel|SetHelp|Text\.Append|Status\.)")
LOG = re.compile(r"^\s*(//|///|/\*)|\bLog\s*\(|\bNote\s*\(|\bCrash\s*\(|Log\.|_log\b")
CYR = re.compile(r"[А-Яа-яЁё]")
LIT = re.compile(r"[$@]?\"(?:[^\"\\]|\\.)*\"")

hits = 0
for path in sorted(glob.glob(f"{root}/**/*.cs", recursive=True)):
    lines = open(path, encoding="utf-8-sig").read().splitlines()
    for n, line in enumerate(lines, 1):
        if LOG.search(line) or "Loc.Tr(" in line or "Loc.T(" in line or line.strip().startswith(("//", "///", "<")):
            continue
        lits = [x for x in LIT.findall(line) if CYR.search(x)]
        if lits and (UI.search(line) or (n > 1 and UI.search(lines[n - 2]))):
            print(f"{path}:{n}: {' | '.join(lits)}")
            hits += 1
print("подозрительных мест:", hits)
