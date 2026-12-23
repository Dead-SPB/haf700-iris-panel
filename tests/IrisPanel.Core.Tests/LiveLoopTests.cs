using IrisPanel.Core.Protocol;
using IrisPanel.Sensors;
using IrisPanel.Sensors.Carousel;
using IrisPanel.Sensors.Live;
using Xunit;

namespace IrisPanel.Core.Tests;

public class LiveLoopTests
{
    private sealed class FakeLink : IPanelLink
    {
        public List<ModeFrame> Live = new();
        public List<ModeFrame> Applied = new();
        public bool Available = true;
        public int ConnectAttempts;

        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default)
        {
            ConnectAttempts++;
            return Task.FromResult(Available);
        }
        public Task SendLiveAsync(ModeFrame frame, CancellationToken ct = default) { Live.Add(frame); return Task.CompletedTask; }
        public Task<bool> ApplyAsync(ModeFrame frame, CancellationToken ct = default) { Applied.Add(frame); return Task.FromResult(true); }
        public Task DisconnectAsync() => Task.CompletedTask;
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

    private static CarouselSlot[] Slots(int dwell = 600) => new[]
    {
        CarouselSlot.Sensor(1, 5, SensorIds.CpuLoad, dwellSeconds: dwell),
        CarouselSlot.Sensor(2, 7, SensorIds.RamLoad, dwellSeconds: dwell),
    };

    [Fact]
    public void интервалМеньше200мсЗапрещён()
        => Assert.Throws<ArgumentOutOfRangeException>(() =>
            new LiveLoop(new FakeSensors(new()), new FakeLink(), new CarouselPlanner(Slots()), intervalMs: 100));

    [Fact]
    public async Task шлётОдинКадрНаТикИБерётЗначенияИзСенсоров()
    {
        var link = new FakeLink();
        var sensors = new FakeSensors(new Dictionary<string, double> { [SensorIds.CpuLoad] = 33.7 });
        var planner = new CarouselPlanner(Slots());
        planner.Start(DateTimeOffset.Now);                       // слот 1 показан сейчас
        var loop = new LiveLoop(sensors, link, planner);

        for (int i = 0; i < 3; i++) await loop.StepAsync();

        Assert.Equal(3, link.Live.Count);
        Assert.All(link.Live, f => Assert.Equal((byte)5, f.Mode));
        Assert.Equal((short)34, link.Live[0].Value);            // округление по протоколу: 33.7 -> 34
        Assert.Equal(3, loop.Stats.FramesSent);
        Assert.Equal(0, loop.Stats.Switches);                   // dwell 600 с — переключений нет
    }

    [Fact]
    public async Task БезStartПервыйТикСразуПереключаетСлот()
    {
        // Осознанное поведение: пока Start() не вызван, планировщик считает, что показывать начали
        // «вечность назад», и первый же шаг делает переключение. GUI обязан вызвать Start при старте.
        var link = new FakeLink();
        var loop = new LiveLoop(new FakeSensors(new Dictionary<string, double>
        {
            [SensorIds.CpuLoad] = 10,
            [SensorIds.RamLoad] = 40,
        }), link, new CarouselPlanner(Slots()));

        var frame = await loop.StepAsync();
        Assert.Equal((byte)7, frame!.Mode);                      // перескочил на второй слот
        Assert.Equal(1, loop.Stats.Switches);
    }

    [Fact]
    public async Task приОтсутствииСенсораШлётРежим18СДвумяДефисами()
    {
        var link = new FakeLink();
        var sensors = new FakeSensors(new Dictionary<string, double>());   // ни одного значения
        var loop = new LiveLoop(sensors, link, new CarouselPlanner(Slots()));

        var frame = await loop.StepAsync();
        Assert.NotNull(frame);
        Assert.Equal((byte)18, frame!.Mode);
        Assert.Equal("--", frame.Text);
    }

    [Fact]
    public async Task постоянныйАссетНеОтправляетНичего()
    {
        var slots = new[]
        {
            CarouselSlot.Media(1, "1112223334.mp4") with { Disposition = AssetDisposition.Persistent },
            CarouselSlot.Sensor(2, 5, SensorIds.CpuLoad),
        };
        var link = new FakeLink();
        var loop = new LiveLoop(new FakeSensors(new Dictionary<string, double> { [SensorIds.CpuLoad] = 10 }),
            link, new CarouselPlanner(slots));

        Assert.Null(await loop.StepAsync());
        Assert.Empty(link.Live);
        Assert.Equal(0, link.ConnectAttempts);                  // даже коннектиться незачем
    }

    [Fact]
    public async Task панельНедоступнаСчитаемСбоиИНеШлёмКадров()
    {
        var link = new FakeLink { Available = false };
        var loop = new LiveLoop(new FakeSensors(new Dictionary<string, double> { [SensorIds.CpuLoad] = 1 }),
            link, new CarouselPlanner(Slots()));

        Assert.Null(await loop.StepAsync());
        Assert.Null(await loop.StepAsync());
        Assert.Empty(link.Live);
        Assert.Equal(2, loop.Stats.ReconnectFailures);
        Assert.Equal("панель недоступна", loop.Stats.LastError);
    }

    [Fact]
    public async Task ПереключениеПроисходитТолькоПослеDwell()
    {
        var slots = new[]
        {
            CarouselSlot.Sensor(1, 5, SensorIds.CpuLoad, dwellSeconds: 5),
            CarouselSlot.Sensor(2, 7, SensorIds.RamLoad, dwellSeconds: 5),
        };
        var link = new FakeLink();
        var planner = new CarouselPlanner(slots);
        planner.Start(DateTimeOffset.Now);                       // первый слот показан сейчас
        var loop = new LiveLoop(new FakeSensors(new Dictionary<string, double>
        {
            [SensorIds.CpuLoad] = 20,
            [SensorIds.RamLoad] = 70,
        }), link, planner);

        await loop.StepAsync();                                  // mode 5
        await loop.StepAsync();                                  // всё ещё mode 5
        Assert.Equal(2, link.Live.Count(f => f.Mode == 5));
        Assert.True(link.Live.All(f => f.Mode == 5));

        planner.Start(DateTimeOffset.Now.AddSeconds(-6));        // «прошло» 6 с с последнего показа
        var frame = await loop.StepAsync();
        Assert.Equal((byte)7, frame!.Mode);                      // переключение состоялось
        Assert.Equal(1, loop.Stats.Switches);
    }
}
