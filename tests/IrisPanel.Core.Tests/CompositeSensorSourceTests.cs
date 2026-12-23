using IrisPanel.Sensors;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>Тесты составного источника M3: слияние по каноническим ID и поведение при отказе ветки.</summary>
public class CompositeSensorSourceTests
{
    private sealed class FakeSource : ISensorSource
    {
        private readonly Dictionary<string, double> _values;
        public SourceStatus Status { get; private set; }
        public string Name { get; }
        public bool FailOnRead;

        public FakeSource(string name, params (string Id, double V)[] values)
        {
            Name = name;
            _values = values.ToDictionary(v => v.Id, v => v.V);
            Status = new SourceStatus(SourceState.Ok, name);
        }

        public Task<SourceStatus> StartAsync(CancellationToken ct) => Task.FromResult(Status);
        public Task<SensorSnapshot> ReadAsync(CancellationToken ct)
        {
            if (FailOnRead) throw new IOException("источник умер");
            var raw = _values.Select(kv => new RawSensor("X", Name, "X", kv.Key, kv.Value)).ToList();
            return Task.FromResult(new SensorSnapshot(_values, DateTimeOffset.Now, Name, raw));
        }
        public Task StopAsync() => Task.CompletedTask;
    }

    [Fact]
    public void приоритетпервогоисточникаавторойдополняет()
    {
        var lhm = new FakeSource("lhm", (SensorIds.GpuTemp, 43), (SensorIds.RamLoad, 85));
        var hw = new FakeSource("hwinfo", (SensorIds.GpuTemp, 50), (SensorIds.CpuTemp, 61));
        var c = new CompositeSensorSource(lhm, hw);

        c.StartAsync(CancellationToken.None).Wait();
        var snap = c.ReadAsync(CancellationToken.None).Result;

        Assert.Equal(43, snap.Value(SensorIds.GpuTemp));    // выиграл первый по приоритету
        Assert.Equal(61, snap.Value(SensorIds.CpuTemp));    // добран вторым
        Assert.Equal(85, snap.Value(SensorIds.RamLoad));
        Assert.Equal(SourceState.Partial, c.Status.State);  // cpu.mhz и т.д. всё ещё нет
        Assert.Contains("cpu.mhz", c.Status.Message);
    }

    [Fact]
    public void мёртвыйисточникнеломаетостальные()
    {
        var lhm = new FakeSource("lhm", (SensorIds.CpuTemp, 60)) { FailOnRead = true };
        var hw = new FakeSource("hwinfo", (SensorIds.CpuMhz, 5100));
        var c = new CompositeSensorSource(lhm, hw);

        c.StartAsync(CancellationToken.None).Wait();
        var snap = c.ReadAsync(CancellationToken.None).Result;
        Assert.Equal(5100, snap.Value(SensorIds.CpuMhz));
        Assert.Null(snap.Value(SensorIds.CpuTemp));
    }

    [Fact]
    public void еслиНиктоНичегоНеДаёт_состояниеНеРаботает()
    {
        var a = new FakeSource("a");
        var b = new FakeSource("b");
        var c = new CompositeSensorSource(a, b);
        c.StartAsync(CancellationToken.None).Wait();
        var snap = c.ReadAsync(CancellationToken.None).Result;
        Assert.Empty(snap.Values);
        Assert.Equal(SourceState.NotRunning, c.Status.State);
    }

    [Fact]
    public void всеидзакрытысостояниеok()
    {
        var parts = SensorIds.All.Select((id, i) => new FakeSource("s" + i, (id, 10))).ToArray();
        var c = new CompositeSensorSource(parts);
        c.StartAsync(CancellationToken.None).Wait();
        var snap = c.ReadAsync(CancellationToken.None).Result;
        Assert.Equal(SensorIds.All.Count, snap.Values.Count);
        Assert.Equal(SourceState.Ok, c.Status.State);
    }

    [Fact]
    public void пустойсписокисточниковзапрещён()
        => Assert.Throws<ArgumentException>(() => new CompositeSensorSource());
}
