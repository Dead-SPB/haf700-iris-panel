# IRIS Panel — the round LCD of the Cooler Master HAF 700 EVO IRIS, properly

> **First time out of the workshop.** This is my first public repository: I had never published code on
> GitHub before, so the layout, wording and release files are put together as best I could figure it out.
> If a heading is clumsy, a term is unclear or something in the repo is organised the way nobody does it —
> say so, I will fix it. What is *inside* is not guesswork: every claim about the panel is backed by a
> measurement, and how we measured is described in [docs/VERIFYING.md](docs/VERIFYING.md).

A Windows application (**one self-contained EXE, C#/.NET 8 + WPF**) plus a **reproducible patch of the
panel's own Android app**, for the 480×480 round display in the Cooler Master HAF 700 EVO IRIS case.

The case's own software (Cooler Master MasterPlus+) only pushes a fixed set of screens and keeps the
display lit forever. This project talks to the same panel on the same protocol and does what the stock
software cannot: your own pictures and animation, telemetry you actually choose, an on-board clock, the
backlight obeying your PC, and the dial/ring artwork replaced.

---

## ⚠️ Read this first: you do this at your own risk

- **You are modifying your case's display.** It is a small Android computer (RDA8810, Android 4.4.2) with
  root enabled at the factory. Installing our patch means rewriting
  `/system/priv-app/app_pd12.apk` — the system app of the panel — and remounting `/system` read-write.
- **It can go wrong, and we have been there.** Once `adb push` silently truncated a 27.4 МБ APK to
  9.6 МБ; the panel rebooted onto the broken file and the ring display simply stopped working until the
  stock APK was restored. Our `install.ps1` now backs up the stock APK, verifies every push by size and
  md5, retries, and offers `-Restore`. That is a mitigation, not a guarantee.
- **Warranty and affiliation.** Nothing here is endorsed, sponsored or approved by Cooler Master.
  Modifying the system partition may complicate a warranty claim. You decide whether that is acceptable.
- **The panel serves one client.** While this app runs, MasterPlus+ must not run (and vice versa).
- **The display can burn in.** A static image left on the panel for days is a real risk. The application
  warns you; it does not forbid you.
- **The app itself is gentle**, but it is not inert: it writes files into the panel's media library, it
  sends frames continuously, and it changes the panel clock. Everything it writes is listed in
  [docs/FEATURES.md](docs/FEATURES.md).
- No warranty of any kind: the code is provided under MPL-2.0 “as is”, without implied warranty. If your
  panel stops being a panel, you get to keep both pieces — so **keep the stock APK copy**, which the
  install script makes for you automatically.

---

## What the program actually does

### On the panel's screen

- **A carousel of up to 12 slots** that rotate on the display. A slot can be:
  - **sensor** — one value (CPU/GPU temperature, load, frequency, RAM load, fan RPM, ping, …) drawn by
    the panel's own renderer with a title, a value and the ring;
  - **media** — one of *your* images, GIFs or videos, uploaded to the panel;
  - **text** — a fixed line of text (≤ 40 characters, the panel's 60sp font, optional scrolling);
  - **clock** — the panel's own clock screen (a real slot kind, not a fake sensor).
- **Ring behaviour you choose per slot**: low/high thresholds (they select one of three rotation speeds —
  the firmware cannot do proportional speed), ring on/off, colour, speed flag.
- **Automatic ring “reset” frame** every 10 minutes, because in long sessions the firmware's ring slows
  down on its own (a known degradation; this is a workaround, not a cure).
- **Screen orientation** (0/90/180/270) and the panel's **clock/time zone** are set from the app.
- **Pulled mode** (default, and the mode the panel expects): the panel asks for data, the app answers —
  about 30 answers per minute. There is also a **timed** mode that pushes on our own timer, for
  experiments.
- The app never restarts the panel's app to show your media: it sends a `mode=17` frame with the file
  name, which avoids the ≈27-second Cooler Master start-up animation.

### With your content

- **Transcodes** images/GIFs/video to what the panel plays: 480×480 H.264 baseline, 25 fps (measured:
  12 s of static content = 35 КБ, 8 s GIF = 22 КБ).
- **Bakes the circular mask into the frame** (`CircleFit` + measured geometry from `calibration.json`),
  because the firmware does **not** mask video — without this your square image shows its corners.
- **Uploads** into the panel's library (`/data/data/com.magic.box/files/`) with the ownership and
  permissions the stock app requires, names files the way the firmware expects (`<epoch>.mp4`), lists the
  library over the protocol, and **only deletes files it created**.

### With the panel's artwork

- **Dial and ring art editor**: the stock APK contains **257 replaceable images** (clock dial faces,
  ticks, hands, masks, ring pieces). The app previews “as in firmware” next to “as it will look” after
  fitting, and writes them back into the APK. Apply on the panel, or revert to firmware.
- **Recolouring of the art families** together (dial, ticks, hands, ring masks), with a flag that keeps
  the light pixels (tick marks, hands) from being painted over.

### With the backlight

- With the patched panel app: **the display is dark when nothing is connected** — PC asleep, app closed,
  or no client at all. It lights up the moment a live client appears, and stays lit while that client
  answers a heartbeat (`0x19` every 5 s; silence longer than 10 s counts as gone).
- A brightness level you set (our own command `0xFA`, absent from stock firmware) becomes the panel's
  remembered “on” level.
- Stock behaviour, for comparison: the panel stayed lit **22 h 36 min** over a sleeping PC.

### As a Windows program

- Runs in the **tray** with a translated menu (start/stop session, open window, quit), and can **start
  with Windows**.
- **Three UI languages** (Russian, English, German): switching rebuilds every label — including the tray
  menu, data-bound labels, dialogs and the log.
- **Light and dark themes**, applied before the first window exists, so nothing flashes.
- **Status line and counters** you can trust: requests, answers, frames sent, screen switches,
  reconnects, sensor-source state, and an explanation of gaps (“snapshot at 18:22:31 from ‘HWiNFO’ — all
  13 values present”).
- **Log** to `logs/iris-YYYY-MM-DD.log` (localised like the UI) and `crash.log` for unhandled errors.
- **Single instance**, and it behaves at shutdown: when Windows ends the session the app stops spawning
  `adb.exe` and stops its threads, so you do not get the `adb.exe … 0xc0000142` error window that a
  naive implementation produces.
- **The version is visible**: window caption `IRIS Panel v1.0.0 — Cooler Master HAF 700 EVO` and the tray
  tooltip; the EXE carries it in `FileVersion`/`ProductVersion`/`FileDescription`.
- **Self-check switches** that drive the UI without a mouse and write a report — `--uicheck`,
  `--langcheck`, `--themetest`, `--traycheck`, `--winsnap`, `--shots`, `--editslot`, `--showdialog`, `--showscreen`,
  `--dialwindow`, `--dialfit`, `--ringlook`, `--endcheck`. They exist because “it looks fine in a
  screenshot” is not proof; see [docs/VERIFYING.md](docs/VERIFYING.md).
- A **command-line twin** (`tools/IrisCli`) with the same protocol code: `info`, `status`, `raw`,
  `raw-send`, `raw-frame`, `sweep`, `live`, `show`, `sensors`, `screenshot`, `pull`, `pulled`, `media`,
  `restore`, `calibrate`, `timesync`, `hwinfo-shm`, `watchdog`.

### What it does **not** do

- It cannot **read back** what the panel is currently showing — the protocol has no such query. The only
  honest checks are `screencap` (which misses the video plane) and photographs.
- It does not support other MagicBox-based cases or panels of a different revision; only our own panel
  has been tested.
- It does not control the case's ARGB lighting through this channel, and it does not read the panel's
  “battery” (there is no battery in the module).
- It cannot make the ring rotate at a smooth, proportional speed — the firmware has three speeds.

---

## The application

Session running, panel answering its own requests; the same window in German and Russian:

| English | Deutsch | Русский |
|---|---|---|
| ![English UI](docs/img/ui-en.png) | ![German UI](docs/img/ui-de.png) | ![Russian UI](docs/img/ui-ru.png) |

Captured by the application itself: `IRIS.exe --shots shots` walks RU → EN → DE in one run and writes
beside the PNGs a report with the real caption of the start button and the status line for each
shot (`ru … кнопка=«Подключить и запустить»`, `en … кнопка=«Connect & start»`, `de … кнопка=«Verbinden & starten»`).
Before that we took three shots by editing `settings.json` in another folder — all three came out
Russian, because the program reads its settings from the EXE folder. That is why `--shots` exists.

---

## How we know anything at all works

Every claim in these docs carries an evidence level:

| Level | Meaning |
|---|---|
| `SRC` | read out of the decompiled stock APK or a donor's source — a claim, not a fact |
| `TCP` | observed on the wire: we sent something, the panel answered |
| `PREF` | read back from the panel's own stored state (`shared_prefs/magic.xml`) |
| `UI` | seen in the application window (checked with UI Automation) |
| `SHOT` | seen in an `screencap` of the panel, or measured on that image |
| `EYE` | seen by a human on the real glass, usually with a photo |

Nothing moves to `SHOT`/`EYE` without an artefact. There are **190 unit tests** and the four source
audits (`loc_check`, `log_scan`, `theme_check`, `ps1_check`) that run in CI.

---

## Requirements

- Windows 10 21H2+ or Windows 11, x64.
- The panel on an internal USB header (it enumerates as a `2516:01c1` composite device; interface 1 is
  ADB, serial `1234567890ABCDEF`). Cooler Master MasterPlus+ is **not** needed and must not run at the
  same time as this app.
- To build: .NET SDK 8+ (tested with SDK 11.0.101). To rebuild the panel patch: JDK 17+ and Python 3.
- Root on the panel is there from the factory (`adb shell id` → `uid=0(root)`).

## Quick start — the application

```powershell
./fetch-runtime.ps1                            # runtime/adb.exe + runtime/ffmpeg.exe
dotnet build IrisPanel.sln -c Release
dotnet test  IrisPanel.sln -c Release          # 190 tests, no panel needed
runtime\adb.exe devices -l                     # the panel must be listed
dotnet run --project src/IrisPanel -c Release
```

## Full path — from a factory panel to everything above

```powershell
# 1. take the stock system app (25.9 МБ on our panel)
runtime\adb.exe pull /system/priv-app/app_pd12.apk artifacts\apk\app_pd12.apk

# 2. build our patch (apktool → smali hooks → dex only → re-sign)
./tools/apk-patch/build.ps1

# 3. install it (backup, remount /system rw, verified push, reboot, checks)
./tools/apk-patch/install.ps1

# 4. run the application: it forwards tcp:18888 → tcp:9900, answers the panel, keeps the heartbeat
dotnet run --project src/IrisPanel -c Release

# 5. want the case back as it left the factory?
./tools/apk-patch/install.ps1 -Restore
```

Details, exact expectations and the traps we already fell into:
[docs/PANEL-APK.md](docs/PANEL-APK.md), [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md).

## Release build

```powershell
./tools/publish.ps1 -Version "v1.0.0"     # single-file IRIS.exe + runtime + licences, ZIP + SHA256SUMS
```

Prebuilt files for this release are attached to the GitHub Release for tag `v1.0.0`: the ZIP with the
application, the patched APK, and the stock APK we started from.

## Repository layout

| Path | Contents |
|---|---|
| `src/IrisPanel/` | WPF application: window, tray, dialogs, themes, localisation |
| `src/IrisPanel.Core/` | panel protocol, transport, `currentType` codec, carousel, `CircleFit`, ffmpeg arguments |
| `src/IrisPanel.Sensors/` | sensor sources: HWiNFO (Remote Data Sharing / shared memory), LibreHardwareMonitor client, demo, composite |
| `src/IrisPanel.SensorsHost/` | the elevated `IrisSensors.exe` helper (UAC once) |
| `tools/IrisCli/` | command-line probes for the panel |
| `tools/apk-patch/` | smali sources, patcher, `build.ps1`, `install.ps1` |
| `tools/*.py`, `tools/*.ps1` | audits (localisation, log strings, themes, PowerShell) and measurement helpers (circle geometry, APK pixel maps) |
| `tests/` | xUnit tests + test media with their licences |
| `docs/` | English documentation |
| `licenses/` | licence texts of everything shipped or linked |

## Documentation

| Document | What it answers |
|---|---|
| [docs/HARDWARE.md](docs/HARDWARE.md) | what the module is: ODM, SoC, Android build, panel driver, geometry, backlight sysfs, no battery |
| [docs/PROTOCOL.md](docs/PROTOCOL.md) | TCP 9900: framing, commands, the 24-byte mode body, mode table, ring behaviour, what cannot be read |
| [docs/PANEL-APK.md](docs/PANEL-APK.md) | **the from-factory path**, step by step, with rollback |
| [docs/BUILD-AND-RUN.md](docs/BUILD-AND-RUN.md) | build, publish, configuration, first session, expected log |
| [docs/FEATURES.md](docs/FEATURES.md) | every feature in detail, incl. exactly what gets written to the panel |
| [docs/SENSORS.md](docs/SENSORS.md) | telemetry sources, what UAC buys, identifier stability |
| [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md) | panel not visible, dead port, dark screen, crashes, bricked APK |
| [docs/VERIFYING.md](docs/VERIFYING.md) | the self-check switches and audits |
| [RELEASE-NOTES.md](RELEASE-NOTES.md) | v1.0.0 contents and known issues |

## Licence and credits

Mozilla Public License 2.0 — see [LICENSE](LICENSE). Our code is MPL-2.0; the panel's firmware and system
app remain Cooler Master's; the protocol reverse-engineering we started from belongs to
[DeDaMrAzR](https://github.com/DeDaMrAzR/HAF700_EVO_Iris_LCD_control) (MPL-2.0) and its fork
[pol4rfuchs](https://github.com/pol4rfuchs/HAF700_EVO_Iris_LCD_control), and the media path came from
[Kyzcreig/haf700-lcd](https://github.com/Kyzcreig/haf700-lcd) (MIT). Full list in
[NOTICE.md](NOTICE.md). Not affiliated with Cooler Master.
