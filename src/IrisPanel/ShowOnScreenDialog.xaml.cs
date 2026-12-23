using System.Windows;
using System.Windows.Controls;
// в проекте включён UseWindowsForms: эти типы иначе неоднозначны между WPF и WinForms
using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using Orientation = System.Windows.Controls.Orientation;
using IrisPanel.Core.Media;
using IrisPanel.Sensors;
using IrisPanel.Sensors.Carousel;
using IrisPanel.Sensors.Config;

namespace IrisPanel.App;

/// <summary>Один вариант «что показать» в диалоге.</summary>
public sealed record ShowItem(SlotKindSetting Kind, string Ref, string Title, string Subtitle,
    string Badge, byte Mode);

/// <summary>
/// Как должны выглядеть кольцо и фон. Это НЕ поля кадра: панель рисует их картинками внутри своего
/// приложения (docs/HARDWARE_NOTES.md, 2026-12-16), поэтому применение = пересобрать и поставить APK.
/// </summary>
public sealed record RingLook(string Style, uint ColorA, uint ColorB, uint BackgroundColor, byte BackgroundAlpha)
{
    /// <summary>Нужно ли вообще трогать прошивку.</summary>
    public bool IsCustom => Style != "stock" || BackgroundAlpha != 0;
}

/// <summary>
/// Диалог «Что показать на экране» (M6). Человек писал: «непонятно как добавлять в карусель» —
/// вместо пустой строки в таблице ему список того, что реально есть: датчики с текущими значениями,
/// ролики, уже лежащие на панели, и надпись. Плюс раздельный выбор цвета текста, кольца и фона
/// (просьба 16.12: «хочу, чтобы выбор цвета был у текста, кольца и фона (сейчас он всегда чёрный)»)
/// и режим «только этот экран».
/// </summary>
public partial class ShowOnScreenDialog : Window
{
    /// <summary>Скорость вращения кольца: панель сама выбирает её по порогам значения.</summary>
    private static readonly (string Name, byte Speed)[] Rings =
    {
        ("как у панели (скорость от значения)", 1),
        ("всегда средняя скорость", 1),
        ("не вращать", 0),
    };

    /// <summary>Подсказки-имена для палитры: чтобы цвет назывался по-человечески, а не hex'ом.</summary>
    private static readonly (string Name, uint Argb)[] Named =
    {
        ("белый", 0xFFFFFFFF), ("чёрный", 0xFF000000), ("циан", 0xFF00E5FF),
        ("малиновый", 0xFFFF2D95), ("жёлтый", 0xFFFFFF00), ("салатовый", 0xFF4CC27A),
        ("голубой", 0xFF4C9EFF), ("оранжевый", 0xFFFFA000), ("красный", 0xFFFF6B6B),
        ("сиреневый", 0xFFB07CFF), ("серый", 0xFFB8BDC2), ("тёмно-синий", 0xFF10203A),
        ("бордовый", 0xFF3A1020),
    };

    private readonly List<ShowItem> _items = new();
    private readonly Func<RingLook, Task>? _applyRing;
    private readonly int _nextSlotId;
    private bool _ready;

    private uint _textColor = 0xFFFFFFFF;
    private uint _ringColor = 0xFF00E5FF;
    private uint _ringColor2 = 0xFFFF2D95;
    private uint _bgColor = 0xFFFF3B30;

    /// <summary>Что выбрать (null — отмена).</summary>
    public SlotSetting? Result { get; private set; }

    /// <summary>True — «только этот экран», то есть карусель выключается.</summary>
    public bool Single { get; private set; }

    public ShowOnScreenDialog(SensorSnapshot? snap, IReadOnlyList<PanelMediaFile> media, int nextSlotId,
        Func<RingLook, Task>? applyRing = null)
    {
        InitializeComponent();
        _ready = true;
        _nextSlotId = Math.Max(1, nextSlotId);
        _applyRing = applyRing;

        foreach (var spec in PanelModes.Table)
        {
            var v = snap?.Value(spec.CanonicalId);
            _items.Add(new ShowItem(
                SlotKindSetting.Sensor, spec.CanonicalId, spec.Title,
                v is null ? Loc.Tr("нет данных у текущих источников")
                          : Loc.T("сейчас: {0} {1} (режим {2})", v.Value.ToString("0.##"), spec.Unit, spec.Mode),
                v is null ? Loc.Tr("нет данных") : Loc.Tr("есть данные"),
                spec.Mode));
        }
        // часы панель считает сама — это единственный экран без датчика (ревизия UI 17.12 18:20).
        // Тип — Clock, а не «датчик» с выдуманным id: иначе планировщик требует SensorId.
        _items.Add(new ShowItem(SlotKindSetting.Clock, "", Loc.Tr("часы панели"),
            "режим 16: время рисует сама панель, 12-часовой формат", "без датчика", 16));
        foreach (var m in media.Where(m => m.IsVideo))
                _items.Add(new ShowItem(SlotKindSetting.Media, m.Name, Loc.T("ролик: {0}", m.Name),
                $"{m.SizeText} · {m.ModifiedText}" + (m.IsPlaying ? " · играет сейчас" : ""),
                m.IsPlaying ? "играет" : "на панели", 17));
                _items.Add(new ShowItem(SlotKindSetting.Text, "", Loc.Tr("надпись текстом"),
            "своя строка до 40 латинских символов (режим 18)", "ввод", 18));

        Things.ItemsSource = _items;
        Things.SelectedItem = _items.FirstOrDefault(i => i.Kind == SlotKindSetting.Sensor &&
                                                       i.Badge == "есть данные") ?? _items[0];

        foreach (var (name, _) in Rings) Ring.Items.Add(Loc.Tr(name));
        foreach (var sec in new[] { 5, 10, 15, 30, 60, 120 }) Dwell.Items.Add(Loc.T("{0} с", sec));
        Ring.SelectedIndex = 0;
        Dwell.SelectedIndex = 1;

        UpdateChips();
        if (!RingStyleApplier.Available())
        {
            // в релизной сборке рядом с EXE нет ни исходного APK, ни tools/apk-patch:
            // перекрасить кольцо можно только там, где лежит собранный проект
            StyleHint.Text = Loc.Tr("В этой сборке нет исходного набора (artifacts/apk + tools/apk-patch), поэтому перекрасить кольцо и фон можно только в папке проекта. Готовые варианты колец — в окне «APK панели…» главного окна.");
            ApplyRingButton.IsEnabled = false;
            _applyRing = null;
        }
    }

    private static string NameOf(uint argb)
    {
        foreach (var (name, v) in Named)
            if (v == argb) return Loc.Tr(name);
        return $"#{argb & 0xFFFFFF:x6}";
    }

    private static System.Windows.Media.Brush BrushOf(uint argb) =>
        new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(
            (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));

    private void UpdateChips()
    {
        if (!_ready) return;
        TextColorChip.Background = BrushOf(_textColor);
        TextColorName.Text = NameOf(_textColor);
        RingColorChip.Background = BrushOf(_ringColor);
        RingColorName.Text = NameOf(_ringColor);
        RingColor2Chip.Background = BrushOf(_ringColor2);
        RingColor2Name.Text = NameOf(_ringColor2);
        BgColorChip.Background = BrushOf(_bgColor);
        BgColorName.Text = NameOf(_bgColor);

        var style = TagOf(RingStyle);
        bool oneColor = style is "solid" or "sector";
        bool twoColor = style == "gradient";
        RingColorLabel.IsEnabled = RingColorButton.IsEnabled = oneColor || twoColor;
        RingColor2Label.Visibility = RingColor2Button.Visibility =
            twoColor ? Visibility.Visible : Visibility.Collapsed;

        var bg = TagOf(BackgroundKind);
        BgColorLabel.IsEnabled = BgColorButton.IsEnabled = bg == "solid";

        ApplyRingButton.IsEnabled = _applyRing is not null && CurrentRingLook().IsCustom;
        ApplyRingButton.Content = CurrentRingLook().IsCustom
            ? Loc.Tr("Применить кольцо и фон на панели (2–3 мин)")
            : Loc.Tr("Применить кольцо и фон на панели");
    }

    private static string TagOf(ComboBox box) =>
        box.SelectedItem is ComboBoxItem { Tag: string t } ? t : "";

    // Фон: панель красит диск маски ЧЁРНЫМ сама, из картинки берётся только форма и альфа
    // (16.12 20:05: перекраска маски в красный на стекле не дала ничего, corners остались чёрными).
    // Поэтому «свой цвет фона» — обещание впустую; реально доступна только прозрачность диска.
    private static byte BackgroundAlpha(string kind) => kind switch
    {
        "solid" => 255,
        "veil" => 170,
        "veil2" => 90,
        _ => (byte)0,
    };

    private RingLook CurrentRingLook() => new(
        TagOf(RingStyle), _ringColor, _ringColor2,
        TagOf(BackgroundKind) == "solid" ? _bgColor : 0u,
        BackgroundAlpha(TagOf(BackgroundKind)));

    private ShowItem? Picked() => Things.SelectedItem as ShowItem;

    private void OnPick(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        var it = Picked();
        bool text = it?.Kind == SlotKindSetting.Text;
        TextBox.Visibility = text ? Visibility.Visible : Visibility.Collapsed;
        TextHint.Visibility = text ? Visibility.Visible : Visibility.Collapsed;
        Error.Text = "";
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e) => Validate();
    private void OnRingStyleChanged(object sender, SelectionChangedEventArgs e) => UpdateChips();
    private void OnBackgroundKindChanged(object sender, SelectionChangedEventArgs e) => UpdateChips();
    private void OnTintToggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        StyleHint.Text = TintWholeScreen.IsChecked == true
            ? Loc.Tr("сплошной цвет приходит в самом кадре и перекрывает и кольцо, и фон — кольцо станет этого цвета")
            : Loc.Tr("Цвет текста панель берёт из кадра — меняется сразу. Кольцо и фон — это картинки внутри приложения панели: их пересборка и установка занимают 2–3 минуты и перегружают панель.");
    }

    private void OnPickBgColor(object sender, RoutedEventArgs e) =>
        PickColor(Loc.Tr("Цвет фона"), (uint c) => { _bgColor = c; UpdateChips(); });

    private void OnPickTextColor(object sender, RoutedEventArgs e) =>
        PickColor(Loc.Tr("Цвет текста"), (uint c) => { _textColor = c; UpdateChips(); });

    private void OnPickRingColor(object sender, RoutedEventArgs e) =>
        PickColor(Loc.Tr("Цвет кольца"), (uint c) => { _ringColor = c; UpdateChips(); });

    private void OnPickRingColor2(object sender, RoutedEventArgs e) =>
        PickColor(Loc.Tr("Второй цвет кольца"), (uint c) => { _ringColor2 = c; UpdateChips(); });


    private void PickColor(string title, Action<uint> onPicked)
    {
        var start = title switch
        {
            "Цвет текста" => _textColor,
            "Цвет кольца" => _ringColor,
            "Цвет фона" => _bgColor,
            _ => _ringColor2,
        };
        var dlg = new ColorPickerWindow(this, start, title);
        if (dlg.ShowDialog() == true) onPicked(dlg.Picked);
    }

    private async void OnApplyRingStyle(object sender, RoutedEventArgs e)
    {
        if (_applyRing is null) return;
        ApplyRingButton.IsEnabled = false;
        Error.Text = "";
        try
        {
            await _applyRing(CurrentRingLook());
        }
        finally
        {
            ApplyRingButton.IsEnabled = CurrentRingLook().IsCustom;
        }
    }

    private bool Validate()
    {
        var it = Picked();
        if (it is null) { Error.Text = Loc.Tr("выбери, что показывать"); return false; }
        if (it.Kind == SlotKindSetting.Text && TextBox.Text.Trim().Length == 0)
        {
            Error.Text = Loc.Tr("введи текст надписи");
            return false;
        }
        Error.Text = "";
        return true;
    }

    private SlotSetting? Build(bool single)
    {
        if (!Validate()) return null;
        var it = Picked()!;
        var dwell = int.Parse(((string)Dwell.SelectedItem).Split(' ')[0]);
        var ringSpeed = Rings[Ring.SelectedIndex].Speed;

        // сплошной цвет из кадра перекрывает всё — это состояние 0, иначе штатное 3
        byte bgState = (byte)(TintWholeScreen.IsChecked == true ? 0 : 3);

        // пороги кольца — как у панели для этого режима (SensorMap/SlotConfig)
        var (low, high) = Ring.SelectedIndex == 0 && it.Kind == SlotKindSetting.Sensor
            ? DefaultThresholds(it.Mode)
            : (0, 0);

        var kind = it.Kind;
        var reference = kind switch
        {
            SlotKindSetting.Text => TextBox.Text.Trim(),
            _ => it.Ref,
        };
        if (kind == SlotKindSetting.Text && reference.Length > IrisPanel.Core.Protocol.IrisFrameBuilder.MaxMode18Text)
            reference = reference[..IrisPanel.Core.Protocol.IrisFrameBuilder.MaxMode18Text];

        return new SlotSetting(single ? 1 : _nextSlotId, kind, reference, dwell,
            DispositionSetting.InCarousel,
            Mode: kind switch
            {
                SlotKindSetting.Media => (byte)17,
                SlotKindSetting.Text => (byte)18,
                SlotKindSetting.Clock => (byte)16,
                _ => it.Mode,
            },
            LowThreshold: low, HighThreshold: high, RoundSpeed: ringSpeed,
            TextColorArgb: _textColor,
            BackgroundState: bgState, BackgroundColorArgb: 0xFF000000);
    }

    /// <summary>
    /// Пороги только у режимов с кольцом из PanelModes. Для часы (16) и прочих бортовых режимов
    /// SlotConfig.ForMode бросает «режим 16 неизвестен»: 17.12 18:28 клик «Только этот экран»
    /// для часов ловился перехватчиком необработанных исключений, диалог молча не возвращал
    /// результат, и слот не добавлялся (logs/crash.log в релизной папке).
    /// </summary>
    private static (int Low, int High) DefaultThresholds(byte mode)
    {
        // те же значения, что SlotConfig.ForMode: кольцо панели меняет скорость по порогам
        if (PanelModes.ForMode(mode) is null) return (0, 0);
        var cfg = SlotConfig.ForMode(mode);
        return (cfg.Low, cfg.High);
    }

    private void OnPickSingle(object sender, RoutedEventArgs e)
    {
        if (!TryBuild(true, out var single)) return;
        Result = single;
        Single = true;
        DialogResult = true;
    }

    private void OnPickCarousel(object sender, RoutedEventArgs e)
    {
        if (!TryBuild(false, out var slot)) return;
        Result = slot;
        Single = false;
        DialogResult = true;
    }

    /// <summary>Список вариантов — для машинной проверки флагом `--uicheck`.</summary>
    internal IReadOnlyList<ShowItem> ItemsProbe => _items;

    /// <summary>
    /// Машинная проверка: выбрать вариант и собрать слот ровно тем путём, которым его собирает
    /// кнопка. Возвращает человеческую строку результата. Нужно потому, что 17.12 18:28 кнопка
    /// «Только этот экран» для часов упала внутри Build() (ArgumentException «режим 16 неизвестен»),
    /// перехватчик проглотил исключение, и для человека это выглядело как «кнопка не работает».
    /// </summary>
    internal string ProbePick(ShowItem item, bool single)
    {
        Things.SelectedItem = item;
        Error.Text = "";
        var ok = TryBuild(single, out var slot);
        if (!ok || slot is null) return "ОШИБКА: " + (Error.Text.Length == 0 ? "слот не собран" : Error.Text);
        return $"ok kind={slot.Kind} mode={slot.Mode} ref='{slot.Ref}' dwell={slot.DwellSeconds} " +
               $"пороги={slot.LowThreshold}/{slot.HighThreshold} speed={slot.RoundSpeed}";
    }

    /// <summary>Build + страховка: любая случайная ошибка должна становиться строкой в диалоге,
    /// а не молчаливым «кнопка не работает» (17.12 18:28).</summary>
    private bool TryBuild(bool single, out SlotSetting? slot)
    {
        slot = null;
        try
        {
            slot = Build(single);
        }
        catch (Exception ex)
        {
            Error.Text = Loc.Tr("не получилось: ") + ex.Message;
            return false;
        }
        return slot is not null;
    }
}
