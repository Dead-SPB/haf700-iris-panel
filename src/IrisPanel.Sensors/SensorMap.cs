using IrisPanel.Core.Protocol;

namespace IrisPanel.Sensors;

/// <summary>Настройка одного слота карусели: какой режим панели и из какого сенсора его кормить.</summary>
public sealed record SlotConfig(
    byte Mode,
    string CanonicalId,
    int Low = 0,
    int High = 0,
    byte RoundSpeed = 1,
    uint TextColorArgb = 0xFFFFFFFF,
    /// <summary>Тип фона кадра (docs/PROTOCOL.md §4): 3 = штатный градиент панели, 0 = заданный
    /// цвет, 1 = фиолетовый, 2 = без изменений, 4 = розовый, 5 = колец нет. Подтверждено `EYE`.</summary>
    byte BackgroundState = 3,
    uint BackgroundColorArgb = 0xFF000000,
    /// <summary>Что показать, если сенсор не найден (PROMPT: «датчик не найден → в слоте `--`»).
    /// Реализуется режимом 18 (текст) — это наш выбор, на железе ещё не проверялся.</summary>
    string MissingText = "--")
{
    public static SlotConfig ForMode(byte mode)
    {
        var spec = PanelModes.ForMode(mode) ?? throw new ArgumentException($"режим {mode} неизвестен");
        var (low, high) = mode switch
        {
            3 or 4 => (20, 90),          // температуры: кольцо зелёное до ~90
            5 or 6 or 7 => (0, 100),     // проценты
            8 or 9 or 10 or 11 or 12 or 13 => (0, 1800),
            _ => (0, spec.Max),
        };
        return new SlotConfig(mode, spec.CanonicalId, low, high);
    }

    /// <summary>Штатный набор M3: режимы 1–8 (PROMPT «Маппинг на режимы 1–8»).</summary>
    public static IReadOnlyList<SlotConfig> Default8 { get; } =
        Enumerable.Range(1, 8).Select(m => ForMode((byte)m)).ToList();
}

/// <summary>Что решено показать в одном слоте: готовый кадр + признак «данные есть».</summary>
public sealed record SlotPlan(byte Mode, string CanonicalId, ModeFrame Frame, bool HasValue, string Note);

/// <summary>
/// Чистая логика «снимок датчиков → кадры режимов» (M3). Никакого железа и ввода-вывода:
/// всё проверяется юнит-тестами, в том числе «нет датчика → `--`» и обрезка по диапазонам.
/// </summary>
public static class SensorMap
{
    /// <summary>Сколько канонических значений ждёт интерфейс (13): строка «все N значений на месте»
    /// не должна врать, если таблица датчиков вырастет.</summary>
    public static int CanonicalCount => SensorIds.All.Count;

    /// <summary>Привести значение сенсора к целому для режима панели (округление + обрезка по диапазону).</summary>
    public static int? ToPanelValue(string canonicalId, double value)
    {
        var spec = PanelModes.ForId(canonicalId);
        if (spec is null) return null;
        if (double.IsNaN(value) || double.IsInfinity(value)) return null;
        var v = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        return Math.Clamp(v, spec.Min, spec.Max);
    }

    public static IReadOnlyList<SlotPlan> Build(SensorSnapshot snap, IReadOnlyList<SlotConfig>? configs = null)
    {
        configs ??= SlotConfig.Default8;
        var plans = new List<SlotPlan>(configs.Count);

        foreach (var cfg in configs)
        {
            var spec = PanelModes.ForMode(cfg.Mode)
                ?? throw new ArgumentException($"режим {cfg.Mode} неизвестен");

            var raw = snap.Value(cfg.CanonicalId);
            var val = raw is double v ? ToPanelValue(cfg.CanonicalId, v) : null;

            if (val is int iv)
            {
                var frame = new ModeFrame
                {
                    Mode = cfg.Mode,
                    Value = (short)iv,
                    LowThreshold = Math.Max(0, Math.Min(cfg.Low, ushort.MaxValue)),
                    HighThreshold = Math.Max(0, Math.Min(cfg.High, ushort.MaxValue)),
                    RoundSpeed = cfg.RoundSpeed,
                    TextColorArgb = cfg.TextColorArgb,
                    BackgroundState = cfg.BackgroundState,
                    BackgroundColorArgb = cfg.BackgroundColorArgb,
                };
                plans.Add(new SlotPlan(cfg.Mode, cfg.CanonicalId, frame, true,
                    $"{spec.Title} = {iv} {spec.Unit}"));
            }
            else
            {
                // Данных нет: режим 18 с текстом «--» (см. SlotConfig.MissingText).
                var frame = new ModeFrame
                {
                    Mode = 18,
                    Value = 0,
                    LowThreshold = 0,
                    HighThreshold = 0,
                    RoundSpeed = 0,
                    Text = cfg.MissingText,
                    TextColorArgb = cfg.TextColorArgb,
                    BackgroundState = cfg.BackgroundState,
                    BackgroundColorArgb = cfg.BackgroundColorArgb,
                };
                plans.Add(new SlotPlan(cfg.Mode, cfg.CanonicalId, frame, false,
                    $"{spec.Title}: сенсор '{cfg.CanonicalId}' не найден → показ '{cfg.MissingText}'"));
            }
        }
        return plans;
    }

    /// <summary>Сводка для диагностики: какие канонические ID закрыты, какие нет (уровень `PREF`/лог).</summary>
    public static IReadOnlyList<string> MissingIds(SensorSnapshot snap, IReadOnlyList<SlotConfig>? configs = null)
    {
        configs ??= SlotConfig.Default8;
        return configs.Where(c => !snap.Has(c.CanonicalId)).Select(c => c.CanonicalId).ToList();
    }
}
