# Release notes — v1.0.0 (first public build)

Everything below was exercised on one real Cooler Master HAF 700 EVO IRIS panel and one Windows 11 x64
host. Where a claim is weaker than that, it says so.

## v1.0.2 - our own adb server, and no more frozen watchdog

- The panel link now uses **our own adb server on port 5038** (every command goes as
  `adb -P 5038 ...`). On 5037 everybody else lives: on the author's machine `C:\adb\adb.exe`
  (platform-tools 36.0.0) sits in PATH while the release ships 37.0.3 - a client of another version
  kills the "foreign" server and starts its own, the device list went empty, and our watchdog answered
  by running `adb kill-server`, which itself crashed `adb.exe` with 0xc0000409 (Windows Error
  Reporting records on 01.01 17:19:10). On a private port nobody can evict us.
- Watchdog recovery is now a ladder: idempotent `adb start-server` first, and `kill-server` only if the
  device still did not appear. Previously `kill-server` was always the first move.
- Fixed a hang in our adb wrapper: `adb devices`/`start-server` fork an adb *server*, and that server
  inherits the redirected pipes, so EOF on stdout may never come - `WaitForExit()` and `Dispose()` then
  waited forever (a test run froze completely). We now wait for the client process with a timeout, take
  whatever the pipes gave us, and never block on the forked server's handles.
- The watchdog message about a foreign adb is no longer an accusation but information: it names the
  other adb and states that we listen on 5038.
- Tests: 196 (4 new: port is ours, every command carries `-P`, an explicit `-P` is not overridden, the
  server on our port answers and returns its output).

## v1.0.1 — the shutdown error window is gone

- Fixed: at every Windows shutdown the screen showed `adb.exe - Application Error (0xc0000142)`.
  v1.0.0 already refused to start `adb.exe` once our own session-end handler ran, but the spawn often
  left a moment **earlier** than the handler: the photo of the dialog (29.12, 01:55:22) matches the log
  line "system is shutting down" at exactly 01:55:22. A process born while the session is being torn
  down cannot initialise its DLLs, and Windows shows that dialog.
- Now the gate consults the flag Windows itself raises (`GetSystemMetrics(SM_SHUTTINGDOWN)`, nonzero as
  soon as a shutdown or logoff starts), plus a second check immediately before `Process.Start`. The same
  guard covers every other child we spawn: `ffmpeg.exe` and the elevated `IrisSensors.exe` helper (a UAC
  prompt during shutdown would just hang).
- Fixed: `--endcheck` never reached the shutdown handler. In a self-check run the window-visibility flag
  is set from the start and the handler returned early, so the check only proved the gate and the process
  stayed alive with the gate raised. Now it runs the whole path: gate line, "system is shutting down",
  session and watchdog stopped, process exits in ~20 s. Expected lines are in `docs/VERIFYING.md`.
- Tests: 192 (2 new for the shutdown guard).

## Application (Windows, one self-contained EXE)

- Live telemetry carousel on the round display: sensor / media / text / clock slots, ring thresholds and
  styles, per-slot disposition (rotation, "only this screen", hidden).
- **Pulled mode** as the default: the panel asks, the app answers (≈30 answers/min observed). Timed mode
  kept for experiments.
- Own pictures, GIFs and video on the panel: ffmpeg 480×480 H.264 baseline 25 fps, upload into the
  panel's library with correct ownership/permissions, shown with a `mode=17` frame — no app restart, no
  27-second start animation.
- `CircleFit`: circular mask baked into the frame, because the firmware does not mask video.
- Backlight policy with the patched panel app: dark when no client, lit while a heartbeat client answers,
  level remembered (`0xFA`), heartbeat `0x19` every 5 s, silence > 10 s counts as gone.
- Dial and ring art editor: 257 images inside the system APK, preview before/after, apply and revert.
- UI: three languages (ru/en/de), light/dark themes applied before the first window, tray icon with
  translated menu and version in the tooltip, autostart with Windows, one instance, structured log
  (localised) and `crash.log`.
- Shutdown safety: no more `adb.exe … 0xc0000142` error window at logoff or shutdown (spawn gate plus
  `SessionEnding`/`ProcessExit` handling); the window does not hide into the tray while Windows is
  ending the session. Checkable with `--endcheck`.
- Version is shown where it helps: window caption `IRIS Panel v1.0.0 — Cooler Master HAF 700 EVO` and the
  tray tooltip; the EXE carries the version in `FileVersion`/`ProductVersion`/`FileDescription`.
- Machine-verifiable UI: `--winsnap`, `--uicheck`, `--langcheck`, `--themetest`, `--traycheck`,
  `--editslot`, `--showdialog`, `--showscreen`, `--dialwindow`, `--dialfit`, `--ringlook`, `--endcheck`, `--shots`.

## Panel APK patch

- Reproducible pipeline from a factory APK: disassemble → patch smali (three hooks + a helper class in
  `classes2.dex`) → rebuild **dex only** → re-sign. Resources stay byte-identical.
- Install with backup, `remount /system`, **size+md5 verified push** with retries, reboot, then automatic
  behaviour checks; `-Restore` returns the stock app.
- Behaviour now measured: boot without a client → `brightness 0`; client connects → 204; client closes →
  0. Logcat: `I/IrisBL 204` → `I/IrisBL 0`.

## Tooling

- 190 unit tests (frame codec including the `body_len = 24 + len(name)` rule, circle fit, carousel
  planning, slot settings migration, heartbeat rules, ADB shutdown gate, version labelling).
- Source audits: `loc_check.py` (490 keys, 317 code strings + 203 XAML strings, 0 untranslated),
  `log_scan.py` (0), `theme_check.py` (0), `ps1_check.py` (8 scripts, 0 problems).
- `tools/IrisCli` probes: `info`, `status`, `raw`, `raw-send`, `raw-frame`, `sweep`, `live`, `show`,
  `sensors`, `screenshot`, `pull`, `pulled`, `media`, `restore`, `calibrate`, `timesync`, `hwinfo-shm`,
  `watchdog`.

## Known issues in this release

- Panel state cannot be read back; `screencap` misses the video plane → verification uses photos.
- The ring slows down in long sessions; we send a reset frame every 10 minutes (workaround, 24-hour
  confirmation still open).
- Case-fan modes 9–13 are not mapped to physical headers on our board.
- HWiNFO Free stops serving shared memory after ≈12 h.
- Only our panel revision is tested. The 12-slot limit and "one client on 9900" are firm.
- The 300 s media loop and the burn-in soak are unfinished.
