namespace IrisPanel.Sensors;

/// <summary>
/// Сырое описание сенсора от источника (LHM-хелпер или HWiNFO), ещё без канонического ID.
/// </summary>
/// <param name="Type">Тип по классификации источника: Temperature, Load, Clock, Fan, …</param>
/// <param name="Hardware">Имя устройства, которому принадлежит сенсор («AMD Ryzen 7 5800X»).</param>
/// <param name="Bus">Шина/категория («CPU», «GPU», «Memory», «SuperIO», «PCIe»…).</param>
/// <param name="Sensor">Имя сенсора («CPU (Tctl/Tdie)», «GPU Core», «Total», «CPU Fan»…).</param>
/// <param name="Value">Значение в единицах источника; null/NaN = «нет данных».</param>
/// <param name="Id">Числовой id сенсора у источника (HWiNFO sensor_id), 0 если источника нет в списке.</param>
public sealed record RawSensor(string Type, string Hardware, string Bus, string Sensor, double? Value, int Id = 0)
{
    /// <summary>Устойчивый ключ сенсора: одинаков между запусками одного железа.</summary>
    public string Key => $"{Type}|{Hardware}|{Bus}|{Sensor}";

    public bool HasValue => Value is double v && !double.IsNaN(v) && !double.IsInfinity(v);
}

/// <summary>
/// Чистая эвристика «сырой сенсор → канонический ID» (M3). Работает без железа, покрыта тестами:
/// на вход подаём список <see cref="RawSensor"/>, на выходе — что выбрано для каждого ID панели.
/// Правила собраны из названий LibreHardwareMonitor и RemoteHWInfo; при конфликте выигрывает
/// первое совпадение по приоритетному списку подстрок, дальше — самый «похожий» сенсор.
/// </summary>
public static class SensorSelection
{
    private static readonly string[] CpuHardwareHints =
        { "cpu", "ryzen", "threadripper", "core i", "xeon", "athlon", "intel(", "amd " };
    private static readonly string[] GpuHints =
        { "geforce", "nvidia", "rtx", "gtx", "radeon", "arc", "iris xe", "vega", "gpu" };

    /// <summary>Приоритет имён сенсоров для каждого канонического ID (первые совпадения важнее).</summary>
    private static readonly IReadOnlyDictionary<string, string[]> NamePriority = new Dictionary<string, string[]>
    {
        [SensorIds.CpuTemp] = new[] { "tctl", "tdie", "package", "cpu temperature", "cpu (", "core (max)", "core average" },
        [SensorIds.GpuTemp] = new[] { "gpu core", "gpu temperature", "hot spot", "gpu" },
        [SensorIds.CpuLoad] = new[] { "total", "cpu usage", "cpu load", "utilization" },
        // LHM называет загрузку графического ядра «GPU Core»; «D3D …» — это загрузка API, она хуже.
        [SensorIds.GpuLoad] = new[] { "gpu core", "gpu load", "core load", "gpu utilization", "d3d" },
        [SensorIds.RamLoad] = new[] { "memory", "ram", "total" },
        // «Bus Clock» — это опорная частота платы (100 МГц), для режима CPU MHz она бесполезна:
        // у HWiNFO реальные частоты называются «P-core 0 Clock»/«Core Clocks», их ставим выше
        [SensorIds.CpuMhz]   = new[] { "core clocks", "core clock", "cpu clock", "p-core", "e-core", "core", "bus clock" },
        [SensorIds.GpuMhz]   = new[] { "gpu core", "core clock", "gpu clock" },
        [SensorIds.CpuFan]   = new[] { "cpu fan", "cpu opt", "opt fan" },
    };

    /// <summary>Категория сенсора: какой канонический ID он вообще может закрыть.</summary>
    private static bool MatchesScope(RawSensor s, string canonicalId)
    {
        var cpu = IsCpu(s);
        var gpu = IsGpu(s);
        var mem = IsMemory(s);
        return canonicalId switch
        {
            SensorIds.CpuTemp => cpu && Eq(s.Type, "temperature"),
            SensorIds.GpuTemp => gpu && Eq(s.Type, "temperature"),
            SensorIds.CpuLoad => cpu && Eq(s.Type, "load"),
            SensorIds.GpuLoad => gpu && Eq(s.Type, "load"),
            SensorIds.RamLoad => mem && Eq(s.Type, "load"),
            SensorIds.CpuMhz  => cpu && Eq(s.Type, "clock"),
            SensorIds.GpuMhz  => gpu && Eq(s.Type, "clock"),
            SensorIds.CpuFan  => Eq(s.Type, "fan") && (cpu || Contains(s.Sensor, "cpu")),
            SensorIds.CaseFan1 or SensorIds.CaseFan2 or SensorIds.CaseFan3
                // Вентилятор видеокарты — не корпусной: реальные данные LHM (RTX 4090: «GPU Fan 1/2»)
                // показывают, что иначе он попадал бы в слоты case fan.
                or SensorIds.CaseFan4 or SensorIds.CaseFan5
                    => Eq(s.Type, "fan") && !Contains(s.Sensor, "cpu") && !Contains(s.Sensor, "pump") && !IsGpu(s),
            _ => false,
        };
    }

    public static readonly string[] CaseFanIds =
        { SensorIds.CaseFan1, SensorIds.CaseFan2, SensorIds.CaseFan3, SensorIds.CaseFan4, SensorIds.CaseFan5 };

    /// <summary>Результат выбора: канонический ID → конкретный сенсор.</summary>
    public sealed record Result(IReadOnlyDictionary<string, RawSensor> Chosen, IReadOnlyList<RawSensor> Unused);

    public static Result Choose(IEnumerable<RawSensor> raws)
    {
        var pool = raws.Where(r => r.HasValue).ToList();
        var chosen = new Dictionary<string, RawSensor>();
        var used = new HashSet<string>();

        // 1) не case-fan'ы: по приоритету имён
        foreach (var id in SensorIds.All.Except(CaseFanIds))
        {
            var pref = NamePriority.TryGetValue(id, out var p) ? p : Array.Empty<string>();
            var best = pool
                .Where(s => MatchesScope(s, id) && !used.Contains(s.Key))
                .OrderBy(s => PrefRank(s.Sensor, pref))
                .ThenByDescending(s => s.Value)
                .FirstOrDefault();
            if (best is not null)
            {
                chosen[id] = best;
                used.Add(best.Key);
            }
        }

        // 2) case-fan'ы: оставшиеся вентиляторы по алфавиту шины/имени
        var fans = pool
            .Where(s => Eq(s.Type, "fan") && !used.Contains(s.Key) && !Contains(s.Sensor, "pump") && !IsGpu(s))
            // приоритет шин: контроллер корпуса/материнки важнее прочего
            .OrderBy(s => BusRank(s.Bus))
            .ThenBy(s => s.Sensor, StringComparer.OrdinalIgnoreCase)
            .ToList();
        for (int i = 0; i < fans.Count && i < CaseFanIds.Length; i++)
        {
            chosen[CaseFanIds[i]] = fans[i];
            used.Add(fans[i].Key);
        }

        return new Result(chosen, pool.Where(s => !used.Contains(s.Key)).ToList());
    }

    private static int PrefRank(string sensor, string[] pref)
    {
        var low = sensor.ToLowerInvariant();
        for (int i = 0; i < pref.Length; i++)
            if (low.Contains(pref[i], StringComparison.Ordinal)) return i;
        return pref.Length + 1;
    }

    /// <summary>Порядок шин корпусных вентиляторов: SuperIO/материнка/контроллер СЖО, потом остальное.</summary>
    private static int BusRank(string bus) => bus.ToLowerInvariant() switch
    {
        "superio" => 0,
        "motherboard" => 1,
        "cooler" => 2,
        "controller" => 3,
        _ => 9,
    };

    private static bool IsCpu(RawSensor s) =>
        Eq(s.Bus, "cpu") || Contains(s.Hardware, CpuHardwareHints);

    private static bool IsGpu(RawSensor s) =>
        Eq(s.Bus, "gpu") || Contains(s.Hardware, GpuHints) || Contains(s.Sensor, GpuHints);

    private static bool IsMemory(RawSensor s) =>
        Eq(s.Bus, "memory") || Contains(s.Hardware, new[] { "memory", "ram" });

    private static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static bool Contains(string hay, string needle) =>
        hay.Contains(needle, StringComparison.OrdinalIgnoreCase);
    private static bool Contains(string hay, IEnumerable<string> needles) =>
        needles.Any(n => hay.Contains(n, StringComparison.OrdinalIgnoreCase));
}
