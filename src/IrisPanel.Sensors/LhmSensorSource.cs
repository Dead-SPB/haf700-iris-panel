using System.Diagnostics;
using System.Net.Sockets;

namespace IrisPanel.Sensors;

/// <summary>
/// Клиент elevated-хелпера IrisSensors.exe (LibreHardwareMonitor). Хелпер поднимается один раз
/// с UAC (`runas`), дальше мы просто читаем JSON-поток по loopback. Если хелпер не отвечает —
/// говорим человеку, что делать (он должен увидеть окно UAC и подтвердить).
/// </summary>
public sealed class LhmSensorSource : ISensorSource, IDisposable
{
    private readonly int _port;
    private readonly string? _helperPath;
    private readonly bool _autoStart;
    private readonly string? _mappingFile;

    private TcpClient? _client;
    private StreamReader? _reader;
    private LhmProtocol.Snap? _last;
    private LhmProtocol.Hello? _hello;
    private Dictionary<string, string>? _pinned;   // канонический ID → ключ сенсора из sensor_mapping.json

    public string Name => "lhm";
    public SourceStatus Status { get; private set; } = new(SourceState.NotRunning, "хелпер IrisSensors ещё не поднят");

    public LhmSensorSource(int port = LhmProtocol.DefaultPort, string? helperPath = null,
        bool autoStart = true, string? mappingFile = null)
    {
        _port = port;
        _helperPath = helperPath ?? LocateHelper();
        _autoStart = autoStart;
        _mappingFile = mappingFile;
    }

    /// <summary>
    /// Где искать elevated-хелпер. В релизном наборе он лежит в runtime\ рядом с IRIS.exe; для
    /// разработки подходят и пути сборки. Без этого `new LhmSensorSource()` никогда не поднимал
    /// хелпер сам (путь был null) — и composite терял половину датчиков, если хелпер не был запущен
    /// руками. Хелпер к тому же умеет выходить по простою (--idle-exit-min), так что за сутки он
    /// почти наверняка умирает хотя бы раз.
    /// </summary>
    public static string? LocateHelper()
    {
        var dirs = new List<string>();
        var exeDir = Path.GetDirectoryName(Environment.ProcessPath ?? "");
        if (!string.IsNullOrEmpty(exeDir)) dirs.Add(exeDir);
        dirs.Add(AppContext.BaseDirectory);
        dirs.Add(Environment.CurrentDirectory);

        var candidates = new List<string>();
        foreach (var d in dirs.Where(d => d.Length > 0))
        {
            candidates.Add(Path.Combine(d, "runtime", "IrisSensors.exe"));
            candidates.Add(Path.Combine(d, "IrisSensors.exe"));
            var parent = Directory.GetParent(d.TrimEnd(Path.DirectorySeparatorChar))?.FullName;
            if (!string.IsNullOrEmpty(parent))
            {
                candidates.Add(Path.Combine(parent, "runtime", "IrisSensors.exe"));
                candidates.Add(Path.Combine(parent, "IrisSensors.exe"));
            }
        }
        // обычная разработка: артефакты сборки хоста
        foreach (var rel in new[]
        {
            Path.Combine("src", "IrisPanel.SensorsHost", "bin", "Release", "net8.0", "IrisSensors.exe"),
            Path.Combine("src", "IrisPanel.SensorsHost", "bin", "Debug", "net8.0", "IrisSensors.exe"),
        })
        {
            candidates.Add(Path.Combine(Environment.CurrentDirectory, rel));
            var exeDir2 = Path.GetDirectoryName(Environment.ProcessPath ?? "");
            if (!string.IsNullOrEmpty(exeDir2)) candidates.Add(Path.Combine(exeDir2, rel));
        }

        foreach (var c in candidates)
            if (File.Exists(c)) return c;
        return null;
    }

    private DateTime _lastHelperReconnect = DateTime.MinValue;

    public async Task<SourceStatus> StartAsync(CancellationToken ct)
    {
        if (_mappingFile is not null && SensorMappingStore.TryLoad(_mappingFile, out var pinned)) _pinned = pinned;

        try
        {
            if (!await TryConnectAsync(ct))
            {
                if (!_autoStart || _helperPath is null || !File.Exists(_helperPath))
                {
                    return Status = new SourceStatus(SourceState.NotRunning,
                        "IrisSensors не отвечает",
                        _helperPath is null
                            ? "собери хелпер: dotnet build src/IrisPanel.SensorsHost -c Release"
                            : $"запусти вручную (будет UAC): \"{_helperPath}\"");
                }
                if (!TryStartHelper(out var err))
                    return Status = new SourceStatus(SourceState.Error, "не удалось запустить хелпер: " + err,
                        "UAC может быть отклонён — запусти хелпер вручную от администратора");
                for (int i = 0; i < 25 && !await TryConnectAsync(ct); i++) await Task.Delay(1000, ct);
            }

            if (_client is null)
                return Status = new SourceStatus(SourceState.NotRunning,
                    "хелпер так и не открыл порт " + _port, "посмотри, что пишет IrisSensors.exe (окно консоли)");

            _hello = await ReadHelloAsync(ct);
            var elev = _hello?.Elevated ?? false;
            return Status = new SourceStatus(SourceState.Ok,
                $"хелпер отвечает (LHM {(_hello?.LhmVersion ?? "?")}, интервал {(_hello?.IntervalMs ?? 0)} мс, права: {(elev ? "администратор" : "обычные — часть сенсоров будет пуста")})");
        }
        catch (Exception ex)
        {
            // Хелпер мог оборвать соединение (его закрыли, он упал, или порт в этот момент подхватил
            // второй экземпляр программы). Наружу летел английский «Unable to read data from the
            // transport connection…», и человек видел непонятную ошибку вместо действия
            // (скриншот 18.12 17:12, журнал: «источник: lhm: Error — исключение: …»).
            DropConnection();
            return Status = new SourceStatus(SourceState.Error, "соединение с хелпером оборвано: " + ex.Message,
                "перезапусти хелпер (runtime\\IrisSensors.exe, будет UAC) или нажми «Проверить»");
        }
    }

    public async Task<SensorSnapshot> ReadAsync(CancellationToken ct)
    {
        if (_reader is null)
        {
            // Хелпер мог завершиться по простою или быть убитым: поднимаем заново, но не чаще раза в
            // минуту — иначе крутим UAC-диалог по кругу весь оставшийся день.
            if (_autoStart && (DateTime.UtcNow - _lastHelperReconnect).TotalSeconds >= 60)
            {
                _lastHelperReconnect = DateTime.UtcNow;
                await StartAsync(ct);
            }
            return SensorSnapshot.Empty(Name);
        }

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            var line = await ReadLineAsync(ct);
            if (line is null)
            {
                // поток закрыт: хелпер завершился (простой, падение, закрытое окно консоли).
                // Обрываем соединение, чтобы следующий ReadAsync поднял его заново.
                DropConnection();
                break;
            }
            switch (LhmProtocol.Decode(line))
            {
                case LhmProtocol.Snap s: _last = s; break;
                case LhmProtocol.Hello h: _hello = h; break;
                case LhmProtocol.Err e: Status = new SourceStatus(SourceState.Error, "хелпер: " + e.Message); break;
            }
            if (_last is not null && _last.Seq > 0) break;
        }

        if (_last is null)
        {
            Status = new SourceStatus(SourceState.NotRunning, "от хелпера не пришло ни одного снапшота");
            DropConnection();
            return SensorSnapshot.Empty(Name);
        }

        var pool = _last.Sensors;
        var chosen = new Dictionary<string, RawSensor>(SensorSelection.Choose(pool).Chosen);

        // Приоритет закреплённым ID (sensor_mapping.json) — так ID стабильны между запусками.
        if (_pinned is not null)
        {
            // У LHM бывают одинаковые (тип, устройство, шина, имя) — например несколько «D3D Copy».
            // ToDictionary на них падает, поэтому группируем.
            var byKey = pool.GroupBy(s => s.Key).ToDictionary(g => g.Key, g => g.First());
            foreach (var (id, key) in _pinned)
                if (byKey.TryGetValue(key, out var raw) && raw.HasValue) chosen[id] = raw;
        }

        var values = new Dictionary<string, double>();
        foreach (var (id, raw) in chosen)
            if (raw.Value is double v) values[id] = LhmProtocol.Normalize(id, v);

        var partial = SensorIds.All.Except(values.Keys).Any(k => !k.StartsWith("case.fan", StringComparison.Ordinal));
        if (partial && Status.State == SourceState.Ok)
            Status = new SourceStatus(SourceState.Partial,
                "часть сенсоров не найдена: " + string.Join(", ", SensorIds.All.Except(values.Keys)),
                "поправь sensor_mapping.json или запусти хелпер с правами администратора");

        return new SensorSnapshot(values, _last.Ts, Name, pool);
    }

    public Task StopAsync()
    {
        try { _reader?.Dispose(); } catch { }
        try { _client?.Dispose(); } catch { }
        _reader = null; _client = null;
        return Task.CompletedTask;
    }

    /// <summary>Забыть про текущее соединение с хелпером: при следующем обращении будет новое.</summary>
    private void DropConnection()
    {
        try { _reader?.Dispose(); } catch { /* поток уже закрыт */ }
        try { _client?.Dispose(); } catch { /* сокет уже дохнет */ }
        _reader = null;
        _client = null;
    }

    public void Dispose() => StopAsync().GetAwaiter().GetResult();

    private async Task<bool> TryConnectAsync(CancellationToken ct)
    {
        try
        {
            var c = new TcpClient();
            await c.ConnectAsync("127.0.0.1", _port, ct);
            c.NoDelay = true;
            _client = c;
            _reader = new StreamReader(c.GetStream());
            return true;
        }
        catch (Exception)
        {
            _client?.Dispose();
            _client = null;
            return false;
        }
    }

    private async Task<LhmProtocol.Hello?> ReadHelloAsync(CancellationToken ct)
    {
        var line = await ReadLineAsync(ct);
        return LhmProtocol.Decode(line ?? "") as LhmProtocol.Hello;
    }

    private async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        if (_reader is null) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(4000);
        try { return await _reader.ReadLineAsync(timeout.Token); }
        catch (OperationCanceledException) { return null; }
    }

    private bool TryStartHelper(out string error)
    {
        error = "";
        // elevated-хелпер через `runas` на разрушаемом сеансе — то же окно 0xc0000142 (фото 29.12),
        // а диалог UAC при выключении вообще зависает: не поднимаем
        if (!IrisPanel.Core.Tooling.ShutdownGuard.ChildProcessesAllowed)
        {
            error = "система завершает работу — хелпер не запускаем";
            return false;
        }
        try
        {
            var psi = new ProcessStartInfo(_helperPath!)
            {
                UseShellExecute = true,          // нужно для Verb="runas"
                Verb = "runas",                  // UAC один раз (§3 PROMPT)
                Arguments = $"--port {_port}",
                WindowStyle = ProcessWindowStyle.Normal,
            };
            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
