using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using IrisPanel.Sensors;
using IrisPanel.Sensors.Carousel;
using IrisPanel.Sensors.Config;
using Color = System.Windows.Media.Color;

namespace IrisPanel.App;

/// <summary>
/// Двойной клик по строке «Порядок показа» (просьба человека 17.12): окно, где правится всё,
/// что в таблицу не влезло — режим, пороги кольца, его скорость, цвет текста и фон кадра.
/// </summary>
public partial class SlotEditDialog : Window
{
    /// <summary>Режимы без датчика в таблице PanelModes: панель умеет и их.</summary>
    private static readonly (int Mode, string Title)[] ExtraModes =
    {
        (14, "ping"), (15, "mic"), (16, "часы"), (17, "медиа"), (18, "текст"), (19, "APM"),
    };

    /// <summary>Типы слота: русская подпись (она же ключ перевода) + имя enum.</summary>
    private static readonly (SlotKindSetting Kind, string Ru)[] KindChoices =
    {
        (SlotKindSetting.Sensor, "датчик"), (SlotKindSetting.Media, "медиа"),
        (SlotKindSetting.Text, "текст"), (SlotKindSetting.Clock, "часы панели"),
    };

    private readonly SlotVm _slot;
    private uint _textColor, _bgColor;
    private List<string> _modes = new();
    private bool _ready;

    public SlotEditDialog(SlotVm slot)
    {
        _slot = slot;
        InitializeComponent();
        Head.Text = Loc.Tr("Настройка экрана: ") + slot.Ref;
        Title = Loc.T("Настройка экрана — {0}", slot.Ref);

        KindBox.ItemsSource = KindChoices.Select(c => Loc.Tr(c.Ru)).ToList();
        KindBox.SelectedIndex = Math.Max(0, Array.FindIndex(KindChoices, c => c.Kind == slot.Kind));
        RefBox.IsReadOnly = slot.Kind == SlotKindSetting.Clock;

        RefBox.ItemsSource = ReferencesFor(slot.Kind);
        RefBox.Text = slot.Ref;

        _modes = new List<string>();
        // заголовок режима переводим, а номер оставляем первой частью строки: `SelectedMode` берёт
        // его по `Split(' ')[0]` (аудит `--langcheck`: «16 — часы» в английском окне)
        var modeIds = new List<int>();
        foreach (var s in PanelModes.Table) { _modes.Add(s.Mode + " — " + Loc.Tr(s.Title)); modeIds.Add(s.Mode); }
        foreach (var (m, t) in ExtraModes) { _modes.Add(m + " — " + Loc.Tr(t)); modeIds.Add(m); }
        ModeBox.ItemsSource = _modes;
        ModeBox.SelectedIndex = Math.Max(0, modeIds.IndexOf(slot.Mode));

        SpeedBox.ItemsSource = new[] { Loc.Tr("как у панели"), Loc.Tr("быстрее"), Loc.Tr("не вращать") };
        SpeedBox.SelectedIndex = _slot.Setting.RoundSpeed switch { 0 => 2, 2 => 1, _ => 0 };

        BgBox.ItemsSource = new[] { Loc.Tr("как в прошивке"), Loc.Tr("сплошной цвет"),
                                    Loc.Tr("без колец"), Loc.Tr("не трогать") };
        BgBox.SelectedIndex = _slot.Setting.BackgroundState switch
        {
            0 => 1, 5 => 2, 2 => 3, _ => 0,
        };

        _textColor = _slot.Setting.TextColorArgb;
        _bgColor = _slot.Setting.BackgroundColorArgb == 0 ? 0xFF000000 : _slot.Setting.BackgroundColorArgb;
        DwellBox.Text = slot.DwellSeconds.ToString();
        // пороги 0/0 означают «не задавались»: показываем штатные для этого режима,
        // иначе человек сохраняет ноль и кольцо крутится без ускорения
        var spec0 = PanelModes.ForMode(slot.Mode);
        var low = _slot.Setting.LowThreshold;
        var high = _slot.Setting.HighThreshold;
        if (low == 0 && high == 0 && spec0 is not null) { low = spec0.Min; high = spec0.Max; }
        LowBox.Text = low.ToString();
        HighBox.Text = high.ToString();
        PaintChips();
        _ready = true;
    }

    /// <summary>Номер режима из выпадашки «1 — CPU MHz».</summary>
    private int SelectedMode()
        => ModeBox.SelectedIndex >= 0 && ModeBox.SelectedIndex < _modes.Count
            ? int.Parse(_modes[ModeBox.SelectedIndex].Split(' ')[0])
            : _slot.Mode;

    private static string ModeTitle(int mode)
        => PanelModes.ForMode(mode)?.Title
           ?? ExtraModes.FirstOrDefault(m => m.Mode == mode).Title ?? "";

    private static IEnumerable<string> ReferencesFor(SlotKindSetting kind)
    {
        if (kind == SlotKindSetting.Text) return new[] { "IRIS PANEL", "HAF 700 EVO IRIS" };
        // у медиа и у часов ссылаться не на что: имя файла задаёт импорт, часам датчик не нужен
        if (kind is SlotKindSetting.Media or SlotKindSetting.Clock) return Enumerable.Empty<string>();
        return PanelModes.Table.Select(s => s.CanonicalId);
    }

    private void OnKindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        var kind = ChosenKind();
        RefBox.ItemsSource = ReferencesFor(kind);
        RefBox.IsReadOnly = kind == SlotKindSetting.Clock;
    }

    /// <summary>Тип слота из выпадашки: подписи переводятся, поэтому берём индекс, а не текст.</summary>
    private SlotKindSetting ChosenKind()
    {
        var i = KindBox.SelectedIndex;
        return i >= 0 && i < KindChoices.Length ? KindChoices[i].Kind : SlotKindSetting.Sensor;
    }

    private void OnModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        var mode = SelectedMode();
        var spec = PanelModes.ForMode(mode);
        if (spec is not null)
        {
            // пороги берём штатные для режима — человек правит их только осознанно
            LowBox.Text = spec.Min.ToString();
            HighBox.Text = spec.Max.ToString();
        }
    }

    private void OnBgChanged(object sender, SelectionChangedEventArgs e) => PaintChips();

    private void OnPickText(object sender, RoutedEventArgs e)
    {
        var dlg = new ColorPickerWindow(this, _textColor, "Цвет текста");
        if (dlg.ShowDialog() == true) { _textColor = dlg.Picked; PaintChips(); }
    }

    private void OnPickBg(object sender, RoutedEventArgs e)
    {
        var dlg = new ColorPickerWindow(this, _bgColor, "Цвет фона");
        if (dlg.ShowDialog() == true) { _bgColor = dlg.Picked; PaintChips(); }
    }

    private void PaintChips()
    {
        TextChip.Background = new SolidColorBrush(Color.FromRgb(
            (byte)(_textColor >> 16), (byte)(_textColor >> 8), (byte)_textColor));
        var bgOn = BgBox.SelectedIndex == 1;
        BgChip.Background = new SolidColorBrush(Color.FromRgb(
            (byte)(_bgColor >> 16), (byte)(_bgColor >> 8), (byte)_bgColor));
        BgChip.Opacity = bgOn ? 1.0 : 0.35;
    }

    /// <summary>
    /// Проверить ввод и собрать SlotSetting. null — что-то не так, причина уже в Error.Text.
    /// </summary>
    private SlotSetting? TryCompose()
    {
        var kind = ChosenKind();
        var reference = (RefBox.Text ?? "").Trim();
        if (reference.Length == 0 && kind != SlotKindSetting.Clock)
        {
            Error.Text = Loc.Tr("нужно указать, что показывать");
            return null;
        }
        if (!int.TryParse(DwellBox.Text, out var dwell) || dwell < 5)
        {
            Error.Text = Loc.Tr("пауза — целое число не меньше 5 секунд");
            return null;
        }
        var mode = kind == SlotKindSetting.Clock ? 16 : SelectedMode();
        // пороги нужны только режимам с кольцом из PanelModes: у часов, текста и медиа их нет,
        // а прежняя проверка «верхний больше нижнего» глушила сохранение таких слотов
        int low = 0, high = 0;
        if (PanelModes.ForMode(mode) is not null)
        {
            if (!int.TryParse(LowBox.Text, out low) || !int.TryParse(HighBox.Text, out high) || high <= low)
            {
                Error.Text = Loc.Tr("пороги: оба целые, верхний больше нижнего");
                return null;
            }
        }
        var speed = (byte)(SpeedBox.SelectedIndex switch { 2 => 0, 1 => 2, _ => 1 });
        var bgState = (byte)(BgBox.SelectedIndex switch { 1 => 0, 2 => 5, 3 => 2, _ => 3 });
        var bg = bgState == 0 ? _bgColor : 0u;

        return new SlotSetting(_slot.Id, kind, reference, dwell,
            _slot.Disposition switch
            {
                AssetDisposition.Off => DispositionSetting.Off,
                AssetDisposition.Persistent => DispositionSetting.Persistent,
                AssetDisposition.ShowOnce => DispositionSetting.ShowOnce,
                _ => DispositionSetting.InCarousel,
            },
            (byte)mode, low, high, speed, _textColor, bgState, bg);
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var s = TryCompose();
        if (s is null) return;
        _slot.ApplySetting(s);
        DialogResult = true;
    }

    /// <summary>Машинная проверка флагом `--uicheck`: проходим всю валидацию окна настройки,
    /// но ничего не применяем. Так видно, почему «Сохранить» молчит (например, часы без ref
    /// и с пустыми порогами раньше не сохранялись никогда).</summary>
    internal string ProbeSave()
    {
        var s = TryCompose();
        return s is null ? "ОШИБКА: " + Error.Text
            : $"ok kind={s.Kind} mode={s.Mode} ref='{s.Ref}' dwell={s.DwellSeconds} пороги={s.LowThreshold}/{s.HighThreshold}";
    }
}
