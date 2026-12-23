#!/usr/bin/env python3
"""Чинит битую кодировку в docs: последние разделы 17.12 записаны как UTF-8 от cp1251-молябки.

Правка точечная: строки, которые декодируются обратно (encode cp1251 -> decode utf-8) и
становятся читаемыми. Остальные байты не трогаем.
"""
import sys

path = sys.argv[1]
start = int(sys.argv[2])          # 1-based
end = int(sys.argv[3])

with open(path, "rb") as f:
    text = f.read().decode("utf-8")

lines = text.split("\n")
fixed = 0
for i in range(start - 1, min(end, len(lines))):
    line = lines[i]
    try:
        cand = line.encode("cp1251").decode("utf-8")
    except (UnicodeEncodeError, UnicodeDecodeError):
        continue
    if cand != line:
        lines[i] = cand
        fixed += 1

with open(path, "wb") as f:
    f.write("\n".join(lines).encode("utf-8"))

print(f"{path}: строк {start}..{end}, исправлено {fixed}")
