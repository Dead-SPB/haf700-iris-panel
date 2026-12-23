# -*- coding: utf-8 -*-
"""tools/hwinfo_manual.py — печатает разделы мануала HWiNFO про обмен данными.

Текст в PDF набран субсегментированным шрифтом, поэтому между буквами пробелы; нормализуем
(убираем пробелы) и ищем ключевые слова, а печатаем с восстановленными пробелами как есть.

Запуск: python tools/hwinfo_manual.py ["путь к PDF"] [ключевое слово]
"""
import re
import sys
import zlib

DEFAULT_PDF = r"C:\Program Files\HWiNFO64\HWiNFO Manual.pdf"


def readable(ch: bytes) -> str:
    parts = []
    for m in re.finditer(rb"\((?:[^()\\]|\\.)*\)", ch):
        s = re.sub(rb"\\([()\\])", rb"\1", m.group()[1:-1])
        parts.append(s.decode("cp1251", "replace"))
    for m in re.finditer(rb"<([0-9A-Fa-f\s]{4,})>", ch):
        h = re.sub(rb"\s", b"", m.group(1)).decode()
        if len(h) % 2:
            continue
        try:
            b = bytes.fromhex(h)
        except ValueError:
            continue
        s = b.decode("utf-16-be", "replace")
        if sum(1 for c in s if c.isprintable()) > 4:
            parts.append(s)
    return " ".join(parts)


def squash(t: str) -> str:
    return re.sub(r"\s+", "", t)


def main(path: str, word: str) -> int:
    data = open(path, "rb").read()
    texts = []
    for m in re.finditer(rb"stream\r?\n", data):
        start, end = m.end(), data.find(b"endstream", m.end())
        if end < 0:
            continue
        try:
            chunk = zlib.decompress(data[start:end])
        except Exception:
            try:
                chunk = zlib.decompressobj().decompress(data[start:end])
            except Exception:
                continue
        t = readable(chunk)
        if len(t.strip()) > 150:
            texts.append(t)
    print(f"потоков с текстом: {len(texts)}")
    key = squash(word).lower()
    shown = 0
    for i, t in enumerate(texts):
        sq = squash(t).lower()
        pos = sq.find(key)
        if pos < 0:
            continue
        shown += 1
        # маппинг обратно в исходную строку: идём по символам, пропуская пробелы
        idx, cnt = 0, 0
        while idx < len(t) and cnt < pos:
            if not t[idx].isspace():
                cnt += 1
            idx += 1
        print(f"=== поток #{i}: окно вокруг «{word}» ===")
        print(re.sub(r"\s+", " ", t[max(0, idx - 300): idx + 3200]))
        print()
        if shown >= 4:
            break
    if not shown:
        print(f"«{word}» не найдено. Вот оглавление:")
        for t in texts[:6]:
            print("  >", re.sub(r"\s+", " ", t)[:400])
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else DEFAULT_PDF,
                  sys.argv[2] if len(sys.argv) > 2 else "SharedMemory"))
