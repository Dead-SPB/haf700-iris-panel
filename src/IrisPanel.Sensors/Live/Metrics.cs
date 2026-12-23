namespace IrisPanel.Sensors.Live;

/// <summary>
/// Карточка метрики в окне (M6) — визуальный язык донора (pol4rfuchs/HAF700_EVO_Iris_LCD_control,
/// `app.py`: сетка карточек «заголовок / крупное значение / полоса / мин-макс»).
/// Максимум полосы берём из разумного предела датчика, а не из текущих данных, чтобы полоса
/// не прыгала от каждого значения.
/// </summary>
/// <param name="SensorId">Канонический ID из <see cref="SensorIds"/>.</param>
/// <param name="Title">Заголовок карточки (как его рисует панель: «CPU TEMPERATURE»).</param>
/// <param name="Unit">Приписка к значению.</param>
/// <param name="Maximum">Предел полосы.</param>
/// <param name="Format">Формат числа: «0» для оборотов и МГц, «0.0» для градусов и процентов.</param>
public sealed record MetricCard(string SensorId, string Title, string Unit, double Maximum, string Format = "0.0")
{
    public string Key => SensorId;
}

/// <summary>Набор карточек по умолчанию — те же девять, что у донора, плюс наши корпусные вентиляторы.</summary>
public static class MetricCards
{
    public static readonly MetricCard[] Default =
    {
        new(SensorIds.CpuMhz,     "CPU FREQUENCY",    " MHz", 6000, "0"),
        new(SensorIds.GpuMhz,     "GPU FREQUENCY",    " MHz", 3000, "0"),
        new(SensorIds.CpuTemp,    "CPU TEMPERATURE",  " °C",  110),
        new(SensorIds.GpuTemp,    "GPU TEMPERATURE",  " °C",  110),
        new(SensorIds.CpuLoad,    "CPU USAGE",        " %",   100),
        new(SensorIds.GpuLoad,    "GPU USAGE",        " %",   100),
        new(SensorIds.RamLoad,    "RAM USAGE",        " %",   100),
        new(SensorIds.CpuFan,     "CPU FAN",          " об/мин", 3000, "0"),
        new(SensorIds.CaseFan1,   "CASE FAN 1",       " об/мин", 3000, "0"),
    };
}

/// <summary>
/// Мин/макс по каждому датчику за сеанс — донорская строка «min/max» под карточкой и кнопка сброса.
/// Отдельный класс, потому что это чистая логика, которую надо покрыть тестами без железа.
/// </summary>
public sealed class MetricExtrema
{

    public void Update(string sensorId, double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return;
        Entry cur = _by.TryGetValue(sensorId, out var e) ? e : new Entry(double.PositiveInfinity, double.NegativeInfinity, 0, 0.0);
        _by[sensorId] = new Entry(Math.Min(cur.Min, value), Math.Max(cur.Max, value), cur.Count + 1, value);
    }

    public void UpdateFrom(SensorSnapshot snap)
    {
        // SensorSnapshot.Values — это словарь ID → значение (NaN означает «датчика нет»)
        foreach (var kv in snap.Values)
            Update(kv.Key, kv.Value);
    }

    private readonly record struct Entry(double Min, double Max, int Count, double Last);
    private readonly Dictionary<string, Entry> _by = new();

    /// <summary>Мин/макс/число отсчётов или null, если данных ещё нет.</summary>
    public (double Min, double Max, int Count)? Of(string sensorId)
        => _by.TryGetValue(sensorId, out var e) && e.Count > 0 ? (e.Min, e.Max, e.Count) : null;

    public double? Last(string sensorId) => _by.TryGetValue(sensorId, out var e) && e.Count > 0 ? e.Last : null;

    public void Reset() => _by.Clear();
    public void Reset(string sensorId) => _by.Remove(sensorId);

    /// <summary>Строка под карточкой, как у донора: «min 34.0 / max 91.0 / 42 readings».</summary>
    public string RangeText(string sensorId, string format)
    {
        var e = Of(sensorId);
        // инвариантная культура: разделитель — точка, как его показывает сама панель,
        // и он не зависит от локали компьютера (иначе тесты падали на «12,5»)
        return e is null ? "нет данных"
            : $"мин {e.Value.Min.ToString(format, System.Globalization.CultureInfo.InvariantCulture)} / " +
              $"макс {e.Value.Max.ToString(format, System.Globalization.CultureInfo.InvariantCulture)} · " +
              $"отсчётов {e.Value.Count}";
    }
}
