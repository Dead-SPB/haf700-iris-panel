# Patching the panel's system app — from a factory panel to ours and back

The stock app on the panel (`com.magic.box`, a HOME application at
`/system/priv-app/app_pd12.apk`) keeps the backlight at its boot level forever: the display stayed lit
for 22 h 36 min over a sleeping PC because its connection watchdog fell back to "lit" when no client
was connected. Everything else we change on the panel is a consequence of that: the display should obey
the PC.

This is the whole procedure, scripted. It assumes a **factory** panel: never rooted by hand, stock APK,
stock resources.

## 0. What you need

```powershell
runtime\adb.exe devices -l          # panel: serial 1234567890ABCDEF
runtime\adb.exe shell id            # uid=0(root) — root is there from the factory
java -version                       # JDK 17+ (apktool needs it)
python --version                    # 3.x, for the patcher
```

If the panel is not in the list: reseat the internal USB cable, check that the `2516:01c1` interface is
bound to WinUSB/ADB Device, or reset the panel through its pinhole (hold 5 s until the screen goes
dark). See [docs/TROUBLESHOOTING.md](TROUBLESHOOTING.md).

## 1. Take the stock APK and record it

```powershell
New-Item -ItemType Directory -Force artifacts\apk | Out-Null
runtime\adb.exe -s 1234567890ABCDEF pull /system/priv-app/app_pd12.apk artifacts\apk\app_pd12.apk
Get-FileHash artifacts\apk\app_pd12.apk -Algorithm MD5
```

On our panel this file is 25.9 МБ and the app is version **1.3.16, versionCode 83**
(`adb shell dumpsys package com.magic.box`). Keep the hash: the patch below must produce a file that
differs **only** in `classes.dex`/`classes2.dex` and the signature.

## 2. Build the patched APK

```powershell
./tools/experiments/experiments/apk-patch/build.ps1
```

The chain (all of it in `build.ps1`, nothing manual):

1. `apktool.jar` 2.10.0 is downloaded into `tools/vendor/` if it is not there;
2. `apktool d` disassembles `artifacts/apk/app_pd12.apk` into `artifacts/apk-work/magicbox`
   — the tree is always disassembled fresh, because `apktool d -f` does **not** overwrite already
   patched `.smali` files and a stale hook silently survives a code change;
3. `tools/experiments/experiments/apk-patch/patch_smali.py` inserts our hooks (see §3);
4. `apktool b` compiles the dex files;
5. `tools/experiments/experiments/apk_repack.py` copies **only** `classes.dex` and `classes2.dex` back into the original APK,
   so resources stay byte-for-byte identical — apktool's own resource rebuild moves bitmaps between
   density folders and changes the start-up animation;
6. `keytool` + `jarsigner` sign it with `SHA256withRSA` (Android 4.4 accepts a v1-only signature).

Result: `artifacts/apk-work/app_pd12.iris.apk` (≈28 МБ). If `apktool` prints `Could not smali file` or
`Invalid register`, the script **stops**: it once produced an APK carrying a *foreign* `classes.dex`,
and the panel then behaved "like before, only strange".

Known smali traps we hit (each cost an install cycle):

- in a method with `.locals 17`, parameters live in `v17…v20`, and `array-length`/`aget-byte` have no
  `/range` form — copy the arguments down with `move-object/from16` first;
- `aget-byte` is **signed**: `0xFA` reads as −6, so comparing with `0xfa` never matches — mask with
  `and-int/lit16 v0, v0, 0xff`;
- `cmd.exe` truncates a command line around 8 КБ: 130 `-Res "…"` pairs silently vanished, and a stale
  log made the failure look like "exit code 1 after success". Use `-ResFile artifacts/apk-work/res-pairs.txt`.

## 3. What the patch does

| Hook | Where | Behaviour after the patch |
|---|---|---|
| backlight follows the link | `LinkPolicy$Watch` | lit **only** while a client is connected *and* answering; no client, or silence longer than 10 s → `brightness 0`. Before: the no-client branch returned 255 and the panel burned all night |
| own command `0xFA` | `SplashActivity.handlerCommand` | a one-byte level 0…255 sets the backlight through `LinkPolicy.level`; the chosen level becomes the "on" level, so after a link drop the panel returns to *your* level, not the factory 204 |
| `BacklightUtil` | new class in `classes2.dex` | writes `/sys/class/backlight/rda-backlight/brightness` (MagicBox runs as `system`, so no root is needed for the sysfs write) |

The PC application pairs with this by sending a heartbeat (`0x19` every 5 s) — see
`src/IrisPanel.Sensors/Live/PanelHeartbeat.cs`.

## 4. Install it

```powershell
./tools/experiments/experiments/apk-patch/install.ps1
```

`install.ps1`: backs the stock APK up to `/data/local/tmp/app_pd12.apk.orig` → remounts `/system`
read-write (ubifs) → pushes the patched APK **with size and md5 verification, up to three retries** →
replaces `/system/priv-app/app_pd12.apk` → reboots the panel (ADB comes back only after the ≈27 s
start-up video) → verifies the behaviour it promised: `brightness 0` with no client, a level with a
client connected, `0` again after the client disconnects.

Why the verification is paranoid: `adb push` once silently truncated a 27.4 МБ APK to 9.6 МБ, the panel
rebooted onto the broken file and the ring "just broke". Size+md5 after every push is now mandatory.

## 5. Revert

```powershell
./tools/experiments/experiments/apk-patch/install.ps1 -Restore     # puts app_pd12.apk.orig back and reboots
```

Or restore the file you pulled in step 1 by hand with the same push-verify-remount dance.

## 6. Level of proof

Everything in this document is `TCP` + `SHOT` + `EYE` on our own panel: the installed patched APK had
md5 `88016858baea7bcfc597dc7540f966cd` (28 418 416 Б) and differed from the v0.0.46 build only in
`classes2.dex` and the signature; logcat showed `I/IrisBL 204` when the client connected and
`I/IrisBL 0` when it closed.
