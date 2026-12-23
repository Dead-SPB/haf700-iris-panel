# runtime/ — sidecar-инструменты

В релизном ZIP рядом с EXE лежат:

- `adb.exe` — Android platform-tools (Apache-2.0). ADB-канал к панели:
  forward `tcp:18888 -> tcp:9900`, `shell`, `push`, `screencap`.
- `ffmpeg.exe` — GPL-сборка (GPL-3.0+). Перекодирование медиа в 480×480 H.264 baseline 25fps.

Скачать бинарники и тексты лицензий в этот каталог: `./fetch-runtime.ps1`.
В git бинари не коммитим (`.gitignore`); сборка из исходников работает и без них —
CLI сам найдёт `adb` в `PATH` (на этой машине он в `C:\adb\adb.exe`).

Если EXE стоит в папке без прав на запись, приложение уходит в `%LOCALAPPDATA%\IrisPanel\`.
