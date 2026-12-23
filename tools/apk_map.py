#!/usr/bin/env python3
# tools/apk_map.py — карта классов APK (без декомпилятора): какие пакеты свои, где сетевой код,
# где обработчики протокола, где работа с подсветкой/экраном.
#
# Зачем: app_pd12.apk (27 МБ) — чужой бинарник, к нему нельзя «правку вслепую». Сначала надо
# понять, КАКИЕ КЛАССЫ вообще существуют (dex type descriptors читаются как строки), и уже их
# потом дизасемблировать точечно. Уровень доказательства: SRC (разбор чужого файла, панель не трогаем).
#
# Запуск: python tools/apk_map.py artifacts/apk/app_pd12.apk
import re
import sys
import zipfile

LIB_PREFIXES = (
    "android/", "java/", "javax/", "kotlin/", "kotlinx/", "org/", "io/reactivex", "io/netty",
    "com/google/", "com/android/", "com/bumptech/", "tv/danmaku/", "okhttp", "okio/",
    "cn/", "de/", "net/", "rx/", "com/squareup/", "com/jakewharton/", "com/basgeekball/",
    "com/hjq/", "com/tencent/", "com/github/", "com/iflytek/", "com/plutok/", "com/birbit/",
    "com/smartdevelop/", "com/makeramen/", "com/handmark", "me/", "fu/", "com/yalantis/",
)

TOPICS = {
    "сеть/сервер": ("Server", "Socket", "Accept", "Connection", "Session", "Tcp", "Channel", "Netty"),
    "протокол": ("Instruction", "Command", "Protocol", "Packet", "Frame", "Message", "Parser"),
    "телеметрия": ("Sensor", "Data", "Info", "Stat", "Monitor", "Temp", "Fan", "Mode"),
    "экран/подсветка": ("Bright", "Backlight", "Screen", "Display", "Led", "Lcd"),
    "данные": ("Prefs", "SharedPref", "File", "Storage", "Download", "Upload"),
}


def main(path: str) -> int:
    z = zipfile.ZipFile(path)
    dexes = [n for n in z.namelist() if n.endswith(".dex")]
    data = b"".join(z.read(n) for n in dexes)
    print(f"{path}: dex={dexes}, размер dex={len(data):,} Б, файлов в apk={len(z.namelist())}")

    descs = set()
    for m in re.finditer(rb"L[A-Za-z0-9_/$.]{4,140};", data):
        s = m.group().decode()[1:-1]
        if s.count("/") >= 1 and not s.startswith("["):
            descs.add(s)

    own = sorted(d for d in descs if not d.startswith(LIB_PREFIXES) and not d.startswith(("androidx/", "com/android/")))
    print(f"\n=== своих (не библиотечных) классов: {len(own)} ===")
    by_pkg = {}
    for d in own:
        pkg = d.rsplit("/", 1)[0].replace("/", ".")
        by_pkg.setdefault(pkg, []).append(d.rsplit("/", 1)[1])
    for pkg in sorted(by_pkg):
        names = by_pkg[pkg]
        print(f"  {pkg}  ({len(names)})")
        if len(names) <= 24:
            print("      " + ", ".join(sorted(names)))

    print("\n=== классы по темам ===")
    for topic, keys in TOPICS.items():
        hits = sorted(d for d in own if any(k.lower() in d.split("/")[-1].lower() for k in keys))
        if not hits:
            continue
        print(f"  [{topic}] {len(hits)}")
        for h in hits[:26]:
            print("      " + h.replace("/", "."))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "artifacts/apk/app_pd12.apk"))
