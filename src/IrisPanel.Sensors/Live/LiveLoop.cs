using IrisPanel.Core.Protocol;
using IrisPanel.Sensors.Carousel;

namespace IrisPanel.Sensors.Live;

/// <summary>То, что GUI использует вместо себя: отправка живых кадров и состояние канала.</summary>
public interface IPanelLink
{
    /// <summary>Подняться (пересоздать adb-forward и TCP) — false, если панель недоступна.</summary>
    Task<bool> EnsureConnectedAsync(CancellationToken ct = default);

    /// <summary>Живой кадр 0x15 (без ожидания ACK).</summary>
    Task SendLiveAsync(ModeFrame frame, CancellationToken ct = default);

    /// <summary>Сохраняющий кадр 0x12 (ждёт ACK).</summary>
    Task<bool> ApplyAsync(ModeFrame frame, CancellationToken ct = default);

    Task DisconnectAsync();
}

public sealed record LiveStats(
    int Ticks, int FramesSent, int Switches, int ReconnectAttempts, int ReconnectFailures,
    DateTimeOffset? LastOkAt, string LastError, int Skipped = 0);

/// <summary>
/// Дополнительная возможность канала: молчаливый keepalive (кадр `0x19` «версия», экран не трогает).
/// Нужен потому, что правленый APK решает «компьютер пропал» по свежести обмена: когда мы перестали
/// слать живые кадры (дедуп для видео), панель через ~15 с гасит подсветку. Замер 18.12 20:56:
/// v0.0.39 без keepalive — 204 на +8 с, потом 0 все остальные 48 с; v0.0.38 (кадры каждую секунду)
/// — 204 держится, но картинка мигает.
/// </summary>
public interface IKeepAliveLink
{
    /// <summary>Отправить кадр, который панель читает, но экран от него не меняется.</summary>
    Task<bool> SendKeepaliveAsync(CancellationToken ct = default);
}

/// <summary>
/// Сердце M6: цикл 1 Гц «сенсоры → планировщик → живой кадр». Вся политика безопасности
/// (пауза переключений, «Постоянно» без живых кадров, пауза между записями файлов) — в
/// `CarouselPlanner`/`CarouselRules`; здесь только тайминг, переподключение и учёт.
/// Чистая логика поверх `IPanelLink`, поэтому тестируется без железа.
/// </summary>
public sealed class LiveLoop
{
    private readonly ISensorSource _sensors;
    private readonly IPanelLink _link;
    private readonly CarouselPlanner _planner;
    private readonly int _intervalMs;
    private LiveStats _stats = new(0, 0, 0, 0, 0, null, "");
    /// <summary>Последний отправленный живой кадр: повтор для медиа/текста/часов не шлём, иначе
    /// панель каждый тик перезапускает экран (картинка мигает, 18.12 20:25).</summary>
    private ModeFrame? _lastLive;
    /// <summary>Частота молчаливого keepalive при пропущенных кадрах (мс), 0 — не слать. Нужен,
    /// потому что панель по свежести обмена решает, гасить ли подсветку (замер 18.12 20:56).</summary>
    public int KeepaliveEveryMs { get; set; } = 5000;
    private DateTimeOffset _lastWire = DateTimeOffset.MinValue;

    public LiveLoop(ISensorSource sensors, IPanelLink link, CarouselPlanner planner, int intervalMs = 1000)
    {
        if (intervalMs < 200) throw new ArgumentOutOfRangeException(nameof(intervalMs), "интервал меньше 200 мс — панель не успевает перерисовывать (SHOT)");
        _sensors = sensors;
        _link = link;
        _planner = planner;
        _intervalMs = intervalMs;
    }

    public LiveStats Stats => _stats;
    public CarouselPlanner Planner => _planner;

    /// <summary>Наблюдатель за снимком датчиков (GUI рисует карточки метрик). Вызывается на каждое чтение.</summary>
    public Action<SensorSnapshot>? OnSnapshot { get; set; }

    /// <summary>Один шаг цикла. Возвращает отправленный кадр или null (пауза/ошибка/постоянный ассет).</summary>
    public async Task<ModeFrame?> StepAsync(CancellationToken ct = default)
    {
        _stats = _stats with { Ticks = _stats.Ticks + 1 };

        if (_planner.Persistent is not null)
        {
            // «Постоянно»: живые кадры не шлём вообще, иначе currentType перезапишется (уровень PREF).
            return null;
        }

        if (!await _link.EnsureConnectedAsync(ct))
        {
            _stats = _stats with { ReconnectFailures = _stats.ReconnectFailures + 1, LastError = "панель недоступна" };
            return null;
        }

        var now = DateTimeOffset.Now;
        if (_planner.IsSwitchDue(now))
        {
        var snap = await _sensors.ReadAsync(ct);
        OnSnapshot?.Invoke(snap);
            var (slot, frame, _) = _planner.Advance(now, snap);
            await _link.SendLiveAsync(frame, ct);
            _lastLive = frame;
            _stats = _stats with
            {
                Switches = _stats.Switches + 1, FramesSent = _stats.FramesSent + 1,
                LastOkAt = DateTimeOffset.Now, LastError = "",
            };
            _ = slot;
            return frame;
        }

        var snap2 = await _sensors.ReadAsync(ct);
        OnSnapshot?.Invoke(snap2);
        var current = _planner.FrameFor(_planner.Current, snap2, out _);
        // тот же приём, что в PulledLoop: повтор одного и того же кадра для видео/текста/часов
        // панель принимает за новое назначение экрана и пересоздаёт плеер (мигает картинка, 18.12 20:25)
        if (_lastLive is not null && _lastLive.Equals(current) && _planner.Current.Kind != SlotKind.Sensor)
        {
            var nowT = DateTimeOffset.Now;
            var quiet = (nowT - _lastWire).TotalMilliseconds >= KeepaliveEveryMs;
            if (quiet && _link is IKeepAliveLink ka && await ka.SendKeepaliveAsync(ct))
            {
                _lastWire = nowT;
            }
            else if (quiet)
            {
                await _link.SendLiveAsync(current, ct);
                _lastLive = current;
                _lastWire = nowT;
                _stats = _stats with { FramesSent = _stats.FramesSent + 1 };
                return current;
            }
            _stats = _stats with { Skipped = _stats.Skipped + 1 };
            return current;
        }
        await _link.SendLiveAsync(current, ct);
        _lastLive = current;
        _lastWire = DateTimeOffset.Now;
        _stats = _stats with { FramesSent = _stats.FramesSent + 1, LastOkAt = DateTimeOffset.Now, LastError = "" };
        return current;
    }

    /// <summary>
    /// Бегает до отмены. Ошибки одной итерации не роняют цикл: при 3 подряд неудачных
    /// переподключениях ждём `backoffMs` и пробуем дальше (панель часто «оживает» сама).
    /// </summary>
    public async Task RunAsync(CancellationToken ct = default, int backoffMs = 15_000, Action<string>? log = null)
    {
        _planner.Start(DateTimeOffset.Now);
        int consecutiveFailures = 0;

        while (!ct.IsCancellationRequested)
        {
            var started = Environment.TickCount64;
            try
            {
                var frame = await StepAsync(ct);
                consecutiveFailures = _stats.LastError == "панель недоступна" ? consecutiveFailures + 1 : 0;
                log?.Invoke(frame is null
                    ? $"тик {_stats.Ticks}: кадров не отправлено ({(_planner.Persistent is not null ? "постоянный ассет" : _stats.LastError)})"
                    : $"тик {_stats.Ticks}: кадр mode={frame.Mode} value={frame.Value}");
                if (consecutiveFailures >= 3)
                {
                    log?.Invoke($"панель не отвечает {consecutiveFailures} раз подряд — пауза {backoffMs / 1000} с");
                    await _link.DisconnectAsync();
                    try { await Task.Delay(backoffMs, ct); } catch (TaskCanceledException) { }
                    consecutiveFailures = 0;
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _stats = _stats with { LastError = ex.Message };
                log?.Invoke("ошибка цикла: " + ex.Message);
                try { await Task.Delay(Math.Min(backoffMs, 3000), ct); } catch (TaskCanceledException) { }
            }

            var rest = _intervalMs - (Environment.TickCount64 - started);
            if (rest > 0) { try { await Task.Delay((int)rest, ct); } catch (TaskCanceledException) { break; } }
        }

        await _link.DisconnectAsync();
    }
}
