#!/usr/bin/env python3
# tools/apk_repack.py — собрать APK заменой только dex-файлов, ресурсы остаются байт в байт.
#
# Почему так: `apktool b` пересобирает ещё и ресурсы (в нашей сборке часть картинок переехала из
# res/drawable-mdpi в res/drawable-hdpi — система начала бы их масштабировать). Для правкиsmali
# это лишнее: нам нужны только classes.dex/classes2.dex, всё остальное берём из оригинала.
# Старая подпись (META-INF/CERT.*, MANIFEST.MF) выбрасывается — APK потом подписывает jarsigner.
#
# Запуск: python tools/apk_repack.py <оригинал.apk> <apk-после-apktool.apk> <результат.apk>
#         [имя-записи-в-apk=локальный-файл ...]   — подмена ресурсов без пересборки ресурсов
# Пример: res/mipmap-mdpi/dial_bg_1.png=artifacts/rings/canvases/canvas-scale-cyan.png
import os
import sys
import zipfile

DROP_PREFIXES = ("META-INF/CERT.", "META-INF/MANIFEST.MF", "META-INF/IRIS.", "META-INF/BNDLTOOL.")


def parse_overrides(specs):
    out = {}
    for spec in specs:
        entry, sep, path = spec.partition('=')
        if not sep or not entry.strip() or not path.strip():
            raise SystemExit(f"не понимаю подмену ресурса: {spec!r} (ждём имя-в-apk=файл)")
        entry, path = entry.strip(), path.strip()
        if not os.path.exists(path):
            raise SystemExit(f"нет файла подмены: {path}")
        out[entry] = path
    return out


def main(base_path: str, built_path: str, out_path: str, *res_specs: str) -> int:
    overrides = parse_overrides(res_specs)
    base = zipfile.ZipFile(base_path)
    built = zipfile.ZipFile(built_path)
    dexes = [n for n in built.namelist() if n.endswith(".dex")]
    print(f"берём dex из собранного APK: {dexes}")

    with zipfile.ZipFile(out_path, "w", zipfile.ZIP_DEFLATED) as out:
        seen = set()
        for item in base.infolist():
            name = item.filename
            if name.startswith(DROP_PREFIXES):
                continue
            if name in dexes:
                continue
            if name in overrides:
                with open(overrides[name], 'rb') as f:
                    out.writestr(item, f.read())
                print(f"подменяю ресурс: {name} <- {overrides[name]} "
                      f"({os.path.getsize(overrides[name]):,} Б было {item.file_size:,} Б)")
            else:
                out.writestr(item, base.read(name))
            seen.add(name)
        for name in dexes:
            out.writestr(name, built.read(name))
            seen.add(name)
        print(f"файлов в результате: {len(seen)}")

    missing = [e for e in overrides if e not in seen]
    if missing:
        print(f"ВНИМАНИЕ: таких записей в оригинале нет: {missing}")

    a, b = zipfile.ZipFile(base_path), zipfile.ZipFile(out_path)
    diff = [n for n in a.namelist()
            if n in b.namelist() and a.getinfo(n).file_size != b.getinfo(n).file_size]
    print(f"отличаются по размеру (кроме dex): {[x for x in diff if not x.endswith('.dex')]}")
    print(f"new size={__import__('os').path.getsize(out_path):,} Б, orig={__import__('os').path.getsize(base_path):,} Б")
    return 0


if __name__ == "__main__":
    sys.exit(main(*sys.argv[1:]))
