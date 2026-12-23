# What the application does

## Slots and the carousel

A slot is one entry of the rotation. Four kinds:

| Kind | What it is | Notes |
|---|---|---|
| sensor | one value from the sensor source, mapped to a panel mode (CPU °C → mode 3, and so on) | thresholds drive the ring |
| media | a picture, GIF or video of ours, uploaded to the panel | shown with mode 17 |
| text | a fixed line of text (mode 18, ≤ 40 ASCII) | logo/text screen |
| clock | the panel's own clock (mode 16) | a real slot kind, not a fake sensor id; old settings migrate |

The planner keeps the schedule; `LiveLoop`/`PulledLoop` push or answer. A slot with no matching sensor
is rendered as `--` (mode 18) instead of silently dropping. `SHOT`

Media assets are fitted with `CircleFit` using the measured geometry from `calibration.json`: the panel
does **not** mask video, so the circular mask must be baked into the frame. `SHOT`

## Media pipeline

ffmpeg transcodes to the panel's native expectation: 480×480, H.264 baseline, 25 fps. Measured sizes:
12 s of static content = 35 КБ, 8 s GIF = 22 КБ. Upload is `adb push` → `cp` into
`/data/data/com.magic.box/files/` → `chown system.system` → `chmod 600`, then a `0x12` frame with
`mode=17` and the file name (`<epoch>.mp4` is the only naming the firmware accepts). No app restart, no
27-second start video. `TCP`+`SHOT`

Files in `files/` are the panel's library; the app lists them through `0xF1` and never deletes what it
did not create.

## Backlight and the heartbeat

With the patched panel app (`docs/PANEL-APK.md`) the display:

- goes dark when nothing is connected (`brightness 0`), when the PC sleeps, or when the app is closed;
- lights up to the remembered level the moment a live client appears;
- keeps that level while the client answers the `0x19` heartbeat every 5 s; silence longer than 10 s is
  treated as gone.

The level can be set from the app (command `0xFA`); that level then becomes the "on" level. `PREF`

## Dial and ring art

The stock APK carries **257 replaceable images** (clock dial faces, ticks, hands, masks, ring pieces).
`DialArtWindow` lists them, previews "as in firmware" next to "as it will look" after fitting, and writes
them back through `build.ps1 -ResFile …`: apply on the panel, or revert to firmware. Art families are
recoloured together (`RingStyleApplier`), with a `keepLight` flag that preserves tick and hand pixels.

## Panel control from the UI

Screen now / show on this screen, orientation, ring style, time sync (zone applied to the panel clock),
delete our own media, and a status line with counters: requests, answers, frames, switches, reconnects.
Counters are counted where the work actually happens (`PulledLoop.StepAsync`), which is why they are
trustworthy in pulled mode.

## Shell behaviour

- one instance (mutex); a second launch tells you instead of stacking;
- tray icon with a translated menu, tooltip showing the version, and a balloon on minimising;
- autostart with Windows (a Start Menu link, no registry tricks);
- light and dark themes, applied before the first window exists (no flash);
- three UI languages; switching language rebuilds the whole UI, including data-bound labels, tray menu
  and the log;
- graceful end of session: on `SessionEnding`/`ProcessExit` the app stops spawning `adb.exe` (a gate
  returns "no process" instead of Windows error `0xc0000142`), stops the session and the heartbeat, then
  disposes the tray. The window does not hide into the tray during logoff;
- window caption and tray tooltip carry the build version (`IRIS Panel v1.0.0 …`).

## Machine-verifiable UI

Every interactive surface has a switch that exercises it without a mouse and writes a report:
`--uicheck`, `--langcheck`, `--themetest`, `--traycheck`, `--winsnap`, `--editslot`, `--showdialog`,
`--showscreen`, `--dialwindow`, `--dialfit`, `--ringlook`, `--endcheck`, `--shots`. Any of these also keeps the
window on screen instead of hiding it, so a screenshot (`SHOT`) is always possible.
