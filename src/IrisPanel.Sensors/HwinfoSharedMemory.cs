using System.Text;
using IrisPanel.Core.Tooling;

namespace IrisPanel.Sensors;

/// <summary>Одно показание из общей памяти HWiNFO (едичица разбора, без канонического ID).</summary>
public sealed record HwSmReading(
    uint Type, uint SensorIndex, uint ReadingId, string LabelOrig, string Unit,
    double Value, double Min, double Max, double Avg, string SensorNameOrig);

/// <summary>
/// Разбор Shared Memory API HWiNFO Pro (мануал §11 «Shared Memory Support»). Путь выбран вместо
/// Remote Data Sharing: у HWiNFO64 Pro общая память публикуется всегда, а HTTP-порт 60000 у человека
/// не поднят (RESEARCH §12, docs/HARDWARE_NOTES.md 2026-12-15).
///
/// Раскладка подтверждена дампом живой секции `Global\HWiNFO_SENS_SM2` (HWiNFO64 Pro 8.60-6120,
/// ревизия 1) и сверена с LibreHardwareMonitor: «Physical Memory Load» 82,0 % против 82,36 % в LHM.
/// Смещения берём из заголовка, а не из констант: в 8.60 элементы шире старых описаний (добавлены
/// UTF-8 копии строк), поэтому шаг приходит из полей SizeOfElement.
///
///   заголовок:  "HWiS" | версия u32 | ревизия u32 | poll_time i64 (unix, сек)
///               | sensors_off u32 | sensors_stride u32 | sensors_count u32
///               | readings_off u32 | readings_stride u32 | readings_count u32
///   сенсор:     id u32 | instance u32 | name_orig[128] | name_user[128] | name_utf8[128]
///   показание:  type u32 | sensor_index u32 | reading_id u32 | label_orig[128] | label_user[128]
///               | unit_orig[16] | value f64 | min f64 | max f64 | avg f64 | label_utf8[128] | unit_utf8[16]
///
/// Типы показаний (замер по дампу): 1=температура, 2=напряжение, 3=об/мин, 4=ток, 5=мощность,
/// 6=частота, 7=загрузка %, 8=прочее.
/// </summary>
public static class HwinfoSharedMemory
{
    public const string SectionName = @"Global\HWiNFO_SENS_SM2";
    public const uint Signature = 0x53695748;      // "HWiS" little-endian
    public const int StringLength = 128;
    public const int UnitLength = 16;
    public const int HeaderSize = 48;

    // смещения внутри показания (rev 1, HWiNFO 8.60): значения идут сразу за unit_orig
    public const int ReadingType = 0;
    public const int ReadingSensorIndex = 4;
    public const int ReadingId = 8;
    public const int ReadingLabelOrig = 12;
    public const int ReadingLabelUser = 140;
    public const int ReadingUnitOrig = 268;
    public const int ReadingValue = 284;
    public const int ReadingValueMin = 292;
    public const int ReadingValueMax = 300;
    public const int ReadingValueAvg = 308;
    public const int ReadingLabelUtf8 = 316;
    public const int ReadingUnitUtf8 = 444;

    public sealed record Header(
        uint Version, uint Revision, long PollTime,
        uint SensorsOffset, uint SensorsStride, uint SensorsCount,
        uint ReadingsOffset, uint ReadingsStride, uint ReadingsCount);

    /// <summary>
    /// Канонический тип сенсора в терминах SensorSelection («Temperature», «Load», …).
    /// Тип 8 у HWiNFO — «прочее», а под него свалены и проценты загрузки памяти, и МБ, и FPS:
    /// поэтому для него категорию определяем по единице (единицы локализованы — берём и EN, и RU).
    /// Замер по дампу 2026-12-15: единицы типа 8 = %, МБ, ГБ, MB/s, KB/s, FPS, ms, x, Yes/No, T, GT/s.
    /// </summary>
    public static string TypeName(uint type, string unit = "")
    {
        switch (type)
        {
            case 1: return "Temperature";
            case 2: return "Voltage";
            case 3: return "Fan";
            case 4: return "Current";
            case 5: return "Power";
            case 6: return "Clock";
            case 7: return "Load";
        }
        var u = unit.Trim().ToLowerInvariant();
        if (u.Length == 0) return "Other";
        if (u.Contains('%')) return "Load";
        if (u.Contains("mhz") || u.Contains("ггц") || u.Contains("мгц")) return "Clock";
        if (u.Contains("rpm") || u.Contains("об/мин") || u.Contains("об/мин")) return "Fan";
        if (u.Contains("°c") || u.Contains("℃") || u.Contains("deg")) return "Temperature";
        if (u is "v" or "в") return "Voltage";
        if (u is "w" or "вт") return "Power";
        return "Other";
    }

    public static Header? ParseHeader(byte[] data)
    {
        if (data.Length < HeaderSize) return null;
        var sig = BitConverter.ToUInt32(data, 0);
        if (sig != Signature) return null;
        var ver = BitConverter.ToUInt32(data, 4);
        var rev = BitConverter.ToUInt32(data, 8);
        var poll = BitConverter.ToInt64(data, 12);
        var so = BitConverter.ToUInt32(data, 20);
        var ssz = BitConverter.ToUInt32(data, 24);
        var sn = BitConverter.ToUInt32(data, 28);
        var ro = BitConverter.ToUInt32(data, 32);
        var rsz = BitConverter.ToUInt32(data, 36);
        var rn = BitConverter.ToUInt32(data, 40);
        if (rsz < ReadingValueAvg + 8 || sn > 100_000 || rn > 1_000_000) return null;
        return new Header(ver, rev, poll, so, ssz, sn, ro, rsz, rn);
    }

    /// <summary>Разбор показаний из дампа; null — заголовок не читается (секция чужая или обрезана).</summary>
    public static IReadOnlyList<HwSmReading>? Parse(byte[] data)
    {
        var h = ParseHeader(data);
        if (h is null) return null;

        var sensors = new List<string>();
        for (uint i = 0; i < h.SensorsCount; i++)
        {
            long b = h.SensorsOffset + (long)i * h.SensorsStride;
            sensors.Add(b + StringLength <= data.Length
                ? Str(data, b + 8, StringLength)                       // name_orig: он всегда ASCII-стабилен
                : "");
        }

        var outList = new List<HwSmReading>((int)h.ReadingsCount);
        for (uint i = 0; i < h.ReadingsCount; i++)
        {
            long b = h.ReadingsOffset + (long)i * h.ReadingsStride;
            if (b + ReadingValueAvg + 8 > data.Length) break;
            var type = BitConverter.ToUInt32(data, (int)b + ReadingType);
            var sidx = BitConverter.ToUInt32(data, (int)b + ReadingSensorIndex);
            var rid = BitConverter.ToUInt32(data, (int)b + ReadingId);
            var label = Str(data, b + ReadingLabelOrig, StringLength);
            var unit = Str(data, b + ReadingUnitOrig, UnitLength);
            var val = BitConverter.ToDouble(data, (int)b + ReadingValue);
            var min = BitConverter.ToDouble(data, (int)b + ReadingValueMin);
            var max = BitConverter.ToDouble(data, (int)b + ReadingValueMax);
            var avg = BitConverter.ToDouble(data, (int)b + ReadingValueAvg);
            outList.Add(new HwSmReading(type, sidx, rid, label, unit, val, min, max, avg,
                sidx < sensors.Count ? sensors[(int)sidx] : ""));
        }
        return outList;
    }

    /// <summary>
    /// Показания → RawSensor для обычной очереди M3 (`SensorSelection` → канонические ID).
    /// Bus выводим из имени источника, потому что HWiNFO не даёт шину напрямую.
    /// </summary>
    public static IReadOnlyList<RawSensor> ToRaw(IReadOnlyList<HwSmReading> readings)
    {
        var list = new List<RawSensor>(readings.Count);
        foreach (var r in readings)
        {
            if (double.IsNaN(r.Value) || double.IsInfinity(r.Value)) continue;
            list.Add(new RawSensor(TypeName(r.Type, r.Unit), r.SensorNameOrig,
                BusOf(r.SensorNameOrig, r.LabelOrig, r.Type),
                r.LabelOrig, r.Value, unchecked((int)r.ReadingId)));
        }
        return list;
    }

    /// <summary>
    /// Шина выводится и из имени источника, и из метки показания: HWiNFO относит «Memory» к
    /// «System: …», а `SensorSelection` ждёт Memory именно по шине/оборудованию.
    /// </summary>
    private static string BusOf(string sensorName, string label, uint type)
    {
        var s = (sensorName + " " + label).ToLowerInvariant();
        if (s.Contains("cpu") || s.Contains("цп") || s.Contains("процессор")) return "CPU";
        if (s.Contains("gpu") || s.Contains("geforce") || s.Contains("nvidia") || s.Contains("radeon")) return "GPU";
        if (s.Contains("memory") || s.Contains("ram") || s.Contains("память")) return "Memory";
        return type switch { 3 => "SuperIO", 1 => "Motherboard", _ => "Other" };
    }

    /// <summary>
    /// Строка из фиксированного поля. Интерфейс отдаёт и ANSI (cp1251), и UTF-8 копии; пробуем UTF-8,
    /// а иначе раскодируем cp1251 сами — подключать System.Text.Encoding.CodePages ради пары строк
    /// незачем, а GetEncoding(1251) без провайдера бросает NotSupportedException.
    /// </summary>
    private static string Str(byte[] data, long offset, int len)
    {
        if (offset < 0 || offset + len > data.Length) return "";
        var end = (int)offset;
        var stop = (int)offset + len;
        while (end < stop && data[end] != 0) end++;
        var bytes = new byte[end - (int)offset];
        Array.Copy(data, offset, bytes, 0, bytes.Length);
        var utf8 = Encoding.UTF8.GetString(bytes);
        if (!utf8.Contains('\uFFFD')) return utf8;
        return DecodeCp1251(bytes);
    }

    /// <summary>Минимальный cp1251: кириллица (0xC0..0xFF → U+0410..U+044F) и частые символы единиц.</summary>
    public static string DecodeCp1251(byte[] bytes)
    {
        var cs = new char[bytes.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            cs[i] = b switch
            {
                >= 0xC0 and <= 0xFF => (char)(b + 0x350),
                0xB0 => '°',
                0xB8 => 'Ё',
                0xA8 => 'ё',
                0xA0 => '\u00A0',
                0x96 => '-',
                0x97 => '\u2014',
                0x85 => '\u2026',
                _ => (char)b,
            };
        }
        return new string(cs);
    }
}

/// <summary>
/// Источник телеметрии: общая память HWiNFO Pro. Не требует ни RDS, ни прав администратора у нашего
/// приложения (чтение между уровнями целостности разрешено), но требует, чтобы HWiNFO был запущен с
/// включённой «Shared Memory Support» и активным экраном сенсоров.
/// </summary>
public sealed class HwinfoSharedMemorySource : ISensorSource
{
    private readonly string _sectionName;
    private IReadOnlyList<RawSensor> _lastRaw = Array.Empty<RawSensor>();

    public string Name => "hwinfo";
    public SourceStatus Status { get; private set; } = new(SourceState.NotRunning, "секция ещё не открывалась");

    public HwinfoSharedMemorySource(string? sectionName = null)
        => _sectionName = sectionName ?? HwinfoSharedMemory.SectionName;

    public Task<SourceStatus> StartAsync(CancellationToken ct)
    {
        using var probe = NamedSection.TryOpen(_sectionName);
        Status = probe is null
            ? new SourceStatus(SourceState.NotRunning, $"секция {_sectionName} не найдена",
                "в HWiNFO: Settings → General → «Shared Memory Support», затем перезапуск HWiNFO и " +
                "открытый экран Sensors (в не-Pro версиях функция гаснет через 12 часов)")
            : new SourceStatus(SourceState.Ok, $"секция {_sectionName} открыта, регион {probe.Size} Б");
        return Task.FromResult(Status);
    }

    public Task<SensorSnapshot> ReadAsync(CancellationToken ct)
    {
        using var sec = NamedSection.TryOpen(_sectionName);
        if (sec is null)
        {
            Status = new SourceStatus(SourceState.NotRunning, $"секция {_sectionName} пропала",
                "HWiNFO закрыт или выключил общую память");
            return Task.FromResult(new SensorSnapshot(new Dictionary<string, double>(), DateTimeOffset.Now,
                Name, _lastRaw));
        }

        // снимок должен описывать один и тот же опрос: читаем заголовок до и после, сверяем poll_time
        var head = sec.Read(0, HwinfoSharedMemory.HeaderSize);
        var h = HwinfoSharedMemory.ParseHeader(head);
        if (h is null)
        {
            Status = new SourceStatus(SourceState.Error, "заголовок секции не распознаётся",
                "проверь версию HWiNFO: интерфейс должен быть SM v2 (сигнатура HWiS)");
            return Task.FromResult(new SensorSnapshot(new Dictionary<string, double>(), DateTimeOffset.Now,
                Name, _lastRaw));
        }

        long need = Math.Min(sec.Size, (long)h.ReadingsOffset + (long)h.ReadingsCount * h.ReadingsStride);
        var body = sec.Read(0, (int)need);
        var readings = HwinfoSharedMemory.Parse(body);
        if (readings is null || readings.Count == 0)
        {
            Status = new SourceStatus(SourceState.Error, "показаний в секции нет",
                "открой в HWiNFO экран Sensors — без него общая память пустая");
            return Task.FromResult(new SensorSnapshot(new Dictionary<string, double>(), DateTimeOffset.Now,
                Name, _lastRaw));
        }

        var after = HwinfoSharedMemory.ParseHeader(sec.Read(0, HwinfoSharedMemory.HeaderSize));
        var torn = after is null || after.PollTime != h.PollTime ||
                   after.ReadingsCount != h.ReadingsCount || after.ReadingsOffset != h.ReadingsOffset;

        var raws = HwinfoSharedMemory.ToRaw(readings);
        _lastRaw = raws;
        var chosen = SensorSelection.Choose(raws);
        var values = new Dictionary<string, double>();
        foreach (var (id, r) in chosen.Chosen)
            if (r.HasValue) values[id] = r.Value!.Value;

        var state = values.Count > 0 ? SourceState.Ok : SourceState.Partial;
        Status = new SourceStatus(state,
            $"{readings.Count} показаний, закрыто ID: {values.Count}/{SensorIds.All.Count}" +
            (torn ? " (снимок перекосился между опросами — следующий будет ровнее)" : ""));
        return Task.FromResult(new SensorSnapshot(values, DateTimeOffset.Now, Name, raws));
    }

    public Task StopAsync() => Task.CompletedTask;
}

/// <summary>Фабрики источников: выбор транспорта остаётся внутри библиотеки (GUI, CLI и live-циклы
/// про него не должны помнить).</summary>
public static class SensorSources
{
    /// <summary>
    /// `hwinfo`: сначала Shared Memory API (HWiNFO Pro публикует секцию `Global\HWiNFO_SENS_SM2` —
    /// работает без Remote Data Sharing и без прав администратора у нашего приложения), а если секции
    /// нет — старый путь через HTTP/JSON на 60000.
    /// </summary>
    public static ISensorSource Hwinfo(string? url = null, string? mappingFile = null)
    {
        using var probe = NamedSection.TryOpen(HwinfoSharedMemory.SectionName);
        // секция есть — HTTP не нужен вовсе
        if (probe is not null) return new HwinfoSharedMemorySource();
        return url is null
            ? new HwinfoSensorSource(mappingFile: mappingFile)
            : new HwinfoSensorSource(url, mappingFile);
    }

    /// <summary>Композиция: LHM + HWiNFO (что закрыто у одного, берётся у другого).</summary>
    public static ISensorSource Composite(string? url = null, string? mappingFile = null)
        => new CompositeSensorSource(new LhmSensorSource(), Hwinfo(url, mappingFile));
}
