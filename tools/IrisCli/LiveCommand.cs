using System.Globalization;
using IrisPanel.Core.Protocol;
using IrisPanel.Core.Tooling;
using IrisPanel.Sensors;
using IrisPanel.Sensors.Carousel;
using IrisPanel.Sensors.Live;

namespace IrisCli;

/// <summary>
/// M6: прогон цикла живых кадров из консоли (то же, что будет делать GUI).
///   live --source demo|lhm|hwinfo|composite --slots "5:cpu.load:10,7:ram.load:10,18:текст"
///        [--seconds 30] [--interval 1000] [--dry] [--persistent]
/// Slots: `режим:сенсор:паузаС` — сенсорные слоты; `17:<имя>.mp4:паузаС` — медиа; `18:<текст>` — текст.
/// `--dry` ничего не отправляет (прокладка логики без железа), `--persistent` проверяет,
/// что при постоянном ассете кадров нет вообще.
/// </summary>
public static class LiveCommand
{
    private sealed class CliLink : IPanelLink
    {
        private readonly Adb? _adb;
        private PanelChannel? _ch;
        public bool Dry;
        public List<string> Sent = new();

        public CliLink(Adb? adb) => _adb = adb;

        public async Task<bool> EnsureConnectedAsync(CancellationToken ct = default)
        {
            if (Dry) return true;
            if (_ch is not null) return true;
            if (_adb is null || !await PanelChannel.EnsureForwardAsync(_adb)) return false;
            try { _ch = await PanelChannel.ConnectAsync(ct: ct); return true; }
            catch { _ch = null; return false; }
        }

        public Task SendLiveAsync(ModeFrame frame, CancellationToken ct = default)
        {
            Sent.Add($"0x15 mode={frame.Mode} value={frame.Value} text='{frame.Text}' media='{frame.MediaName}'");
            return _ch is null ? Task.CompletedTask : _ch.SendLiveAsync(frame, ct);
        }

        public async Task<bool> ApplyAsync(ModeFrame frame, CancellationToken ct = default)
        {
            Sent.Add($"0x12 mode={frame.Mode} media='{frame.MediaName}'");
            if (_ch is null) return true;
            var ack = await _ch.ApplyAndWaitAckAsync(IrisFrameBuilder.BuildApplyFrame(frame), 3000, ct);
            return ack.Ok;
        }

        public async Task DisconnectAsync()
        {
            if (_ch is not null) { await _ch.DisposeAsync(); _ch = null; }
            if (!Dry && _adb is not null) await _adb.RemoveForwardAsync();
        }
    }

    public static async Task<int> RunAsync(string[] args)
    {
        var o = Options.Parse(args);
        var r = new Report();
        r.Line($"IrisCli live — цикл телеметрия→кадры, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        var slotsSpec = o.Get("slots") ?? "5:cpu.load:10,7:ram.load:10,4:gpu.temp:10";
        var slots = new List<CarouselSlot>();
        int id = 1;
        foreach (var part in slotsSpec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var f = part.Split(':', StringSplitOptions.TrimEntries);
            if (f.Length < 2) { r.Note($"плохой слот '{part}' (ожидается режим:сенсор[:пауза])"); return 2; }
            if (!byte.TryParse(f[0], out var mode)) { r.Note($"режим '{f[0]}' не число"); return 2; }
            int dwell = f.Length > 2 && int.TryParse(f[2], out var d) ? d : 10;

            if (mode == 17) slots.Add(CarouselSlot.Media(id++, f[1], dwell));
            else if (mode == 18)
                slots.Add(new CarouselSlot(id++, "текст", SlotKind.Text, Text: f[1], DwellSeconds: dwell));
            else slots.Add(CarouselSlot.Sensor(id++, mode, f[1], dwell));
        }

        var errs = CarouselRules.Validate(slots);
        foreach (var e in errs) r.Note("валидация: " + e);
        if (errs.Count > 0) return 2;

        if (o.Has("persistent"))
            slots[0] = slots[0] with { Disposition = AssetDisposition.Persistent };

        var planner = new CarouselPlanner(slots);
        r.Kv("слотов в ротации", planner.Count + (planner.Persistent is null ? "" : " (+1 постоянный)"));

        ISensorSource Build(string kind) => kind switch
        {
            "demo" => new DemoSensorSource(),
            "lhm" => new LhmSensorSource(),
            "hwinfo" => SensorSources.Hwinfo(),
            _ => SensorSources.Composite(),
        };
        var source = Build(o.Get("source") ?? "demo");
        var st = await source.StartAsync(CancellationToken.None);
        r.Kv("источник", $"{source.Name}: {st.State} — {st.Message}");

        bool dry = o.Has("dry");
        var adbPath = dry ? o.AdbPath : (o.AdbPath ?? Adb.Locate());
        if (!dry && adbPath is null) { r.Note("adb.exe не найден (для проверки без панели — --dry)"); return 3; }
        var link = new CliLink(adbPath is null ? null : new Adb(adbPath)) { Dry = dry };
        var loop = new LiveLoop(source, link, planner, o.GetInt("interval", 1000));

        int seconds = o.GetInt("seconds", 10);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        r.Section($"цикл {seconds} с, интервал {o.GetInt("interval", 1000)} мс{(o.Has("dry") ? " (dry: не отправляем)" : "")}");
        await loop.RunAsync(cts.Token, log: line => r.Line("  " + line));

        r.Section("итоги");
        var s = loop.Stats;
        r.Kv("тиков", s.Ticks);
        r.Kv("кадров отправлено", s.FramesSent);
        r.Kv("переключений слотов", s.Switches);
        r.Kv("сбоев подключения", s.ReconnectFailures);
        r.Kv("последняя ошибка", string.IsNullOrEmpty(s.LastError) ? "нет" : s.LastError);
        if (link.Sent.Count > 0)
        {
            r.Line("  последние кадры:");
            foreach (var line in link.Sent.TakeLast(5)) r.Line("    " + line);
        }
        if (o.OutPath is not null) r.Line("отчёт: " + r.Save(o.OutPath));
        await source.StopAsync();
        return 0;
    }
}
