namespace IrisPanel.Sensors;

/// <summary>
/// Канонические ID телеметрии. Они СТАБИЛЬНЫ между запусками и между источниками (LHM / HWiNFO / demo):
/// источник приводит свои сенсоры к этим ID (см. <see cref="SensorSelection"/>), а маппинг на панель
/// работает только с ними. Диапазоны и смысл режимов — docs/PROTOCOL.md §5 (уровень `EYE` доноров,
/// режимы 1–9, 14, 16, 18 подтверждены нашими снимками — RESUME §4).
/// </summary>
public static class SensorIds
{
    public const string CpuMhz = "cpu.mhz";
    public const string GpuMhz = "gpu.mhz";
    public const string CpuTemp = "cpu.temp";
    public const string GpuTemp = "gpu.temp";
    public const string CpuLoad = "cpu.load";
    public const string GpuLoad = "gpu.load";
    public const string RamLoad = "ram.load";
    public const string CpuFan = "cpu.fan";
    public const string CaseFan1 = "case.fan1";
    public const string CaseFan2 = "case.fan2";
    public const string CaseFan3 = "case.fan3";
    public const string CaseFan4 = "case.fan4";
    public const string CaseFan5 = "case.fan5";

    public static readonly IReadOnlyList<string> All = new[]
    {
        CpuMhz, GpuMhz, CpuTemp, GpuTemp, CpuLoad, GpuLoad, RamLoad, CpuFan,
        CaseFan1, CaseFan2, CaseFan3, CaseFan4, CaseFan5,
    };
}

/// <summary>Канонический ID → режим панели + диапазон значения + единица.</summary>
public sealed record PanelModeSpec(byte Mode, string CanonicalId, int Min, int Max, string Unit, string Title)
{
    /// <summary>Нужно ли кольцу вращаться (режимы % и RPM имеют кольцо; MHz/°C — тоже, но
    /// скорость вращения оставляем «средней», как у доноров).</summary>
    public bool HasRing => Mode is >= 5 and <= 13;
}

/// <summary>Таблица «сенсор → режим» для M3 (PROMPT §«Маппинг на режимы 1–8»).</summary>
public static class PanelModes
{
    public static readonly IReadOnlyList<PanelModeSpec> Table = new[]
    {
        new PanelModeSpec(1, SensorIds.CpuMhz,  0, 9990, "MHz", "CPU MHz"),
        new PanelModeSpec(2, SensorIds.GpuMhz,  0, 6000, "MHz", "GPU MHz"),
        new PanelModeSpec(3, SensorIds.CpuTemp, -50, 150, "°C", "CPU °C"),
        new PanelModeSpec(4, SensorIds.GpuTemp, -50, 150, "°C", "GPU °C"),
        new PanelModeSpec(5, SensorIds.CpuLoad, 0, 100, "%", "CPU %"),
        new PanelModeSpec(6, SensorIds.GpuLoad, 0, 100, "%", "GPU %"),
        new PanelModeSpec(7, SensorIds.RamLoad, 0, 100, "%", "RAM %"),
        new PanelModeSpec(8, SensorIds.CpuFan,  0, 9999, "RPM", "CPU fan"),
        new PanelModeSpec(9, SensorIds.CaseFan1, 0, 9999, "RPM", "case fan 1"),
        new PanelModeSpec(10, SensorIds.CaseFan2, 0, 9999, "RPM", "case fan 2"),
        new PanelModeSpec(11, SensorIds.CaseFan3, 0, 9999, "RPM", "case fan 3"),
        new PanelModeSpec(12, SensorIds.CaseFan4, 0, 9999, "RPM", "case fan 4"),
        new PanelModeSpec(13, SensorIds.CaseFan5, 0, 9999, "RPM", "case fan 5"),
    };

    public static PanelModeSpec? ForMode(int mode) => Table.FirstOrDefault(t => t.Mode == mode);
    public static PanelModeSpec? ForId(string id) => Table.FirstOrDefault(t => t.CanonicalId == id);
}
