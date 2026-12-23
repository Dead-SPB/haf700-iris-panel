#!/usr/bin/env python3
"""tools/log_scan.py — какие строки журнала уходят в интерфейс и не переведены.

Журнал — часть интерфейса: при английском языке он обязан быть английским (замечание человека
18.12 17:53). Смотрим вызовы `Log(...)`, `Log?.Invoke(...)`, `_log(...)`, `log(...)` и ищем в их
аргументах кириллицу вне `Loc.Tr`/`Loc.T`/`Texts.T`.

Запуск:
  python tools/log_scan.py            — список мест
  python tools/log_scan.py --templates— только уникальные шаблоны (чтобы по ним писать переводы)
"""
import glob
import re
import sys

# на Windows консоль по умолчанию cp866/cp1251 и падает на кириллице в выводе (23.12:
# UnicodeEncodeError в CI) — переключаем вывод в UTF-8. ВАЖНО: это должно стоять ДО всего
# вывода, иначе не помогает
for _s in (sys.stdout, sys.stderr):
    if hasattr(_s, 'reconfigure'):
        _s.reconfigure(encoding='utf-8', errors='replace')

CALL = re.compile(r"\b(?:Log\(|Log\?\.Invoke\(|_log\(|\blog\()")
CYR = re.compile(r"[А-Яа-яЁё]")
WRAP = re.compile(r"\b(?:Loc\.Tr|Loc\.T|Texts\.T|Texts\.Tr)\s*\(")
LIT = re.compile(r"\$?\"(?:[^\"\\]|\\.)*\"")

rows, templates = [], set()
files = glob.glob("src/IrisPanel/**/*.cs", recursive=True) + \
        glob.glob("src/IrisPanel.Sensors/**/*.cs", recursive=True) + \
        glob.glob("src/IrisPanel.Core/**/*.cs", recursive=True)
for path in files:
    text = open(path, encoding="utf-8-sig").read().splitlines()
    n = 0
    while n < len(text):
        line = text[n]
        if CALL.search(line):
            # многострочный вызов: собираем до баланса скобок
            chunk, depth, m = line, line.count("(") - line.count(")"), n
            while depth > 0 and m + 1 < len(text):
                m += 1
                chunk += " " + text[m]
                depth += text[m].count("(") - text[m].count(")")
            if WRAP.search(chunk):          # перевод уже на продолжении строки — не считаем дырой
                n = m + 1
                continue
            lits = [x for x in LIT.findall(chunk) if CYR.search(x)]
            if lits:
                rows.append((path, n + 1, lits))
                for x in lits:
                    templates.add(x[1:-1])
            n = m
        n += 1

if "--templates" in sys.argv:
    for t in sorted(templates):
        print(t)
    print("уникальных шаблонов:", len(templates))
else:
    for path, n, lits in rows:
        print(f"{path}:{n}: {' | '.join(lits)}")
    print("мест без перевода:", len(rows), "; уникальных строк:", len(templates))

