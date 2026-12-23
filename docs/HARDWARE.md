# What the display module actually is

Measured on our own case; every row carries its evidence level.

## Identity

| Fact | Value | Level |
|---|---|---|
| The module is a small Android computer, not a dumb LCD | hangs on the case's internal USB header as a composite `2516:01c1`; interface 1 is ADB (class `0xFF`/`0x42`/`0x01`) | `TCP` |
| SoC | RDA8810, `ro.product.device=etau`, kernel 3.10.62, `mem=236M` on the cmdline, `flash_if=normal emmc_id=86` | `TCP` |
| OS | Android 4.4.2 (KOT49H), system build dated 2022-01-05 | `TCP` |
| Root | available from the factory: `adb shell id` → `uid=0(root)`; `su` present; `com.koushikdutta.superuser` and `com.rda.filemanager` installed | `TCP` |
| UI application | `com.magic.box` **1.3.16 / versionCode 83**, runs as HOME, UID `system` (1000) | `TCP` |
| Sidecar receiver | `pcdatareceiver` versionCode 19 | `TCP` |
| ODM of the module | Coolermicro (the vendor string in the firmware dump) | `SRC` |
| ADB serial | always `1234567890ABCDEF` | `TCP` |

## Panel

| Fact | Value | Level |
|---|---|---|
| Driver | `rgb_hx8369` → Himax **HX8369** controller on a parallel RGB bus | `TCP` (driver name), `SRC` (controller identity) |
| Mode | 480×480, RGB565; framebuffer is 480×960 (double height); 50 fps reported by `dumpsys display` | `TCP`+`SHOT` |
| Density | 120 dpi ⇒ the active circle is **4.0″ ≈ 101.6 mm** | `TCP` |
| Visible circle on the glass | centre ≈ (240, 240), radius ≈ 240 px; all four corners of the frame are outside the visible circle | `EYE`+`SHOT` (measured from a photo of a test pattern, `tools/measure_photo_circle.py`) |
| Framebuffer contents | `screencap` captures the Android UI (`FLAG_SECURE` set on the app window) but **does not capture the video plane** used by media mode 17 | `SHOT` |
| Display init sequence | present in the kernel image (`artifacts/panel-dump/dummy.bin`), i.e. in-tree, not in the app | `SRC` |

## Backlight

| Fact | Value | Level |
|---|---|---|
| Interface | `/sys/class/backlight/rda-backlight/brightness`, raw **0…255**; `max_brightness` = 255 | `TCP` |
| Factory "on" level on this panel | **204**, not 255 | `TCP` |
| Who can write it | anything running as `system` — the stock app itself, no root needed | `TCP` |
| Stock policy | lit at boot, and the connection watchdog fell back to lit when no client was connected → the display stayed on 24/7 while the PC slept (measured 22 h 36 min) | `TCP`+`EYE` |
| Our policy (patched APK) | lit only while a client is connected and answering; silence > 10 s or no client → 0 | `TCP`+`EYE` |
| Command `0xFA` (ours, not in stock firmware) | sets the level and makes it the remembered "on" level | `PREF` |

## Power and battery

There is **no battery in the module**. `dumpsys battery` and `/sys/class/power_supply/battery` report a
phantom gauge of the power rail; do not build logic on them. `adb shell uptime` on the panel also lies —
read `/proc/uptime` instead. (`TCP`)

## Storage

`/data` is 308 МБ (4096-byte × 78936 blocks, which matches both `0xF0 QUERY_SPACE` and `df /data`), with
≈287 МБ free. The media library lives in `/data/data/com.magic.box/files/`; files must be owned by
`system:system` with mode `600` for the stock app to accept them. `TCP`

## What we deliberately did not chase

- A datasheet for the HX8369 variant: the init sequence is in the kernel image, and we extracted it
  rather than guessing timings.
- The second MagicBox revision / other cases with the same board — untested.
- Replacing the module with an ESP32-S3 and a round 480×480 "3SPI+RGB" panel: evaluated, not built.
  A 16-bit RGB bus fits the pin count, 18-bit is a squeeze; one 480×480 RGB565 frame is 450 KiB so
  PSRAM is mandatory; pixel clock 4–8 МГц is enough for a slow carousel; USB-CDC plus JPEG streaming
  replaces the Android stack — and the stock video path (H.264 in the firmware) is lost.
