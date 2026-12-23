IRIS Panel — the round LCD of the Cooler Master HAF 700 EVO IRIS
================================================================

What this is
------------
One program (IRIS.exe) that drives the round display in your case: a carousel of live sensors
(CPU/GPU/RAM/fans/ping), your own pictures and video, the panel's own clock. The display goes dark
when nothing is connected and lights up as soon as this program talks to it.

Documentation, sources and the panel patch live in the repository:
https://github.com/Dead-SPB/haf700-iris-panel
Read docs/PANEL-APK.md before you touch the panel's system app.

Read this before you start
--------------------------
* You are changing your case's display module: it is a small Android computer with factory root.
  Installing the patched system app rewrites /system/priv-app/app_pd12.apk. That is your decision
  and your risk; the install script keeps a copy of the stock app and can restore it.
* Cooler Master's MasterPlus+ must NOT run at the same time: the panel serves one client.
* A static picture left on the panel for days can burn in. The program warns, it does not forbid.
* Not affiliated with Cooler Master. No warranty of any kind (MPL-2.0 "as is").

First run
---------
1. Unpack this archive wherever you like (for example C:\IRIS). It runs from that folder.
2. The panel must be connected to an internal USB header and powered on.
3. Sensors: either
     - HWiNFO running with Remote Data Sharing enabled (it serves http://127.0.0.1:60000/json.json), or
     - no HWiNFO at all: then start the elevated helper once
       (IrisSensors.exe is asked for by the program; UAC once) — that is LibreHardwareMonitor,
       and without administrator rights CPU temperatures and fans are missing.
   Without any sensor source the program still runs; those slots show "--".
4. Start IRIS.exe. Keep these three options on (they are on by default):
     "start session on launch"  — the display starts living without pressing anything;
     "watch the panel"          — every minute: if the panel's app hung or its port disappeared,
                                  the program restarts it;
     "start with Windows"       — the program launches at logon (no administrator rights needed).
5. The window caption shows the version, e.g. "IRIS Panel v1.0.0 — Cooler Master HAF 700 EVO".

How to tell it is really working
--------------------------------
Open the log file logs\iris-YYYY-MM-DD.log (its language follows the UI language). Healthy start:

  session raised ...
  start: the panel requests data itself (pulled mode, read step 1000 ms)
  panel clock: synchronized; ...
  in the last minute: panel answers 30

If you see "session raised WITHOUT sensors", HWiNFO is not serving data — that is not a crash.
The screen itself can be captured: menu / "Screenshot" or from the repository
  dotnet run --project tools/IrisCli -c Release -- screenshot panel.png
Note: that capture shows the Android UI plane; the video plane is not captured — trust your eyes there.

Files in this archive
---------------------
IRIS.exe             the application (self-contained, nothing to install)
runtime\adb.exe      Android platform tools used to reach the panel
runtime\ffmpeg.exe   transcoder for your pictures/video
runtime\app_pd12.iris.apk   our patched panel system app (install it with tools/apk-patch/install.ps1
                            from a checkout of the repository — that script backs up the stock app,
                            verifies the copy and can revert everything)
calibration.json     the measured circle geometry of THIS panel revision
licenses\            licence texts of everything shipped here
SHA256SUMS.txt       checksums of these files

To revert the panel to factory state
-----------------------------------
Run, from a checkout of the repository with the panel connected:
  ./tools/apk-patch/install.ps1 -Restore
It puts back the copy of the stock app it made during install and reboots the panel
(about two minutes, with the stock ~27 s start animation).
