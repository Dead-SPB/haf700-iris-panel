using System.Text.Json;

namespace IrisPanel.Sensors;

/// <summary>
/// Разбор JSON от RemoteHWInfo (http://127.0.0.1:60000/json.json) — второй источник по PROMPT §3.
/// Точные имена полей доноры не документируют одинаково, поэтому разбор защитный: поддерживаем
/// и «sensels», и «result», и sensor_id/id, sensor_name/name, sensor_type/parameter/type.
/// Уровень этих допущений — `SRC` (заметки донора #2), на нашей машине не проверено.
/// </summary>
public static class HwinfoJson
{
    public static IReadOnlyList<RawSensor> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        JsonElement arr = default;
        bool found = false;
        foreach (var name in new[] { "sensors", "result", "SensorData", "data" })
        {
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var a) &&
                a.ValueKind == JsonValueKind.Array) { arr = a; found = true; break; }
        }
        if (!found && root.ValueKind == JsonValueKind.Array) { arr = root; found = true; }
        if (!found) return Array.Empty<RawSensor>();

        var list = new List<RawSensor>();
        foreach (var e in arr.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var type = First(e, "sensor_type", "type", "parameter", "SensorType");
            var sensor = First(e, "sensor_name", "name", "SensorName", "label");
            var hardware = First(e, "hardware_name", "hardware", "computer_name", "source");
            var bus = First(e, "sensor_parent_name", "bus", "interface", "area");
            double? value = Number(e, "sensor_value", "value", "data", "current_value");
            if (value is null) value = ParseUnit(First(e, "sensor_value_string", "value_string", "String"));
            if (string.IsNullOrEmpty(sensor) && string.IsNullOrEmpty(type)) continue;
            var id = Number(e, "sensor_id", "id", "parameter_id");
            list.Add(new RawSensor(type, hardware, string.IsNullOrEmpty(bus) ? "hwinfo" : bus, sensor, value,
                (int)(id ?? 0)));
        }
        return list;
    }

    /// <summary>Применить пользовательский маппинг hwinfo_mapping.json: канонический ID → имя или id сенсора.</summary>
    public static IReadOnlyDictionary<string, double> ApplyMapping(
        IReadOnlyList<RawSensor> raws, IReadOnlyDictionary<string, string> mapping)
    {
        var values = new Dictionary<string, double>();
        foreach (var (id, selector) in mapping)
        {
            var hit = raws.FirstOrDefault(r =>
                r.Sensor.Equals(selector, StringComparison.OrdinalIgnoreCase) ||
                r.Key.Equals(selector, StringComparison.OrdinalIgnoreCase) ||
                r.Id.ToString() == selector);
            if (hit?.Value is double v && !double.IsNaN(v)) values[id] = LhmProtocol.Normalize(id, v);
        }
        return values;
    }

    /// <summary>Собрать снимок: сначала закреплённый маппинг, потом общая эвристика.</summary>
    public static SensorSnapshot ToSnapshot(IReadOnlyList<RawSensor> raws, DateTimeOffset ts,
        IReadOnlyDictionary<string, string>? mapping = null)
    {
        var values = new Dictionary<string, double>();
        if (mapping is { Count: > 0 })
            foreach (var (k, v) in ApplyMapping(raws, mapping)) values[k] = v;

        var chosen = SensorSelection.Choose(raws).Chosen;
        foreach (var (id, raw) in chosen)
            if (!values.ContainsKey(id) && raw.Value is double v && !double.IsNaN(v))
                values[id] = LhmProtocol.Normalize(id, v);

        return new SensorSnapshot(values, ts, "hwinfo", raws);
    }

    private static string First(JsonElement e, params string[] names)
    {
        foreach (var n in names)
            if (e.TryGetProperty(n, out var v))
                return v.ValueKind switch
                {
                    JsonValueKind.String => v.GetString() ?? "",
                    JsonValueKind.Number => v.GetRawText(),
                    _ => "",
                };
        return "";
    }

    private static double? Number(JsonElement e, params string[] names)
    {
        foreach (var n in names)
            if (e.TryGetProperty(n, out var v))
            {
                if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
                if (v.ValueKind == JsonValueKind.String && v.GetString() is string s && TryUnit(s, out var d)) return d;
            }
        return null;
    }

    private static double? ParseUnit(string s) => s.Length > 0 && TryUnit(s, out var d) ? d : null;

    private static bool TryUnit(string s, out double value)
    {
        var clean = new string(s.Where(c => char.IsDigit(c) || c == '.' || c == '-').ToArray());
        return double.TryParse(clean, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out value) && (clean.Length > 0);
    }
}
