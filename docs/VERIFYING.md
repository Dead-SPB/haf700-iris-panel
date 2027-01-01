# Verifying a claim without looking at the screen

The project keeps a rule: a claim about the panel does not enter code or documentation until it is
proven at the `SHOT` or `EYE` level, and an interface claim is proven by a machine run, not by a
screenshot someone liked.

## Evidence levels

`TCP` < `PREF` < `UI` < `SHOT` < `EYE` — see the table in `README.md`. Each level has its instrument:

| Level | Instrument |
|---|---|
| `TCP` | `tools/IrisCli` — `info`, `status`, `raw <hex>`, `raw-frame <mode> <value>`, `sweep`, `live`, `watchdog` |
| `PREF` | `IrisCli pull` — read `/data/data/com.magic.box/shared_prefs/magic.xml` and diff it |
| `UI` | the `--*check` switches below, driving the real WPF tree |
| `SHOT` | `IrisCli screenshot out.png` (Android UI plane), photos for the video plane |
| `EYE` | human confirmation on the glass |

## Self-check switches (the application, no mouse needed)

```powershell
IRIS.exe --winsnap window.png    # render the window to PNG, exit
IRIS.exe --shots shots           # one run: shots-ru/en/de.png + shots-report.txt with the real
                                 # caption of the start button and the status line per language
IRIS.exe --uicheck report.txt    # build 15 dialog variants, check slot persistence
IRIS.exe --langcheck report.txt  # walk all three languages, look for overlaps/clipping
IRIS.exe --themetest report.txt  # light/dark palette sanity
IRIS.exe --traycheck report.txt  # tray menu labels and tooltip, all languages
IRIS.exe --dialwindow / --dialfit / --ringlook / --editslot / --showdialog / --showscreen
IRIS.exe --endcheck              # the whole shutdown path without rebooting the PC. Must print
                                 # two lines in logs/: "shutdown gate: before code 0, after code -3
                                 # (no process was created)" and "system is shutting down (check):
                                 # stopping session and watchdog"; then the process must exit in ~20 s.
                                 # Needs the session running - run it on a copy of your settings.
```

Any of these flags also keeps the window visible (a normal launch hides it into the tray), so a visual
check is always possible afterwards.

## Why this discipline exists

Because the panel lies in three specific ways:

- `screencap` does not contain the video plane, so a media screen can look black in a capture and be
  fine on the glass;
- the protocol cannot report the current screen — a successful frame send says nothing;
- the module's `uptime` is wrong; read `/proc/uptime`.

And because our own tooling lied twice: `adb push` truncated a system APK, and apktool produced an APK
with a foreign `classes.dex` after a smali error. Both are now checked mechanically (md5 after push,
hard failure on smali errors).

## Test suite

`dotnet test` runs 190 tests without hardware: frame codec (including the `body_len = 24 + len(name)`
rule), circle fitting, carousel planning, slot settings migration (clock kind), localisation coverage,
version labelling, the ADB shutdown gate, heartbeat rules.

## Audits of the sources

```powershell
python tools/loc_check.py    # 490 keys; every UI string in code and XAML must have ru/en/de
python tools/log_scan.py     # no untranslated log strings
python tools/theme_check.py  # no hard-coded colours
python tools/ps1_check.py    # PowerShell parses; BOM preserved
```
