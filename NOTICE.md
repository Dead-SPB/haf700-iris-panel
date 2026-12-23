# Notice — where this came from, and what is inside it

## What we learned from others

| Source | Licence | What it gave us |
|---|---|---|
| [DeDaMrAzR/HAF700_EVO_Iris_LCD_control](https://github.com/DeDaMrAzR/HAF700_EVO_Iris_LCD_control) — including its `protocol.md` | **MPL-2.0** | the first public reverse-engineering of the panel: frame framing, `0x12`/`0x15` bodies, mode table, ACK behaviour, start/shutdown animations. Our implementation is independent C#, but the protocol knowledge is theirs and the frame layout they documented is what we verified on our own hardware |
| [pol4rfuchs/HAF700_EVO_Iris_LCD_control](https://github.com/pol4rfuchs/HAF700_EVO_Iris_LCD_control) (fork of the above) | **MPL-2.0** | carousel/threshold and colour practice, the ring-degradation workaround (reset frame mode 5 / value 25), `docs/extra-modes.md` |
| [Kyzcreig/haf700-lcd](https://github.com/Kyzcreig/haf700-lcd) | **MIT** | the path to *our own* content on the panel: 480×480 H.264 25 fps transcode, `adb push` + ownership/permissions in `files/`, `currentType` editing, `restore`, `screencap` verification |
| Cooler Master | proprietary | the firmware and the system app `com.magic.box` (`/system/priv-app/app_pd12.apk`) that we disassemble, patch and, in our releases, redistribute for convenience. It remains Cooler Master's work |

If you copy the protocol tables into your own project, keep the MPL-2.0 notice for those files and credit
the two donor repositories — as we do.

## Software we ship or link

| Component | Licence | How it is used |
|---|---|---|
| Android platform-tools (`adb.exe`) | Apache-2.0 | downloaded into `runtime/` by `fetch-runtime.ps1`, shipped in the release ZIP as a sidecar |
| FFmpeg (`ffmpeg.exe`, GPL build) | GPL-3.0+ | downloaded the same way; used as a separate process for transcoding |
| `apktool` 2.10.0 | Apache-2.0 | downloaded into `tools/vendor/` when missing; used to disassemble and rebuild the panel APK |
| LibreHardwareMonitorLib 0.9.6 | MPL-2.0 | NuGet dependency of the elevated sensor helper |
| xUnit | MIT | test framework |
| .NET 8 / WPF / Windows Forms | MIT (dotnet) | the application itself; `NotifyIcon` comes from Windows Forms |
| test media in `tests/media/` | per-file notices in that folder | fixtures for the media pipeline |

Licence texts are in `licenses/`; `LICENSE` at the repository root is MPL-2.0 and applies to our code.

## The panel's own data

Reading and writing `/data/data/com.magic.box/…` and `/system/priv-app/app_pd12.apk` needs root, which
this module exposes from the factory. Patching the system app is a modification of your hardware:
`install.ps1` always keeps a copy of the stock APK (`/data/local/tmp/app_pd12.apk.orig`) and `-Restore`
puts it back. Anything else you write into `files/` or `magic.xml` should be backed up by you.

## Not affiliated

Not affiliated with Cooler Master. Model names and product names are the property of their owners.
