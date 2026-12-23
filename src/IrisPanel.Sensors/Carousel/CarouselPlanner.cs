using IrisPanel.Core.Protocol;
using IrisPanel.Sensors;
using IrisPanel.Core.Media;

namespace IrisPanel.Sensors.Carousel;

/// <summary>Что человек назначил на слот (PROMPT §2.2 «Постоянно / В карусели / Пока сейчас»).</summary>
public enum AssetDisposition
{
    /// <summary>Не показывать.</summary>
    Off,
    /// <summary>Показывать всегда: карусель и живые кадры для этого состояния НЕ шлются вообще
    /// (иначе `currentType` перезапишется и ассет слетит после перезапуска панели). Уровень `PREF`.</summary>
    Persistent,
    /// <summary>Участник карусели: переключается живыми кадрами `0x15`.</summary>
    InCarousel,
    /// <summary>Показать один раз прямо сейчас (одноразовая команда), в карусель не попадает.</summary>
    ShowOnce,
}

/// <summary>Тип содержимого слота.</summary>
public enum SlotKind
{
    /// <summary>Число из датчика (режимы 1–13).</summary>
    Sensor,
    /// <summary>Видео с панели (режим 17 + имя файла, уже загруженного в `files/`).</summary>
    Media,
    /// <summary>Текст/логотип (режим 18).</summary>
    Text,
    /// <summary>Бортовые часы панели (режим 16): значения в кадре нет, датчик не нужен.
    /// Отдельный тип, а не «датчик» с выдуманным id — иначе валидатор требует SensorId,
    /// а в settings.json живёт фальшивый ref (замер 17.12).</summary>
    Clock,
}

/// <summary>Слот карусели (максимум 12, как у донора).</summary>
public sealed record CarouselSlot(
    int Id,
    string Title,
    SlotKind Kind,
    AssetDisposition Disposition = AssetDisposition.InCarousel,
    byte Mode = 0,
    string? SensorId = null,
    string? MediaName = null,
    string? Text = null,
    int DwellSeconds = 10,
    int LowThreshold = 0,
    int HighThreshold = 0,
    byte RoundSpeed = 1,
    uint TextColorArgb = 0xFFFFFFFF,
    /// <summary>Тип фона кадра (docs/PROTOCOL.md §4): 3 = штатный градиент, 0 = свой цвет,
    /// 1 = фиолетовый, 2 = без изменений, 4 = розовый, 5 = колец нет. Уровень `EYE`.</summary>
    byte BackgroundState = 3,
    uint BackgroundColorArgb = 0xFF000000)
{
    public static CarouselSlot Sensor(int id, byte mode, string sensorId, int dwellSeconds = 10,
            int low = 0, int high = 0, string? title = null)
        => new(id, title ?? $"{mode}:{sensorId}", SlotKind.Sensor, AssetDisposition.InCarousel,
            mode, SensorId: sensorId, DwellSeconds: dwellSeconds, LowThreshold: low, HighThreshold: high);

    public static CarouselSlot Media(int id, string mediaName, int dwellSeconds = 20, string? title = null)
        => new(id, title ?? mediaName, SlotKind.Media, AssetDisposition.InCarousel, 17,
            MediaName: mediaName, DwellSeconds: dwellSeconds);
}

/// <summary>Жёсткие правила, выставленные замерами на этой панели (не «настройки», а ограничения).</summary>
public static class CarouselRules
{
    public const int MaxSlots = 12;                       // доноры: 12 слотов (SRC)
    /// <summary>Минимум между переключениями содержимого. 8 переключений по ~5 с кадрами — без падений
    /// (замер 2026-12-13), поэтому 5 с считаем безопасным нижним пределом. Уровень `TCP`.</summary>
    public const double MinSwitchSeconds = 5;
    /// <summary>Минимум между ЗАПИСЯМИ в files/ (push/удаление). Перезапись играющего файла роняет
    /// плеер: 8 быстрых записей = 2 падения, пауза 30 с = 0. Уровень `TCP`.</summary>
    public const double MinFileWriteGapSeconds = 30;
    /// <summary>Сколько ждать после живого `0x15`, прежде чем считать, что картинка сменилась
    /// (по снимку видно не раньше ~2 с). Уровень `SHOT`.</summary>
    public const double RepaintLatencySeconds = 2;
    /// <summary>Для «Постоянно» живые кадры не шлются никогда.</summary>
    public const bool PersistentDisallowsLiveFrames = true;

    public static IReadOnlyList<string> Validate(IReadOnlyList<CarouselSlot> slots)
    {
        var errors = new List<string>();
        if (slots.Count > MaxSlots)
            errors.Add($"слотов {slots.Count}, максимум {MaxSlots}");
        foreach (var s in slots)
        {
            if (s.DwellSeconds < MinSwitchSeconds)
                errors.Add($"слот {s.Id} («{s.Title}»): dwell {s.DwellSeconds} с < минимума {MinSwitchSeconds} с");
            switch (s.Kind)
            {
                  case SlotKind.Sensor:
                      if (string.IsNullOrWhiteSpace(s.SensorId))
                          errors.Add($"слот {s.Id}: не указан сенсор");
                      // 1..13 — телеметрия; 16 — бортовые часы панели (замер 2026-12-15: режим 16
                      // показывает время в 12-часовом формате без AM/PM). 17 и 18 выбирают сами
                      // kinds Media и Text, режимом слота их задавать не нужно.
                      if (s.Mode is < 1 or > 16)
                          errors.Add($"слот {s.Id}: режим {s.Mode} вне 1..16");
                      break;
                case SlotKind.Media:
                    if (!MediaNaming.IsValid(s.MediaName ?? ""))
                        errors.Add($"слот {s.Id}: имя медиа '{s.MediaName}' недопустимо (нужен вид 1234567890.mp4)");
                    break;
                case SlotKind.Text:
                    if (string.IsNullOrWhiteSpace(s.Text))
                        errors.Add($"слот {s.Id}: пустой текст");
                    else if (s.Text!.Length > IrisFrameBuilder.MaxMode18Text)
                        errors.Add($"слот {s.Id}: текст длиннее {IrisFrameBuilder.MaxMode18Text} ASCII");
                    break;
                case SlotKind.Clock:
                    // датчик не нужен, но режим обязан быть бортовым: 16 — единственное, что панель
                    // рисует своим временем (SHOT: evidence/2026-12-13_M2_mode16.png)
                    if (s.Mode != 0 && s.Mode != 16)
                        errors.Add($"слот {s.Id}: для «часов» режим должен быть 16, стоит {s.Mode}");
                    break;
            }
        }
        return errors;
    }
}

/// <summary>
/// Планировщик карусели (чистая логика, без IO): решает, что и каким кадром показать в момент t,
/// и не даёт нарушить правила (пауза между записями файлов, «Постоянно» без живых кадров).
/// </summary>
public sealed class CarouselPlanner
{
    private readonly IReadOnlyList<CarouselSlot> _all;
    private readonly IReadOnlyList<CarouselSlot> _slots;
    private int _index;
    private DateTimeOffset _lastSwitch = DateTimeOffset.MinValue;
    private DateTimeOffset _lastFileWrite = DateTimeOffset.MinValue;

    public CarouselPlanner(IReadOnlyList<CarouselSlot> slots)
    {
        var errors = CarouselRules.Validate(slots);
        if (errors.Count > 0)
            throw new ArgumentException("карусель невалидна: " + string.Join("; ", errors));
        _all = slots;
        _slots = slots.Where(s => s.Disposition == AssetDisposition.InCarousel).ToList();
    }

    public int Count => _slots.Count;
    public CarouselSlot Current => _slots.Count == 0 ? throw new InvalidOperationException("карусель пуста") : _slots[_index];

    /// <summary>Слот, назначенный как постоянный ассет (если есть) — ему живые кадры не шлются.</summary>
    /// <summary>Постоянный ассет, если задан: ему живые кадры не шлются вообще.</summary>
    public CarouselSlot? Persistent => _all.FirstOrDefault(s => s.Disposition == AssetDisposition.Persistent);

    public IReadOnlyList<CarouselSlot> AllSlots => _all;

    /// <summary>
    /// Отметить старт карусели: первый слот показан в момент now. Без этого планировщик считает,
    /// что переключать пора сразу (в `_lastSwitch` стоит MinValue).
    /// </summary>
    public void Start(DateTimeOffset now)
    {
        _index = 0;
        _lastSwitch = now;
    }

    /// <summary>Пора ли переключать слот (учитывает dwell и минимум между переключениями).</summary>
    public bool IsSwitchDue(DateTimeOffset now) =>
        _slots.Count > 1 &&
        (now - _lastSwitch).TotalSeconds >= Math.Max(CarouselRules.MinSwitchSeconds, Current.DwellSeconds);

    /// <summary>Можно ли сейчас писать в files/ (push/удаление).</summary>
    public bool CanWriteFiles(DateTimeOffset now) =>
        (now - _lastFileWrite).TotalSeconds >= CarouselRules.MinFileWriteGapSeconds;

    public void MarkFileWrite(DateTimeOffset now) => _lastFileWrite = now;

    /// <summary>Кадр для текущего слота (сенсорные слоты берут значение из снимка, при отсутствии — `--`).</summary>
    public ModeFrame FrameFor(CarouselSlot slot, SensorSnapshot snap, out string note)
    {
        switch (slot.Kind)
        {
            case SlotKind.Clock:
            case SlotKind.Sensor when slot.Mode == 16:
                // Бортовые часы панели (замер 15.12 и прогон 17.12): панель рисует своё время
                // в 12-часовом формате, значение в кадре не нужно — датчик тут не нужен вовсе.
                note = "часы панели";
                return new ModeFrame
                {
                    Mode = 16,
                    Value = 0,
                    RoundSpeed = 0,
                    TextColorArgb = slot.TextColorArgb,
                    BackgroundState = slot.BackgroundState,
                    BackgroundColorArgb = slot.BackgroundColorArgb,
                };

            case SlotKind.Media:
                note = $"медиа {slot.MediaName}";
                return new ModeFrame
                {
                    Mode = 17, Value = 0, RoundSpeed = 1, MediaName = slot.MediaName ?? "",
                    TextColorArgb = slot.TextColorArgb,
                    BackgroundState = slot.BackgroundState,
                    BackgroundColorArgb = slot.BackgroundColorArgb,
                };

            case SlotKind.Text:
                note = $"текст '{slot.Text}'";
                return new ModeFrame
                {
                    Mode = 18,
                    Text = slot.Text ?? "",
                    RoundSpeed = 0,
                    Scroll = (slot.Text?.Length ?? 0) > 20 ? (byte)1 : (byte)0,
                    TextColorArgb = slot.TextColorArgb,
                    BackgroundState = slot.BackgroundState,
                    BackgroundColorArgb = slot.BackgroundColorArgb,
                };

            default:
                var cfg = new SlotConfig(slot.Mode, slot.SensorId!, slot.LowThreshold, slot.HighThreshold,
                    slot.RoundSpeed, slot.TextColorArgb, slot.BackgroundState, slot.BackgroundColorArgb);
                var plan = SensorMap.Build(snap, new[] { cfg })[0];
                note = plan.Note;
                return plan.Frame;
        }
    }

    /// <summary>Переключиться на следующий слот и вернуть его кадр.</summary>
    public (CarouselSlot Slot, ModeFrame Frame, string Note) Advance(DateTimeOffset now, SensorSnapshot snap)
    {
        if (_slots.Count == 0) throw new InvalidOperationException("карусель пуста");
        _index = (_index + 1) % _slots.Count;
        _lastSwitch = now;
        var frame = FrameFor(Current, snap, out var note);
        return (Current, frame, note);
    }
}
