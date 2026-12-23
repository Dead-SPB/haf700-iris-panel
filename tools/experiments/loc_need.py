#!/usr/bin/env python3
"""tools/loc_need.py — какие из перечисленных ключей уже есть в таблице переводов.

Одноразовая помощь при правке переводов: `Localization.cs` большой, а дубль ключа в словаре
значит «первый перевод теряется молча» (это ловит loc_check.py, но лучше не создавать).
Запуск: python tools/loc_need.py keys.txt   (одна строка = один ключ)
"""
import re
import sys

t = open("src/IrisPanel/Localization.cs", encoding="utf-8-sig").read()
have = set(re.findall(r'\["([^"]+)"\]\s*=', t))
missing = []
for line in open(sys.argv[1], encoding="utf-8"):
    k = line.rstrip("\n")
    if not k:
        continue
    print(("ЕСТЬ   " if k in have else "НЕТ    ") + k)
    if k not in have:
        missing.append(k)
print("нужно добавить:", len(missing))
