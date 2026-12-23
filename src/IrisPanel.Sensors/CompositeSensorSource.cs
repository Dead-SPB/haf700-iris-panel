namespace IrisPanel.Sensors;

/// <summary>
/// Составной источник (M3): несколько источников по приоритету, значения объединяются по
/// каноническим ID. Нужен потому, что на реальных машинах ни один источник не закрывает всё:
/// замер 2026-12-14 — LHM даже с правами администратора не дал `cpu.temp`/`cpu.mhz`/`cpu.fan`
/// (нет датчиков кольца CPU и SuperIO), зато дал GPU, память и вентиляторы контроллера СЖО;
/// HWiNFO, наоборот, силён именно на CPU/плате.
/// Приоритет: первый источник, у которого есть значение для ID, выигрывает.
/// </summary>
public sealed class CompositeSensorSource : ISensorSource
{
    private readonly ISensorSource[] _sources;

    public string Name => "composite(" + string.Join("+", _sources.Select(s => s.Name)) + ")";
    public SourceStatus Status { get; private set; } = new(SourceState.NotRunning, "источники ещё не поднимались");

    public CompositeSensorSource(params ISensorSource[] sources)
    {
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        if (_sources.Length == 0) throw new ArgumentException("нужен хотя бы один источник", nameof(sources));
    }

    public async Task<SourceStatus> StartAsync(CancellationToken ct)
    {
        var parts = new List<string>();
        int ok = 0;
        foreach (var s in _sources)
        {
            SourceStatus st;
            try { st = await s.StartAsync(ct); }
            catch (Exception ex) { st = new SourceStatus(SourceState.Error, "исключение: " + ex.Message); }
            if (st.State is SourceState.Ok or SourceState.Partial) ok++;
            parts.Add($"{s.Name}: {st.State} — {st.Message}");
        }

        var state = ok == 0 ? SourceState.NotRunning : (ok == _sources.Length ? SourceState.Ok : SourceState.Partial);
        var hints = _sources.Select(s => s.Status.Hint).Where(h => !string.IsNullOrEmpty(h)).Cast<string>().ToList();
        return Status = new SourceStatus(state,
            string.Join(" | ", parts),
            hints.Count > 0 ? string.Join("; ", hints) : null);
    }

    public async Task<SensorSnapshot> ReadAsync(CancellationToken ct)
    {
        var values = new Dictionary<string, double>();
        var raw = new List<RawSensor>();
        var seen = new HashSet<string>();
        SensorSnapshot? firstOk = null;

        foreach (var s in _sources)
        {
            SensorSnapshot snap;
            try { snap = await s.ReadAsync(ct); }
            catch (Exception) { continue; }
            if (snap.Values.Count == 0) continue;
            firstOk ??= snap;

            foreach (var (id, v) in snap.Values)
                if (!values.ContainsKey(id)) values[id] = v;
            foreach (var r in snap.Raw)
                if (seen.Add(r.Key + "|" + s.Name)) raw.Add(r);
        }

        var ts = firstOk?.TakenAt ?? DateTimeOffset.Now;
        var missing = SensorIds.All.Except(values.Keys).ToList();
        if (values.Count == 0)
            Status = new SourceStatus(SourceState.NotRunning,
                "ни один источник не дал данных: " + string.Join(", ", missing));
        else if (missing.Count > 0)
            Status = new SourceStatus(SourceState.Partial,
                "нет данных: " + string.Join(", ", missing) + " (источники: " + Name + ")");
        else
            Status = new SourceStatus(SourceState.Ok, "все канонические ID закрыты (" + Name + ")");

        return new SensorSnapshot(values, ts, Name, raw);
    }

    public async Task StopAsync()
    {
        foreach (var s in _sources)
        {
            try { await s.StopAsync(); } catch { }
        }
    }
}
