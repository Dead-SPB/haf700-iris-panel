# IRIS Panel — the round LCD of the Cooler Master HAF 700 EVO IRIS, properly

A Windows application (**one self-contained EXE, C#/.NET 8 + WPF**) plus a **reproducible patch of the
panel's own Android app**, for the 480×480 round display in the Cooler Master HAF 700 EVO IRIS case.

It does what the stock software does not:

- **live telemetry carousel** — CPU/GPU/RAM/fan/ping values plus the ring, driven by HWiNFO or an
  elevated LibreHardwareMonitor helper;
- **your own pictures and animation on the panel** — uploaded as files and shown without the 27-second
  start-up video;
- **the circle actually respected** — every asset is fitted to the visible circle and the mask is baked
  into the frame, because the panel firmware never masks video;
- **the backlight obeyed** — the display goes dark when the PC is off, asleep or the app is closed,
  and lights up the moment a live client connects (stock firmware kept it lit all night);
- **the ring art replaced** — 257 images inside the stock APK (dial, ring, masks) can be edited and
  written back;
- **it behaves on shutdown** — no `adb.exe … 0xc0000142` error window when Windows logs off;
- three UI languages (Russian, English, German), light and dark themes, tray icon, autostart.

This repository is a **standalone implementation**. It builds on the reverse-engineering of
[DeDaMrAzR/HAF700_EVO_Iris_LCD_control](https://github.com/DeDaMrAzR/HAF700_EVO_Iris_LCD_control)
(and its fork [pol4rfuchs](https://github.com/pol4rfuchs/HAF700_EVO_Iris_LCD_control)) and on
[Kyzcreig/haf700-lcd](https://github.com/Kyzcreig/haf700-lcd); see [NOTICE.md](NOTICE.md).

---

## The application

Session running, panel answering its own requests; the same window in German and Russian (the UI has
three languages, and switching it rebuilds every label, including the tray menu and the log):

| English | Deutsch | Русский |
|---|---|---|
| ![English UI](docs/img/ui-en.png) | ![German UI](docs/img/ui-de.png) | ![Russian UI](docs/img/ui-ru.png) |

Captured by the application itself (`IRIS.exe --winsnap out.png`) from build v0.0.50 — the v1.0.0 UI is
the same except for the version in the caption. No photo of the real glass is included yet: the panel
photographs are still to be taken.

---

## Does it really work? How we know

Every claim in these docs is tagged with the level of evidence it rests on:

| Level | What it means |
|---|---|
| `SRC` | read out of the decompiled stock APK or a donor's source — a claim, not a fact |
| `TCP` | observed on the wire: we sent something and the panel answered |
| `PREF` | read back from the panel's own stored state (`shared_prefs/magic.xml`) |
| `UI` | seen in the application window (machine-checked with UI Automation) |
| `SHOT` | seen in an `screencap` of the panel, or measured on that image |
| `EYE` | seen by a human on the real glass, usually with a photo |

Nothing in these docs moves to `SHOT`/`EYE` without an artefact. The application ships with **190 unit
tests** and a set of self-check switches (`--uicheck`, `--langcheck`, `--themetest`, `--traycheck`,
`--winsnap`, `--endcheck`, …) so that interface and metric claims can be re-verified by a machine
instead of by eyeballing a screen. See [docs/VERIFYING.md](docs/VERIFYING.md).

---

## Requirements

- Windows 10 21H2+ or Windows 11, x64.
- The panel connected to an internal USB header (it enumerates as a `2516:01c1` composite device;
  interface 1 is ADB). Cooler Master MasterPlus+ is **not** required and must not be running while
  this app is — the panel serves **one** TCP client at a time.
- To build: .NET SDK 8 or newer (tested with SDK 11.0.101). To rebuild the APK: JDK 17+ and Python 3.
- The panel is rooted from the factory (`adb shell id` → `uid=0(root)`, `su` present).

## Quick start

```powershell
# 1. sidecars (adb.exe, ffmpeg.exe)
./fetch-runtime.ps1

# 2. build and test (tests do not need a panel)
dotnet build IrisPanel.sln -c Release
dotnet test  IrisPanel.sln -c Release

# 3. check the panel is reachable and talk to it
runtime\adb.exe devices -l
dotnet run --project tools/IrisCli -c Release -- info
dotnet run --project tools/IrisCli -c Release -- screenshot panel.png

# 4. run the app
dotnet run --project src/IrisPanel -c Release

# 5. release build: one self-contained EXE + runtime + licences
./tools/publish.ps1 -Version "v1.0.0"
```

To make the panel actually behave the way this project describes (backlight following the PC,
heartbeat, your own media), patch its system app once — see
[docs/PANEL-APK.md](docs/PANEL-APK.md). Start from a **factory** panel; the whole chain is scripted.

## What is in here

| Path | Contents |
|---|---|
| `src/IrisPanel/` | WPF application: window, tray, dialogs, themes, localisation |
| `src/IrisPanel.Core/` | panel protocol, transport, `currentType` codec, carousel, `CircleFit`, ffmpeg arguments |
| `src/IrisPanel.Sensors/` | sensor sources: HWiNFO shared memory, LibreHardwareMonitor client, demo |
| `src/IrisPanel.SensorsHost/` | the elevated `IrisSensors.exe` helper (UAC once) |
| `tools/IrisCli/` | command-line probes: `info`, `screenshot`, `raw`, `raw-frame`, `show`, `sweep`, `restore`, … |
| `tools/apk-patch/` | the stock-APK patch: smali sources, patcher, `build.ps1`, `install.ps1` |
| `tools/*.py` | audit and measurement scripts (localisation, log strings, themes, PowerShell syntax, circle geometry from photos) |
| `tests/` | 190 xUnit tests + test media and their licences |
| `docs/` | the English documentation set (this is the part written for you) |
| `licenses/` | licence texts of everything we ship or link |

Code comments are in Russian; documentation is in English. The UI strings live in one table
(`src/IrisPanel.Core/Tooling/Texts.cs`) with Russian as the key language, and an audit script keeps the
translations complete — so the comments and string keys stay where they are.

## Documentation

| Document | What it answers |
|---|---|
| [docs/HARDWARE.md](docs/HARDWARE.md) | what this display module actually is: ODM, SoC, Android build, panel driver, geometry, backlight sysfs, why there is no battery |
| [docs/PROTOCOL.md](docs/PROTOCOL.md) | the TCP 9900 protocol: framing, commands, the 24-byte mode body, mode table, ring behaviour, what the protocol cannot tell you |
| [docs/PANEL-APK.md](docs/PANEL-APK.md) | **the from-factory path**: pull the stock APK, patch it with our scripts, install it safely, verify, and revert |
| [docs/BUILD-AND-RUN.md](docs/BUILD-AND-RUN.md) | building, publishing, configuration file, sensor sources, first session |
| [docs/FEATURES.md](docs/FEATURES.md) | what the application does: slots, carousel, pulled vs timed mode, media, dial art, backlight, tray, themes, languages |
| [docs/SENSORS.md](docs/SENSORS.md) | telemetry sources, what UAC really buys you, identifier stability |
| [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md) | panel not visible, dead 9900 port, dark screen, ring degradation, crashes, bricked APK and how we recovered |
| [docs/VERIFYING.md](docs/VERIFYING.md) | the self-check switches and audit scripts: how to prove a claim without looking at the screen |
| [RELEASE-NOTES.md](RELEASE-NOTES.md) | v1.0.0: what this first public release contains |

## Known limits (we do not hide them)

- The panel's own state **cannot be read back over the protocol**: `sendall` succeeding does not mean
  the picture changed. We verify with `screencap` (which does not capture the video plane) and photos.
- The ring has **three discrete speeds**, not a proportional one; long live sessions degrade it, and we
  work around it with a reset frame every 10 minutes.
- One TCP connection on port 9900: two instances of anything (ours or MasterPlus+) will fight.
- Only one panel revision is confirmed — ours. Other MagicBox revisions are untested.
- A static image left on the panel forever risks burn-in; the app warns, it does not forbid.
- The panel's built-in `uptime` command lies; measure `/proc/uptime`.

## Licence

Mozilla Public License 2.0 (see [LICENSE](LICENSE)) for the code in this repository. Third-party
components, the Cooler Master firmware we patch, and the donor projects we learned from are listed in
[NOTICE.md](NOTICE.md).
