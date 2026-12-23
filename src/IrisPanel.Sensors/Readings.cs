namespace IrisPanel.Sensors;

/// <summary>
/// Один снимок телеметрии: канонический ID → значение (в единицах режима панели: MHz, °C, %, RPM)
/// плюс исходные сенсоры, чтобы диагностика «что откуда взялось» была возможна без повторного опроса.
/// </summary>
public sealed record SensorSnapshot(
    IReadOnlyDictionary<string, double> Values,
    DateTimeOffset TakenAt,
    string SourceName,
    IReadOnlyList<RawSensor> Raw)
{
    public static SensorSnapshot Empty(string source) =>
        new(new Dictionary<string, double>(), DateTimeOffset.Now, source, Array.Empty<RawSensor>());

    public double? Value(string canonicalId) =>
        Values.TryGetValue(canonicalId, out var v) && !double.IsNaN(v) ? v : null;

    public bool Has(string canonicalId) => Value(canonicalId) is not null;
}

/// <summary>Статус источника для UI/CLI: почему данных нет и что делать человеку.</summary>
public enum SourceState
{
    /// <summary>Работает, данные идут.</summary>
    Ok,
    /// <summary>Источник запущен, но конкретных сенсоров не нашёл (в слотах будет «--»).</summary>
    Partial,
    /// <summary>Не запущен / недоступен: например elevated-хелпер ещё не поднят (нужен UAC).</summary>
    NotRunning,
    /// <summary>Ошибка транспорта или разбора данных.</summary>
    Error,
}

public sealed record SourceStatus(SourceState State, string Message, string? Hint = null);

/// <summary>Контракт источника телеметрии (§3 PROMPT.md): LHM-хелпер, HWiNFO RemoteHWInfo, demo.</summary>
public interface ISensorSource
{
    string Name { get; }

    /// <summary>Поднять источник (для LHM — возможно с UAC-промптом: предупредить человека заранее).</summary>
    Task<SourceStatus> StartAsync(CancellationToken ct);

    /// <summary>Актуальный снимок (источники кэшируют последний цикл обновления).</summary>
    Task<SensorSnapshot> ReadAsync(CancellationToken ct);

    /// <summary>Последний статус (без повторного опроса).</summary>
    SourceStatus Status { get; }

    Task StopAsync();
}
