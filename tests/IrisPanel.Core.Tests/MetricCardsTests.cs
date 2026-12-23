using IrisPanel.Sensors;
using IrisPanel.Sensors.Live;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>Карточки метрик и мин/макс — то, чем окно похоже на донора (app.py: MetricTitle/MetricValue/полоса/мин-макс).</summary>
public class MetricCardsTests
{
    [Fact]
    public void МинимаМаксимНакапливаютсяПоОтсчётам()
    {
        var e = new MetricExtrema();
        e.Update("cpu.temp", 40);
        e.Update("cpu.temp", 91);
        e.Update("cpu.temp", 34);
        var got = e.Of("cpu.temp");
        Assert.NotNull(got);
        Assert.Equal(34, got!.Value.Min);
        Assert.Equal(91, got.Value.Max);
        Assert.Equal(3, got.Value.Count);
        Assert.Equal(34, e.Last("cpu.temp"));      // последнее увиденное значение
    }

    [Fact]
    public void NanИInfinityНеПортятСтатистику()
    {
        var e = new MetricExtrema();
        e.Update("cpu.temp", 50);
        e.Update("cpu.temp", double.NaN);
        e.Update("cpu.temp", double.PositiveInfinity);
        var got = e.Of("cpu.temp");
        Assert.Equal(50, got!.Value.Min);
        Assert.Equal(50, got.Value.Max);
        Assert.Equal(1, got.Value.Count);
    }

    [Fact]
    public void СбросаНетДанныхИПослеСброса()
    {
        var e = new MetricExtrema();
        Assert.Null(e.Of("gpu.temp"));
        Assert.Equal("нет данных", e.RangeText("gpu.temp", "0.0"));
        e.Update("gpu.temp", 61);
        Assert.NotNull(e.Of("gpu.temp"));
        e.Reset();
        Assert.Null(e.Of("gpu.temp"));
        e.Update("gpu.temp", 61);
        e.Update("gpu.load", 12);
        e.Reset("gpu.temp");
        Assert.Null(e.Of("gpu.temp"));
        Assert.NotNull(e.Of("gpu.load"));
    }

    [Fact]
    public void СнимокДатчиковНаполняетЭкстремумы()
    {
        var e = new MetricExtrema();
        var snap = new SensorSnapshot(new Dictionary<string, double>
        {
            ["cpu.load"] = 12.5,
            ["ram.load"] = 83.0,
            ["gpu.temp"] = double.NaN,          // датчика нет — не должен попасть в статистику
        }, DateTimeOffset.Now, "test", Array.Empty<IrisPanel.Sensors.RawSensor>());
        e.UpdateFrom(snap);
        Assert.Equal(12.5, e.Of("cpu.load")!.Value.Min);
        Assert.Null(e.Of("gpu.temp"));
        Assert.Contains("мин 12.5", e.RangeText("cpu.load", "0.0"));
    }

    [Fact]
    public void НаборКарточекПокрываетГлавноеИНеПовторяется()
    {
        var ids = MetricCards.Default.Select(c => c.SensorId).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        foreach (var id in new[] { SensorIds.CpuMhz, SensorIds.CpuTemp, SensorIds.CpuLoad,
                                   SensorIds.GpuTemp, SensorIds.RamLoad, SensorIds.CpuFan })
            Assert.Contains(id, ids);
        Assert.All(MetricCards.Default, c => Assert.True(c.Maximum > 0, $"предел карточки {c.Title} должен быть положительным"));
    }
}
