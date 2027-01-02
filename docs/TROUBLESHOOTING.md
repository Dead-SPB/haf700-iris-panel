# Troubleshooting

Everything here was actually hit and fixed on real hardware.

## Another program also uses adb

We do not share the usual adb server: every command we run is `adb -P 5038 ...`, so our server lives on
port 5038 and belongs to us alone. A phone tool, an emulator or Cooler Master's own software running
`adb` on the default 5037 cannot evict us, and we never kill their server. If a device disappears from
*their* `adb devices` right after they started, that is a fight between their own versions, not with us.
Our watchdog says so in the log: "another adb is in PATH (...) - we listen on port 5038, it cannot
silence us".

## Panel and ADB

| Symptom | Cause and cure |
|---|---|
| `adb devices` is empty | internal USB cable seated wrong, or the `2516:01c1` interface is not bound to WinUSB. Use the Android USB driver (the one from MasterPlus+ works). The panel enumerates as a composite device: the lighting part can be present while ADB is missing |
| panel shows only the start animation, no UI update | `com.magic.box` is HOME and restarts with a ≈27 s `res/raw/start.mp4` after any `am force-stop` or reboot. ADB itself may only appear after that video |
| only lighting, screen dead | hardware reset: pinhole on the module, hold 5 s until the glass goes dark; or `adb reboot` (≈2 min to come up, 27 s of animation) |
| `adb push` "succeeded" but the file is smaller | it happens: a 27.4 МБ APK arrived as 9.6 МБ and the panel booted onto a broken system app. Always verify size **and** md5 after a push (our `install.ps1` retries three times) |
| `adb shell` tools missing | this Android build has no `stat -c`, `awk strtonum`, etc. Use `ls -l` and parse |

## Port 9900

| Symptom | Cause and cure |
|---|---|
| connect succeeds but no answer, or the picture stops updating | the panel serves **one** client. MasterPlus+, a second copy of this app, or one of our CLI probes displaced you. Close them; `adb forward --list`, and `adb forward --remove tcp:18888` to clean up |
| forward exists, connection refused | the panel's app is not up yet (start video) or crashed. `adb shell dumpsys activity | findstr magic` and, if needed, reboot the panel |
| MagicBox crashes when playing video | reproduced conditions: rapid `show` switching between media; long continuous playback (36 min) did not crash. The app now avoids force-stop switching and uses mode-17 frames instead. One `SIGSEGV` in the Vivante driver was seen on 18.12 01:11 in the stock stack |

## Backlight

| Symptom | Cause and cure |
|---|---|
| display stays lit all night with the PC asleep | stock firmware: the watchdog's "no client" branch returns lit. Install the patched APK (`docs/PANEL-APK.md`) |
| display is dark and stays dark | expected with the patched APK when no client is connected. Start the application, or check the heartbeat log line |
| level returns to 204 after a link drop | 204 is this panel's factory level; with the patched app the level you set via `0xFA` becomes the remembered "on" level |
| `dumpsys battery` shows strange values | there is **no battery** in the module; that gauge is the power rail. Ignore it |

## Application

| Symptom | Cause and cure |
|---|---|
| `adb.exe … 0xc0000142` window at logoff/shutdown (fixed in v1.0.0) | the app kept spawning `adb.exe` while the session was already tearing down. Now `SystemEvents.SessionEnding` / `ProcessExit` close a spawn gate first (spawns return "no process"), then stop the session, heartbeat and tray. Check with `--endcheck` |
| two instances | a mutex keeps one; the second tells you and exits |
| UI in the wrong language after switching | data-bound labels are rebuilt on the language event, not only on button click — if you see a stale string, that path was broken; run `--langcheck` |
| the "Add to carousel"/"Only this screen" dialog does nothing | fixed in v1.0.0 series: an unknown mode threw inside the dialog and it silently returned nothing. It now reports the error in the dialog; `--uicheck` builds 15 dialog variants |
| carousel became empty after deleting rows | deleting now saves immediately and warns when the carousel is emptied |
| slots lost after editing settings | regression found through release logs: the language event fired on empty lists and rewrote `settings.json`. Subscribe after loading; keep a backup |
| PowerShell scripts fail on Cyrillic text | `powershell.exe` 5.1 needs the UTF-8 **BOM**; editors strip it. `python tools/ps1_check.py --fix` restores it |
| long `build.ps1 -Res "…"` argument list silently ignored | `cmd.exe` truncates around 8 КБ. Use `-ResFile` |
| a panel feature stopped working after "successful" APK build | apktool once emitted an APK with a foreign `classes.dex` after a smali error; `build.ps1` now fails on `Could not smali file`/`Invalid register`, and always re-disassembles the tree |

## Verifying instead of guessing

Do not trust `sendall`, do not trust a log line, do not trust the panel's `uptime`. Use
`docs/VERIFYING.md`: `screencap`, `IrisCli raw-frame`, the `--*check` switches, `/proc/uptime`.
