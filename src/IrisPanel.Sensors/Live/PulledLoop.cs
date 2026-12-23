using IrisPanel.Core.Protocol;
using IrisPanel.Sensors.Carousel;

namespace IrisPanel.Sensors.Live;

/// <summary>
/// Канал, который умеет не только отправлять кадры, но и читать то, что прислала панель.
/// Правленый MagicBox (RESEARCH §11.7) раз в секунду пишет запрос <see cref="PulledLoop.RequestCmd"/>,
/// то есть данные забирает экран, а не навязывает программа.
/// </summary>
public interface IRequestingPanelLink : IPanelLink
{
    /// <summary>Прочитать один кадр от панели; null — за таймаут ничего не пришло.</summary>
    Task<(byte Cmd, byte[] Body)?> ReadFrameAsync(int timeoutMs, CancellationToken ct = default);
}

public sealed record PullStats(
    int Requests, int Answers, int FramesSent, int Switches, int OtherFrames, int ReadTimeouts,
    int ReconnectFailures, DateTimeOffset? LastOkAt, string LastError, int Skipped = 0);

/// <summary>
/// M6, режим «экран сам забирает данные»: ждём кадр-запрос от панели и отвечаем живым кадром 0x15
/// на текущий слот карусели. В отличие от <see cref="LiveLoop"/> инициатива у панели: нет
/// подключения — нет и трафика (а панель по тому же признаку решает, гасить ли подсветку).
///
/// Логика планирования та же, что в LiveLoop: <see cref="CarouselPlanner"/> (пауза слотов, «Постоянно»
/// без живых кадров, защита от частых переключений). Здесь только тайминг, учёт и переподключение.
/// Проверено на панели 2026-12-15: 19 запросов → 19 ответов → 3 переключения
/// (docs/HARDWARE_NOTES.md, evidence/2026-12-15_PULLED_shot*.png).
/// </summary>
public sealed class PulledLoop
{
    /// <summary>Команда запроса, которую шлёт панель (см. ReqFrame.smali).</summary>
    public const byte RequestCmd = 0x16;

    private readonly ISensorSource _sensors;
    private readonly IRequestingPanelLink _link;
    private readonly CarouselPlanner _planner;
    private PullStats _stats = new(0, 0, 0, 0, 0, 0, 0, null, "");
    /// <summary>Последний живой кадр, реально отправленный панели. Для видео/текста/часов повтор
    /// того же кадра не шлём: панель от 0x15 пересоздаёт плеер, и картинка мигает раз в секунду
    /// (logcat 18.12 20:25:44–20:25:50: 6 × «Video: first frame decoded» за 5,3 с при неизменном
    /// слоте). Сбрасываем, когда канал падал — после перезапуска панели кадр обязан уйти.</summary>
    private ModeFrame? _lastLive;
    /// <summary>Как часто молча напоминать панели о себе, когда живой кадр не нужен (мс). 0 — не
    /// напоминать (тогда панель по своей политике гасит подсветку через ~15 с без трафика).</summary>
    public int KeepaliveEveryMs { get; set; } = 5000;
    /// <summary>Момент, когда в канал ушёл последний байт (кадр или keepalive).</summary>
    private DateTimeOffset _lastWire = DateTimeOffset.MinValue;

    public PulledLoop(ISensorSource sensors, IRequestingPanelLink link, CarouselPlanner planner)
    {
        _sensors = sensors;
        _link = link;
        _planner = planner;
    }

    public PullStats Stats => _stats;
    public CarouselPlanner Planner => _planner;

    /// <summary>Наблюдатель за снимком датчиков (GUI рисует карточки метрик). Вызывается на каждое чтение.</summary>
    public Action<SensorSnapshot>? OnSnapshot { get; set; }

    /// <summary>
    /// Один ответ на один запрос панели. Возвращает null, если запроса не было или канал лежит.
    /// </summary>
    public async Task<ModeFrame?> StepAsync(int readTimeoutMs = 1500, CancellationToken ct = default)
    {
        if (_planner.Count == 0)
            return null;

        var f = await _link.ReadFrameAsync(readTimeoutMs, ct);
        if (f is null)
        {
            _stats = _stats with { ReadTimeouts = _stats.ReadTimeouts + 1 };
            return null;
        }

        var (cmd, body) = f.Value;
        if (cmd != RequestCmd)
        {
            // ACK'и и прочее: не наши, но игнорируем молча — счётчик нужен, чтобы видеть мусор в потоке
            _stats = _stats with { OtherFrames = _stats.OtherFrames + 1 };
            return null;
        }

        _stats = _stats with { Requests = _stats.Requests + 1 };

        if (_planner.Persistent is not null)
        {
            // «Постоянно»: живые кадры не шлём вообще, иначе currentType перезапишется (уровень PREF).
            return null;
        }

        var now = DateTimeOffset.Now;
        var snap = await _sensors.ReadAsync(ct);
        OnSnapshot?.Invoke(snap);
        ModeFrame frame;
        if (_planner.IsSwitchDue(now))
        {
            (_, frame, _) = _planner.Advance(now, snap);
            _stats = _stats with { Switches = _stats.Switches + 1 };
        }
        else
        {
            frame = _planner.FrameFor(_planner.Current, snap, out _);
        }

        if (_lastLive is not null && _lastLive.Equals(frame) && _planner.Current.Kind != SlotKind.Sensor)
        {
            var quiet = (now - _lastWire).TotalMilliseconds >= KeepaliveEveryMs;
            if (quiet && _link is IKeepAliveLink ka && await ka.SendKeepaliveAsync(ct))
            {
                _lastWire = now;
            }
            else if (quiet)
            {
                // канал не умеет keepalive — иначе панель решит, что компьютера нет, и погасит
                // подсветку; шлём кадр, как делали раньше
                await _link.SendLiveAsync(frame, ct);
                _lastLive = frame;
                _lastWire = now;
                _stats = _stats with { FramesSent = _stats.FramesSent + 1 };
            }
            _stats = _stats with
            {
                Answers = _stats.Answers + 1, Skipped = _stats.Skipped + 1,
                LastOkAt = now, LastError = "",
            };
            return frame;
        }

        await _link.SendLiveAsync(frame, ct);
        _lastLive = frame;
        _lastWire = now;
        // Кадры считаются здесь, а не в GUI: это то место, где кадр реально уходит на панель.
        // 17.12 18:33 в статусе было «кадров 0» при 20 ответах — GUI считал по Timed-циклу,
        // а pulled-цикл про кадры вообще не сообщал.
        _stats = _stats with
        {
            Answers = _stats.Answers + 1, FramesSent = _stats.FramesSent + 1,
            LastOkAt = now, LastError = "",
        };
        return frame;
    }

    /// <summary>
    /// Крутится, пока не отменят токен или пока не будет отвечено `maxRequests` (0 — без лимита;
    /// лимит нужен тестам). Ошибки канала не роняют цикл: поднимаем соединение заново.
    /// </summary>
    public async Task RunAsync(CancellationToken ct = default, int readTimeoutMs = 1500,
        int maxRequests = 0, int reconnectFailuresBeforeBackoff = 3, int backoffMs = 15_000,
        Action<string>? log = null)
    {
        _planner.Start(DateTimeOffset.Now);
        var fails = 0;
        int answered = 0, answeredAtSummary = 0;
        byte lastMode = 255;
        int lastValue = int.MinValue;
        var sinceSummary = DateTimeOffset.Now;
        while (!ct.IsCancellationRequested)
        {
            if (maxRequests > 0 && _stats.Requests >= maxRequests)
                return;

            // как в LiveLoop: поднимаем канал на каждом шаге — это дёшево и переживает перегрузку
            // панели/переподключение adb (RESEARCH §11: панель иногда пропадает и возвращается сама)
            if (!await _link.EnsureConnectedAsync(ct))
            {
                _lastLive = null;      // канал лежал — после перезапуска панели шлём кадр заново
                fails++;
                _stats = _stats with { ReconnectFailures = _stats.ReconnectFailures + 1, LastError = "панель недоступна" };
                log?.Invoke($"канал не поднят (попыток: {fails})");
                // пауза обязательна: без неё крутим пустой цикл на всей CPU, пока панель пропала
                var wait = fails >= reconnectFailuresBeforeBackoff ? backoffMs : 500;
                if (fails >= reconnectFailuresBeforeBackoff) fails = 0;
                try
                {
                    await Task.Delay(wait, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                continue;
            }
            fails = 0;

            var frame = await StepAsync(readTimeoutMs, ct);
            if (frame is null) continue;

            // Раньше на каждый ответ панели шла отдельная строка: при шаге 1 с на одном экране журнал
            // заполнялся одинаковыми «REQ → режим 7 значение 89» и в нём было не найти ничего.
            // Пишем только важное: сменили экран, значение заметно прыгнуло, и раз в минуту итог.
            answered++;
            if (frame.Mode != lastMode)
            {
                log?.Invoke($"экран: режим {frame.Mode} значение {frame.Value} (панель сама запросила)");
                lastMode = frame.Mode;
                lastValue = frame.Value;
            }
            else if (Math.Abs(frame.Value - lastValue) >= ValueJump)
            {
                log?.Invoke($"значение на экране: режим {frame.Mode} → {frame.Value}");
                lastValue = frame.Value;
            }

            var now = DateTimeOffset.Now;
            if (now - sinceSummary >= SummaryEvery)
            {
                log?.Invoke($"за последнюю минуту: ответов панели {answered - answeredAtSummary}");
                answeredAtSummary = answered;
                sinceSummary = now;
            }
        }
    }

    /// <summary>Насколько должно измениться показанное значение, чтобы это попало в журнал.</summary>
    private const int ValueJump = 5;
    private static readonly TimeSpan SummaryEvery = TimeSpan.FromMinutes(1);
}
