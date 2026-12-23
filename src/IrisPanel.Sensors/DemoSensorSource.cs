namespace IrisPanel.Sensors;

/// <summary>
/// Демо-источник (обязателен по PROMPT §3): работает без датчиков и без панели, даёт плавные
/// синусоиды, чтобы UI, карусель и тесты было видно сразу. Можно заморозить значения словарём.
/// </summary>
public sealed class DemoSensorSource : ISensorSource
{
    private readonly IReadOnlyDictionary<string, double>? _fixed;
    private readonly double _amplitude;
    private readonly TimeProvider _time;
    private int _tick;

    public string Name => "demo";
    public SourceStatus Status { get; private set; } = new(SourceState.Ok, "демо-значения (нет реальных датчиков)");

    public DemoSensorSource(IReadOnlyDictionary<string, double>? fixedValues = null, double amplitude = 1.0,
        TimeProvider? time = null)
    {
        _fixed = fixedValues;
        _amplitude = amplitude;
        _time = time ?? TimeProvider.System;
    }

    public Task<SourceStatus> StartAsync(CancellationToken ct) => Task.FromResult(Status);

    public Task<SensorSnapshot> ReadAsync(CancellationToken ct)
    {
        _tick++;
        var t = _tick;
        var phase = t * 0.15 * _amplitude;
        var values = new Dictionary<string, double>
        {
            [SensorIds.CpuMhz]  = 3200 + 400 * Math.Sin(phase),
            [SensorIds.GpuMhz]  = 1400 + 200 * Math.Sin(phase * 0.7),
            [SensorIds.CpuTemp] = 48 + 12 * Math.Sin(phase * 0.5),
            [SensorIds.GpuTemp] = 55 + 10 * Math.Sin(phase * 0.4 + 1),
            [SensorIds.CpuLoad] = 35 + 30 * Math.Sin(phase),
            [SensorIds.GpuLoad] = 42 + 25 * Math.Sin(phase * 0.9 + 2),
            [SensorIds.RamLoad] = 58 + 8 * Math.Sin(phase * 0.3),
            [SensorIds.CpuFan]  = 780 + 120 * Math.Sin(phase * 0.6),
            [SensorIds.CaseFan1] = 1050 + 150 * Math.Sin(phase * 0.5 + 0.5),
            [SensorIds.CaseFan2] = 900 + 100 * Math.Sin(phase * 0.4 + 1.5),
        };

        if (_fixed is not null)
            foreach (var (k, v) in _fixed) values[k] = v;

        var raw = values.Select(kv => new RawSensor(TypeOf(kv.Key), "demo", "demo", kv.Key, kv.Value)).ToList();
        return Task.FromResult(new SensorSnapshot(values, _time.GetUtcNow(), Name, raw));
    }

    public Task StopAsync() => Task.CompletedTask;

    private static string TypeOf(string id) => id switch
    {
        SensorIds.CpuTemp or SensorIds.GpuTemp => "Temperature",
        SensorIds.CpuLoad or SensorIds.GpuLoad or SensorIds.RamLoad => "Load",
        SensorIds.CpuMhz or SensorIds.GpuMhz => "Clock",
        _ => "Fan",
    };
}
