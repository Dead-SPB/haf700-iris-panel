# Telemetry sources

Three sources feed the panel; the application can also mix them.

| Source | How | Privileges | What it gives |
|---|---|---|---|
| **HWiNFO + Remote Data Sharing** | HTTP/JSON from `http://127.0.0.1:60000/json.json` (`HwinfoSensorSource`) | none | whatever HWiNFO sees; the usual choice, since HWiNFO is already running on most rigs |
| **LibreHardwareMonitor helper** | `IrisSensors.exe` (project `IrisPanel.SensorsHost`) speaks a small TCP protocol to `LhmSensorSource` | UAC once, when elevated | CPU temperatures/clocks, SuperIO fan and voltage sensors |
| **demo** | synthetic values | none | for UI work without hardware |
| composite | HWiNFO first, helper fills the gaps | as above | status `Partial` when one of them is missing |

## What elevation actually changes (measured, `TCP`)

Running the helper **without** administrator rights still enumerates ~126 sensors but yields **no CPU
temperatures, no CPU clocks and no SuperIO devices**. With elevation they appear. This is the only
reason for the UAC prompt.

## HWiNFO specifics

- The **free** version stops serving shared memory some 12 hours after start; if values freeze, restart
  HWiNFO (or use the helper).
- If the log says *"session raised WITHOUT sensors"*, HWiNFO is not running with Remote Data Sharing on
  port 60000 — not a crash: sensor slots render `--`.
- Sensor identity across runs: the app stores a mapping of "canonical id → HWiNFO sensor id"
  (`SensorMappingStore`), because vendor ids shift between HWiNFO versions. Canonical ids are what the
  slot table and the panel modes speak.

## Canonical ids → panel modes

The panel has a fixed mode table (`docs/PROTOCOL.md` §5), so the mapping is explicit: CPU °C → mode 3,
GPU °C → 4, CPU load → 5, GPU load → 6, RAM load → 7, CPU fan → 8, case fans → 9…13 (which physical
header is which fan is **not** determined on our board), ping → 14, CPU/GPU frequency → 1/2, clock → 16.
Unknown or missing sensors become `--` through mode 18.

## Debugging

```powershell
dotnet run --project src/IrisPanel.SensorsHost -- --once      # one snapshot to console, no UAC
dotnet run --project src/IrisPanel.SensorsHost -- --serve     # the helper as a server
dotnet run --project tools/IrisCli -c Release -- sensors --source hwinfo
dotnet run --project tools/IrisCli -c Release -- sensors --source composite
dotnet run --project tools/IrisCli -c Release -- raw-frame 3 55   # one frame, no carousel
dotnet run --project tools/IrisCli -c Release -- screenshot panel.png
```

The last two close the loop the honest way: the value we read, the frame we sent, and the pixels that
came back.
