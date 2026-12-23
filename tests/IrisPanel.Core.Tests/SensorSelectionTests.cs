using IrisPanel.Core.Protocol;
using IrisPanel.Sensors;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>
/// Тесты M3 без железа. Данные-образцы сняты реально: вывод `IrisSensors.exe --once` на этой машине
/// (i9-14900K + RTX 4090 + контроллер OCTO + СЖО), лог evidence/2026-12-14_M3_host-once-nonadmin.log.
/// Поэтому проверкиclose к жизни, а не к выдуманному формату.
/// </summary>
public class SensorSelectionTests
{
    private static RawSensor R(string type, string hw, string bus, string sensor, double? v) =>
        new(type, hw, bus, sensor, v);

    /// <summary>Снимок без администратора: температур и частот CPU нет, GPU/память/вентиляторы есть.</summary>
    private static List<RawSensor> NonAdminMachine() => new()
    {
        R("Load", "Intel Core i9-14900K", "Cpu", "CPU Core #1 Thread #1", 27.69),
        R("Load", "Intel Core i9-14900K", "Cpu", "CPU Core Max", 67.69),
        R("Load", "Intel Core i9-14900K", "Cpu", "CPU Total", 11.71),
        R("Power", "Intel Core i9-14900K", "Cpu", "CPU Package", 0),
        R("Load", "Total Memory", "Memory", "Memory", 84.06),
        R("Load", "Virtual Memory", "Memory", "Memory", 79.77),
        R("Temperature", "NVIDIA GeForce RTX 4090", "GpuNvidia", "GPU Core", 42),
        R("Temperature", "NVIDIA GeForce RTX 4090", "GpuNvidia", "GPU Hot Spot", 51.59),
        R("Clock", "NVIDIA GeForce RTX 4090", "GpuNvidia", "GPU Core", 465),
        R("Clock", "NVIDIA GeForce RTX 4090", "GpuNvidia", "GPU Memory", 5001.99),
        R("Load", "NVIDIA GeForce RTX 4090", "GpuNvidia", "GPU Core", 6),
        R("Fan", "NVIDIA GeForce RTX 4090", "GpuNvidia", "GPU Fan 1", 1002),
        R("Fan", "NVIDIA GeForce RTX 4090", "GpuNvidia", "GPU Fan 2", 1045),
        R("Fan", "OCTO", "Cooler", "Fan #1", 502),
        R("Fan", "OCTO", "Cooler", "Fan #2", 647),
        R("Fan", "OCTO", "Cooler", "Fan #3", 648),
        R("Fan", "OCTO", "Cooler", "Fan #4", 483),
        R("Fan", "OCTO", "Cooler", "Fan #5", 725),
        R("Fan", "OCTO", "Cooler", "Fan #6", 2313),
        R("Temperature", "high flow NEXT", "Cooler", "Water Temperature", 24.5),
    };

    [Fact]
    public void безАдминаНаходитGpuПамятьИКорпусныеНоНеТемпературуCpu()
    {
        var res = SensorSelection.Choose(NonAdminMachine());

        Assert.Equal("CPU Total", res.Chosen[SensorIds.CpuLoad].Sensor);
        Assert.Equal("Total Memory", res.Chosen[SensorIds.RamLoad].Hardware);
        Assert.Equal("GPU Core", res.Chosen[SensorIds.GpuTemp].Sensor);
        Assert.Equal(42, res.Chosen[SensorIds.GpuTemp].Value);
        Assert.Equal(465, res.Chosen[SensorIds.GpuMhz].Value);          // не 5001 (GPU Memory)
        Assert.Equal(6, res.Chosen[SensorIds.GpuLoad].Value);
        Assert.DoesNotContain(res.Chosen.Keys, k => k == SensorIds.CpuTemp);
        Assert.DoesNotContain(res.Chosen.Keys, k => k == SensorIds.CpuMhz);
        Assert.DoesNotContain(res.Chosen.Keys, k => k == SensorIds.CpuFan);
    }

    [Fact]
    public void вентиляторВидеокартыНеСчитаетсяКорпусным()
    {
        var res = SensorSelection.Choose(NonAdminMachine());
        foreach (var id in SensorSelection.CaseFanIds)
            if (res.Chosen.TryGetValue(id, out var f))
                Assert.DoesNotContain("GPU", f.Sensor);
        Assert.Equal("Fan #1", res.Chosen[SensorIds.CaseFan1].Sensor);
    }

    [Fact]
    public void сАдминистраторомБерётTctlИЧастотыЯдраИКулер()
    {
        var pool = NonAdminMachine();
        pool.AddRange(new[]
        {
            R("Temperature", "Intel Core i9-14900K", "Cpu", "CPU (Tctl/Tdie)", 61.0),
            R("Temperature", "Intel Core i9-14900K", "Cpu", "CPU Package", 58.0),
            R("Clock", "Intel Core i9-14900K", "Cpu", "Core Clocks", 5100.0),
            R("Clock", "Intel Core i9-14900K", "Cpu", "Bus Clock", 100.0),
            R("Fan", "Nuvoton NCT6796D", "SuperIO", "CPU Fan", 812),
            R("Fan", "Nuvoton NCT6796D", "SuperIO", "Chassis Fan #1", 690),
        });

        var res = SensorSelection.Choose(pool);
        Assert.Equal("CPU (Tctl/Tdie)", res.Chosen[SensorIds.CpuTemp].Sensor);
        Assert.Equal(5100, res.Chosen[SensorIds.CpuMhz].Value);
        Assert.Equal("CPU Fan", res.Chosen[SensorIds.CpuFan].Sensor);
        Assert.Equal("Chassis Fan #1", res.Chosen[SensorIds.CaseFan1].Sensor);   // SuperIO важнее Cooler
    }

    [Fact]
    public void значенияNaNНеУчаствуют()
    {
        var pool = new List<RawSensor> { R("Temperature", "Intel Core i9-14900K", "Cpu", "CPU (Tctl/Tdie)", double.NaN) };
        var res = SensorSelection.Choose(pool);
        Assert.Empty(res.Chosen);
    }

    [Fact]
    public void загрузкуGpuБерётЯдроАНеD3D()
    {
        var pool = new List<RawSensor>
        {
            R("Load", "NVIDIA GeForce RTX 4090", "GpuNvidia", "D3D 3D", 0.66),
            R("Load", "NVIDIA GeForce RTX 4090", "GpuNvidia", "GPU Core", 6),
            R("Load", "NVIDIA GeForce RTX 4090", "GpuNvidia", "GPU Memory", 97.13),
        };
        var res = SensorSelection.Choose(pool);
        Assert.Equal("GPU Core", res.Chosen[SensorIds.GpuLoad].Sensor);
    }
}

public class SensorMapTests
{
    private static SensorSnapshot Snap(params (string Id, double V)[] vals) =>
        new(vals.ToDictionary(v => v.Id, v => v.V), DateTimeOffset.Now, "test", Array.Empty<RawSensor>());

    [Fact]
    public void восемьШтатныхСлотовВсеЗаполняются()
    {
        var snap = Snap(
            (SensorIds.CpuMhz, 3200.4), (SensorIds.GpuMhz, 1400.6), (SensorIds.CpuTemp, 61.2),
            (SensorIds.GpuTemp, 42.0), (SensorIds.CpuLoad, 11.7), (SensorIds.GpuLoad, 6.4),
            (SensorIds.RamLoad, 84.06), (SensorIds.CpuFan, 812.0));

        var plans = SensorMap.Build(snap);
        Assert.Equal(8, plans.Count);
        Assert.All(plans, p => Assert.True(p.HasValue, p.Note));
        Assert.Equal((short)3200, plans.Single(p => p.Mode == 1).Frame.Value);
        Assert.Equal((short)1401, plans.Single(p => p.Mode == 2).Frame.Value);      // округление
        Assert.Equal((short)61, plans.Single(p => p.Mode == 3).Frame.Value);
        Assert.Equal((short)12, plans.Single(p => p.Mode == 5).Frame.Value);
        Assert.Equal((short)84, plans.Single(p => p.Mode == 7).Frame.Value);
        Assert.Equal((short)812, plans.Single(p => p.Mode == 8).Frame.Value);
        Assert.All(plans, p => Assert.True(IrisFrameBuilder.TryValidate(p.Frame, out _), p.Note));
    }

    [Fact]
    public void нетДатчикаВСлотеПоказываетсяДвеЧертые()
    {
        var snap = Snap((SensorIds.CpuLoad, 50));                    // только один сенсор есть
        var plans = SensorMap.Build(snap);

        Assert.Equal(8, plans.Count);
        var missing = plans.Where(p => !p.HasValue).ToList();
        Assert.Equal(7, missing.Count);
        Assert.All(missing, p =>
        {
            Assert.Equal((byte)18, p.Frame.Mode);
            Assert.Equal("--", p.Frame.Text);
        });
        Assert.Equal((byte)5, plans.Single(p => p.HasValue).Frame.Mode);
        Assert.Contains("cpu.temp", SensorMap.MissingIds(snap));
    }

    [Fact]
    public void значенияОбрезаютсяПоДиапазонуРежима()
    {
        Assert.Equal(150, SensorMap.ToPanelValue(SensorIds.CpuTemp, 197.4));     // потолок °C
        Assert.Equal(-50, SensorMap.ToPanelValue(SensorIds.CpuTemp, -63));       // пол °C
        Assert.Equal(100, SensorMap.ToPanelValue(SensorIds.CpuLoad, 100.9));
        Assert.Equal(9999, SensorMap.ToPanelValue(SensorIds.CaseFan1, 42000));
        Assert.Equal(9990, SensorMap.ToPanelValue(SensorIds.CpuMhz, 12345));
        Assert.Null(SensorMap.ToPanelValue(SensorIds.CpuLoad, double.NaN));
        Assert.Null(SensorMap.ToPanelValue("нет.такого.id", 10));
    }

    [Fact]
    public void порогиКольцаНеЛомаютКадр()
    {
        var snap = Snap((SensorIds.CpuTemp, 70));
        var plans = SensorMap.Build(snap, new[] { SlotConfig.ForMode(3) });
        var f = plans[0].Frame;
        Assert.Equal(20, f.LowThreshold);
        Assert.Equal(90, f.HighThreshold);
        Assert.True(IrisFrameBuilder.TryValidate(f, out var err), err);
    }
}
