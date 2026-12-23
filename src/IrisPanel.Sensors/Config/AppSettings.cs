using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using IrisPanel.Sensors;
using IrisPanel.Sensors.Carousel;

namespace IrisPanel.Sensors.Config;

/// <summary>
/// Как источник берёт значение слота — текстово, чтобы правка была читаемой руками.
/// Clock — экран, которому датчик не нужен вовсе (бортовые часы, режим 16): до 17.12 такие слоты
/// оформлялись как «датчик» с фальшивым ref = panel.clock, потому что планировщик требовал SensorId.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SlotKindSetting { Sensor, Media, Text, Clock }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DispositionSetting { Off, Persistent, InCarousel, ShowOnce }

/// <summary>Один слот в файле настроек (`Ref` = канонический ID сенсора | имя медиа | текст).</summary>
public sealed record SlotSetting(
    int Id,
    SlotKindSetting Kind,
    string Ref,
    int DwellSeconds = 10,
    DispositionSetting Disposition = DispositionSetting.InCarousel,
    byte Mode = 0,
    int LowThreshold = 0,
    int HighThreshold = 0,
    byte RoundSpeed = 1,
    uint TextColorArgb = 0xFFFFFFFF,
    byte BackgroundState = 3,
    uint BackgroundColorArgb = 0xFF000000);

/// <summary>Настройки приложения (M6). Лежат рядом с EXE (`settings.json`), правятся GUI и руками.</summary>
public sealed record AppSettings(
    string Source = "composite",
    int IntervalMs = 1000,
    bool MaskEnabled = true,
    string CalibrationPath = IrisPanel.Core.Media.Calibration.DefaultFileName,
    string MappingPath = "sensor_mapping.json",
    string LibraryPath = "artifacts/media/library.json",
      int BackoffSeconds = 15,
      IReadOnlyList<SlotSetting>? Slots = null,
      // M6/M8: программа должна уметь жить сутки без участия человека — запускать сеанс сама и не
      // закрываться по крестику, если окно спрятали в трей
      bool AutoStartSession = true,
      bool MinimizeToTray = true,
      // «Запускать свёрнутым в трей» (просьба человека 18.12 22:50): стартуем вообще без окна,
      // только иконка в трее. По умолчанию выключено — иначе человек не найдёт окно при первом
      // запуске после включения галки.
      bool StartMinimizedToTray = false,
      // надзор за панелью: у живого MagicBox иногда пропадает LISTEN 9900 (замер 2026-12-15);
      // без перезапуска приложения панели суточный прогон висит без канала
      bool WatchPanel = true,
      // зона часов панели: фиксированная +03:00, а не Europe/Moscow — tzdata в Android 4.4 старше
      // переноса Москвы на UTC+3 и врёт на час (замер 2026-12-15). POSIX-знак в имени перевёрнут.
      string PanelTimeZone = "Etc/GMT-3",
       // язык интерфейса: ru | en | de (переключатель в окне, Localization.cs)
       string Language = "ru",
       // тема интерфейса: dark | light | auto («как у Windows», читается из реестра).
       // Палитры — Palette.Dark.xaml / Palette.Light.xaml, переключение — ThemeManager.cs.
       string Theme = "dark")
  {
    public const string DefaultFileName = "settings.json";

    public static IReadOnlyList<SlotSetting> DefaultSlots() => new[]
    {
        new SlotSetting(1, SlotKindSetting.Sensor, SensorIds.CpuLoad, 10, Mode: 5),
        new SlotSetting(2, SlotKindSetting.Sensor, SensorIds.RamLoad, 10, Mode: 7),
        new SlotSetting(3, SlotKindSetting.Sensor, SensorIds.GpuTemp, 10, Mode: 4),
    };

      // [JsonIgnore]: это вычисляемое свойство, а не настройка. Без него settings.json удваивался
      // дублем «effectiveSlots», и человек, правя файл руками, не понимал, какой список настоящий.
      [System.Text.Json.Serialization.JsonIgnore]
      public IReadOnlyList<SlotSetting> EffectiveSlots => Slots is { Count: > 0 } ? Slots : DefaultSlots();

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (IntervalMs < 200) errors.Add($"interval_ms {IntervalMs} < 200 (панель не успевает перерисовывать, SHOT)");
        if (BackoffSeconds < 5) errors.Add("backoff_seconds должен быть >= 5");
        if (Source is not ("demo" or "lhm" or "hwinfo" or "composite" or "auto"))
            errors.Add($"неизвестный источник телеметрии '{Source}'");
        var ids = new HashSet<int>();
        foreach (var s in EffectiveSlots)
        {
            if (!ids.Add(s.Id)) errors.Add($"дублируется id слота {s.Id}");
            // «часам» ссылаться не на что: это единственный слот без датчика (17.12, режим 16)
            if (string.IsNullOrWhiteSpace(s.Ref) && s.Kind != SlotKindSetting.Clock)
                errors.Add($"слот {s.Id}: пусто значение 'ref'");
        }
        return errors;
    }

    /// <summary>Слоты настроек → модель планировщика (валидация правил карусели — общая).</summary>
    public IReadOnlyList<CarouselSlot> ToCarouselSlots() =>
        EffectiveSlots.Select(s => SlotSettingExt.ToCarousel(s)).ToList();

    public CarouselPlanner ToPlanner() => new(ToCarouselSlots());

    public static AppSettings Load(string path)
    {
        if (!File.Exists(path)) return new AppSettings();
        try
        {
            var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOpts()) ?? new AppSettings();
            return s;
        }
        catch (JsonException)
        {
            // битый settings.json не должен ронять приложение: берём дефолт, но портим молча
            return new AppSettings();
        }
    }

    public void Save(string path)
    {
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOpts()), new UTF8Encoding(false));
    }

    private static JsonSerializerOptions JsonOpts() => new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

/// <summary>Один слот настройки -> слот планировщика. Отдельная функция, чтобы «показать сейчас» и
/// карусель строили кадр одинаково (иначе «показать сейчас» покажет не то, что потом крутится).</summary>
public static class SlotSettingExt
{
    public static CarouselSlot ToCarousel(SlotSetting s) => new(
        s.Id,
        Title: s.Kind == SlotKindSetting.Clock && string.IsNullOrWhiteSpace(s.Ref) ? "часы" : s.Ref,
        Kind: s.Kind switch
        {
            SlotKindSetting.Media => SlotKind.Media,
            SlotKindSetting.Text => SlotKind.Text,
            SlotKindSetting.Clock => SlotKind.Clock,
            _ => SlotKind.Sensor,
        },
        Disposition: s.Disposition switch
        {
            DispositionSetting.Off => AssetDisposition.Off,
            DispositionSetting.Persistent => AssetDisposition.Persistent,
            DispositionSetting.ShowOnce => AssetDisposition.ShowOnce,
            _ => AssetDisposition.InCarousel,
        },
        Mode: s.Kind == SlotKindSetting.Media ? (byte)17
              : s.Kind == SlotKindSetting.Text ? (byte)18
              : s.Kind == SlotKindSetting.Clock ? (byte)16
              : s.Mode,
        SensorId: s.Kind == SlotKindSetting.Sensor ? s.Ref : null,
        MediaName: s.Kind == SlotKindSetting.Media ? s.Ref : null,
        Text: s.Kind == SlotKindSetting.Text ? s.Ref : null,
        DwellSeconds: s.DwellSeconds,
        LowThreshold: s.LowThreshold,
        HighThreshold: s.HighThreshold,
        RoundSpeed: s.RoundSpeed,
        TextColorArgb: s.TextColorArgb,
        BackgroundState: s.BackgroundState,
        BackgroundColorArgb: s.BackgroundColorArgb);
}
