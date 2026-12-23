#!/usr/bin/env python3
# tools/dex_stats.py — сколько ссылок в пулах dex и что уже есть из нужных нам классов.
#
# Зачем: apktool не смог собрать classes.dex после нашей правки — «Unsigned short value out of
# range: 65539», то есть пул ссылок на методы у исходного dex уже на пределе 65536. Значит нельзя
# добавлять новые методы-референсы; надо либо класть класс во второй dex, либо использовать только
# те методы, которые в пуле уже есть.
#
# Запуск: python tools/dex_stats.py artifacts/apk/app_pd12.apk
import struct
import sys
import zipfile

HEADER_FIELDS = [
    # заголовок dex: size/off идут парами u32 начиная с 0x38
    ("string_ids", 0x38), ("type_ids", 0x40), ("proto_ids", 0x48),
    ("field_ids", 0x50), ("method_ids", 0x58), ("class_defs", 0x60),
]


def describe(dex: bytes, name: str) -> None:
    print(f"--- {name}: {len(dex):,} Б ---")
    for label, off in HEADER_FIELDS:
        size, data = struct.unpack_from("<II", dex, off)
        print(f"  {label:11s} size={size:>6} @0x{data:06x}")
    msize, moff = struct.unpack_from("<II", dex, 0x58)
    tsize, toff = struct.unpack_from("<II", dex, 0x40)
    ssize, soff = struct.unpack_from("<II", dex, 0x38)

    def utf(off: int) -> str:
        # mutf8: сначала uleb128 длина
        n = 0
        shift = 1
        i = off
        while True:
            b = dex[i]
            n += (b & 0x7F) * shift
            i += 1
            if not (b & 0x80):
                break
            shift <<= 7
        return dex[i:i + n].decode("utf-8", "replace")

    types = [utf(struct.unpack_from("<I", dex, toff + 4 * t)[0]) for t in range(tsize)]
    strs = [utf(struct.unpack_from("<I", dex, soff + 4 * s)[0]) for s in range(ssize)]
    methods = set()
    for m in range(msize):
        cls_idx, _proto, name_idx = struct.unpack_from("<HHI", dex, moff + 8 * m)
        methods.add((types[cls_idx], strs[name_idx]))

    print(f"  уникальных (класс, метод) в пуле: {len(methods)}")
    need = {
        "Ljava/io/FileWriter;": ["<init>", "write", "close", "flush"],
        "Ljava/io/FileOutputStream;": ["<init>", "write", "close", "flush"],
        "Ljava/io/OutputStream;": ["write", "close", "flush"],
        "Ljava/lang/String;": ["valueOf"],
        "Ljava/lang/Integer;": ["toString"],
        "Ljava/lang/Throwable;": ["printStackTrace", "getMessage"],
        "Ljava/io/PrintStream;": ["println", "print"],
        "Ljava/io/File;": ["exists", "getAbsolutePath"],
    }
    for cls, names in need.items():
        have = sorted(n for c, n in methods if c == cls and n in names)
        print(f"  {cls:30s} есть: {', '.join(have) if have else '—'}")


def main(path: str) -> int:
    z = zipfile.ZipFile(path)
    for n in [x for x in z.namelist() if x.endswith(".dex")]:
        describe(z.read(n), n)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "artifacts/apk/app_pd12.apk"))
