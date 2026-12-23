# Building, running, first session

## Build

```powershell
./fetch-runtime.ps1                            # runtime/adb.exe, runtime/ffmpeg.exe + licence texts
dotnet build IrisPanel.sln -c Release          # target framework net8.0-windows (WPF)
dotnet test  IrisPanel.sln -c Release          # 190 tests, no panel needed
```

Requires .NET SDK 8+ (the SDK is only needed to build; the published EXE is self-contained).
On Windows, build with `dotnet build` even if you only run tests: the test projects do **not** build the
WPF project, so a compile error in the UI layer can hide until publish time.

## Audits (they are part of the build discipline)

```powershell
python tools/experiments/loc_check.py      # every UI string must have translations (ru/en/de)
python tools/experiments/log_scan.py       # every log line in code must be translatable
python tools/theme_check.py    # no hard-coded colours outside the palette
python tools/experiments/experiments/ps1_check.py      # PowerShell scripts parse and keep their BOM
```

## Release build

```powershell
./tools/experiments/experiments/publish.ps1 -Version "v1.0.0"
```

Produces `artifacts/release/IRIS-v1.0.0/` — one single-file `IRIS.exe` (self-contained, ≈155 МБ), the
`runtime/` sidecars, licence texts and a first-run README — plus a ZIP of the same. Version numbers are
written into the EXE (`Version`/`AssemblyVersion`/`FileVersion`/`InformationalVersion`/`AssemblyTitle`),
which is what the window caption, the tray tooltip and the Windows "notification sender" name display.

## Panel connection

The application manages the ADB forward itself (`tcp:18888 → tcp:9900`) and expects the panel serial
`1234567890ABCDEF`. Only one TCP client can be connected at a time: **kill other tools before you
start** — our own `IrisCli` probes and `install.ps1` displace the running session (ADB shell commands
are safe).

## Configuration

`settings.json` next to the EXE (or `settings.local.json` for a local override). It holds the slot
table, the update step, the sensor source, the language, the theme, the tray/autostart flags and the
backlight level. It is created on first exit; a machine-specific one is never committed.

## First session, expected log

```
настройки: в порядке
слотов: N, шаг 1000 мс, источник hwinfo
сеанс поднят …
запуск: панель сама запрашивает данные (режим pulled, шаг чтения 1000 мс)
часы панели: синхронизированы; зона Etc/GMT-3 применена
экран: режим 17 значение 0 (панель сама запросила)
за последнюю минуту: ответов панели 30
```

The log is written to `logs/iris-YYYY-MM-DD.log` (and `crash.log` for unhandled exceptions). Log lines
are localised like UI strings, so the log language follows the UI language.

If the line says **"session raised WITHOUT sensors"**, HWiNFO is not running with Remote Data Sharing —
that is not a failure: the panel then shows `--` in the sensor slots.

## Two run modes

- **pulled** (default, and what the stock panel expects): the panel asks, we answer. Our step only sets
  the answer rate. This is the mode that keeps the ring alive and the heartbeat honest.
- **timed**: we push `0x15` on our own timer. Kept for experiments and for panels in other states.
