using IrisPanel.Core.Protocol;
using IrisPanel.Sensors;
using IrisPanel.Sensors.Carousel;
using IrisPanel.Sensors.Live;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>
/// M6, режим «экран сам забирает данные». Правленый MagicBox шлёт кадр 0x16 раз в секунду
/// (RESEARCH §11.7, проверено на панели); наш цикл обязан ответить ровно один живой кадр на один
/// запрос и не выдумывать трафик, когда запросов нет.
/// </summary>
public class PulledLoopTests
{
    private sealed class FakeLink : IRequestingPanelLink, IKeepAliveLink
    {
        public List<ModeFrame> Live = new();
        public Queue<(byte Cmd, byte[] Body)> Incoming = new();
        public bool Available = true;
        public int Reads;
        public int Keeps;

        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default) => Task.FromResult(Available);
        public Task SendLiveAsync(ModeFrame frame, CancellationToken ct = default) { Live.Add(frame); return Task.CompletedTask; }
        public Task<bool> SendKeepaliveAsync(CancellationToken ct = default) { Keeps++; return Task.FromResult(true); }
        public Task<bool> ApplyAsync(ModeFrame frame, CancellationToken ct = default) => Task.FromResult(true);
        public Task DisconnectAsync() => Task.CompletedTask;

        public Task<(byte Cmd, byte[] Body)?> ReadFrameAsync(int timeoutMs, CancellationToken ct = default)
        {
            Reads++;
            if (Incoming.Count == 0) return Task.FromResult<(byte Cmd, byte[] Body)?>(null);
            return Task.FromResult<(byte Cmd, byte[] Body)?>(Incoming.Dequeue());
        }
    }

    private sealed class FakeSensors : ISensorSource
    {
        private readonly Dictionary<string, double> _v;
        public FakeSensors(Dictionary<string, double> v) => _v = v;
        public string Name => "fake";
        public SourceStatus Status { get; private set; } = new(SourceState.Ok, "тест");
        public Task<SourceStatus> StartAsync(CancellationToken ct) => Task.FromResult(Status = new SourceStatus(SourceState.Ok, "тест"));
        public Task StopAsync() => Task.CompletedTask;
        public Task<SensorSnapshot> ReadAsync(CancellationToken ct) =>
            Task.FromResult(new SensorSnapshot(new Dictionary<string, double>(_v), DateTimeOffset.Now, "fake", new List<RawSensor>()));
    }

    private static List<CarouselSlot> Slots(int dwell = 5) => new()
    {
        CarouselSlot.Sensor(1, 5, SensorIds.CpuLoad, dwellSeconds: dwell),
        CarouselSlot.Sensor(2, 7, SensorIds.RamLoad, dwellSeconds: dwell),
    };

    private static (FakeLink link, PulledLoop loop) Make(Dictionary<string, double>? values = null,
        List<CarouselSlot>? slots = null)
    {
        var link = new FakeLink();
        var sensors = new FakeSensors(values ?? new Dictionary<string, double>
        {
            [SensorIds.CpuLoad] = 33.7,
            [SensorIds.RamLoad] = 61.2,
        });
        var planner = new CarouselPlanner(slots ?? Slots());
        planner.Start(DateTimeOffset.Now);
        return (link, new PulledLoop(sensors, link, planner));
    }

    [Fact]
    public async Task безЗапросаПанелиНичегоНеОтправляем()
    {
        var (link, loop) = Make();
        var f = await loop.StepAsync();
        Assert.Null(f);
        Assert.Empty(link.Live);
        Assert.Equal(1, loop.Stats.ReadTimeouts);
    }

    [Fact]
    public async Task наЗапросОтвечаетОднимЖивымКадром()
    {
        var (link, loop) = Make();
        link.Incoming.Enqueue((PulledLoop.RequestCmd, Array.Empty<byte>()));
        var f = await loop.StepAsync();
        Assert.NotNull(f);
        Assert.Single(link.Live);
        Assert.Equal(5, link.Live[0].Mode);                      // первый слот — режим 5 (загрузка CPU)
        Assert.Equal(1, loop.Stats.Requests);
        Assert.Equal(1, loop.Stats.Answers);
        Assert.Equal(0, loop.Stats.Switches);                    // переключения ещё не пришло
    }

    [Fact]
    public async Task постороннийКадрНеВызываетОтвет()
    {
        var (link, loop) = Make();
        link.Incoming.Enqueue((IrisFrame.CmdLedCarousel, Array.Empty<byte>()));   // 0x12 — не запрос
        var f = await loop.StepAsync();
        Assert.Null(f);
        Assert.Empty(link.Live);
        Assert.Equal(1, loop.Stats.OtherFrames);
    }

    [Fact]
    public async Task переключениеСлотаПроисходитТолькоПоDwell()
    {
        var (link, loop) = Make();                                // dwell 5 с на слот
        var ct = new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token;
        for (int i = 0; i < 7; i++) link.Incoming.Enqueue((PulledLoop.RequestCmd, Array.Empty<byte>()));
        await loop.RunAsync(ct, readTimeoutMs: 5, maxRequests: 7);

        Assert.Equal(7, loop.Stats.Requests);
        Assert.Equal(7, loop.Stats.Answers);
        Assert.Equal(7, link.Live.Count);                         // ровно один ответ на каждый запрос
        Assert.InRange(loop.Stats.Switches, 0, 2);                // за пару секунд — максимум одно переключение
        Assert.Contains(link.Live, f => f.Mode == 5);
    }

    [Fact]
    public async Task ПостоянныйСлотНеПолучаетЖивыхКадров()
    {
        var slots = Slots();
        slots[0] = slots[0] with { Disposition = AssetDisposition.Persistent };
        var (link, loop) = Make(slots: slots);
        for (int i = 0; i < 3; i++) link.Incoming.Enqueue((PulledLoop.RequestCmd, Array.Empty<byte>()));
        var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token;
        await loop.RunAsync(ct, readTimeoutMs: 5, maxRequests: 3);

        Assert.Equal(3, loop.Stats.Requests);
        Assert.Equal(0, loop.Stats.Answers);                      // «Постоянно» живыми кадрами не перезаписываем
        Assert.Empty(link.Live);
    }

    [Fact]
    public async Task мёртвыйКаналНеРоняетЦикл()
    {
        var (link, loop) = Make();
        link.Available = false;
        for (int i = 0; i < 2; i++) link.Incoming.Enqueue((PulledLoop.RequestCmd, Array.Empty<byte>()));
        var ct = new CancellationTokenSource(TimeSpan.FromSeconds(3)).Token;
        await loop.RunAsync(ct, readTimeoutMs: 5, maxRequests: 2, reconnectFailuresBeforeBackoff: 99, backoffMs: 10);

        Assert.Empty(link.Live);
        Assert.True(loop.Stats.ReconnectFailures >= 1);
        Assert.Equal("панель недоступна", loop.Stats.LastError);
    }

    /// <summary>Видео (как и текст/часы) панель пересоздаёт от каждого живого кадра: повтор того же
    /// кадра — это мигающая картинка раз в секунду. Замер logcat 18.12 20:25:44–20:25:50:
    /// 6 × «Video: first frame decoded» за 5,3 с при неизменном слоте. Датчиковые слоты шлём как
    /// раньше — там значение может измениться в любом ответе.</summary>
    [Fact]
    public async Task медиаСлотНеОтправляетОдинИТотЖеКадрПовторно()
    {
        var slots = new List<CarouselSlot>
        {
            CarouselSlot.Media(1, "1393757671.mp4", dwellSeconds: 30),
            CarouselSlot.Sensor(2, 5, SensorIds.CpuLoad, dwellSeconds: 30),
        };
        var (link, loop) = Make(slots: slots);
        for (int i = 0; i < 4; i++) link.Incoming.Enqueue((PulledLoop.RequestCmd, Array.Empty<byte>()));
        var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token;
        await loop.RunAsync(ct, readTimeoutMs: 5, maxRequests: 4);

        Assert.Equal(4, loop.Stats.Requests);
        Assert.Equal(4, loop.Stats.Answers);
        Assert.Single(link.Live);                       // первый кадр ушёл, повторы — нет
        Assert.Equal(3, loop.Stats.Skipped);
        Assert.Equal(17, link.Live[0].Mode);
    }

    [Fact]
    public async Task датчиковыйСлотШлётКаждыйОтвет()
    {
        var slots = new List<CarouselSlot>
        {
            CarouselSlot.Sensor(1, 5, SensorIds.CpuLoad, dwellSeconds: 30),
        };
        var (link, loop) = Make(slots: slots);
        for (int i = 0; i < 3; i++) link.Incoming.Enqueue((PulledLoop.RequestCmd, Array.Empty<byte>()));
        var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token;
        await loop.RunAsync(ct, readTimeoutMs: 5, maxRequests: 3);

        Assert.Equal(3, link.Live.Count);
        Assert.Equal(0, loop.Stats.Skipped);
    }

    /// <summary>Раз живые кадры для видео не шлются, панель решает, что компьютера нет, и гасит
    /// подсветку (замер 18.12 20:56: 204 продержалось 8 с, потом 0 все остальные 48 с). Поэтому на
    /// паузе уходит молчаливый keepalive — экран от него не перерисовывается.</summary>
    [Fact]
    public async Task пропускКадраКомпенсируетсяKeepalive()
    {
        var slots = new List<CarouselSlot>
        {
            CarouselSlot.Media(1, "1393757671.mp4", dwellSeconds: 30),
        };
        var (link, loop) = Make(slots: slots);
        loop.KeepaliveEveryMs = 0;                     // «тишина» наступила сразу
        for (int i = 0; i < 4; i++) link.Incoming.Enqueue((PulledLoop.RequestCmd, Array.Empty<byte>()));
        var ct2 = new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token;
        await loop.RunAsync(ct2, readTimeoutMs: 5, maxRequests: 4);

        Assert.Single(link.Live);                      // кадр один
        Assert.Equal(3, link.Keeps);                   // три напоминания вместо трёх повторов кадра
        Assert.Equal(3, loop.Stats.Skipped);
    }
}
