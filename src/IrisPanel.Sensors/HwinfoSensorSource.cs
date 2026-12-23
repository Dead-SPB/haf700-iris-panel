using System.Net.Http.Json;
using System.Text.Json;

namespace IrisPanel.Sensors;

/// <summary>
/// Второй источник по PROMPT §3: HWiNFO + RemoteHWInfo (без администратора).
/// Маппинг в hwinfo_mapping.json: { "cpu.temp": "CPU (Tctl/Tdie)", "cpu.load": "1002", … }
/// Значение — либо имя сенсора, либо его числовой id. Если файла нет — работает эвристика
/// <see cref="SensorSelection"/>.
/// ВАЖНО: HWiNFO Free отключает shared memory через 12 ч (RESEARCH §6) — при 404/пустом ответе
/// говорим человеку про перезапуск HWiNFO, а не молчим.
/// </summary>
public sealed class HwinfoSensorSource : ISensorSource, IDisposable
{
    private readonly Uri _endpoint;
    private readonly string? _mappingFile;
    private readonly HttpClient _http;
    private IReadOnlyDictionary<string, string>? _mapping;

    public string Name => "hwinfo";
    public SourceStatus Status { get; private set; } = new(SourceState.NotRunning, "запрос к RemoteHWInfo ещё не делался");

    public HwinfoSensorSource(string url = "http://127.0.0.1:60000/json.json", string? mappingFile = null,
        HttpMessageHandler? handler = null)
    {
        _endpoint = new Uri(url);
        _mappingFile = mappingFile;
        _http = handler is null ? new HttpClient { Timeout = TimeSpan.FromSeconds(4) } : new HttpClient(handler);
    }

    public async Task<SourceStatus> StartAsync(CancellationToken ct)
    {
        if (_mappingFile is not null && HwinfoMapping.TryLoad(_mappingFile, out var m)) _mapping = m;

        // раньше старт рапортовал Ok, даже когда HWiNFO не запущен: GUI выглядел сломанным
        // (карточки пустые, а статус «всё хорошо»). Проверяем порт коротким запросом.
        try
        {
            using var probe = await _http.GetAsync(_endpoint, HttpCompletionOption.ResponseHeadersRead, ct);
            if (probe.IsSuccessStatusCode)
                return Status = new SourceStatus(SourceState.Ok,
                    $"источник HWiNFO: {_endpoint} (маппинг: {(_mapping is null ? "нет файла — эвристика" : _mapping.Count + " записей")})");
            return Status = new SourceStatus(SourceState.NotRunning,
                $"HWiNFO ответил {(int)probe.StatusCode} на {_endpoint}",
                "запусти HWiNFO и включи Settings → General → «Shared Memory Support» (общая память — " +
                "основной путь на этой машине; Remote Data Sharing не поднят)");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return Status = new SourceStatus(SourceState.NotRunning,
                $"HWiNFO не отвечает на {_endpoint}: {ex.Message}",
                "запусти HWiNFO и включи Settings → General → «Shared Memory Support»; экран Sensors " +
                "должен быть открыт, иначе общая память пустая");
        }
    }

    public async Task<SensorSnapshot> ReadAsync(CancellationToken ct)
    {
        string json;
        try
        {
            var resp = await _http.GetAsync(_endpoint, ct);
            if (!resp.IsSuccessStatusCode)
            {
                Status = new SourceStatus(SourceState.NotRunning,
                    $"RemoteHWInfo ответил {(int)resp.StatusCode}",
                    "включи HWiNFO → Preferences → Remote Data Sharing (HTTP) и помни, что Free-версия выключает это через 12 ч");
                return SensorSnapshot.Empty(Name);
            }
            json = await resp.Content.ReadAsStringAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Status = new SourceStatus(SourceState.NotRunning,
                "RemoteHWInfo недоступен: " + ex.Message,
                "HWiNFO с включённым Remote Data Sharing должен быть запущен (порт 60000)");
            return SensorSnapshot.Empty(Name);
        }

        var raws = HwinfoJson.Parse(json);
        if (raws.Count == 0)
        {
            Status = new SourceStatus(SourceState.Error,
                "RemoteHWInfo вернул ответ без сенсоров — разбор JSON надо поправить под эту версию HWiNFO");
            return SensorSnapshot.Empty(Name);
        }

        var snap = HwinfoJson.ToSnapshot(raws, DateTimeOffset.Now, _mapping);
        Status = new SourceStatus(snap.Values.Count > 0 ? SourceState.Ok : SourceState.Partial,
            $"получено сенсоров: {raws.Count}, сопоставлено: {snap.Values.Count}");
        return snap;
    }

    public Task StopAsync() => Task.CompletedTask;
    public void Dispose() => _http.Dispose();
}

/// <summary>Чтение/запись hwinfo_mapping.json (канонический ID → имя или id сенсора HWiNFO).</summary>
public static class HwinfoMapping
{
    public static bool TryLoad(string path, out IReadOnlyDictionary<string, string> map)
    {
        map = new Dictionary<string, string>();
        if (!File.Exists(path)) return false;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            var d = new Dictionary<string, string>();
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String) d[p.Name] = p.Value.GetString()!;
            map = d;
            return d.Count > 0;
        }
        catch (Exception) { return false; }
    }

    public static void Save(string path, IReadOnlyDictionary<string, string> map)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(map, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }));
    }
}
