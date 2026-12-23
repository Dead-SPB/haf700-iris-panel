using System.Text.Json;

namespace IrisPanel.Sensors;

/// <summary>
/// Протокол elevated-хелпера IrisSensors.exe (M3). Одна строка = один JSON-объект, TCP на
/// 127.0.0.1:19711. Хелпер пишет: сначала hello, затем снапшоты с интервалом intervalMs.
/// Спецификация — docs/SENSORS.md.
/// </summary>
public static class LhmProtocol
{
    public const int DefaultPort = 19711;

    public sealed record Hello(string Host, string Version, int IntervalMs, bool Elevated, string? LhmVersion);
    public sealed record Snap(int Seq, DateTimeOffset Ts, IReadOnlyList<RawSensor> Sensors);
    public sealed record Err(string Message);

    public static string EncodeHello(Hello h) => JsonSerializer.Serialize(new
    {
        k = "hello", host = h.Host, ver = h.Version, intervalMs = h.IntervalMs,
        elevated = h.Elevated, lhm = h.LhmVersion,
    });

    public static string EncodeSnap(Snap s) => JsonSerializer.Serialize(new
    {
        k = "snap", seq = s.Seq, ts = s.Ts.ToString("O"),
        s = s.Sensors.Select(x => new { t = x.Type, h = x.Hardware, b = x.Bus, s = x.Sensor, v = x.HasValue ? x.Value : null }),
    });

    public static string EncodeError(string message) =>
        JsonSerializer.Serialize(new { k = "err", m = message });

    public static object? Decode(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(line); }
        catch (JsonException) { return null; }          // мусор в потоке не должен ронять клиента
        using (doc)
        {
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        var kind = root.TryGetProperty("k", out var k) ? k.GetString() : null;
        switch (kind)
        {
            case "hello":
                return new Hello(
                    Str(root, "host"), Str(root, "ver"),
                    root.TryGetProperty("intervalMs", out var im) ? im.GetInt32() : 1000,
                    root.TryGetProperty("elevated", out var el) && el.GetBoolean(),
                    root.TryGetProperty("lhm", out var l) ? l.GetString() : null);
            case "snap":
            {
                var ts = DateTimeOffset.Now;
                if (root.TryGetProperty("ts", out var t) && t.TryGetDateTimeOffset(out var parsed)) ts = parsed;
                var list = new List<RawSensor>();
                if (root.TryGetProperty("s", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var e in arr.EnumerateArray())
                    {
                        double? v = null;
                        if (e.TryGetProperty("v", out var vv))
                            v = vv.ValueKind == JsonValueKind.Number ? vv.GetDouble()
                                : vv.ValueKind == JsonValueKind.String && double.TryParse(vv.GetString(), out var d) ? d : null;
                        list.Add(new RawSensor(Str(e, "t"), Str(e, "h"), Str(e, "b"), Str(e, "s"), v));
                    }
                }
                return new Snap(root.TryGetProperty("seq", out var q) ? q.GetInt32() : 0, ts, list);
            }
            case "err":
                return new Err(Str(root, "m"));
            default:
                return null;
        }
        }
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>Собрать снимок: сырые сенсоры → канонические значения (стабильные ID).</summary>
    public static SensorSnapshot ToSnapshot(Snap snap, string sourceName = "lhm")
    {
        var chosen = SensorSelection.Choose(snap.Sensors).Chosen;
        var values = new Dictionary<string, double>();
        foreach (var (id, raw) in chosen)
            if (raw.Value is double v) values[id] = Normalize(id, v);
        return new SensorSnapshot(values, snap.Ts, sourceName, snap.Sensors);
    }

    /// <summary>Единицы: LHM отдаёт ГГц для части часов и % с дробями — приводим к режимам панели.</summary>
    public static double Normalize(string canonicalId, double v)
    {
        if (canonicalId is SensorIds.CpuMhz or SensorIds.GpuMhz && v > 0 && v < 64)
            return v * 1000;                                   // ГГц → МГц
        return v;
    }
}
