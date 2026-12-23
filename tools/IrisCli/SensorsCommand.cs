using System.Globalization;
using IrisPanel.Core.Protocol;
using IrisPanel.Core.Tooling;
using IrisPanel.Sensors;

namespace IrisCli;

/// <summary>
/// M3 — диагностика датчиков: что источник видит, как это легло в режимы панели 1–8, и какой кадр
/// получился. Железа не требует: `--source demo` работает всегда, `--source lhm` — если поднят
/// IrisSensors.exe (он может быть поднят без UAC, но тогда не будет температур/частот CPU).
/// </summary>
public static class SensorsCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var o = Options.Parse(args);
        var r = new Report();
        r.Line($"IrisCli sensors — этап M3, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        var sourceKind = (o.Get("source") ?? "demo").ToLowerInvariant();
        ISensorSource Lhm() => new LhmSensorSource(
            o.GetInt("port", LhmProtocol.DefaultPort),
            HelperPath(o),
            autoStart: !o.Has("no-autostart"),
            mappingFile: o.Get("mapping"));
        // HWiNFO: фабри сама решает — сначала общая память (работает без RDS), только если её нет
        // идём в HTTP на 60000
        ISensorSource Hwinfo() => SensorSources.Hwinfo(
            o.Get("url") ?? "http://127.0.0.1:60000/json.json",
            o.Get("hwinfo-mapping") ?? o.Get("mapping"));

        // composite = реальный рабочий вариант: LHM даёт GPU/память/вентиляторы контроллера СЖО,
        // HWiNFO — температуры и частоты CPU (на нашей машине LHM их не отдал даже с UAC).
        ISensorSource source = sourceKind switch
        {
            "demo" => new DemoSensorSource(),
            "lhm" => Lhm(),
            "hwinfo" => Hwinfo(),
            "composite" or "auto" => new CompositeSensorSource(Lhm(), Hwinfo()),
            var other => throw new ArgumentException(
                $"источник '{other}' неизвестен (demo|lhm|hwinfo|composite)"),
        };

        var status = await source.StartAsync(CancellationToken.None);
        r.Section($"1. источник '{source.Name}'");
        r.Kv("состояние", status.State + " — " + status.Message);
        if (status.Hint is not null) r.Note(status.Hint);
        if (status.State is SourceState.NotRunning or SourceState.Error)
        {
            await source.StopAsync();
            if (o.OutPath is not null) r.Line("отчёт: " + r.Save(o.OutPath));
            return 4;
        }

        var snap = await source.ReadAsync(CancellationToken.None);
        await source.StopAsync();

        r.Section($"2. что показал источник (снимок {snap.TakenAt:HH:mm:ss})");
        r.Kv("всего сенсоров", snap.Raw.Count);
        if (o.Has("all"))
        {
            var grep = (o.Get("grep") ?? "").ToLowerInvariant();
            foreach (var s in snap.Raw)
            {
                var line = $"  {s.Type,-12} {s.Hardware,-32} {s.Bus,-12} {s.Sensor,-26} {s.Value?.ToString("F2", CultureInfo.InvariantCulture) ?? "—"}";
                if (grep.Length == 0 || line.ToLowerInvariant().Contains(grep)) r.Line(line);
            }
        }
        var chosen = SensorSelection.Choose(snap.Raw).Chosen;
        foreach (var (id, raw) in chosen.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            r.Line($"  {id,-10} ← {raw.Type,-11} {raw.Hardware,-30} {raw.Sensor,-24} {raw.Value?.ToString("F2", CultureInfo.InvariantCulture) ?? "—"}");
        r.Kv("сопоставлено ID", $"{snap.Values.Count} из {SensorIds.All.Count}");
        var missed = SensorIds.All.Except(snap.Values.Keys).ToList();
        if (missed.Count > 0) r.Note("нет данных: " + string.Join(", ", missed));

        var modes = (o.Get("modes") ?? "1,2,3,4,5,6,7,8")
            .Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => byte.Parse(s)).Select(SlotConfig.ForMode).ToList();

        r.Section("3. маппинг в режимы панели");
        var plans = SensorMap.Build(snap, modes);
        foreach (var p in plans)
        {
            var live = IrisFrameBuilder.BuildLiveFrame(p.Frame);
            r.Line($"  слот режим {p.Mode,-2} {p.CanonicalId,-10} {(p.HasValue ? "есть" : "НЕТ")} → {IrisFrame.Hex(live)}");
            r.Line($"      {p.Note}");
        }

        if (o.Has("save-mapping") && snap.Raw.Count > 0)
        {
            var path = o.Get("mapping") ?? SensorMappingStore.DefaultFileName;
            SensorMappingStore.SaveFromSnapshot(path, snap);
            r.Note("маппинг сохранён: " + Path.GetFullPath(path));
        }

        if (o.Has("send"))
        {
            r.Section("4. отправка живых кадров 0x15 на панель");
            var adbPath = o.AdbPath ?? Adb.Locate();
            if (adbPath is null) { r.Note("adb.exe не найден"); return 2; }
            var adb = new Adb(adbPath);
            if (!await PanelChannel.EnsureForwardAsync(adb)) { r.Note("forward не создан"); return 3; }
            try
            {
                await using var ch = await PanelChannel.ConnectAsync();
                foreach (var p in plans)
                {
                    await ch.SendLiveAsync(p.Frame);
                    r.Line($"  отправлен режим {p.Frame.Mode} value={p.Frame.Value} ({p.CanonicalId})");
                    await Task.Delay(1200);
                }
                r.Note("помни: живые 0x15 ПЕРЕЗАПИСЫВАЮТ currentType — после теста верни исходный кадр" +
                       " (IrisCli raw-frame / raw 12 …), а в режиме «Постоянно» живые кадры не шлются.");
            }
            catch (Exception ex) { r.Note("TCP: " + ex.Message); }
            finally { await adb.RemoveForwardAsync(); }
        }

        if (o.OutPath is not null) r.Line("отчёт: " + r.Save(o.OutPath));
        return snap.Values.Count > 0 ? 0 : 5;
    }

    private static string? HelperPath(Options o)
    {
        if (o.Get("helper") is string h && File.Exists(h)) return Path.GetFullPath(h);
        foreach (var candidate in new[]
        {
            "src/IrisPanel.SensorsHost/bin/Release/net8.0-windows/IrisSensors.exe",
            "artifacts/publish/IrisSensors.exe",
        })
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        return null;
    }
}
