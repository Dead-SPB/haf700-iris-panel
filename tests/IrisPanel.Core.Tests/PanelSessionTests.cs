using IrisPanel.Core.Protocol;
using IrisPanel.Sensors;
using IrisPanel.Sensors.Carousel;
using IrisPanel.Sensors.Config;
using IrisPanel.Sensors.Live;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>
/// M6: сеанс, которым управляет GUI. Проверям без железа и без WPF: запуск/остановка, реакция на
/// битые настройки, работа pulled-режима (панель сама шлёт 0x16) и timed-режима (таймер на ПК).
/// </summary>
public class PanelSessionTests
{
    private sealed class FakeLink : IRequestingPanelLink
    {
        public readonly List<ModeFrame> Live = new();
        public int RequestsToServe = int.MaxValue;
        public bool Available = true;

        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(Available);
        public Task SendLiveAsync(ModeFrame frame, CancellationToken ct = default) { lock (Live) Live.Add(frame); return Task.CompletedTask; }
        public Task<bool> ApplyAsync(ModeFrame frame, CancellationToken ct = default) => Task.FromResult(true);
        public Task DisconnectAsync() => Task.CompletedTask;

        public Task<(byte Cmd, byte[] Body)?> ReadFrameAsync(int timeoutMs, CancellationToken ct = default)
            => Task.FromResult(RequestsToServe-- > 0
                ? ((byte)PulledLoop.RequestCmd, Array.Empty<byte>())
                : (null as (byte Cmd, byte[] Body)?));
    }

    private sealed class FakeSource : ISensorSource
    {
        public string Name => "fake";
        public SourceStatus Status { get; private set; } = new(SourceState.Ok, "тест");
        public Task<SourceStatus> StartAsync(CancellationToken ct) => Task.FromResult(Status = new SourceStatus(SourceState.Ok, "тест"));
        public Task StopAsync() => Task.CompletedTask;
        public Task<SensorSnapshot> ReadAsync(CancellationToken ct) => Task.FromResult(new SensorSnapshot(
            new Dictionary<string, double> { [SensorIds.CpuLoad] = 42.0, [SensorIds.RamLoad] = 30.0, [SensorIds.GpuTemp] = 55.0 },
            DateTimeOffset.Now, "fake", new List<RawSensor>()));
    }

    private static AppSettings GoodSettings(string source = "demo") => new()
    {
        Source = source,
        IntervalMs = 300,
        Slots = new List<SlotSetting>
        {
            new SlotSetting(1, SlotKindSetting.Sensor, SensorIds.CpuLoad, 5, Mode: 5),
            new SlotSetting(2, SlotKindSetting.Sensor, SensorIds.RamLoad, 5, Mode: 7),
        },
    };

    [Fact]
    public async Task битыеНастройкиНеЗапускаютСеанс()
    {
        // AppSettings.Validate ловит некорректный интервал/источник/дубли слотов —
        // правила карусели (dwell) проверяет CarouselRules при построении планировщика
        var bad = GoodSettings(source: "неизвестно");
        var session = new PanelSession(bad, new FakeSource(), new FakeLink());
        Assert.False(await session.StartAsync());
        Assert.Equal(SessionState.Faulted, session.Status.State);
        Assert.Contains("источник", session.Status.Message, StringComparison.OrdinalIgnoreCase);
        await session.DisposeAsync();
    }

    [Fact]
    public async Task сеансПоднимаетсяДажеБезДатчиков()
    {
        // 18.12 17:12: при закрытом HWiNFO и оборванном хелпере программа отказывалась запускать
        // сеанс целиком — панель молчала, карточки пустые, «всё умерло». Теперь сеанс работает,
        // а отсутствие датчиков это только состояние источника.
        var dead = new DeadSource();
        var session = new PanelSession(GoodSettings(), dead, new FakeLink { RequestsToServe = 3 });
        Assert.True(await session.StartAsync());
        Assert.True(session.IsRunning);
        Assert.True(session.SourceDegraded);
        Assert.Contains("источник лежит", session.SourceProblem ?? "");
        await session.DisposeAsync();
    }

    private sealed class DeadSource : ISensorSource
    {
        public string Name => "dead";
        public SourceStatus Status { get; private set; } = new(SourceState.NotRunning, "источник лежит");
        public Task<SourceStatus> StartAsync(CancellationToken ct) =>
            Task.FromResult(Status = new SourceStatus(SourceState.NotRunning, "источник лежит"));
        public Task<SensorSnapshot> ReadAsync(CancellationToken ct) => Task.FromResult(SensorSnapshot.Empty(Name));
        public Task StopAsync() => Task.CompletedTask;
    }

    [Fact]
    public async Task pulledРежимОтвечаетНаЗапросыПанели()
    {
        var link = new FakeLink { RequestsToServe = 6 };
        var session = new PanelSession(GoodSettings(), new FakeSource(), link);
        Assert.True(await session.StartAsync());
        Assert.True(session.IsRunning);

        await Task.Delay(800);
        await session.StopAsync();

        Assert.False(session.IsRunning);
        Assert.True(session.Status.Requests >= 4, $"запросов обработано: {session.Status.Requests}");
        Assert.Equal(session.Status.Requests, session.Status.Answers);
        lock (link.Live)
        {
            Assert.NotEmpty(link.Live);
            Assert.All(link.Live, f => Assert.Equal(5, f.Mode));       // dwell 5 с — за секунду слот не меняется
        }
    }

    [Fact]
    public async Task timedРежимШлётКадрыПоТаймеру()
    {
        var link = new FakeLink { RequestsToServe = 0 };
        var session = new PanelSession(GoodSettings(), new FakeSource(), link);
        session.Configure(GoodSettings(), SessionMode.Timed);
        Assert.True(await session.StartAsync());
        await Task.Delay(1000);
        await session.StopAsync();

        Assert.True(session.Status.FramesSent >= 2, $"кадров отправлено: {session.Status.FramesSent}");
    }

    /// <summary>Замер 17.12 18:33: в статусе было «кадров 0» при 20 ответах панели. Счётчик обязан
    /// жить там, где кадр уходит в канал, — и в pulled-режиме тоже.</summary>
    [Fact]
    public async Task pulledРежимСчитаетКаждыйОтправленныйКадр()
    {
        var link = new FakeLink { RequestsToServe = 6 };
        var session = new PanelSession(GoodSettings(), new FakeSource(), link);
        Assert.True(await session.StartAsync());
        await Task.Delay(800);
        var live = await session.RefreshAsync();
        await session.StopAsync();

        Assert.True(live.FramesSent >= 4, $"кадров: {live.FramesSent}");
        Assert.Equal(live.Answers, live.FramesSent);            // в pulled ответ панели = ровно один кадр
        lock (link.Live)
            Assert.Equal(live.FramesSent, link.Live.Count);     // счётчик совпадает с тем, что реально ушло
        Assert.True(session.Status.FramesSent >= 4, $"после остановки: {session.Status.FramesSent}");
    }

    /// <summary>«Показать этот экран сейчас» — это сохраняющий кадр 0x12, он тоже обязан попасть в счётчик.</summary>
    [Fact]
    public async Task показатьЭкранСейчасУчитываетсяВСчётчикеКадтов()
    {
        var link = new FakeLink { RequestsToServe = 0 };
        var session = new PanelSession(GoodSettings(), new FakeSource(), link);
        Assert.True(await session.StartAsync());

        var (ok, _) = await session.ApplyNowAsync(
            new SlotSetting(1, SlotKindSetting.Sensor, SensorIds.CpuLoad, 5, Mode: 5));
        Assert.True(ok);
        var st = await session.RefreshAsync();
        await session.DisposeAsync();

        Assert.True(st.FramesSent >= 1, $"кадров после 0x12: {st.FramesSent}");
    }

    [Fact]
    public async Task остановкаБезЗапускаБезопаснаИПовторныйСтартРаботает()
    {
        var session = new PanelSession(GoodSettings(), new FakeSource(), new FakeLink { RequestsToServe = 2 });
        await session.StopAsync();
        Assert.Equal(SessionState.Stopped, session.Status.State);

        Assert.True(await session.StartAsync());
        Assert.True(session.IsRunning);
        await session.StopAsync();
        Assert.False(session.IsRunning);
        await session.StopAsync();                                  // второй stop — без исключения
    }

    [Fact]
    public async Task refreshСообщаетЧтоПанельНаСвязи()
    {
        var session = new PanelSession(GoodSettings(), new FakeSource(), new FakeLink { RequestsToServe = 1 });
        var st = await session.RefreshAsync();
        Assert.True(st.PanelPresent);
        Assert.Equal(SessionState.Stopped, st.State);
    }

    [Fact]
    public void дефолтныеНастройкиВалидныИДаютПланировщик()
    {
        var s = new AppSettings();
        Assert.Empty(s.Validate());
        var planner = s.ToPlanner();
        Assert.True(planner.Count >= 3);
    }
}
