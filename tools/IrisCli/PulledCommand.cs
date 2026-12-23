using IrisPanel.Core.Protocol;
using IrisPanel.Core.Tooling;
using IrisPanel.Sensors;
using IrisPanel.Sensors.Carousel;
using IrisPanel.Sensors.Live;

namespace IrisCli;

/// <summary>
/// M6/новая фича: режим «экран сам забирает данные». Панель (apatчed MagicBox) раз в секунду пишет
/// кадр-запрос `16 80 00 01 00 00` (cmd 0x16), а мы отвечаем живым кадром 0x15 на текущий слот
/// карусели. То есть инициатива у панели: нет подключения к ПК — нет и данных, и подсветка гаснет
/// (это же соединение использует политика яркости в APK).
///
/// Проверено на панели 2026-12-15: REQ приходят сами, ровно 1 Гц; ответ уходит в то же соединение.
/// Работает поверх обычного adb-forward 18888→9900, IP-сеть и демон на панели не нужны.
///
/// live --slots ... : таймер на стороне ПК (старый путь).
/// pulled --slots ...: ответ на запрос панели (новый путь).
/// </summary>
public static class PulledCommand
{
    public const byte CmdPanelRequest = 0x16;

    public static async Task<int> RunAsync(string[] args)
    {
        var o = Options.Parse(args);
        var r = new Report();
        r.Line($"IrisCli pulled — отвечаем на запросы панели, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        var slotsSpec = o.Get("slots") ?? "5:cpu.load:10,7:ram.load:10,4:gpu.temp:10";
        var slots = new List<CarouselSlot>();
        var id = 0;
        foreach (var part in slotsSpec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var f = part.Split(':', StringSplitOptions.TrimEntries);
            if (f.Length < 2) { r.Note($"пропущен слот '{part}' (формат режим:сенсор:пауза)"); continue; }
            var mode = byte.Parse(f[0]);
            var dwell = f.Length > 2 ? int.Parse(f[2]) : 10;
            if (mode == 17) slots.Add(CarouselSlot.Media(id++, f[1], dwell));
            else if (mode == 18) slots.Add(new CarouselSlot(id++, "текст", SlotKind.Text, Text: f[1], DwellSeconds: dwell));
            else slots.Add(CarouselSlot.Sensor(id++, mode, f[1], dwell));
        }
        var errs = CarouselRules.Validate(slots);
        if (errs.Count > 0) { foreach (var e in errs) r.Note(e); return 2; }

        var planner = new CarouselPlanner(slots);
        planner.Start(DateTimeOffset.Now);
        r.Kv("слотов в ротации", planner.Count);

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
        if (st.State is SourceState.NotRunning or SourceState.Error)
        {
            if (st.Hint is not null) r.Note(st.Hint);
            await source.StopAsync();
            return 4;
        }

        Adb? adb = null;
        CliPipe? pipe = null;
        if (!o.Has("dry"))
        {
            var adbPath = o.AdbPath ?? Adb.Locate();
            if (adbPath is null) { r.Note("adb не найден (runtime/adb.exe)"); return 5; }
            adb = new Adb(adbPath);
            if (!await PanelChannel.EnsureForwardAsync(adb)) { r.Note("не подняли adb-forward 18888→9900"); return 5; }
            pipe = new CliPipe(await PanelChannel.ConnectAsync());
        }

        var seconds = o.GetInt("seconds", 30);
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        r.Section($"ожидание запросов панели (cmd 0x{CmdPanelRequest:X2}) в течение {seconds} с");
        var loop = new PulledLoop(source, (IRequestingPanelLink?)pipe ?? new DryPipe(), planner);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            await loop.RunAsync(cts.Token, readTimeoutMs: 1500,
                log: m => r.Line("  " + m));
        }
        finally
        {
            if (pipe is not null) await pipe.DisposeAsync();
            if (adb is not null) await adb.RemoveForwardAsync();
            await source.StopAsync();
        }

        var s = loop.Stats;
        r.Section("итог");
        r.Kv("запросов от панели", s.Requests);
        r.Kv("отвечено кадров", s.Answers);
        r.Kv("кадров ушло в канал", s.FramesSent);
        r.Kv("переключений слотов", s.Switches);
        r.Kv("посторонних кадров", s.OtherFrames);
        r.Kv("тихих таймаутов", s.ReadTimeouts);
        r.Kv("сбоев подъёма канала", s.ReconnectFailures);
        if (s.Requests == 0)
            r.Note("запросов нет: на панели должен стоять правленый APK (tools/apk-patch) — " +
                   "проверь logcat на onClientConnected и яркость");
        if (o.OutPath is not null) r.Line("отчёт: " + r.Save(o.OutPath));
        return 0;
    }

    /// <summary>Настоящий канал: PanelChannel через adb-forward 18888→9900.</summary>
    private sealed class CliPipe : IRequestingPanelLink, IAsyncDisposable
    {
        private readonly PanelChannel _ch;
        public CliPipe(PanelChannel ch) => _ch = ch;
        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(_ch.IsConnected);
        public Task<(byte Cmd, byte[] Body)?> ReadFrameAsync(int timeoutMs, CancellationToken ct = default)
            => _ch.ReadFrameAsync(timeoutMs, ct);
        public Task SendLiveAsync(ModeFrame frame, CancellationToken ct = default) => _ch.SendLiveAsync(frame, ct);
        public Task<bool> ApplyAsync(ModeFrame frame, CancellationToken ct = default)
            => _ch.ApplyAndWaitAckAsync(IrisFrameBuilder.BuildApplyFrame(frame), 3000, ct).ContinueWith(t => t.Result.Ok);
        public Task DisconnectAsync() => _ch.DisposeAsync().AsTask();
        public ValueTask DisposeAsync() => _ch.DisposeAsync();
    }

    /// <summary>--dry: сами играем панель, чтобы проверить логику ответов без железа.</summary>
    private sealed class DryPipe : IRequestingPanelLink
    {
        private int _n;
        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task SendLiveAsync(ModeFrame frame, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> ApplyAsync(ModeFrame frame, CancellationToken ct = default) => Task.FromResult(true);
        public Task DisconnectAsync() => Task.CompletedTask;
        public async Task<(byte Cmd, byte[] Body)?> ReadFrameAsync(int timeoutMs, CancellationToken ct = default)
        {
            await Task.Delay(1000, ct);
            return _n++ < 5 ? ((byte)PulledLoop.RequestCmd, Array.Empty<byte>()) : null;
        }
    }
}
