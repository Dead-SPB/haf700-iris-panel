# -*- coding: utf-8 -*-
"""tools/hwinfo_probe.py — выжимка из HWiNFO Manual.pdf про Shared Memory API (раздел 11).

Зачем: прежде чем писать источник датчиков, надо достать точные имена объектов разделения и
раскладку структур, а не угадывать. Текст в PDF лежит во FlateDecode-потоках, строки — либо в
(...) (cp1251), либо в <...> hex (UTF-16BE для кириллических шрифтов), поэтому разбираем оба.

Запуск: python tools/hwinfo_probe.py ["путь к PDF"]
"""
import re
import sys
import zlib

DEFAULT_PDF = r"C:\Program Files\HWiNFO64\HWiNFO Manual.pdf"
KEYWORDS = ("shared memory", "hmsharedmemory", "hmsensor", "openfilemapping", "mapviewoffile",
            "createfilemapping", "pro version", "sensorindex", "sensorelement")


def readable(ch: bytes) -> str:
    parts = []
    for m in re.finditer(rb"\((?:[^()\\]|\\.)*\)", ch):
        s = m.group()[1:-1]
        s = re.sub(rb"\\([()\\])", rb"\1", s)
        parts.append(s.decode("cp1251", "replace"))
    for m in re.finditer(rb"<([0-9A-Fa-f\s]{4,})>", ch):
        h = re.sub(rb"\s", b"", m.group(1)).decode()
        try:
            b = bytes.fromhex(h)
        except ValueError:
            continue
        if len(b) % 2:
            continue
        s = b.decode("utf-16-be", "replace")
        if sum(1 for c in s if c.isprintable()) > 4:
            parts.append(s)
    return " ".join(parts)


def main(path: str) -> int:
    data = open(path, "rb").read()
    print(f"PDF: {len(data):,} Б")
    streams = []
    for m in re.finditer(rb"stream\r?\n", data):
        start = m.end()
        end = data.find(b"endstream", start)
        if end < 0:
            continue
        raw = data[start:end]
        for cand in (raw, raw.strip()):
            try:
                chunk = zlib.decompress(cand)
                break
            except Exception:
                chunk = None
        if chunk is None:
            continue
        t = readable(chunk)
        if len(t.strip()) > 200:
            streams.append(t)
    print("потоков с читаемым текстом:", len(streams))

    found = False
    for t in streams:
        low = t.lower()
        if any(k in low for k in KEYWORDS):
            found = True
            print("=== фрагмент ===")
            print(" ".join(t.split())[:3000])
            print()
    if not found:
        print("ключевых слов не найдено; вот оглавливание (первые потоки):")
        for t in streams[:4]:
            print("  >", " ".join(t.split())[:220])
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else DEFAULT_PDF))
