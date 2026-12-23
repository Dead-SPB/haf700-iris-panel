using System.Text;
using IrisPanel.Sensors;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>Протокол хелпера (M3) и разбор RemoteHWInfo — чистые тесты без сети и железа.</summary>
public class SensorProtocolTests
{
    [Fact]
    public void снапшотКодитсяИРазбираетсяОбратно()
    {
        var sensors = new List<RawSensor>
        {
            new("Temperature", "Intel Core i9-14900K", "Cpu", "CPU (Tctl/Tdie)", 61),
            new("Fan", "OCTO", "Cooler", "Fan #1", 502),
            new("Load", "Total Memory", "Memory", "Memory", null),
        };
        var line = LhmProtocol.EncodeSnap(new LhmProtocol.Snap(7, new DateTimeOffset(2026, 12, 14, 16, 40, 0, TimeSpan.FromHours(3)), sensors));

        var back = LhmProtocol.Decode(line) as LhmProtocol.Snap;
        Assert.NotNull(back);
        Assert.Equal(7, back!.Seq);
        Assert.Equal(3, back.Sensors.Count);
        Assert.Equal("CPU (Tctl/Tdie)", back.Sensors[0].Sensor);
        Assert.Equal(61, back.Sensors[0].Value);
        Assert.Null(back.Sensors[2].Value);
        Assert.False(back.Sensors[2].HasValue);
    }

    [Fact]
    public void helloРазбираетсяИОшибкиТоже()
    {
        var h = LhmProtocol.Decode(LhmProtocol.EncodeHello(
            new LhmProtocol.Hello("IrisSensors", "1.0", 1000, true, "0.9.6"))) as LhmProtocol.Hello;
        Assert.NotNull(h);
        Assert.True(h!.Elevated);
        Assert.Equal(1000, h.IntervalMs);

        Assert.IsType<LhmProtocol.Err>(LhmProtocol.Decode(LhmProtocol.EncodeError("нет драйвера")));
        Assert.Null(LhmProtocol.Decode("не json"));
        Assert.Null(LhmProtocol.Decode(""));
    }

    [Fact]
    public void гигагерцыПриводятсяКМегагерцамТолькоДляЧастот()
    {
        Assert.Equal(5100, LhmProtocol.Normalize(SensorIds.CpuMhz, 5.1));
        Assert.Equal(465, LhmProtocol.Normalize(SensorIds.GpuMhz, 465));
        Assert.Equal(61, LhmProtocol.Normalize(SensorIds.CpuTemp, 61));
        Assert.Equal(0.5, LhmProtocol.Normalize(SensorIds.CpuLoad, 0.5));      // проценты не трогаем
    }

    [Fact]
    public void снимокИзСнапшотаПолучаетКаноническиеID()
    {
        var snap = new LhmProtocol.Snap(1, DateTimeOffset.Now, new List<RawSensor>
        {
            new("Temperature", "Intel Core i9-14900K", "Cpu", "CPU (Tctl/Tdie)", 61),
            new("Clock", "Intel Core i9-14900K", "Cpu", "Core Clocks", 5.1),      // ГГц → МГц
            new("Load", "Intel Core i9-14900K", "Cpu", "CPU Total", 11.7),
            new("Load", "Total Memory", "Memory", "Memory", 84),
        });
        var s = LhmProtocol.ToSnapshot(snap);
        Assert.Equal(5100, s.Value(SensorIds.CpuMhz));
        Assert.Equal(61, s.Value(SensorIds.CpuTemp));
        Assert.Equal(11.7, s.Value(SensorIds.CpuLoad));
        Assert.Equal(84, s.Value(SensorIds.RamLoad));
        Assert.Null(s.Value(SensorIds.GpuTemp));
    }

    [Fact]
    public void удалённыйМаппингПерекрываетЭвристику()
    {
        var pinned = new Dictionary<string, string>
        {
            [SensorIds.CpuTemp] = "Temperature|Nuvoton|SuperIO|CPU (Tctl/Tdie)",
        };
        var path = Path.Combine(Path.GetTempPath(), "iris_map_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            SensorMappingStore.Save(path, pinned.ToDictionary(kv => kv.Key,
                kv => new RawSensor("Temperature", "Nuvoton", "SuperIO", "CPU (Tctl/Tdie)", 77)));
            Assert.True(SensorMappingStore.TryLoad(path, out var loaded));
            Assert.Equal("Temperature|Nuvoton|SuperIO|CPU (Tctl/Tdie)", loaded[SensorIds.CpuTemp]);
        }
        finally { File.Delete(path); }
    }
}

public class HwinfoJsonTests
{
    [Fact]
    public void разбираетФорматSensorsИФорматResult()
    {
        var json = """
        {"sensors":[
          {"sensor_id":1000,"sensor_name":"CPU (Tctl/Tdie)","sensor_type":"Temperature","hardware_name":"Intel Core i9-14900K","sensor_value":61.5},
          {"sensor_id":1001,"sensor_name":"CPU Total","parameter":"Load","hardware_name":"Intel Core i9-14900K","sensor_value_string":"11.71 %"}
        ]}
        """;
        var raws = HwinfoJson.Parse(json);
        Assert.Equal(2, raws.Count);
        Assert.Equal(61.5, raws[0].Value);
        Assert.Equal(11.71, raws[1].Value);              // из строки со значением
        Assert.Equal("Load", raws[1].Type);              // поле parameter как тип
    }

    [Fact]
    public void снимокHWiNFOЧерезМаппингИЧерезЭвристику()
    {
        var json = """
        {"result":[
          {"id":10,"name":"CPU (Tctl/Tdie)","type":"Temperature","hardware_name":"Ryzen 7 5800X","value":55},
          {"id":11,"name":"Total","type":"Load","hardware_name":"Ryzen 7 5800X","value":7},
          {"id":12,"name":"Memory","type":"Load","hardware_name":"Generic Memory","value":63},
          {"id":13,"name":"GPU Core","type":"Temperature","hardware_name":"NVIDIA GeForce RTX 3070","value":39},
          {"id":14,"name":"GPU Core","type":"Clock","hardware_name":"NVIDIA GeForce RTX 3070","value":1402},
          {"id":15,"name":"GPU Load","type":"Load","hardware_name":"NVIDIA GeForce RTX 3070","value":22}
        ]}
        """;
        var raws = HwinfoJson.Parse(json);
        var snap = HwinfoJson.ToSnapshot(raws, DateTimeOffset.Now);
        Assert.Equal(55, snap.Value(SensorIds.CpuTemp));
        Assert.Equal(7, snap.Value(SensorIds.CpuLoad));
        Assert.Equal(63, snap.Value(SensorIds.RamLoad));
        Assert.Equal(39, snap.Value(SensorIds.GpuTemp));
        Assert.Equal(1402, snap.Value(SensorIds.GpuMhz));
        Assert.Equal(22, snap.Value(SensorIds.GpuLoad));

        var pinned = new Dictionary<string, string> { ["cpu.temp"] = "10" };
        var byId = HwinfoJson.ApplyMapping(raws, pinned);
        Assert.Equal(55, byId[SensorIds.CpuTemp]);
    }

    [Fact]
    public void пустойИлиНепонятныйОтветНеПадает()
    {
        Assert.Empty(HwinfoJson.Parse("{}"));
        Assert.Empty(HwinfoJson.Parse("[]"));
        Assert.Empty(HwinfoJson.Parse("{\"sensors\":[1,2,3]}"));
    }
}
