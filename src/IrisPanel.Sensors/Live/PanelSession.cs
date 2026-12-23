using IrisPanel.Core.Protocol;
using IrisPanel.Core.Tooling;
using IrisPanel.Sensors.Carousel;
using IrisPanel.Sensors.Config;

namespace IrisPanel.Sensors.Live;

public enum SessionMode
{
    /// <summary>Панель сама спрашивает (кадр 0x16 раз в секунду) — мы отвечаем. Требует правленый APK.</summary>
    Pulled,
    /// <summary>Старый путь: таймер на стороне ПК, живые кадры по расписанию.</summary>
    Timed,
}

public enum SessionState { Stopped, Running, Faulted }

public sealed record SessionStatus(
    SessionState State, string Message, bool PanelPresent, int Requests, int Answers, int Switches,
    int FramesSent, int ReconnectFailures, DateTimeOffset? LastOkAt, string LastError);

/// <summary>
/// M6: то, чем управляет GUI. Оборачивает настройки (AppSettings) → планировщик карусели →
/// источник датчиков → канал к панели в один запускаемый/останавливаемый сеанс. Никакого WPF
/// внутри, поэтому проверяется тестами без железа.
///
/// Два режима: <see cref="SessionMode.Pulled"/> — панель сама присылает запрос 0x16 (правленый
/// MagicBox, RESEARCH §11.7), мы отвечаем кадром; <see cref="SessionMode.Timed"/> — обычный
/// <see cref="LiveLoop"/> с таймером на стороне ПК.
/// </summary>
public sealed class PanelSession : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly ISensorSource? _injectedSource;
    private readonly IRequestingPanelLink? _injectedLink;
    private CancellationTokenSource? _cts;
    private Task? _run;
    private ISensorSource? _source;
    private IRequestingPanelLink? _link;
    private LiveLoop? _timed;
    private PulledLoop? _pulled;
    /// <summary>Сколько сохраняющих кадров 0x12 ушло сверх цикла («показать этот экран сейчас»).
    /// Считаем тут, потому что 0x12 отправляет сеанс, а не цикл карусели.</summary>
    private int _framesApplied;

    public SessionStatus Status { get; private set; } =
        new(SessionState.Stopped, "остановлено", false, 0, 0, 0, 0, 0, null, "");
    public event Action<string>? Log;

    public AppSettings Settings { get; private set; }
    public SessionMode Mode { get; private set; } = SessionMode.Pulled;

    /// <summary>Мин/макс по датчикам за сеанс — строка под карточкой метрики и кнопка «Сброс мин/макс».</summary>
    public MetricExtrema Extrema { get; } = new();

    /// <summary>Последний прочитанный снимок (null — если чтения ещё не было).</summary>
    public SensorSnapshot? LastSnapshot { get; private set; }

    /// <summary>Сеанс идёт, но датчиков нет (HWiNFO закрыт, хелпер оборвал соединение). Панель при этом
    /// живёт: часы, текст и медиа датчиков не требуют. Сбрасывается, как только приходят значения.</summary>
    public bool SourceDegraded { get; private set; }

    /// <summary>Почему датчиков нет (сообщение источника) — чтобы окно и журнал говорили причину,
    /// а не просто пустые карточки. Гаснет вместе с `SourceDegraded`.</summary>
    public string? SourceProblem { get; private set; }

    private void OnSensorSnapshot(SensorSnapshot snap)
    {
        LastSnapshot = snap;
        Extrema.UpdateFrom(snap);
        if (snap.Values.Count > 0) { SourceDegraded = false; SourceProblem = null; }
    }

    public PanelSession(AppSettings settings, ISensorSource? source = null, IRequestingPanelLink? link = null)
    {
        Settings = settings;
        _injectedSource = source;
        _injectedLink = link;
    }

    public bool IsRunning { get { lock (_gate) return _run is { IsCompleted: false }; } }

    public void Configure(AppSettings settings, SessionMode mode)
    {
        lock (_gate)
        {
            Settings = settings;
            Mode = mode;
        }
    }

    public static ISensorSource BuildSource(string kind) => kind.Trim().ToLowerInvariant() switch
    {
        "demo" => new DemoSensorSource(),
        "lhm" => new LhmSensorSource(),
        "hwinfo" => SensorSources.Hwinfo(),
        _ => SensorSources.Composite(),
    };

    /// <summary>Запустить сеанс. false — не удалось (настройки, панель или источник). Причина в Status.</summary>
    public async Task<bool> StartAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_run is { IsCompleted: false }) return true;
        }

        var bad = Settings.Validate();
        if (bad.Count > 0)
        {
            Status = Status with { State = SessionState.Faulted, Message = string.Join("; ", bad) };
            Log?.Invoke(Texts.Tr("настройки не проходят проверку: ") + Status.Message);
            return false;
        }

        var source = _injectedSource ?? BuildSource(Settings.Source);
        var adbPath = Adb.Locate();
        var link = _injectedLink ?? new AdbPanelLink(adbPath is null ? null : new Adb(adbPath)) { Dry = false };
        var planner = Settings.ToPlanner();

        _source = source;
        _link = link;
        _framesApplied = 0;

        var st = await source.StartAsync(ct);
        SourceDegraded = false;
        SourceProblem = null;
        if (st.State is SourceState.NotRunning or SourceState.Error)
        {
            // Датчиков нет — сеанс всё равно поднимаем. Раньше при закрытом HWiNFO (или оборванном
            // соединении с хелпером) программа отказывалась запускать сеанс целиком: панель молчала,
            // карточки пустые, человек видел «всё умерло» (18.12 17:12 — лог «источник: lhm: Error —
            // исключение: Unable to read data…», «не запустилось»). Часы панели, текст и медиа не
            // требуют датчиков, а источники переподключаются сами в ReadAsync.
            SourceDegraded = true;
            SourceProblem = st.Message;
            Log?.Invoke(Texts.Tr("сеанс поднят БЕЗ датчиков — ") + st.Message +
                        (st.Hint is null ? "" : " — " + st.Hint) +
                        Texts.Tr(". Часы, текст и медиа работают; экраны значений поедут, когда датчики появятся."));
        }

        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        if (Mode == SessionMode.Pulled)
        {
            var loop = new PulledLoop(source, link, planner);
            _pulled = loop;
            loop.OnSnapshot = OnSensorSnapshot;
            Log?.Invoke(Texts.T("запуск: панель сама запрашивает данные (режим pulled, шаг чтения {0} мс)", Settings.IntervalMs));
            _ = Task.Run(async () =>
            {
                // Режим «панель сама запрашивает» живёт только в нашей модификации прошивки. Если за
                // 25 с не пришло ни одного запроса — на панели, скорее всего, сток, и молчание выглядит
                // как «ваще ничего не работает» (случилось 17.12 после откатa на сток).
                try
                {
                    await Task.Delay(25_000, token);
                    if (!token.IsCancellationRequested && loop.Stats.Requests == 0)
                        Log?.Invoke(Texts.Tr("панель за 25 с не прислала ни одного запроса — на ней стоит стоковая прошивка, ") +
                                    Texts.Tr("а запросы шлёт только наша модификация. Установить: «APK панели…» → «наша модификация» ") +
                                    Texts.Tr("(или tools/apk-patch/install.ps1)."));
                }
                catch (OperationCanceledException) { /* сеанс остановили раньше */ }
            });
            _run = Task.Run(async () =>
            {
                try
                {
                    await loop.RunAsync(token, Math.Max(200, Settings.IntervalMs), log: m => Log?.Invoke(m));
                }
                catch (OperationCanceledException) { /* штатная остановка */ }
                finally
                {
                    lock (_gate)
                    {
                        var s = loop.Stats;
                        Status = Status with
                        {
                            State = SessionState.Stopped, Message = "остановлено",
                            Requests = s.Requests, Answers = s.Answers, Switches = s.Switches,
                            FramesSent = s.FramesSent + _framesApplied,
                            ReconnectFailures = s.ReconnectFailures, LastOkAt = s.LastOkAt, LastError = s.LastError,
                        };
                    }
                }
            }, token);
        }
        else
        {
            var loop = new LiveLoop(source, link, planner, Math.Max(200, Settings.IntervalMs));
            _timed = loop;
            loop.OnSnapshot = OnSensorSnapshot;
            Log?.Invoke(Texts.T("запуск: таймер на стороне ПК ({0} мс)", Settings.IntervalMs));
            _run = Task.Run(async () =>
            {
                try
                {
                    await loop.RunAsync(token, log: m => Log?.Invoke(m));
                }
                catch (OperationCanceledException) { }
                finally
                {
                    lock (_gate)
                    {
                        var s = loop.Stats;
                        Status = Status with
                        {
                            State = SessionState.Stopped, Message = "остановлено",
                            FramesSent = s.FramesSent + _framesApplied, Switches = s.Switches,
                            ReconnectFailures = s.ReconnectFailures, LastOkAt = s.LastOkAt, LastError = s.LastError,
                        };
                    }
                }
            }, token);
        }

        Status = Status with { State = SessionState.Running, Message = "работает", LastError = "" };
        return true;
    }

    /// <summary>
    /// Показать один экран СЕЙЧАС, не дожидаясь карусели: собрать кадр из слота (значение — из
    /// последнего снимка датчиков) и отправить 0x12 «применить и сохранить». Нужен, когда человек
    /// выбирает «только этот экран» — панель иначе останется на том, что показывала.
    /// </summary>
    public async Task<(bool Ok, string Note)> ApplyNowAsync(SlotSetting slot, CancellationToken ct = default)
    {
        if (_link is null) return (false, "сеанс не запущен — экран показать нечем");
        var carousel = SlotSettingExt.ToCarousel(slot);
        var snap = LastSnapshot ?? SensorSnapshot.Empty(Settings.Source);
        var planner = new CarouselPlanner(new[] { carousel });
        var frame = planner.FrameFor(carousel, snap, out var note);
        if (!await _link.EnsureConnectedAsync(ct)) return (false, "нет канала к панели");
        var ok = await _link.ApplyAsync(frame, ct);
        if (ok) System.Threading.Interlocked.Increment(ref _framesApplied);
        Log?.Invoke(ok
            ? Texts.T("применили кадр: {0} (0x12, режим {1})", note, frame.Mode)
            : Texts.T("кадр не принят: {0}", note));
        return (ok, note);
    }

    /// <summary>Остановить сеанс и закрыть канал. Повторный вызов безопасен.</summary>
    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? run;
        lock (_gate)
        {
            cts = _cts;
            run = _run;
            _cts = null;
            _run = null;
            _timed = null;
        }
        cts?.Cancel();
        if (run is not null)
        {
            try { await run; } catch { /* уже учтено в Status */ }
        }
        _pulled = null;
        if (_link is not null) { try { await _link.DisconnectAsync(); } catch { } }
        if (_source is not null) { try { await _source.StopAsync(); } catch { } }
        _link = null;
        _source = null;
        Status = Status with { State = SessionState.Stopped, Message = "остановлено" };
    }

    /// <summary>Свежий снимок для GUI: есть ли панель в adb + счётчики цикла.</summary>
    public async Task<SessionStatus> RefreshAsync(CancellationToken ct = default)
    {
        var link = _link as AdbPanelLink;
        var present = link is null || await link.PanelPresentAsync(ct);
        int req = Status.Requests, ans = Status.Answers, sw = Status.Switches, sent = Status.FramesSent,
            fails = Status.ReconnectFailures;
        DateTimeOffset? ok = Status.LastOkAt;
        string err = Status.LastError;
        if (_pulled is not null)
        {
            var s = _pulled.Stats;
            req = s.Requests; ans = s.Answers; sw = s.Switches; fails = s.ReconnectFailures;
            sent = s.FramesSent + _framesApplied;
            ok = s.LastOkAt; err = s.LastError;
        }
        else if (_timed is not null)
        {
            var s = _timed.Stats;
            sent = s.FramesSent + _framesApplied; sw = s.Switches; fails = s.ReconnectFailures;
            ok = s.LastOkAt; err = s.LastError;
        }
        Status = Status with
        {
            PanelPresent = present, Requests = req, Answers = ans, FramesSent = sent, Switches = sw,
            ReconnectFailures = fails, LastOkAt = ok, LastError = err,
        };
        return Status;
    }

    public async ValueTask DisposeAsync() => await StopAsync();

}
