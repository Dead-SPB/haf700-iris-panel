namespace IrisPanel.Sensors.Live;

/// <summary>
/// Минимум, который нужно молчаливому сердцебиению. `AdbPanelLink` подходит под него как есть:
/// `EnsureConnectedAsync` поднимает adb-forward и TCP к 9900, `SendKeepaliveAsync` шлёт `0x19`
/// (экран от него не меняется), `DisconnectAsync` закрывает сокет и снимает форвард.
/// </summary>
public interface IHeartbeatLink
{
    Task<bool> EnsureConnectedAsync(CancellationToken ct = default);
    Task<bool> SendKeepaliveAsync(CancellationToken ct = default);
    Task DisconnectAsync();
}

/// <summary>Правило: когда панель надо держать «живой» даже без карусели.</summary>
public static class HeartbeatRule
{
    /// <summary>
    /// Сердцебиение нужно, пока приложение запущено, но сеанс данных не ведёт. Правка 21.12
    /// (человек: «вчера экран не выключился»): патчёный MagicBox теперь гасит подсветку, когда к
    /// панели нет клиента, поэтому без heartbeat остановленный сеанс = тёмный экран.
    /// </summary>
    public static bool ShouldRun(bool appRunning, bool sessionRunning) => appRunning && !sessionRunning;
}

/// <summary>
/// Молчаливое сердцебиение к панели: держит одно соединение с 9900 и раз в `everyMs` шлёт `0x19`,
/// чтобы политика «компьютер пропал → погасить подсветку» нас не гасила, когда карусель
/// намеренно остановлена. Перед запуском сеанса его обязательно нужно остановить: панель
/// обслуживает один клиент на 9900, и второй соединившийся вытеснил бы сеанс.
/// </summary>
public sealed class PanelHeartbeat
{
    private readonly IHeartbeatLink _link;
    private readonly int _everyMs;
    private readonly int _retryMs;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    /// <summary>Не шуметь в журнале на каждую неудачу: пишем один раз, пока не починилось.</summary>
    private bool _warned;

    /// <summary>Журнальные строки (русские, как и весь лог приложения).</summary>
    public event Action<string>? Log;

    /// <summary>В приложении интервал 5 с (порог тишины патчёного MagicBox — 10 с). нижняя граница нужна только тестам: 10 мс.</summary>
    public PanelHeartbeat(IHeartbeatLink link, int everyMs = 5000, int retryMs = 5000)
    {
        _link = link;
        _everyMs = Math.Max(10, everyMs);
        _retryMs = Math.Max(10, retryMs);
    }

    public bool IsRunning => _loop is not null;

    public void Start()
    {
        if (_loop is not null) return;
        _cts = new CancellationTokenSource();
        var t = _cts.Token;
        _loop = Task.Run(() => RunAsync(t));
        Log?.Invoke(IrisPanel.Core.Tooling.Texts.T("сердцебиение панели: запускаю (каждые {0} мс, кадр 0x19)", _everyMs));
    }

    /// <summary>Остановить цикл и закрыть канал, дождавшись текущего шага.</summary>
    public async Task StopAsync()
    {
        var loop = _loop;
        var cts = _cts;
        _loop = null;
        _cts = null;
        if (cts is not null)
        {
            cts.Cancel();
            if (loop is not null)
            {
                try { await loop; } catch { /* свалившийся канал — не беда */ }
            }
            cts.Dispose();
        }
        try { await _link.DisconnectAsync(); } catch { /* уже закрыт */ }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!await _link.EnsureConnectedAsync(ct))
                {
                    Warn(IrisPanel.Core.Tooling.Texts.Tr("сердцебиение: панель не достала — пробую позже"));
                    await DelayAsync(_retryMs, ct);
                    continue;
                }
                if (!await _link.SendKeepaliveAsync(ct))
                {
                    Warn(IrisPanel.Core.Tooling.Texts.Tr("сердцебиение: канал умер, подниму новый"));
                    await DelayAsync(_retryMs, ct);
                    continue;
                }
                if (_warned)
                {
                    _warned = false;
                    Log?.Invoke(IrisPanel.Core.Tooling.Texts.Tr("сердцебиение: панель снова отвечает"));
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e)
            {
                Warn(IrisPanel.Core.Tooling.Texts.Tr("сердцебиение: сбой — ") + e.Message);
                await DelayAsync(_retryMs, ct);
            }
            await DelayAsync(_everyMs, ct);
        }
    }

    private void Warn(string message)
    {
        if (_warned) return;
        _warned = true;
        Log?.Invoke(message);
    }

    private static async Task DelayAsync(int ms, CancellationToken ct)
    {
        try { await Task.Delay(ms, ct); } catch (OperationCanceledException) { }
    }
}
