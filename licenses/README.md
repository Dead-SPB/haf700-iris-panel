# Тексты лицензий

Полные тексты скачивает `fetch-runtime.ps1` (или их кладут вручную):

| Файл | Кому относится | Канонический URL |
|---|---|---|
| `Apache-2.0.txt` | `adb.exe` (Android platform-tools), xUnit | https://www.apache.org/licenses/LICENSE-2.0.txt |
| `GPL-3.0.txt` | `ffmpeg.exe` (GPL build) | https://www.gnu.org/licenses/gpl-3.0.txt |
| `MPL-2.0.txt` | заимствования протокола у доноров #1/#2, LibreHardwareMonitorLib | https://www.mozilla.org/media/MPL/2.0/index.txt |
| `MIT.txt` | заимствования у донора #3 (Kyzcreig), SkiaSharp, H.NotifyIcon | https://opensource.org/license/mit |

Также в релиз кладём `FFMPEG-BUILD.txt` — вывод `ffmpeg -build_id -version` нашей сборки
(какие external-библиотеки входят в GPL-сборку).
