using System.Text.Json;

namespace IrisPanel.Sensors;

/// <summary>
/// Закреплённый маппинг «канонический ID → ключ сенсора источника» (sensor_mapping.json).
/// Нужен, чтобы ID были стабильны между запусками и чтобы человек мог поправить выбор руками:
/// <code>
/// { "cpu.temp": "Temperature|AMD Ryzen 7 5800X|CPU|CPU (Tctl/Tdie)",
///   "cpu.fan":  "Fan|Nuvoton NCT6796D|SuperIO|CPU Fan" }
/// </code>
/// </summary>
public static class SensorMappingStore
{
    public const string DefaultFileName = "sensor_mapping.json";

    public static bool TryLoad(string path, out Dictionary<string, string> map)
    {
        map = new Dictionary<string, string>();
        if (!File.Exists(path)) return false;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String) map[p.Name] = p.Value.GetString()!;
            return map.Count > 0;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Сохранить выбор (перезаписывает файл). Ключи — RawSensor.Key, стабильные для железа.</summary>
    public static void Save(string path, IReadOnlyDictionary<string, RawSensor> chosen)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var plain = chosen.ToDictionary(kv => kv.Key, kv => kv.Value.Key);
        File.WriteAllText(path, JsonSerializer.Serialize(plain, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }));
    }

    public static void SaveFromSnapshot(string path, SensorSnapshot snap)
    {
        var chosen = SensorSelection.Choose(snap.Raw).Chosen;
        Save(path, chosen);
    }
}
