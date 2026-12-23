using System.Text;
using IrisPanel.Sensors;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>
/// M3: разбор Shared Memory API HWiNFO Pro. Тесты на синтетическом снимке, собранном по раскладке,
/// подтверждённой дампом живой секции (HWiNFO64 Pro 8.60-6120): заголовок 48 Б, сенсор 392 Б,
/// показание 460 Б со значениями по +284. Так проверка не зависит от запущенного HWiNFO.
/// </summary>
public class HwinfoSharedMemoryTests
{
    private const int SensorStride = 392;
    private const int ReadingStride = 460;

    private static void Put(byte[] buf, int off, string s, int max)
    {
        var b = Encoding.ASCII.GetBytes(s);
        Array.Copy(b, 0, buf, off, Math.Min(b.Length, max));
    }

    private static byte[] Sensor(uint id, uint instance, string name)
    {
        var b = new byte[SensorStride];
        Array.Copy(BitConverter.GetBytes(id), 0, b, 0, 4);
        Array.Copy(BitConverter.GetBytes(instance), 0, b, 4, 4);
        Put(b, 8, name, 128);
        Put(b, 136, name, 128);
        Put(b, 264, name, 128);
        return b;
    }

    private static byte[] Reading(uint type, uint sensorIndex, uint id, string label, string unit,
        double value, double min = 0, double max = 0, double avg = 0)
    {
        var b = new byte[ReadingStride];
        Array.Copy(BitConverter.GetBytes(type), 0, b, 0, 4);
        Array.Copy(BitConverter.GetBytes(sensorIndex), 0, b, 4, 4);
        Array.Copy(BitConverter.GetBytes(id), 0, b, 8, 4);
        Put(b, 12, label, 128);
        Put(b, 140, label, 128);
        Put(b, 268, unit, 16);
        foreach (var (off, v) in new[] { (284, value), (292, min), (300, max), (308, avg) })
            Array.Copy(BitConverter.GetBytes(v), 0, b, off, 8);
        Put(b, 316, label, 128);
        Put(b, 444, unit, 16);
        return b;
    }

    private static byte[] Image(byte[] sensors, byte[][] readings)
    {
        int so = 48;
        int ro = so + sensors.Length;
        var buf = new byte[ro + readings.Sum(r => r.Length)];
        Array.Copy(BitConverter.GetBytes(0x53695748u), 0, buf, 0, 4);   // "HWiS"
        Array.Copy(BitConverter.GetBytes(2u), 0, buf, 4, 4);            // версия
        Array.Copy(BitConverter.GetBytes(1u), 0, buf, 8, 4);            // ревизия
        Array.Copy(BitConverter.GetBytes(1_797_345_704L), 0, buf, 12, 8); // poll_time
        foreach (var (off, v) in new[] { (20, so), (24, SensorStride), (28, sensors.Length / SensorStride),
                                         (32, ro), (36, ReadingStride), (40, readings.Length) })
            Array.Copy(BitConverter.GetBytes((uint)v), 0, buf, off, 4);
        Array.Copy(sensors, 0, buf, so, sensors.Length);
        int p = ro;
        foreach (var r in readings) { Array.Copy(r, 0, buf, p, r.Length); p += r.Length; }
        return buf;
    }

    private static byte[] TypicalImage() => Image(
        Sensor(0xF0000301, 0, "CPU [#0]: Intel Core i9-14900K: Enhanced")
            .Concat(Sensor(0xF0000310, 0, "NVIDIA GeForce RTX 4090"))
            .Concat(Sensor(0x08000000, 0, "System: ASUS")).ToArray(),
        new[]
        {
            Reading(1, 0, 0x01000001, "CPU (Tctl/Tdie)", "C", 61.5),
            Reading(6, 0, 0x06000002, "Core Clocks", "MHz", 5400.0),
            Reading(7, 0, 0x07000003, "CPU Total", "%", 12.5),
            Reading(3, 0, 0x03000004, "CPU Fan", "RPM", 890.0),
            Reading(1, 1, 0x01000005, "GPU Core", "C", 46.0),
            Reading(7, 1, 0x07000006, "GPU Core", "%", 17.0),
            Reading(7, 2, 0x07000007, "Memory", "%", 82.0),
        });

    [Fact]
    public void ЗаголовокЧитаетсяИОтбраковываетЧужое()
    {
        var h = HwinfoSharedMemory.ParseHeader(TypicalImage());
        Assert.NotNull(h);
        Assert.Equal(2u, h!.Version);
        Assert.Equal(7u, h.ReadingsCount);
        Assert.Null(HwinfoSharedMemory.ParseHeader(new byte[8]));
        Assert.Null(HwinfoSharedMemory.ParseHeader(new byte[48]));          // нули: сигнатура не та
    }

    [Fact]
    public void ПоказанияРазбираютсяСоСмещенийИзЗаголовка()
    {
        var rs = HwinfoSharedMemory.Parse(TypicalImage())!;
        Assert.Equal(7, rs.Count);
        var temp = rs.First(r => r.LabelOrig == "CPU (Tctl/Tdie)");
        Assert.Equal(61.5, temp.Value);
        Assert.Equal("CPU [#0]: Intel Core i9-14900K: Enhanced", temp.SensorNameOrig);
        Assert.Equal(5400.0, rs.First(r => r.LabelOrig == "Core Clocks").Value);
        Assert.Equal(46.0, rs.First(r => r.SensorIndex == 1 && r.Type == 1).Value);
    }

    [Fact]
    public void ТипыПереводятсяВПривычнуюКлассификацию()
    {
        Assert.Equal("Temperature", HwinfoSharedMemory.TypeName(1));
        Assert.Equal("Voltage", HwinfoSharedMemory.TypeName(2));
        Assert.Equal("Fan", HwinfoSharedMemory.TypeName(3));
        Assert.Equal("Clock", HwinfoSharedMemory.TypeName(6));
        Assert.Equal("Load", HwinfoSharedMemory.TypeName(7));
        Assert.Equal("Other", HwinfoSharedMemory.TypeName(8));
    }

    [Fact]
    public void РеальныйСнимокHWiNFOРазбираетсяИЗакрываетId()
    {
        // TestData/hwinfo-sm2-sample.bin — дамп живой секции Global\HWiNFO_SENS_SM2
        // (HWiNFO64 Pro 8.60-6120, 26 сенсоров по 392 Б, 705 показаний по 460 Б), обрезанный до конца
        // массива показаний. защищает раскладку от молчаливого обновления HWiNFO.
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "hwinfo-sm2-sample.bin");
        Assert.True(File.Exists(path), "нет фикстуры " + path);
        var data = File.ReadAllBytes(path);
        var h = HwinfoSharedMemory.ParseHeader(data);
        Assert.NotNull(h);
        Assert.Equal(2u, h!.Version);
        Assert.Equal(392u, h.SensorsStride);
        Assert.Equal(460u, h.ReadingsStride);

        var readings = HwinfoSharedMemory.Parse(data)!;
        Assert.Equal((int)h.ReadingsCount, readings.Count);
        Assert.Contains(readings, r => r.Type == 1 && r.Value is > 20 and < 110);      // температуры
        Assert.Contains(readings, r => r.Type == 3 && r.Value is > 0 and < 20000);      // вентиляторы

        var chosen = SensorSelection.Choose(HwinfoSharedMemory.ToRaw(readings)).Chosen;
        // значения фикстуры: загрузка памяти 83,3 %, частоты ядер 5300…5600 МГц, температуры 30…70 °C
        Assert.Equal(83.3, chosen[SensorIds.RamLoad].Value!.Value, 4);
        Assert.InRange(chosen[SensorIds.CpuMhz].Value!.Value, 5000, 6000);   // не «Bus Clock» 100 МГц
        Assert.InRange(chosen[SensorIds.CpuTemp].Value!.Value, 20, 110);
        Assert.InRange(chosen[SensorIds.GpuTemp].Value!.Value, 20, 110);
        Assert.True(chosen.ContainsKey(SensorIds.CpuFan), "cpu.fan не закрыт: " +
            string.Join(",", chosen.Keys));
    }

    [Fact]
    public void ПрочееТип8КлассифицируетсяПоЕдиницам()
    {
        // HWiNFO прячет загрузку памяти под тип 8 — без единиц ram.load не закрыть
        Assert.Equal("Load", HwinfoSharedMemory.TypeName(8, "%"));
        Assert.Equal("Clock", HwinfoSharedMemory.TypeName(8, "МГц"));
        Assert.Equal("Fan", HwinfoSharedMemory.TypeName(8, "RPM"));
        Assert.Equal("Other", HwinfoSharedMemory.TypeName(8, "Yes/No"));
        Assert.Equal("Other", HwinfoSharedMemory.TypeName(8, "МБ"));
        Assert.Equal("Other", HwinfoSharedMemory.TypeName(8, ""));
    }

    [Fact]
    public void Cp1251РаскодировываетсяБезДополнительныхПакетов()
    {
        // «МГц» в cp1251
        var bytes = new byte[] { 0xCC, 0xC3, 0xF6 };   // «МГц» из живого дампа
        // байты взяты из живого дампа: единица «МГц» у HWiNFO именно такая
        Assert.Equal("МГц", HwinfoSharedMemory.DecodeCp1251(bytes));
    }

    [Fact]
    public void ОтборЗакрываетКаноническиеIdБезHWiNFOЗаПусто()
    {
        var raws = HwinfoSharedMemory.ToRaw(HwinfoSharedMemory.Parse(TypicalImage())!);
        var chosen = SensorSelection.Choose(raws).Chosen;
        Assert.Equal(61.5, Assert.Contains(SensorIds.CpuTemp, chosen).Value);
        Assert.Equal(5400.0, Assert.Contains(SensorIds.CpuMhz, chosen).Value);
        Assert.Equal(12.5, Assert.Contains(SensorIds.CpuLoad, chosen).Value);
        Assert.Equal(46.0, Assert.Contains(SensorIds.GpuTemp, chosen).Value);
        Assert.Equal(82.0, Assert.Contains(SensorIds.RamLoad, chosen).Value);
        Assert.Equal(890.0, Assert.Contains(SensorIds.CpuFan, chosen).Value);
    }

    [Fact]
    public void ИсточникНеСтартуетБезСекции()
    {
        var src = new HwinfoSharedMemorySource(@"Local\ЭтогоТочноНет");
        var st = src.StartAsync(CancellationToken.None).Result;
        Assert.Equal(SourceState.NotRunning, st.State);
        Assert.Contains("Shared Memory Support", st.Hint ?? "");
    }

    [Fact]
    public void ФабрикаНеЛомаетсяКогдаСекцииНет()
    {
        var src = SensorSources.Hwinfo("http://127.0.0.1:59999/json.json");
        Assert.Equal("hwinfo", src.Name);
    }
}
