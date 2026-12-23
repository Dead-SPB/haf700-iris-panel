#!/usr/bin/env python3
"""tools/panel/silence-test.py — проверка нового правила подсветки: «клиент подключился, но
молчит ≥10 с → панель гасит экран; первый кадр от ПК → снова включает».

Зачем: во сне компьютера USB-гаджет панели остаётся CONFIGURED (замер 17.12 23:34), поэтому прежнего
признака `android0/state` для сна не хватает. Правило живёт в `LinkPolicy$Watch` (правки в
tools/apk-patch/LinkPolicy.smali и LinkPolicy$Watch.smali), а отметку «ПК ответил» ставит хук
`LinkPolicy.read()` в `SplashActivity.onClientRead`.

Что делает: поднимает adb-forward на 9900, подключается сам и шлёт настоящий живой кадр 0x15
(тот же, что панель хранит в currentType), потом молчит, потом отвечает снова. Параллельно читает
яркость с панели. Выход — таблица «время | фаза | state | brightness | IrisBL».

Запуск: python tools/panel/silence-test.py [--adb runtime/adb.exe] [--serial 1234567890ABCDEF]
Перед запуском приложение на ПК должно быть НЕ подключено (иначе отвечает оно, а не тест).
"""
import argparse
import socket
import subprocess
import time

FRAME = bytes.fromhex(
    "158000010018"                       # заголовок живого кадра 0x15
    "01157C000027060000000001FFFFFFFF"   # режим 1, значение 5500
    "0003FF000000"                       # фон state=3, цвет FF000000
    "0000")
BL = "/sys/class/backlight/rda-backlight/brightness"
ST = "/sys/class/android_usb/android0/state"


def sh(adb, serial, cmd):
    return subprocess.run([adb, "-s", serial, "shell", cmd], capture_output=True,
                          text=True, encoding="utf-8", errors="replace").stdout.strip()


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--adb", default="runtime/adb.exe")
    ap.add_argument("--serial", default="1234567890ABCDEF")
    ap.add_argument("--talk", type=int, default=15, help="секунд отвечать в начале и в конце")
    ap.add_argument("--silent", type=int, default=40, help="секунд молчать в середине")
    a = ap.parse_args()

    subprocess.run([a.adb, "-s", a.serial, "forward", "tcp:19900", "tcp:9900"],
                   capture_output=True, text=True)
    t0 = time.time()
    rows = []

    def sample(phase):
        rows.append((f"{time.time() - t0:6.1f}", phase, sh(a.adb, a.serial, f"cat {ST}"),
                     sh(a.adb, a.serial, f"cat {BL}")))

    s = socket.create_connection(("127.0.0.1", 19900), timeout=5)
    print(f"подключились к 9900; кадры по {len(FRAME)} байт")

    def talk(sec, phase):
        stop = time.time() + sec
        while time.time() < stop:
            s.sendall(FRAME)
            sample(phase)
            time.sleep(2)

    talk(a.talk, "отвечаю")
    # молчание: сокет открыт, данных нет — это и есть «ПК уснул, приложение заморожено»
    stop = time.time() + a.silent
    while time.time() < stop:
        sample("молчу")
        time.sleep(2)
    talk(a.talk, "снова отвечаю")
    s.close()

    for r in rows:
        print("  ".join(str(x) for x in r))
    print("=== IrisBL (решения политики):")
    print(sh(a.adb, a.serial, "logcat -d -v time -s IrisBL"))
    subprocess.run([a.adb, "-s", a.serial, "forward", "--remove", "tcp:19900"], capture_output=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
