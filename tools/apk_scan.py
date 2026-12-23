#!/usr/bin/env python3
# tools/apk_scan.py — быстрый разбор APK без декомпилятора: чем пахнет внутри dex/ресурсов.
#
# Почему так: полный apktool/baksmali-разбор 27 МБ APK долгий, а нам сначала надо понять,
# ЕСТЬ ЛИ в приложении зацепки: сокет 9900, запись подсветки, HTTP-клиент, имена классов
# телеметрии. Строки dex'а для этого достаточно (уровень SRC: чужой бинарник, не наша сборка).
#
# Запуск:  python tools/apk_scan.py artifacts/apk/app_pd12.apk
import re
import sys
import zipfile

KEYWORDS = [
    b"9900", b"ServerSocket", b"Socket(", b"backlight", b"brightness", b"bl_power",
    b"pcdata", b"PCData", b"okhttp", b"HttpClient", b"URLConnection", b"http://",
    b"temperature", b"Temperature", b"fan", b"carousel", b"Carousel", b"currentType",
    b"magic.xml", b"SharedPreference", b"Sensor", b"sensor", b"mode", b"ScreenOff",
    b"screenshot", b"IjkMediaPlayer", b"surface", b"/sys/class", b"Runtime.exec",
    b"getRuntime", b"su ", b"svc ", b"settings put",
]

CLASS_RE = re.compile(rb"L[a-zA-Z0-9_/$;.]{4,120};")
PRINTABLE = re.compile(rb"[\x20-\x7e]{4,}")


def scan(path: str) -> int:
    z = zipfile.ZipFile(path)
    names = z.namelist()
    dexes = [n for n in names if n.endswith(".dex")]
    print(f"файлов: {len(names)}, dex: {dexes}")
    for n in names:
        if n.endswith((".xml", ".MF", ".RSA")) and "res/" not in n:
            data = z.read(n)
            if n.endswith(".xml") and len(data) < 40_000:
                txt = data.decode("utf-8", "ignore")
                if any(k in txt for k in ("sharedUserId", "uses-permission", "uses-feature")):
                    print(f"--- {n} (текстовый манифест) ---")
                    print("\n".join(txt.splitlines()[:60]))
    total = b""
    for n in dexes:
        total += z.read(n)
    print(f"размер dex суммарно: {len(total):,} Б")

    print("\n=== классы, в именах которых есть ключевые слова ===")
    interesting = set()
    for m in CLASS_RE.finditer(total):
        s = m.group()
        low = s.lower()
        for kw in (b"pcdata", b"sensor", b"socket", b"backlight", b"bright", b"carousel",
                   b"mode", b"led", b"lcd", b"display", b"network", b"data", b"box"):
            if kw in low:
                interesting.add(s.decode())
    for c in sorted(interesting):
        if c.count("/") <= 6 and "android/support" not in c and "androidx" not in c:
            print("  " + c)

    print("\n=== ключевые слова (сколько раз и первый контекст) ===")
    for kw in KEYWORDS:
        idxs = [m.start() for m in re.finditer(re.escape(kw), total)]
        if not idxs:
            continue
        i = idxs[0]
        ctx = b" ".join(p for p in PRINTABLE.findall(total[max(0, i - 60):i + 90]))
        print(f"  {kw.decode():18s} x{len(idxs):<5} {ctx.decode('utf-8', 'ignore')[:150]}")
    return 0


if __name__ == "__main__":
    sys.exit(scan(sys.argv[1] if len(sys.argv) > 1 else "artifacts/apk/app_pd12.apk"))
