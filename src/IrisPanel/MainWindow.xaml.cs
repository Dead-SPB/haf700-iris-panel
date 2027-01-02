using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using IrisCli;
using IrisPanel.Core.Media;
using IrisPanel.Core.Tooling;
using IrisPanel.Sensors;
using IrisPanel.Sensors.Carousel;
using IrisPanel.Sensors.Config;
using IrisPanel.Sensors.Live;

namespace IrisPanel.App;

/// <summary>
/// M6: окно управления сеансом. Тяжёлая логика — в <see cref="PanelSession"/> (без WPF, покрыта
/// тестами); здесь только ввод/вывод: режим, шаг, редактор карусели, журнал, статус.
/// Интерфейс на русском (v1).
/// </summary>
public partial class MainWindow : Window
{
    private const int MaxLogLines = 300;

    private readonly ObservableCollection<string> _logLines = new();
    /// <summary>Строки журнала такими, их написал источник (на языке момента события): по ним окно
    /// перерисовывает журнал при смене языка.</summary>
    private readonly List<string> _logRaw = new();
    private readonly ObservableCollection<SlotVm> _slots = new();
    private readonly ObservableCollection<MetricVm> _cards = new();
    private readonly DispatcherTimer _ticker;
    private readonly DispatcherTimer _watch;
    private PanelSession? _session;
    /// <summary>Молчаливое сердцебиение к панели, пока сеанс остановлен (см. PanelHeartbeat):
    /// с 21.12 патчёный MagicBox гасит подсветку без клиента на 9900, поэтому остановленная
    /// карусель иначе означала бы тёмный экран.</summary>
    private PanelHeartbeat? _heartbeat;
    /// <summary>Переключатели «Источник» и «Кто ведёт карусель»: их выбор применяется сразу.
    /// `_choicesReady` — не реагировать на инициализацию окна и на то, что выбор ставим мы сами
    /// (SyncSourceCombo), иначе загрузка настроек перезапускала бы сеанс.</summary>
    private bool _choicesReady;
    private bool _applyingChoice;
    private int _appliedInterval = -1;
    private TrayIcon? _tray;
    private bool _exiting;
    private bool _watchBusy;
    /// <summary>Когда надзор в последний раз перезапускал adb-сервер (не чаще раза в 2 минуты).</summary>
    private DateTime _lastAdbRestart = DateTime.MinValue;
    private DateTime _lastTimeSync = DateTime.MinValue;
    private ScreenPreviewWindow? _previewWindow;
    private ApkWindow? _apkWindow;
    private DialArtWindow? _dialWindow;

    /// <summary>Флаги-самопроверки: при них программа обязана отработать до конца, а не уехать в трей
    /// и не зависнуть на модальном «уже запущено».</summary>
    private static readonly string[] SelfCheckFlags =
    {
        "--winsnap", "--uicheck", "--traycheck", "--ringlook", "--dialfit",
        "--dialwindow", "--showdialog", "--editslot", "--showscreen",
        "--themetest",
        "--langcheck",
        "--shots",
        "--endcheck",
    };

    /// <summary>Запуск сделан ради машинной проверки по флагу, а не ради работы в трее.</summary>
    public static bool IsSelfCheckRun() => Environment.GetCommandLineArgs()
        .Any(a => SelfCheckFlags.Any(f => string.Equals(a, f, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Тёмная полоса заголовка, как делает донор (DWM attribute 20) — иначе окно выглядит чужим.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        DarkTitleBar.Apply(this, dark: ThemeManager.IsDark);
        // Самопроверка по флагу не имеет права «спрятаться в трей»: окно закрыли, сеанс висит
        // в трее, а проверка (--ringlook, --winsnap, …) молча не выполнена — замер 17.12 23:01,
        // когда сборка кольца не запустилась из-за leftover-экземпляра.
        if (IsSelfCheckRun()) _exiting = true;
        // список медиа на панели нужен сразу: программу открывают в том числе чтобы посмотреть, что чистить
        ContentRendered += async (_, _) => await RefreshMediaAsync();

        // окно по флагу (--editslot, --showdialog…) должно открываться и без съёмки --winsnap,
        // иначе машинная проверка внешнегоности возможна только в режиме снимка окна
        if (Switch(Environment.GetCommandLineArgs(), "--winsnap") is null)
            ContentRendered += (_, _) => OpenFlagWindow();

        // --winsnap <файл>: отрисовать окно в PNG и выйти — это уровень SHOT для самого интерфейса,
        // без него внешность можно проверить только глазами человека
        var snap = Switch(Environment.GetCommandLineArgs(), "--winsnap");
        if (!string.IsNullOrWhiteSpace(snap))
        {
            // --snapwait N: подождать N секунд, чтобы окно успели накормить данными (иначе
            // снимок всегда пустой и карточки метрик не проверить)
            var waitMs = int.TryParse(Switch(Environment.GetCommandLineArgs(), "--snapwait"), out var w)
                ? Math.Max(0, w) * 1000 : 0;
            ContentRendered += async (_, _) =>
            {
                // новое окно проверяем тем же флагом: снимок берём из него, а не из главного
                OpenFlagWindow();
                if (waitMs > 0) await Task.Delay(waitMs);
                var ok = DarkTitleBar.SaveWindowPng(_snapWindow ?? this, snap);
                Log(Texts.Tr("снимок окна: ") + (ok ? snap : Texts.Tr("не получился")));
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _exiting = true;
                    Application.Current.Shutdown();
                }), System.Windows.Threading.DispatcherPriority.Background);
            };
        }

        // --traycheck <файл>: машинная проверка подписей меню трея — его не видно ни в --winsnap,
        // ни в UIA главного окна. Пишет в файл подписи для ru/en/de и выходит.
        var trayCheck = Switch(Environment.GetCommandLineArgs(), "--traycheck");
        if (!string.IsNullOrWhiteSpace(trayCheck))
        {
            ContentRendered += (_, _) =>
            {
                var lines = new List<string>();
                var keep = Loc.Lang;
                foreach (var lang in new[] { Loc.Ru, Loc.En, Loc.De })
                {
                    Loc.Lang = lang;
                    _tray?.Relabel();
                    lines.Add($"{lang}: {_tray?.DebugMenuLabels()}");
                    lines.Add($"   tooltip: {_tray?.DebugTooltip()}");
                }
                Loc.Lang = keep;
                _tray?.Relabel();
                try { File.WriteAllLines(trayCheck, lines); } catch { /* пусть хотя бы корректно выйдет */ }
                _exiting = true;
                Application.Current.Shutdown();
            };
        }

        // --shots <префикс>: снять ГЛАВНОЕ ОКНО во всех трёх языках одним прогоном и рядом положить
        // отчёт, какой язык какой снимок (по реальной подписи кнопки и строке состояния). Это нужно
        // для документации: снимать «через settings.json в другой папке» нельзя — программа читает
        // настройки из папки EXE, и 23.12 все три снимка в README вышли русскими, хотя в настройках
        // стояли en и de.
        var shots = Switch(Environment.GetCommandLineArgs(), "--shots");
        if (!string.IsNullOrWhiteSpace(shots))
        {
            ContentRendered += async (_, _) =>
            {
                var keepLang = Loc.Lang;
                var report = new List<string>();
                foreach (var lang in new[] { Loc.Ru, Loc.En, Loc.De })
                {
                    Loc.Lang = lang;
                    await Task.Delay(900);            // окно перестраивается на Loc.Changed
                    var file = $"{shots}-{lang}.png";
                    var ok = DarkTitleBar.SaveWindowPng(this, file);
                    report.Add($"{lang}: файл={file} ok={ok} кнопка=«{StartButton.Content}» " +
                               $"состояние=«{StatusText.Text}»");
                    Log(Texts.Tr("снимок окна: ") + file);
                }
                Loc.Lang = keepLang;
                try { File.WriteAllLines(shots + "-report.txt", report); }
                catch (Exception ex) { Log(Texts.Tr("не записал отчёт — ") + ex.Message); }
                _exiting = true;
                Application.Current.Shutdown();
            };
        }

        // --langcheck <файл>: машинная проверка переводов в ЖИВОМ интерфейсе — все окна во всех
        // трёх языках, и наружу только то, что при английском/немецком осталось по-русски. До этого
        // такие дыры находил только человек скриншотами (18.12 17:00 — пункт списка в окне APK,
        // 18.12 17:12 — «нет данных» под карточками датчиков).
        var langCheck = Switch(Environment.GetCommandLineArgs(), "--langcheck");
        if (!string.IsNullOrWhiteSpace(langCheck))
        {
            ContentRendered += async (_, _) =>
            {
                var keepLang = Loc.Lang;
                var keepTheme = ThemeMode;
                var report = await LangAudit.RunAsync(this, Log);
                Loc.Lang = keepLang;
                ThemeManager.Apply(keepTheme);
                try { File.WriteAllText(langCheck, report); } catch (Exception ex) { Log(Texts.Tr("langcheck: не записал отчёт — ") + ex.Message); }
                Log(report.Length == 0 ? Texts.Tr("langcheck: русским в чужих языках не пахнет")
                                       : Texts.T("langcheck: мест с русской подписью — {0}", report.Count(c => c == '\n')));
                _exiting = true;
                Application.Current.Shutdown();
            };
        }

        // --themetest <префикс>: снять окно, переключить тему на светлую, снять ещё раз, и по
        // средней яркости сказать, меняется ли что-нибудь. Другого способа проверить ЖИВУЮ смену
        // темы нет: снимок экрана через DWM (cua) подмешивает подложку рабочего стола, а настройки
        // темы до старта (App.OnStartup) ловят только половину случая. Именно так 18.12 16:47
        // человек показал, что после клика «светлая» окно осталось тёмным: в разметке семи окон
        // было 39 `{StaticResource …Brush}`, которые связываются один раз при загрузке.
        var themeTest = Switch(Environment.GetCommandLineArgs(), "--themetest");
        if (!string.IsNullOrWhiteSpace(themeTest))
        {
            ContentRendered += async (_, _) =>
            {
                await Task.Delay(700);
                var before = themeTest + "-before.png";
                var lumBefore = DarkTitleBar.Luminance(this);
                DarkTitleBar.SaveWindowPng(this, before);
                // переворачиваем ТЕКУЩУЮ тему: иначе при уже светлой настройке проверка молчала бы
                // с вердиктом «не меняется» (замер 18.12 17:23: 218,5 → 218,5)
                var flip = ThemeManager.IsDark ? ThemeManager.Light : ThemeManager.Dark;
                ThemeManager.Apply(flip);
                ThemeMode = flip;                       // иначе кнопки показывают прежний выбор
                UpdateThemeButtons();
                UpdateLangButtons();
                await Task.Delay(700);
                var after = themeTest + "-after.png";
                var lumAfter = DarkTitleBar.Luminance(this);
                DarkTitleBar.SaveWindowPng(this, after);
                Log(Texts.T("themetest: до {0:F1}, после {1:F1} — ", lumBefore, lumAfter) +
                    (Math.Abs(lumAfter - lumBefore) > 40 ? Texts.Tr("тема живая") : Texts.Tr("ТЕМА НЕ МЕНЯЕТСЯ")));
                _exiting = true;
                Application.Current.Shutdown();
            };
        }

        // --uicheck <файл>: машинная проверка путей, которые иначе проверяются только кликами по
        // диалогам: «Что показать на экране» (каждый вариант) и окно настройки слота. Симулированную
        // мышь WPF не принимает, а доступ окна по accessibility человек подтверждает не всегда.
        var uiCheck = Switch(Environment.GetCommandLineArgs(), "--uicheck");
        if (!string.IsNullOrWhiteSpace(uiCheck))
        {
            ContentRendered += (_, _) =>
            {
                var lines = new List<string>();
                try
                {
                    lines.Add($"слотов загружено: {_slots.Count}");
                    foreach (var s in _slots)
                        lines.Add($"  слот {s.Id}: kind={s.KindTag} ref='{s.Ref}' mode={s.Mode} " +
                                  $"dwell={s.DwellSeconds} подписи=«{s.KindLabel}» / «{s.DispositionLabel}»");

                    var dlg = new ShowOnScreenDialog(_session?.LastSnapshot, Array.Empty<PanelMediaFile>(),
                                                     _slots.Count + 1) { Owner = this };
                    lines.Add($"диалог «Что показать на экране»: вариантов {dlg.ItemsProbe.Count}");
                    foreach (var item in dlg.ItemsProbe)
                        lines.Add($"  [{item.Kind} «{item.Title}» ref='{item.Ref}'] → {dlg.ProbePick(item, false)}");

                    var clock = new SlotVm(97, SlotKindSetting.Clock, "", 10, 16, AssetDisposition.InCarousel);
                    lines.Add($"окно настройки «часы» → {new SlotEditDialog(clock).ProbeSave()}");
                    var text = SlotVm.From(new SlotSetting(98, SlotKindSetting.Text, "CM IRIS", 8, Mode: 18));
                    lines.Add($"окно настройки «текст» → {new SlotEditDialog(text).ProbeSave()}");
                    var sensor = SlotVm.From(new SlotSetting(99, SlotKindSetting.Sensor, SensorIds.RamLoad, 10, Mode: 7));
                    lines.Add($"окно настройки «датчик RAM» → {new SlotEditDialog(sensor).ProbeSave()}");

                    // путь «Добавить в карусель» → settings.json: раньше после диалога в файле
                    // оставалось 0 слотов, и порядок показа терялся
                    int before = _slots.Count;
                    _slots.Add(SlotVm.From(new SlotSetting(before + 1, SlotKindSetting.Clock, "", 10, Mode: 16)));
                    ComposeSettings(save: true);
                    SlotsGrid.UpdateLayout();
                    var reloaded = AppSettings.Load(SettingsPath());
                    lines.Add($"сохранение после добавления: в окне {before + 1}, в settings.json " +
                              $"{reloaded.Slots?.Count ?? -1}");
                    _slots.RemoveAt(_slots.Count - 1);
                    ComposeSettings(save: true);
                    lines.Add($"откат проверки: в settings.json " +
                              $"{AppSettings.Load(SettingsPath()).Slots?.Count ?? -1} слотов");
                }
                catch (Exception ex)
                {
                    lines.Add("СБОЙ ПРОВЕРКИ: " + ex.Message);
                }
                try { File.WriteAllLines(uiCheck, lines); } catch { /* пусть хотя бы корректно выйдет */ }
                Log(Texts.Tr("проверка интерфейса: ") + uiCheck);
                _exiting = true;
                Application.Current.Shutdown();
            };
        }

        // --ringlook "style,A,B,bgColor,alpha" [--noinstall]: машинная проверка генератора
        // картинок кольца/фона/циферблата — тот же код, что у кнопки в диалоге, только без кликов.
        // Без --noinstall ещё и ставит APK на панель (перезагрузка 2–3 минуты).
        var ringLook = Switch(Environment.GetCommandLineArgs(), "--ringlook");
        if (!string.IsNullOrWhiteSpace(ringLook))
        {
            ContentRendered += async (_, _) =>
            {
                var parts = ringLook.Split(',');
                static uint Hex(string s) => uint.TryParse(s.Trim().Replace("#", ""),
                    System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0u;
                var look = new RingLook(
                    parts.Length > 0 ? parts[0].Trim() : "stock",
                    parts.Length > 1 ? Hex(parts[1]) : 0xFF00E5FF,
                    parts.Length > 2 ? Hex(parts[2]) : 0xFFFF2D95,
                    parts.Length > 3 ? Hex(parts[3]) : 0xFF0A3A28,
                    parts.Length > 4 && byte.TryParse(parts[4].Trim(), out var a) ? a : (byte)255);
                bool install = !Environment.GetCommandLineArgs()
                    .Any(x => string.Equals(x, "--noinstall", StringComparison.OrdinalIgnoreCase));
                Log(Texts.T("генератор колец: {0}, #{1:x6}/#{2:x6}, ", look.Style, look.ColorA & 0xFFFFFF, look.ColorB & 0xFFFFFF) +
                    Texts.T("фон #{0:x6} альфа {1}, установка: {2}", look.BackgroundColor & 0xFFFFFF, look.BackgroundAlpha, install));
                var (ok, note) = await RingStyleApplier.ApplyAsync(look, Log, install: install);
                Log(ok ? "ringlook: " + note : Texts.Tr("ringlook не вышло: ") + note);
                _exiting = true;
                Application.Current.Shutdown();
            };
        }
    }

    /// <summary>Иконка окна — тот же рисунок, что значок в трее (кольцо + точка).</summary>
    private static System.Windows.Media.ImageSource MakeWindowIcon()
    {
        var vis = new System.Windows.Controls.Grid { Width = 32, Height = 32 };
        vis.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = 24, Height = 24,
            Stroke = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x00, 0xBE, 0xF0)),
            StrokeThickness = 4,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
        });
        vis.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = 8, Height = 8,
            Fill = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF0, 0xF0, 0xF5)),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
        });
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(32, 32, 96, 96,
            System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(vis);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>Переключатель RU/EN/DE: язык живёт в settings.json, переводится всё открытое.</summary>
    private void OnLanguage(object sender, RoutedEventArgs e)
    {
        Loc.Lang = sender == LangEn ? Loc.En : sender == LangDe ? Loc.De : Loc.Ru;
        ComposeSettings(save: true);      // язык хранится в settings.json
        Log(Texts.Tr("язык интерфейса: ") + Loc.Lang);
    }

    /// <summary>
    /// Перестройка подписей после смены языка. Именно на событии `Loc.Changed`, а не в обработчике
    /// кнопки: связанные с данными подписи (`Loc.Apply` их не трогает) обязаны обновляться при любом
    /// способе смены языка — и в ручной проверке `--langcheck`, которая ставит язык напрямую
    /// (18.12 17:12: в английском окне под карточками датчиков осталось «нет данных»).
    /// </summary>
    private void OnLangChanged()
    {
        Dispatcher.Invoke(() =>
        {
        UpdateLangButtons();
        Loc.ApplyAll();
        ApplyTitle();                   // заголовок окна пересобираем после переводчика
        // связанные подписи Loc не трогает (иначе отваливается привязка) — их надо пересоздать
        foreach (var s in _slots) s.RefreshLabels();
        foreach (var m in _media) m.RefreshLabels();
        _tray?.Relabel();               // меню трея живёт вне дерева окна — переводим его отдельно
        UpdateSlotsHint();
        AutostartHint.Text = ShellAutostart.IsEnabled()
            ? Loc.Tr("будет запускаться при входе в Windows")
            : Loc.Tr("сейчас не запускается с Windows");
        RefreshStatusText();
        RelocalizeLog();       // журнал целиком на новый язык, а не только новые строки
        });
    }

    /// <summary>
    /// Заголовок окна: база из `Strings.ru.xaml` + номер версии из самой сборки (просьба человека
    /// 23.12: «хочу, чтобы вместо просто "IRIS Panel" было IRIS Panel и номер версии» — иначе
    /// релизные папки различаются только именем на диске). Делаем это кодом ПОСЛЕ `Loc.ApplyAll`:
    /// переводчик окна пишет в `Title` перевод исходной строки, и номер он бы стёр. Нового ключа в
    /// таблице переводов не появляется — база берётся из ресурса `App_Title`.
    /// </summary>
    private void ApplyTitle()
    {
        var baseTitle = Application.Current.Resources["App_Title"] as string;
        if (string.IsNullOrWhiteSpace(baseTitle)) baseTitle = "IRIS Panel";
        // Номер ставим СРАЗУ после «IRIS Panel», а не в хвост: база — «IRIS Panel — Cooler Master
        // HAF 700 EVO», и в узкой шапке (окно свёрнуто/монитор небольшой) хвост просто обрезается,
        // а человеку номер нужен, чтобы отличать, какой сборкой он пользуется.
        Title = baseTitle.StartsWith("IRIS Panel", StringComparison.Ordinal)
            ? "IRIS Panel " + IrisPanel.Core.VersionInfo.Badge + baseTitle["IRIS Panel".Length..]
            : baseTitle + "  ·  " + IrisPanel.Core.VersionInfo.Badge;
    }

    /// <summary>Подпись состояния без сеанса — раньше бралась из `Strings.ru.xaml` и потому была
    /// русской в любом языке (нашёл аудит `--langcheck`, 18.12 17:16).</summary>
    private void RefreshStatusText()
        => StatusText.Text = Loc.Tr("Сеанс не запущен. Нажмите «Запуск», чтобы панель начала забирать телеметрию.");

    private void UpdateLangButtons()
    {
        var accent = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["AccentBrush"];
        var normal = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["FieldBrush"];
        foreach (var (btn, code) in new[] { (LangRu, Loc.Ru), (LangEn, Loc.En), (LangDe, Loc.De) })
        {
            var on = Loc.Lang == code;
            btn.Background = on ? accent : normal;
            // текст активной кнопки — тот же, что у акцентных кнопок (`OnAccentBrush`): с чёрным
            // «RU/EN/DE» выглядели иначе, чем «тёмная/светлая/авто» (замечание человека 18.12 18:15)
            btn.Foreground = on ? (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["OnAccentBrush"]
                                : (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["FgBrush"];
        }
    }

    public MainWindow()
    {
        InitializeComponent();
        // `--maximize`: развернуть окно — косметические дефекты (налезание рамок, обрезанный текст)
        // видны не только наdefault-размере, а UIA/Win32 не даёт мне развернуть окно извне
        if (Environment.GetCommandLineArgs().Contains("--maximize")) WindowState = WindowState.Maximized;
        Loc.Lang = ReadSettingsFile().Language ?? Loc.Ru;
        UpdateLangButtons();
        // подписку ставим ПОСЛЕ чтения языка из настроек: иначе `Loc.Changed` выстрелил бы на пустых
        // списках и перезаписал бы settings.json (ловушка «0 слотов» 17.12 18:22)
        Loc.Changed += OnLangChanged;
        LogList.ItemsSource = _logLines;
        Icon = MakeWindowIcon();
        ApplyTitle();

        // выпадающие списки в колонках таблицы
        foreach (var col in SlotsGrid.Columns.OfType<DataGridComboBoxColumn>())
        {
            if (col.Header?.ToString() == "тип")
                col.ItemsSource = new[] { SlotKindSetting.Sensor, SlotKindSetting.Media,
                                          SlotKindSetting.Text, SlotKindSetting.Clock };
            else
                col.ItemsSource = new[] { AssetDisposition.Off, AssetDisposition.Persistent,
                                          AssetDisposition.InCarousel, AssetDisposition.ShowOnce };
        }
        SlotsGrid.ItemsSource = _slots;
        // сетка строки ещё не отрисовала, а «Добавить в карусель»/перетаскивание карточки могут
        // случиться раньше: ComposeSettings делает CommitEdit, и без отрисованных строк он работает
        // по пустому дереву (замер 17.12 18:22 — settings.json с 0 слотов после диалога)
        _slots.CollectionChanged += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            SlotsGrid.UpdateLayout();
            UpdateSlotsHint();
        }), DispatcherPriority.Background);
        MetricHost.ItemsSource = _cards;
        foreach (var card in MetricCards.Default) _cards.Add(new MetricVm(card));

        var settings = ReadSettingsFile();
        // флаги командной строки применяем ДО того, как окно зафиксирует источник: иначе `--source lhm`
        // перекрывался настройкой из файла (проверено 2026-12-15 на собранном EXE)
        var cmd = Environment.GetCommandLineArgs();
        var srcArg = Switch(cmd, "--source");
        if (!string.IsNullOrWhiteSpace(srcArg)) settings = settings with { Source = srcArg! };
        IntervalBox.Text = settings.IntervalMs.ToString();
        _appliedInterval = settings.IntervalMs;
        AutoRunBox.IsChecked = settings.AutoStartSession;
        TrayBox.IsChecked = settings.MinimizeToTray;
        StartTrayBox.IsChecked = settings.StartMinimizedToTray;
        MaskBox.IsChecked = settings.MaskEnabled;
        WatchBox.IsChecked = settings.WatchPanel;
        // тема: кнопки в шапке должны показывать то, что реально сохранено (просьба 18.12 16:19)
        ThemeMode = string.IsNullOrWhiteSpace(settings.Theme) ? ThemeManager.Dark : settings.Theme;
        UpdateThemeButtons();
        WinStartBox.IsChecked = ShellAutostart.IsEnabled();
        AutostartHint.Text = WinStartBox.IsChecked == true
            ? Loc.Tr("будет запускаться при входе в Windows")
            : Loc.Tr("сейчас не запускается с Windows");
        SyncSourceCombo(settings.Source);
        _choicesReady = true;
        foreach (var s in settings.EffectiveSlots)
        {
            var normalized = NormalizeClock(s);
            if (!ReferenceEquals(normalized, s))
                Log(Texts.T("слот {0}: часы переведены из «датчик» (ref был «{1}») в честный тип «часы»", s.Id, s.Ref));
            _slots.Add(SlotVm.From(normalized));
        }
        var errs = settings.Validate();
        Log(Texts.Tr("настройки: ") + (errs.Count == 0 ? Texts.Tr("в порядке") : string.Join("; ", errs)));
        Log(Texts.T("слотов: {0}, шаг {1} мс, источник {2}", _slots.Count, settings.IntervalMs, settings.Source) +
            (srcArg is null ? "" : Texts.Tr(" (по флагу --source)")));
        UpdateSlotsHint();

        _ticker = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _ticker.Tick += async (_, _) => await RefreshStatusAsync();
        _ticker.Start();

        // надзор за панелью раз в минуту; только пока сеанс идёт (остановленный человеком не трогаем)
        _watch = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _watch.Tick += async (_, _) => await WatchPanelAsync();
        _watch.Start();

        _tray = new TrayIcon(
            showWindow: () => { Show(); WindowState = WindowState.Normal; Activate(); },
            startSession: () => Dispatcher.BeginInvoke(new Action(() => OnStart(this, new RoutedEventArgs())),
                DispatcherPriority.ApplicationIdle),
            stopSession: () => Dispatcher.BeginInvoke(new Action(() => OnStop(this, new RoutedEventArgs())),
                DispatcherPriority.ApplicationIdle),
            exit: () => { _exiting = true; Close(); });

        // «Запускать свёрнутым в трей» (просьба человека 18.12 22:50): при обычном запуске окно не
        // показываем вообще — остаётся только иконка в трее (двойной клик по ней поднимает окно).
        // Сеанс при этом стартует как обычно, если стоит «Автозапуск сеанса при старте».
        // Любой машинный флаг (--winsnap, --langcheck, --traycheck, --editslot …) отменяет скрытие:
        // иначе аудит и снимки работают по невидимому окну.
        if (StartTrayBox.IsChecked == true && cmd.Length <= 1)
        {
            ShowActivated = false;
            WindowState = WindowState.Minimized;
            Opacity = 0;                       // окно не мигнёт на экране до ContentRendered
            ContentRendered += (_, _) =>
            {
                Hide();
                Opacity = 1;
                _tray?.Balloon(Texts.Tr("IRIS Panel свёрнут в трей"),
                    Texts.Tr("окно скрыто; двойной клик по иконке — показать, правый клик — меню"));
            };
            Log(Texts.Tr("старт свёрнутым в трей: окно скрыто, ищи иконку в трее"));
        }

        // --start запускает сеанс сразу (удобно для автозапуска и для проверки без кликов)
        var noStart = cmd.Any(a => string.Equals(a, "--no-start", StringComparison.OrdinalIgnoreCase));
        if (!noStart && (settings.AutoStartSession ||
                         cmd.Any(a => string.Equals(a, "--start", StringComparison.OrdinalIgnoreCase))))
            Dispatcher.BeginInvoke(new Action(() => OnStart(this, new RoutedEventArgs())),
                DispatcherPriority.ApplicationIdle);
        else if (!noStart && !settings.AutoStartSession && cmd.Length <= 1)
            // Обычный запуск (двойной клик/автозапуск), но карусель не стартует сама: с правки
            // 21.12 панель без клиента на 9900 тёмная, поэтому держим её живой сердцебиением.
            // Прогон checks (--winsnap и прочее) сюда не попадает: у них есть переключатели,
            // и они не должны отбирать канал у живого сеанса. Важно: GetCommandLineArgs()[0] —
            // это путь к EXE, «чистый» запуск даёт Length = 1, а не 0 (замер 21.12 16:53: с
            // == 0 сердцебиение не поднялось ни разу, панель была тёмная).
            Dispatcher.BeginInvoke(new Action(EnsureHeartbeat), DispatcherPriority.ApplicationIdle);

        // --import <файл>: импортировать и поставить в карусель без кликов по диалогу
        var pending = PendingImport();
        if (!string.IsNullOrWhiteSpace(pending) && File.Exists(pending))
            Dispatcher.BeginInvoke(new Action(() => _ = ImportMediaAsync(pending)),
                DispatcherPriority.ApplicationIdle);

        // Выключение, перезагрузка или выход из учётки. Пока Windows рвёт сеанс, приложение всё ещё
        // дёргает adb.exe (сеанс, надзор, сердцебиение), а процесс, рождённый уже на разрушении
        // сеанса, не может инициализировать свои DLL — и человек получает окно
        // «adb.exe — Application Error … (0xc0000142)» (замечание 23.12: «при выключении компа
        // всегда вылезает ошибка adb 0xc0000142»). Поэтому на этом событии мы останавливаем себя
        // сами и поднимаем гейт Adb.ShutdownStarted. SystemEvents ловит и тот случай, когда окно
        // скрыто в трее и WPF-событие до нас не доходит.
        Microsoft.Win32.SystemEvents.SessionEnding += (_, ev) =>
        {
            try { Dispatcher.Invoke(() => OnSystemEnding(ev.Reason.ToString())); }
            catch { /* диспетчер уже сворачивается */ }
        };
        Application.Current.SessionEnding += (_, ev) => OnSystemEnding(ev.ReasonSessionEnding.ToString());
        // Страховка: если процесс сворачивают без наших событий (жёсткий TerminateProcess не даёт
        // ничего, но обычный выход домена даёт) — с этой минуты adb.exe больше не запускаем.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => IrisPanel.Core.Tooling.Adb.ShutdownStarted = true;

        // --endcheck: машинная проверка того, что делается на выключении, без перезагрузки ПК.
        // Сначала adb ещё работает, потом поднимаем гейт и зовём ровно тот же обработчик, который
        // дёргают SessionEnding и SM_SHUTTINGDOWN: он обязан показать код -3 (процесс не создавался),
        // остановить сеанс и надзор и выйти. Ждём 4 с, чтобы сеанс успел подняться.
        if (cmd.Any(a => string.Equals(a, "--endcheck", StringComparison.OrdinalIgnoreCase)))
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                // ждать обязательно без блокировки UI-потока: GetAwaiter().GetResult() на потоке
                // диспетчера врубает взаимоблокировку (продолжение `adb` просится на тот же поток) —
                // прогон 23.12 13:36 висел именно так.
                await Task.Delay(4000);
                await EndCheckAsync();
            }), DispatcherPriority.ApplicationIdle);
    }

    private async Task EndCheckAsync()
    {
        var path = IrisPanel.Core.Tooling.Adb.Locate();
        if (path is not null)
        {
            var before = await new IrisPanel.Core.Tooling.Adb(path).RunAsync(new[] { "devices" }, 5000);
            IrisPanel.Core.Tooling.Adb.ShutdownStarted = true;
            var after = await new IrisPanel.Core.Tooling.Adb(path).RunAsync(new[] { "devices" }, 5000);
            Log(Texts.T("проверка гейта выключения: до — код {0}, после — код {1} (-3 = процесс не создавался)",
                before.Code, after.Code));
        }
        // force=true: в режиме самопроверки `_exiting` стоит с самого начала (строка 81 — чтобы окно не
        // уезжало в трей), и без force проверка вообще не входила в обработчик: 23.12 и 01.01 в журнале
        // была строка про гейт, а «система завершает работу (check)» не появлялась, процесс оставался
        // живым с поднятым гейтом.
        OnSystemEnding("check", force: true);
    }

    /// <summary>Сеанс сворачивается: стоп надзору, таймерам, сеансу и сердцебиению, выход без
    /// новых запусков adb.exe (гейт `Adb.ShutdownStarted`) и без прятанья в трей (`_exiting`).</summary>
    private void OnSystemEnding(string reason, bool force = false)
    {
        // force нужен машинной проверке `--endcheck`: в режиме самопроверки `_exiting` стоит с самого
        // начала (строка 81 — чтобы окно не уезжало в трей), и без force проверка не входила в
        // обработчик: 23.12 и 01.01 в журнале была строка про гейт, а «система завершает работу (check)»
        // не появлялась, процесс оставался живым с поднятым гейтом.
        if (_exiting && !force) return;
        _exiting = true;
        IrisPanel.Core.Tooling.Adb.ShutdownStarted = true;
        _watch.Stop();
        _ticker.Stop();
        Log(Texts.T("система завершает работу ({0}): останавливаем сеанс и надзор", reason));
        var session = _session;
        _session = null;
        var hb = _heartbeat;
        _heartbeat = null;
        // Гасим сеанс и сердцебиение вне потока диспетчера: блокировать его нельзя (взаимоблокировка
        // на продолжениях async-методов), а с поднятым гейтом они и так не запускают adb. Сокеты
        // доживут до выхода процесса в любом случае.
        _ = Task.Run(async () =>
        {
            try { if (session is not null) await session.StopAsync(); } catch { /* канал уже рвётся */ }
            try { if (hb is not null) await hb.StopAsync(); } catch { /* канал уже рвётся */ }
        });
        _tray?.Dispose();
        _tray = null;
        Application.Current.Shutdown();
    }

    /// <summary>Признак «система сворачивает сеанс» (выключение/перезагрузка/выход из учётки).
    /// `SM_SHUTTINGDOWN` не ноль, начиная с момента, когда Windows готовится к завершению — это
    /// надёжнее событий: их может не быть, если окно спрятано в трей. Плюс страховка на случай,
    /// когда нас убирают без сообщений — `Environment.HasShutdownStarted`.</summary>
    private static bool SystemIsShuttingDown
    {
        get
        {
            try { return GetSystemMetrics(SM_SHUTTINGDOWN) != 0 || Environment.HasShutdownStarted; }
            catch { return Environment.HasShutdownStarted; }
        }
    }

    private const int SM_SHUTTINGDOWN = 0x002A;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    private static string? Switch(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }

    // ---------- настройки ----------

    /// <summary>
    /// Папка программы. Для single-file публикации AppContext.BaseDirectory — это временная папка
    /// распаковки, поэтому ориентируемся на путь самого EXE: рядом с ним и лежат settings.json,
    /// calibration.json и logs/.
    /// </summary>
    private static string AppDir() => AppPaths.Dir;

    /// <summary>
    /// Окно работы с APK панели: снять бэкап, залить бэкап обратно, залить нашу модификацию,
    /// поставить готовый вариант колец (просьба человека от 16.12).
    /// </summary>
    private void OnOpenApkWindow(object sender, RoutedEventArgs e)
    {
        if (_apkWindow is not null)
        {
            _apkWindow.Activate();
            return;
        }
        _apkWindow = new ApkWindow(Log) { Owner = this };
        _apkWindow.Closed += (_, _) => _apkWindow = null;
        _apkWindow.Show();
    }

    /// <summary>
    /// Окно «Кольца и циферблат»: замена картинок кольца/фона/циферблата внутри APK панели
    /// (просьба человека от 16.12). Одно окно: повторный клик поднимает уже открытое.
    /// </summary>
    private void OnOpenDialArtWindow(object sender, RoutedEventArgs e)
    {
        if (_dialWindow is not null)
        {
            _dialWindow.Activate();
            return;
        }
        _dialWindow = new DialArtWindow(Log) { Owner = this };
        _dialWindow.Closed += (_, _) => _dialWindow = null;
        _dialWindow.Show();
    }

    private static string SettingsPath()
    {
        // рядом с EXE — единственное место записи: программа живёт в трее, и рабочая папка у неё
        // может быть любой (ярлык, автозапуск, «Открыть с помощью»)
        return Path.Combine(AppDir(), AppSettings.DefaultFileName);
    }

    private static AppSettings ReadSettingsFile()
    {
        try
        {
            var p = SettingsPath();
            if (File.Exists(p)) return AppSettings.Load(p);
            // старое место (рядом с проектом, если запускали из IDE) — читаем, но писать будем уже рядом с EXE
            var legacy = AppSettings.DefaultFileName;
            return File.Exists(legacy) ? AppSettings.Load(legacy) : new AppSettings();
        }
        catch
        {
            // битый settings.json не должен мешать запуску: берём дефолт, скажем об этом в журнале
            return new AppSettings();
        }
    }

    /// <summary>Собрать AppSettings из того, что сейчас в окне (и сохранить, если просят).</summary>
    private AppSettings ComposeSettings(bool save)
    {
        SlotsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        var settings = new AppSettings(
            Source: ChosenSource(),
            IntervalMs: int.TryParse(IntervalBox.Text, out var ms) ? Math.Max(200, ms) : 1000,
            MaskEnabled: MaskBox.IsChecked == true,
            Slots: _slots.Select(s => s.ToSetting()).ToList(),
            AutoStartSession: AutoRunBox.IsChecked == true,
                MinimizeToTray: TrayBox.IsChecked == true,
            StartMinimizedToTray: StartTrayBox.IsChecked == true,
            WatchPanel: WatchBox.IsChecked == true, Language: Loc.Lang, Theme: ThemeMode);
        var bad = settings.Validate();
        var rules = CarouselRules.Validate(settings.ToCarouselSlots());
        foreach (var e in bad.Concat(rules)) Log(Texts.Tr("проверка: ") + e);
        if (save && bad.Count == 0)
        {
            try
            {
                settings.Save(SettingsPath());
                Log(Texts.T("сохранено: {0} · слотов {1}", SettingsPath(), settings.Slots?.Count ?? 0));
            }
            catch (Exception ex)
            {
                Log(Texts.Tr("не удалось сохранить: ") + ex.Message);
            }
        }
        return settings;
    }

    private void SyncSourceCombo(string source)
    {
        foreach (var item in SourceBox.Items.OfType<ComboBoxItem>())
            if (string.Equals(item.Content?.ToString(), source, StringComparison.OrdinalIgnoreCase))
            {
                _applyingChoice = true;
                SourceBox.SelectedItem = item;
                _applyingChoice = false;
                return;
            }
    }

    /// <summary>Смена источника/режима карусели. Раньше эти переключатели не имели обработчиков:
    /// выбрать можно было, но заработало бы только после остановки и нового запуска — человек:
    /// «источник не переключается» (18.12 20:00).</summary>
    private void OnSourceChanged(object sender, SelectionChangedEventArgs e) => ApplyChoice();

    private void OnModeChanged(object sender, SelectionChangedEventArgs e) => ApplyChoice();

    /// <summary>Шаг карусели применяется сразу — как и источник (та же причина: значение читалось
    /// только при следующем запуске). Лишних перезапусков не делаем: если шаг не менялся, молчим.</summary>
    private void OnIntervalApplied(object sender, RoutedEventArgs e)
    {
        if (!_choicesReady || _applyingChoice) return;
        var ms = int.TryParse(IntervalBox.Text, out var v) ? Math.Max(200, v) : 1000;
        if (ms == _appliedInterval) return;
        ApplyChoice();
    }

    private void OnIntervalKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) OnIntervalApplied(sender, new RoutedEventArgs());
    }

    private async void ApplyChoice()
    {
        if (!_choicesReady || _applyingChoice) return;
        var settings = ComposeSettings(save: true);
        _appliedInterval = settings.IntervalMs;
        var carousel = ChosenMode() == SessionMode.Timed
            ? Loc.Tr("таймер на компьютере") : Loc.Tr("панель сама запрашивает");
        if (_session is null)
        {
            Log(Texts.T("выбрано: источник {0}, карусель — {1}; сеанс не запущен, применится при запуске",
                        settings.Source, carousel));
            return;
        }
        Log(Texts.T("перезапускаю сеанс: источник {0}, карусель — {1}", settings.Source, carousel));
        try { await _session.StopAsync(); }
        catch (Exception ex) { Log(Texts.Tr("остановка не прошла: ") + ex.Message); }
        _session = null;
        await StartWiredAsync(settings);
        await RefreshStatusAsync();
    }

    private string ChosenSource() => (SourceBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "composite";

    /// <summary>
    /// Старые настройки хранили бортовые часы как «датчик» с выдуманным ref = panel.clock, потому
    /// что планировщик требовал SensorId (замечание человека 17.12). Тип «часы» — честный: у него
    /// нет датчика вовсе. Правку делаем один раз при загрузке, при следующем сохранении в файл
    /// ляжет уже новый вид.
    /// </summary>
    private static SlotSetting NormalizeClock(SlotSetting s)
        => s.Kind == SlotKindSetting.Sensor && (s.Ref == "panel.clock" || s.Mode == 16)
            ? s with { Kind = SlotKindSetting.Clock, Ref = "", Mode = 16 }
            : s;

    private SessionMode ChosenMode() =>
        (ModeBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "Timed" ? SessionMode.Timed : SessionMode.Pulled;

    // ---------- редактор карусели ----------

    private void OnAddSlot(object sender, RoutedEventArgs e)
    {
        if (_slots.Count >= CarouselRules.MaxSlots)
        {
            Log(Texts.T("больше {0} слотов панель не показывает", CarouselRules.MaxSlots));
            return;
        }
        var nextMode = (byte)(5);
        _slots.Add(new SlotVm(_slots.Count + 1, SlotKindSetting.Sensor, SensorIds.CpuLoad, 10, nextMode,
            AssetDisposition.InCarousel));
        UpdateSlotsHint();
    }

    private void OnRemoveSlot(object sender, RoutedEventArgs e)
    {
        if (SlotsGrid.SelectedItem is SlotVm vm)
        {
            _slots.Remove(vm);
            for (int i = 0; i < _slots.Count; i++) _slots[i].Id = i + 1;
            UpdateSlotsHint();
            ComposeSettings(save: true);
            Log(Texts.T("убрали слот «{0}» из карусели, осталось {1}", vm.Ref, _slots.Count) +
                (_slots.Count == 0 ? Texts.Tr(" — карусель пуста, панель останется на последнем экране") : ""));
            return;
        }
        if (_slots.Count == 0) { Log(Texts.Tr("карусель и так пуста — удалять нечего")); return; }
        var last = _slots[^1];
        _slots.RemoveAt(_slots.Count - 1);
        for (int i = 0; i < _slots.Count; i++) _slots[i].Id = i + 1;
        UpdateSlotsHint();
        ComposeSettings(save: true);
        Log(Texts.T("строка не была выбрана — убрали последний слот «{0}», осталось {1}", last.Ref, _slots.Count) +
            (_slots.Count == 0 ? Texts.Tr(" — карусель пуста, панель останется на последнем экране") : ""));
    }

    private void OnSaveSettings(object sender, RoutedEventArgs e)
    {
        var settings = ComposeSettings(save: true);
        Log(Texts.T("настройки сохранены: {0} · слотов {1}", SettingsPath(), settings.EffectiveSlots.Count));
    }

    // ---------- «что показать на экране» ----------

    /// <summary>
    /// Диалог вместо пустой строки в таблице: список того, что реально можно показать (датчики с
    /// текущими значениями, ролики на панели, надпись) + цвет текста/фон + режим «только этот экран».
    /// </summary>
    private async void OnShowOnScreen(object sender, RoutedEventArgs e)
    {
        var media = await ReadPanelMediaAsync();
        var dlg = new ShowOnScreenDialog(_session?.LastSnapshot, media, _slots.Count + 1, ApplyRingLookAsync)
        { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result is null) return;

        var slot = dlg.Result;
        if (dlg.Single)
        {
            _slots.Clear();
            _slots.Add(SlotVm.From(slot));
            Log(Texts.T("показываем один экран: {0} (режим {1}), карусель выключена", slot.Ref, slot.Mode));
        }
        else
        {
            if (_slots.Count >= CarouselRules.MaxSlots)
            {
                Log(Texts.T("в карусели уже {0} слотов — больше панель не показывает, ", CarouselRules.MaxSlots) +
                    Texts.Tr("убери лишние и повтори"));
                return;
            }
            _slots.Add(SlotVm.From(slot));
            Log(Texts.T("добавили в карусель: {0} (режим {1}, {2} с)", slot.Ref, slot.Mode, slot.DwellSeconds));
        }
        UpdateSlotsHint();
        ComposeSettings(save: true);
        await RestartSessionWithApplyAsync();
    }

    /// <summary>Кольцо и фон — картинки внутри приложения панели: применяем пересборкой прошивки.</summary>
    private async Task ApplyRingLookAsync(RingLook look)
    {
        Log(Texts.T("палитра кольца: {0}, цвета #{1:x6}/#{2:x6}, ", look.Style, look.ColorA & 0xFFFFFF, look.ColorB & 0xFFFFFF) +
            Texts.T("диск маски: альфа {0} (0 = чёрный, как в прошивке)", look.BackgroundAlpha));
        var (ok, note) = await RingStyleApplier.ApplyAsync(look, Log);
        Log(ok ? Texts.Tr("кольцо и фон: ") + note : Texts.Tr("кольцо и фон не применены: ") + note);
    }

    // ---------- порядок показа руками: перетащить строку ----------

    private System.Windows.Point _dragStart;
    private SlotVm? _dragItem;

    /// <summary>Строка таблицы под курсором (человек просил: «зажать один из № и задать порядок вручную»).</summary>
    private SlotVm? RowUnder(object? source)
    {
        var dep = source as DependencyObject;
        while (dep is not null && dep is not DataGridRow)
            dep = System.Windows.Media.VisualTreeHelper.GetParent(dep);
        return (dep as DataGridRow)?.Item as SlotVm;
    }

    // ---------- перетаскивание карточки показателя в карусель (просьба человека 17.12) ----------

    private System.Windows.Point _metricStart;
    private MetricVm? _metricDrag;

    private void OnMetricCardDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _metricStart = e.GetPosition(null);
        _metricDrag = (sender as FrameworkElement)?.DataContext as MetricVm;
    }

    private void OnMetricCardMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_metricDrag is null || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) return;
        var p = e.GetPosition(null);
        if (Math.Abs(p.X - _metricStart.X) < 10 && Math.Abs(p.Y - _metricStart.Y) < 10) return;
        var item = _metricDrag;
        _metricDrag = null;
        System.Windows.DragDrop.DoDragDrop(SlotsGrid, new System.Windows.DataObject(typeof(MetricVm), item),
                                           System.Windows.DragDropEffects.Copy);
    }

    /// <summary>Карточка упала на таблицу: слот создаётся с дефолтными параметрами режима.</summary>
    private void AddMetricSlot(MetricVm m)
    {
        var id = m.Card.SensorId;
        if (_slots.Any(s => s.Kind == SlotKindSetting.Sensor && s.Ref == id))
        {
            Log("«" + m.Title + Texts.Tr("» уже в карусели — дубль не добавляю"));
            return;
        }
        if (_slots.Count >= CarouselRules.MaxSlots)
        {
            Log(Texts.Tr("в карусели уже ") + _slots.Count + Texts.Tr(" слотов — больше панель не переваривает"));
            return;
        }
        var spec = PanelModes.Table.FirstOrDefault(s => s.CanonicalId == id);
        if (spec is null)
        {
            Log(Texts.Tr("для «") + m.Title + Texts.Tr("» нет режима экрана — в карусель не добавить"));
            return;
        }
        var cfg = SlotConfig.ForMode(spec.Mode);
        var vm = new SlotVm(_slots.Count + 1, SlotKindSetting.Sensor, id, 10, spec.Mode,
                            AssetDisposition.InCarousel,
                            new SlotSetting(_slots.Count + 1, SlotKindSetting.Sensor, id, 10,
                                DispositionSetting.InCarousel, Mode: spec.Mode,
                                LowThreshold: cfg.Low, HighThreshold: cfg.High, RoundSpeed: 1,
                                TextColorArgb: 0xFFFFFFFF, BackgroundState: 3,
                                BackgroundColorArgb: 0xFF000000));
        _slots.Add(vm);
        UpdateSlotsHint();
        ComposeSettings(save: true);
        Log(Texts.Tr("показатель «") + m.Title + Texts.Tr("» добавлен в карусель слотом ") + vm.Id +
            Texts.Tr(" (режим ") + cfg.Mode + Texts.Tr(", пауза 10 с, пороги ") + cfg.Low + "/" + cfg.High +
            Texts.Tr(") — двойной клик по строке, если надо настроить"));
        _ = RestartSessionWithApplyAsync();
    }

    /// <summary>Двойной клик по строке карусели: окно настройки слота (просьба человека 17.12).</summary>
    private void OnSlotRowDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (SlotsGrid.SelectedItem is not SlotVm vm) return;
        var dlg = new SlotEditDialog(vm) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var s = vm.Setting;
        ComposeSettings(save: true);
        Log(Texts.Tr("слот ") + vm.Id + Texts.Tr(" настроен: режим ") + s.Mode + Texts.Tr(", пауза ") + s.DwellSeconds + Texts.Tr(" с, порог ")
            + s.LowThreshold + "/" + s.HighThreshold + Texts.Tr(", скорость кольца ") + s.RoundSpeed
            + Texts.Tr(", фон state=") + s.BackgroundState);
        _ = RestartSessionWithApplyAsync();
    }

    private void OnSlotRowDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(SlotsGrid);
        _dragItem = RowUnder(e.OriginalSource);
    }

    private void OnSlotRowMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_dragItem is null || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) return;
        var p = e.GetPosition(SlotsGrid);
        if (Math.Abs(p.Y - _dragStart.Y) < 8 && Math.Abs(p.X - _dragStart.X) < 8) return;
        var item = _dragItem;
        _dragItem = null;
        System.Windows.DragDrop.DoDragDrop(SlotsGrid, new System.Windows.DataObject(typeof(SlotVm), item),
                                           System.Windows.DragDropEffects.Move);
    }

    private void OnSlotRowDrop(object sender, System.Windows.DragEventArgs e)
    {
        // прилетела карточка показателя из «Живых показателей» — это новый слот, а не перестановка
        if (e.Data.GetData(typeof(MetricVm)) is MetricVm metric)
        {
            AddMetricSlot(metric);
            return;
        }
        if (e.Data.GetData(typeof(SlotVm)) is not SlotVm dragged) return;
        int from = _slots.IndexOf(dragged);
        if (from < 0) return;
        var target = RowUnder(e.OriginalSource);
        int to = target is null ? _slots.Count - 1 : _slots.IndexOf(target);
        if (to < 0 || to == from) return;
        _slots.Move(from, to);
        for (int i = 0; i < _slots.Count; i++) _slots[i].Id = i + 1;
        UpdateSlotsHint();
        ComposeSettings(save: true);
        Log(Texts.T("порядок изменён: «{0}» переехал с {1} на {2} — применю при следующем", dragged.Ref, from + 1, to + 1)
            + Texts.Tr(" переключении (сеанс перезапущен не был)"));
        _ = RestartSessionWithApplyAsync();
    }

    /// <summary>
    /// Применить новые слоты сразу: перезапустить сеанс (иначе планировщик крутит старое) и отправить
    /// 0x12, чтобы экран сменился без ожидания следующего переключения.
    /// </summary>
    private async Task RestartSessionWithApplyAsync()
    {
        if (_session is null) { Log(Texts.Tr("сеанс не запущен — настройки сохранены, применятся при запуске")); return; }
        var settings = ComposeSettings(save: false);
        if (settings.Validate().Count > 0)
        {
            Log(Texts.Tr("карусель не применяется: ") + string.Join("; ", settings.Validate()));
            return;
        }
        await _session.StopAsync();
        _session.Configure(settings, ChosenMode());
        if (!await _session.StartAsync())
        {
            Log(Texts.Tr("после изменения карусели сеанс не поднялся: ") + _session.Status.Message);
            EnsureHeartbeat();
            return;
        }
        var first = settings.EffectiveSlots.FirstOrDefault();
        if (first is not null)
        {
            var (ok, note) = await _session.ApplyNowAsync(first);
            Log(ok ? Texts.T("экран переключён сразу: {0}", note) : Texts.T("экран не переключён: {0}", note));
        }
    }

    // ---------- медиа на панели ----------

    private readonly ObservableCollection<MediaRow> _media = new();

    private async void OnRefreshMedia(object sender, RoutedEventArgs e) => await RefreshMediaAsync();

    private async Task RefreshMediaAsync()
    {
        var rows = (await ReadPanelMediaAsync())
            .Select(f => new MediaRow(f)).ToList();
        if (rows.Count == 0)
        {
            MediaHint.Text = Loc.Tr("список пуст или панель не видна — детали в журнале");
            return;
        }
        _media.Clear();
        foreach (var r in rows) _media.Add(r);
        MediaGrid.ItemsSource = _media;
        var junk = rows.Count(r => r.File.IsJunk);
        var firm = rows.Count(r => !r.File.IsOurs);
        MediaHint.Text = Loc.T("файлов: {0} · наших старых: {1} · файлов прошивки: {2} (их не трогаем)",
                               rows.Count, junk, firm)
                         + " · " + Loc.Tr("отметь галочкой, что удалить");
        Log(Texts.T("медиа на панели: {0} файлов, из них старых (не наших в библиотеке) — ", rows.Count) +
            $"{rows.Count(r => r.File.IsJunk)}");
    }

    /// <summary>Списать файлы панели (ls -l files/) и определить, какой из них сейчас играет.</summary>
    private async Task<IReadOnlyList<PanelMediaFile>> ReadPanelMediaAsync()
    {
        var path = Adb.Locate();
        if (path is null)
        {
            Log(Texts.Tr("adb не найден — список медиа на панели не получить"));
            return Array.Empty<PanelMediaFile>();
        }
        try
        {
            var settings = ComposeSettings(save: false);
            var lib = MediaLibrary.Load(Path.GetFullPath(settings.LibraryPath));
            var files = await PanelMediaList.ListAsync(new Adb(path), lib);
            return files;
        }
        catch (Exception ex)
        {
            Log(Texts.Tr("список медиа: сбой — ") + ex.Message);
            return Array.Empty<PanelMediaFile>();
        }
    }

    private async void OnDeleteMedia(object sender, RoutedEventArgs e)
    {
        var marked = _media.Where(m => m.Marked).ToList();
        if (marked.Count == 0)
        {
            MediaHint.Text = Loc.Tr("отметь галочкой файлы, которые удалить");
            Log(Texts.Tr("удалять нечего: ни одного файла не отмечено"));
            return;
        }
        await DeleteMediaAsync(marked);
    }

    private async void OnDeleteJunk(object sender, RoutedEventArgs e)
    {
        if (_media.Count == 0) { await RefreshMediaAsync(); }
        var junk = _media.Where(m => m.File.IsJunk).ToList();
        if (junk.Count == 0)
        {
            MediaHint.Text = Loc.Tr("старья нет: все файлы либо наши, либо играют, либо принадлежат прошивке");
            Log(Texts.Tr("старья не нашли"));
            return;
        }
        await DeleteMediaAsync(junk);
    }

    /// <summary>
    /// Удаление файлов с панели. Сначала бэкап magic.xml (на случай, если удаляемый файл был назначен
    /// в currentType), потом rm; играющий файл не удаляем никогда.
    /// </summary>
    private async Task DeleteMediaAsync(IReadOnlyList<MediaRow> rows)
    {
        var path = Adb.Locate();
        if (path is null) { Log(Texts.Tr("adb не найден — удалить нечем")); return; }
        var adb = new Adb(path);
        var safe = rows.Where(r => !r.File.IsPlaying).ToList();
        var skipped = rows.Count - safe.Count;
        if (safe.Count == 0)
        {
            Log(Texts.Tr("отмечен только играющий файл — его не удаляем (плеер упадёт)"));
            return;
        }

        var bak = await PanelBackup.BackupMagicXmlAsync(adb,
            Path.Combine(AppDir(), "logs", $"magic-before-delete-{DateTime.Now:HH-mm-ss}.xml"));
        Log(Texts.T("бэкап magic.xml: {0} (на панели) и {1}", bak.DeviceBackup, bak.LocalCopy) +
            (bak.Ok ? " (" + Texts.Tr("ок") + ")"
                    : " (" + Texts.T("не удалось — {0}", bak.Note) + ")"));

        int done = 0;
        foreach (var r in safe)
        {
            var res = await adb.ShellAsync($"rm -f {PanelBackup.FilesDir}/{r.File.Name}", 20_000);
            if (res.Ok) done++;
            else Log(Texts.T("не удалили {0}: {1}", r.File.Name, res.Output.Trim()));
        }
        Log(Texts.T("удалили {0} из {1} файлов на панели", done, safe.Count) +
            (skipped > 0 ? Texts.T(" (пропущен играющий: {0})", skipped) : ""));
        MediaHint.Text = Loc.T("удалено файлов: {0}", done);
        await RefreshMediaAsync();
    }

    /// <summary>
    /// Один шаг надзора. Панель умеет «жить без сервера»: процесс com.magic.box есть, картинка рисуется,
    /// а LISTEN 9900 исчез (замер 2026-12-15 после перезапуска из импорта). Pull-циклу в этом случае
    /// нечего ждать, и сутки превращаются в тишину — лечится перезапуском приложения панели.
    /// </summary>
    /// <summary>
    /// Выставить панеле время и зону. Зона фиксированная (+03:00), а не Europe/Moscow: tzdata панели
    /// старше переноса Москвы на UTC+3, и с «Moscow» бортовые часы убегали на час вперёд
    /// (замер 2026-12-15: ПК 18:39, панель 19:39 MSK).
    /// </summary>
    private async Task SyncPanelClockAsync()
    {
        _lastTimeSync = DateTime.Now;
        try
        {
            var path = Adb.Locate();
            if (path is null) return;
            var settings = ComposeSettings(save: false);
            var res = await PanelTimeSync.SyncAsync(new Adb(path), settings.PanelTimeZone);
            Log(Texts.T("часы панели: {0}", res.Ok ? Texts.Tr("синхронизированы") : Texts.Tr("не удалось")) + "; " +
                Texts.T("дрейф был {0:+0;-0;0} с, зона {1} {2}, теперь {3}",
                        res.DriftSeconds, settings.PanelTimeZone,
                        res.TimeZoneApplied ? Texts.Tr("применена") : Texts.Tr("НЕ применена"),
                        res.PanelNow));
            if (res.TimeZoneChanged)
            {
                // MagicBox читает таймзону при старте процесса: без перезапуска циферблат (режим 16)
                // продолжит рисовать время в старой зоне (замер: 02:44 вместо 06:45)
                Log(Texts.Tr("часы панели: зона менялась — перезапускаю приложение панели, ~27 с на start-анимацию"));
                await PanelHealthProbe.RestartMagicBoxAsync(new Adb(path));
            }
        }
        catch (Exception ex)
        {
            Log(Texts.Tr("часы панели: сбой — ") + ex.Message);
        }
    }

    private async Task WatchPanelAsync()
    {
        if (_watchBusy || _exiting) return;
        if (WatchBox.IsChecked != true || _session is not { IsRunning: true }) return;
        _watchBusy = true;
        try
        {
            var path = Adb.Locate();
            if (path is null) return;
            var adb = new Adb(path);
            var h = await PanelHealthProbe.ReadAsync(adb);
            var action = PanelHealthRules.Decide(h);
            if ((DateTime.Now - _lastTimeSync).TotalHours >= 6) await SyncPanelClockAsync();
            if (action == HealthAction.None) return;

            Log(Texts.Tr("надзор: ") + PanelHealthRules.Explain(action) +
                Texts.T(" (процесс={0}, порт={1}, падения={2}, awake={3})", h.ProcessAlive, h.ListenerUp, h.CrashCount, h.Awake));
            if (action is HealthAction.RestartMagicBox or HealthAction.StartMagicBox)
            {
                await PanelHealthProbe.RestartMagicBoxAsync(adb);
                Log(Texts.Tr("надзор: панель перезапускается, ~27 с займёт start-анимация"));
            }
            if (action == HealthAction.RestartAdbServer)
            {
                // не чаще раза в 2 минуты: перезапуск сервера рвёт наш же туннель
                if ((DateTime.Now - _lastAdbRestart).TotalSeconds < 120) return;
                _lastAdbRestart = DateTime.Now;
                var foreign = PanelHealthProbe.ForeignAdbOnPath(path);
                if (foreign is not null)
                    Log(Texts.T("надзор: в PATH есть другой adb ({0}) — мы на порту {1}, он нас не глушит", foreign, IrisPanel.Core.Tooling.Adb.ServerPort));
                var back = await PanelHealthProbe.RestartAdbServerAsync(adb);
                Log(back
                    ? Texts.Tr("надзор: adb-сервер перезапущен, панель снова видна")
                    : Texts.Tr("надзор: перезапуск adb-сервера не помог — это правда USB-уровень"));
            }
        }
        catch (Exception ex)
        {
            Log(Texts.Tr("надзор: сбой проверки — ") + ex.Message);
        }
        finally
        {
            _watchBusy = false;
        }
    }

    /// <summary>
    /// Импорт своего видео/картинки: тот же конвейер, что и `IrisCli show` (ffmpeg с маской круга →
    /// имя по хэшу → push → место в files/ с правами system), только без перезапуска MagicBox.
    /// Результат сразу попадает в карусель как медиа-слот.
    /// </summary>
    /// <summary>
    /// «Импорт медиа…» открывает окно редактора (просьба человека от 16.12): сначала показываем
    /// файл и то, как он ляжет на круг, и только потом импортируем. Настройки редактора едут в тот
    /// же конвейер теми же флагами, которыми импорт проверялся из CLI.
    /// </summary>
    private async void OnImportMedia(object sender, RoutedEventArgs e)
    {
        var dlg = new MediaEditorDialog(Log) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.SourcePath is null) return;

        await ImportMediaAsync(dlg.SourcePath, dlg.Flags);
    }

    /// <summary>Тело импорта — отдельно, чтобы его можно было вызвать флагом --import (проверка без кликов).</summary>
    private async Task ImportMediaAsync(string source, IReadOnlyList<string>? editorFlags = null)
    {
        ImportButton.IsEnabled = false;
        Log(Texts.Tr("импорт медиа: ") + source + Texts.Tr(" — перекодирование займёт 10–60 с"));

        var settings = ComposeSettings(save: false);
        var args = new List<string> { source, "--library", Path.GetFullPath(settings.LibraryPath) };
        if (settings.MaskEnabled) args.Add("--mask");
        if (editorFlags is not null) args.AddRange(editorFlags);

        var captured = new StringBuilder();
        var realOut = Console.Out;
        int code;
        try
        {
            Console.SetOut(new StringWriter(captured));
            code = await ShowCommand.RunAsync(args.ToArray());
        }
        catch (Exception ex)
        {
            code = -1;
            captured.AppendLine("исключение: " + ex.Message);
        }
        finally
        {
            Console.SetOut(realOut);
            ImportButton.IsEnabled = true;
        }

        foreach (var line in captured.ToString().Split('\n').Where(l => l.Trim().Length > 0).Take(60))
            Log("  " + line.Trim());
        Log(Texts.T("импорт завершён (код {0})", code));
        if (code != 0) return;

        var entry = FindJustImported(settings.LibraryPath, source);
        if (entry is null)
        {
            Log(Texts.Tr("не нашли запись в библиотеке медиа — слот не добавлен, имя файла выше"));
            return;
        }
        if (_slots.Count >= CarouselRules.MaxSlots)
        {
            Log(Texts.T("слотов уже {0} — медиа лежит на панели как «Постоянно», слот не добавлен", CarouselRules.MaxSlots));
            return;
        }
        _slots.Add(new SlotVm(_slots.Count + 1, SlotKindSetting.Media, entry.Name, 20, 17,
            AssetDisposition.InCarousel));
        UpdateSlotsHint();
        ComposeSettings(save: true);
        Log(Texts.T("добавили слот с медиа {0} (20 с в карусели)", entry.Name));
    }

    /// <summary>Свежая запись библиотеки: тот же файл-источник или загруженный менее минуты назад.</summary>
    private static IrisPanel.Core.Media.MediaLibrary.Entry? FindJustImported(string libraryPath, string source)
    {
        var lib = IrisPanel.Core.Media.MediaLibrary.Load(Path.GetFullPath(libraryPath));
        return lib.Entries.FirstOrDefault(en => string.Equals(en.Local, source, StringComparison.OrdinalIgnoreCase))
               ?? lib.Entries.OrderByDescending(en => en.UploadedAt)
                   .FirstOrDefault(en => en.UploadedAt > DateTimeOffset.Now.AddMinutes(-3));
    }

    /// <summary>Галки режима работы сохраняются сразу — иначе их легко забыть перед суточным тестом.</summary>
    private void OnSettingToggled(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        TrySaveSettings();
        Log(Texts.T("режим: автозапуск сеанса = {0}, ", AutoRunBox.IsChecked == true) +
            Texts.T("закрывать в трей = {0}, старт свёрнутым = {1}",
                TrayBox.IsChecked == true, StartTrayBox.IsChecked == true));
    }

    private void OnWindowsStartToggled(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        var want = WinStartBox.IsChecked == true;
        if (ShellAutostart.Set(want))
        {
            AutostartHint.Text = want ? Loc.Tr("будет запускаться при входе в Windows")
                                      : Loc.Tr("сейчас не запускается с Windows");
            Log(want ? Texts.Tr("добавили запуск при входе в Windows (HKCU\\...\\Run)")
                     : Texts.Tr("убрали запуск при входе в Windows"));
        }
        else
        {
            WinStartBox.IsChecked = !want;                       // откатываем галку, если реестр не пустили
            Log(Texts.T("не удалось изменить автозапуск: {0}", ShellAutostart.Error));
        }
    }

    // ───────────────────────── тема окна (dark | light | auto) ─────────────────────────
    // Палитры — Palette.Dark.xaml / Palette.Light.xaml, подмена словаря — ThemeManager.Apply,
    // шапки окон перекрачивает класс-хук в App.OnStartup (просьба человека 18.12 16:19).

    /// <summary>Что выбрано в настройках; какая тема действует — ThemeManager.Active.</summary>
    public string ThemeMode { get; private set; } = ThemeManager.Dark;

    private static System.Windows.Media.Brush ThemeBrush(string key) =>
        (System.Windows.Media.Brush)System.Windows.Application.Current.Resources[key];

    private void OnTheme(object sender, RoutedEventArgs e)
    {
        ThemeMode = sender == ThemeLight ? ThemeManager.Light
                  : sender == ThemeAuto ? ThemeManager.Auto : ThemeManager.Dark;
        ThemeManager.Apply(ThemeMode);
        // кисти поменялись — подсветку кнопок и подписи нужно пересобрать на новых
        UpdateThemeButtons();
        UpdateLangButtons();
        foreach (var s in _slots) s.RefreshLabels();
        foreach (var m in _media) m.RefreshLabels();
        _tray?.Relabel();
        ComposeSettings(save: true);
        Log(Texts.T("тема: {0}, действует {1}", ThemeMode, ThemeManager.Active));
    }

    private void UpdateThemeButtons()
    {
        var accent = ThemeBrush("AccentBrush");
        var normal = ThemeBrush("FieldBrush");
        var onFg = ThemeBrush("OnAccentBrush");
        var offFg = ThemeBrush("FgBrush");
        foreach (var (btn, mode) in new[] { (ThemeDark, ThemeManager.Dark),
                                           (ThemeLight, ThemeManager.Light),
                                           (ThemeAuto, ThemeManager.Auto) })
        {
            var on = ThemeMode == mode;
            btn.Background = on ? accent : normal;
            btn.Foreground = on ? onFg : offFg;
        }
    }

    private void UpdateSlotsHint()
        => SlotsHint.Text = Loc.T("слотов: {0} из {1}", _slots.Count, CarouselRules.MaxSlots);

    /// <summary>Подписи выпадашек таблицы по имени enum: перевод идёт от Tag, а не от русски
    /// написанного в XAML Content — иначе при смене языка выбор в таблице пропадал.</summary>
    private static readonly Dictionary<string, string> KindRu = new()
    {
        ["Sensor"] = "датчик", ["Media"] = "медиа", ["Text"] = "текст", ["Clock"] = "часы панели",
    };
    private static readonly Dictionary<string, string> DispositionRu = new()
    {
        ["InCarousel"] = "в карусели", ["Persistent"] = "постоянно",
        ["ShowOnce"] = "один раз", ["Off"] = "выключено",
    };

    private void OnPrepareSlotCell(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (e.EditingElement is not System.Windows.Controls.ComboBox box) return;
        foreach (var item in box.Items.OfType<ComboBoxItem>())
        {
            var tag = item.Tag as string ?? "";
            var ru = KindRu.TryGetValue(tag, out var k) ? k
                   : DispositionRu.TryGetValue(tag, out var d) ? d : null;
            if (ru is not null) item.Content = Loc.Tr(ru);
        }
    }

    // ---------- сеанс ----------

    private void Log(string line)
    {
        // путь программы сворачиваем в «.\»: иначе строки про настройки и APK вырезаются по ширине
        // панели, и журнал в окне не читается (косметика по скриншоту человека 18.12 18:41)
        var root = AppPaths.Dir + Path.DirectorySeparatorChar;
        if (line.Contains(root)) line = line.Replace(root, "." + Path.DirectorySeparatorChar);
        var stamped = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}";
        _logRaw.Add(stamped);
        while (_logRaw.Count > MaxLogLines) _logRaw.RemoveAt(0);
        _logLines.Add(Show(stamped));
        while (_logLines.Count > MaxLogLines) _logLines.RemoveAt(0);
        LogScroll.ScrollToEnd();
        AppendToLogFile(stamped);
    }

    /// <summary>Как показать строку журнала в ТЕКУЩЕМ языке: значения уже подставлены, поэтому
    /// строку сопоставляем с шаблоном переводов и перерисовываем (<c>Texts.Relocalize</c>).</summary>
    private static string Show(string stamped)
        => stamped.Length > 21 ? stamped[..21] + Texts.Relocalize(stamped[21..]) : stamped;

    /// <summary>Перерисовать весь журнал на новый язык — иначе после переключения в окне каша из
    /// русских и английских стрел (скриншот 18.12 18:41, стрелка в журнал).</summary>
    private void RelocalizeLog()
    {
        var shown = _logRaw.Select(Show).ToList();
        _logLines.Clear();
        foreach (var s in shown) _logLines.Add(s);
        LogScroll.ScrollToEnd();
    }

    /// <summary>
    /// Журнал дублируется в файл рядом с EXE (logs/iris-ГГГГ-ММ-ДД.log): сутки прогонять нужно без
    /// окна, а вопросы «колько панель отваливалась и что программа сделала» иначе не на чём проверить.
    /// </summary>
    private void AppendToLogFile(string stamped)
    {
        try
        {
            var dir = Path.Combine(AppDir(), "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, $"iris-{DateTime.Now:yyyy-MM-dd}.log"), stamped + Environment.NewLine);
        }
        catch
        {
            // журнал не должен ронять приложение (диск, антивирус, права)
        }
    }

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        var settings = ComposeSettings(save: false);
        if (settings.Validate().Count > 0)
        {
            Log(Texts.Tr("запуск отменён: настройки не проходят проверку"));
            return;
        }
        await StartWiredAsync(settings);
        await RefreshStatusAsync();
    }

    /// <summary>Поднять сеанс по этим настройкам, подключив журнал и кнопки. Возвращает true, если
    /// сеанс живой.</summary>
    private async Task<bool> StartWiredAsync(AppSettings settings)
    {
        // Панель обслуживает один клиент на 9900: сначала отпускаем сердцебиение, иначе сеанс
        // подключится вторым и вытеснит сам себя.
        await HaltHeartbeatAsync();
        _session = new PanelSession(settings);
        _session.Configure(settings, ChosenMode());
        _session.Log += m => Dispatcher.Invoke(() => Log(m));

        StartButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        if (!await _session.StartAsync())
        {
            StartButton.IsEnabled = true;
            StopButton.IsEnabled = false;
            Log(Texts.Tr("не запустилось: ") + _session.Status.Message);
            _session = null;
            EnsureHeartbeat();
            return false;
        }
        await SyncPanelClockAsync();      // режимы 12-13 показывают бортовое время, оно должно совпадать
        return true;
    }

    private async void OnStop(object sender, RoutedEventArgs e)
    {
        if (_session is not null) await _session.StopAsync();
        _session = null;
        StartButton.IsEnabled = true;
        StopButton.IsEnabled = false;
        await RefreshStatusAsync();
        EnsureHeartbeat();
    }

    /// <summary>Поднять сердцебиение, если оно нужно и ещё не поднято (вызывать после остановки
    /// сеанса). Без adb не пытаемся — иначе в журнале шум на каждую попытку.</summary>
    private void EnsureHeartbeat()
    {
        if (_heartbeat is not null) return;
        if (!HeartbeatRule.ShouldRun(appRunning: true, sessionRunning: _session is { IsRunning: true })) return;
        var adbPath = Adb.Locate();
        if (adbPath is null) { Log(Texts.Tr("adb не найден (runtime/adb.exe)")); return; }
        _heartbeat = new PanelHeartbeat(new AdbPanelLink(new Adb(adbPath)) { Dry = false });
        _heartbeat.Log += m => Dispatcher.Invoke(() => Log(m));
        _heartbeat.Start();
    }

    /// <summary>Погасить сердцебиение и закрыть его канал (перед запуском сеанса и при выходе).</summary>
    private async Task HaltHeartbeatAsync()
    {
        if (_heartbeat is null) return;
        var hb = _heartbeat;
        _heartbeat = null;
        await hb.StopAsync();
    }

    private async void OnCheckPanel(object sender, RoutedEventArgs e)
    {
        var adbPath = Adb.Locate();
        if (adbPath is null) { Log(Texts.Tr("adb не найден (runtime/adb.exe)")); return; }
        var link = new AdbPanelLink(new Adb(adbPath));
        var present = await link.PanelPresentAsync();
        Log(present
            ? Texts.Tr("панель видна в adb (USB-линк с компьютером есть — подсветка должна гореть)")
            : Texts.Tr("панель НЕ видна в adb — проверь PnP-узел VID_18D1 (или VID_2516, если состав гада стковой)"));
    }

    private Window? _snapWindow;

    /// <summary>
    /// Кнопка «Перезапустить ADB» (просьба человека 18.12 22:35, после случая «экран не отвечает»):
    /// панель стояла на USB (PnP VID_18D1 — OK), а `adb devices` был пуст 8 минут, и надзор
    /// разводил руками. Это `adb kill-server` + `adb start-server`: панель не трогает, рвёт только
    /// наш USB-туннель, а сеанс сам поднимет канал заново (PulledLoop переподключается).
    /// </summary>
    private async void OnRebootAdb(object sender, RoutedEventArgs e)
    {
        var adbPath = Adb.Locate();
        if (adbPath is null)
        {
            Log(Texts.Tr("adb не найден (runtime/adb.exe)"));
            return;
        }

        CheckButton.IsEnabled = false;
        RebootAdbButton.IsEnabled = false;
        try
        {
            Log(Texts.Tr("перезапускаю adb-сервер…"));
            var foreign = PanelHealthProbe.ForeignAdbOnPath(adbPath);
            if (foreign is not null)
                Log(Texts.T("надзор: в PATH есть другой adb ({0}) — мы на порту {1}, он нас не глушит", foreign, IrisPanel.Core.Tooling.Adb.ServerPort));
            var adb = new Adb(adbPath);
            var back = await PanelHealthProbe.RestartAdbServerAsync(adb);
            _lastAdbRestart = DateTime.Now;      // надзор сразу после этого не должен повторять
            Log(back
                ? Texts.Tr("adb-сервер перезапущен, панель снова видна")
                : Texts.Tr("перезапуск adb-сервера не помог — проверь кабель и питание панели"));
            if (back && _session is { IsRunning: true })
                Log(Texts.Tr("сеанс поднимет канал сам, пару секунд"));
        }
        catch (Exception ex)
        {
            Log(Texts.Tr("перезапуск adb-сервера не удался — ") + ex.Message);
        }
        finally
        {
            CheckButton.IsEnabled = true;
            RebootAdbButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// `--editmedia <файл>` открывает окно редактора картинок с загруженным файлом,
    /// `--showscreen` — окно текущего экрана. Нужно для уровня SHOT: внешность этих окон иначе
    /// можно проверить только кликами мышью.
    /// </summary>
    private void OpenFlagWindow()
    {
        var cmd = Environment.GetCommandLineArgs();
        var edit = Switch(cmd, "--editmedia");
        if (!string.IsNullOrWhiteSpace(edit) && File.Exists(edit))
        {
            var dlg = new MediaEditorDialog(Log) { Owner = this };
            _snapWindow = dlg;
            dlg.LoadFile(edit);
            dlg.Show();
            return;
        }
        if (Switch(cmd, "--showscreen") is not null)
        {
            var w = new ScreenPreviewWindow(Log) { Owner = this };
            _snapWindow = w;
            w.Show();
            return;
        }
        if (Switch(cmd, "--apkwindow") is not null)
        {
            var a = new ApkWindow(Log) { Owner = this };
            _snapWindow = a;
            a.Show();
            return;
        }
        if (Switch(cmd, "--dialwindow") is not null)
        {
            var d = new DialArtWindow(Log) { Owner = this };
            _snapWindow = d;
            d.Show();
            return;
        }
        // --dialfit <исходник> [--entry dial_bg_3] [--out файл.png]: машинная проверка подгонки
        // своей картинки под размер записи APK и под круг (тот же DialArt.Fit, что и в окне).
        var dialFit = Switch(cmd, "--dialfit");
        if (!string.IsNullOrWhiteSpace(dialFit))
        {
            var lines = new List<string>();
            try
            {
                var entryName = Switch(cmd, "--entry") ?? "dial_bg_3";
                var outPath = Switch(cmd, "--out") ?? $"evidence/DIALFIT_{entryName}.png";
                var apk = Path.Combine(RingStyleApplier.Root, "artifacts", "apk", "app_pd12.apk");
                var entry = DialArt.ListEntries(apk).FirstOrDefault(e => e.Name == entryName);
                if (entry is null)
                    lines.Add($"нет записи «{entryName}» в {apk}");
                else
                {
                    var calPath = Path.Combine(AppPaths.Dir, Calibration.DefaultFileName);
                    var geo = File.Exists(calPath) ? Calibration.Load(calPath).Geometry
                                                   : Calibration.Provisional().Geometry;
                    var png = DialArt.Fit(dialFit, entry.Width, entry.Height, geo, mask: true, zoom: 1.0);
                    var dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllBytes(outPath, png);
                    lines.Add($"{Path.GetFileName(dialFit)} → {entry.Path} ({entry.Width}×{entry.Height}): " +
                              $"{png.Length} байт, записано {outPath}; круг центр ({geo.CenterX},{geo.CenterY}) r={geo.Radius}");
                }
            }
            catch (Exception ex)
            {
                lines.Add("СБОЙ: " + ex.Message);
            }
            try { File.WriteAllLines("evidence/DIALFIT.log", lines); } catch { }
            Log(lines.FirstOrDefault() ?? Texts.Tr("dialfit: пусто"));
            _exiting = true;
            Application.Current.Shutdown();
            return;
        }
        var editSlot = Switch(cmd, "--editslot");
        if (editSlot is not null && _slots.Count > 0)
        {
            var idx = int.TryParse(editSlot, out var n) ? Math.Clamp(n - 1, 0, _slots.Count - 1) : 0;
            var ed = new SlotEditDialog(_slots[idx]) { Owner = this };
            _snapWindow = ed;
            ed.Show();
        }

        if (Switch(cmd, "--showdialog") is not null)
        {
            var d = new ShowOnScreenDialog(_session?.LastSnapshot, Array.Empty<PanelMediaFile>(), 1, ApplyRingLookAsync)
            { Owner = this };
            _snapWindow = d;
            d.Show();
        }
    }

    /// <summary>Медиа, пришедшее как `--import <файл>`: запускаем сразу после появления окна.</summary>
    private string? PendingImport()
    {
        var cmd = Environment.GetCommandLineArgs();
        for (int i = 0; i < cmd.Length - 1; i++)
            if (string.Equals(cmd[i], "--import", StringComparison.OrdinalIgnoreCase)) return cmd[i + 1];
        return null;
    }

    private async Task RefreshStatusAsync()
    {
        if (_session is null)
        {
            RefreshStatusText();
            _tray?.SetRunning(false, Loc.Tr("сеанс остановлен"));
            ConnectionState.Text = Loc.Tr("ОТКЛЮЧЕНО");
            ConnectionState.Style = (Style)FindResource("StatusBadText");
            SourceStatus.Text = Loc.Tr("сеанс не запущен — карточки показывают прочитанное до остановки");
            return;
        }
        var s = await _session.RefreshAsync();
        var mode = ChosenMode() == SessionMode.Pulled ? Loc.Tr("запросы от панели") : Loc.Tr("таймер ПК");

        ConnectionState.Text = s.State == SessionState.Running && s.PanelPresent ? Loc.Tr("ПОДКЛЮЧЕНО")
                             : s.State == SessionState.Running ? Loc.Tr("НЕТ ПАНЕЛИ") : Loc.Tr("ОТКЛЮЧЕНО");
        ConnectionState.Style = (Style)FindResource(
            s.State == SessionState.Running && s.PanelPresent ? "StatusOkText" : "StatusBadText");
        UpdateMetricCards();
        _tray?.SetRunning(s.State == SessionState.Running,
            s.State == SessionState.Running
                ? Loc.T("{0}: ответов {1}, {2}", mode, s.Answers,
                        s.PanelPresent ? Loc.Tr("панель на связи") : Loc.Tr("панель не видна"))
                : s.Message);
        // строка статуса собирается из переводимых кусков: раньше она оставалась русской в EN/DE
        var state = s.State == SessionState.Running ? Loc.Tr("работает")
                  : s.State == SessionState.Stopped ? Loc.Tr("остановлено") : Loc.Tr("ошибка");
        StatusText.Text =
            $"{state} · {mode} · " +
            Loc.T("запросов {0}, ответов {1}, кадров {2}, переключений {3}, переподключений {4}",
                  s.Requests, s.Answers, s.FramesSent, s.Switches, s.ReconnectFailures) +
            " · " + (s.PanelPresent ? Loc.Tr("панель на связи") : Loc.Tr("панель не видна")) +
            (string.IsNullOrEmpty(s.LastError) ? "" : " · " + s.LastError);
    }

    /// <summary>Карточки метрик: текущее значение, полоса от максимума и строка мин/макс (как у донора).</summary>
    private void UpdateMetricCards()
    {
        if (_session is null) return;
        var snap = _session.LastSnapshot;
        foreach (var card in _cards)
        {
            var v = snap?.Value(card.Card.SensorId);
            card.SetCurrent(v);
            card.SetRange(_session.Extrema.Of(card.Card.SensorId));
        }
        SourceStatus.Text = Loc.T("источник: {0}; значений в снимке: {1}; шаг {2} мс",
                                  _session.Settings.Source, snap?.Values.Count ?? 0,
                                  _session.Settings.IntervalMs);
        SensorStatus.Text = _session.SourceDegraded
            ? Loc.Tr("датчиков нет — панель работает на часах, тексте и медиа; значения поедут, когда датчики появятся")
            : ExplainGaps(snap);
    }

    /// <summary>
    /// «Почему на экране прочерк» человеческим языком: пустые карточки без объяснения выглядят как
    /// сломанная программа (замер 2026-12-16: HWiNFO не запущен -> половина ID пустые, а статус был Ok).
    /// </summary>
    private static string ExplainGaps(SensorSnapshot? snap)
    {
        if (snap is null) return Loc.Tr("ни одного снимка от источников ещё не было");
        var missing = SensorMap.MissingIds(snap);
        var taken = snap.TakenAt.ToString("HH:mm:ss");
        if (missing.Count == 0)
            return Loc.T("снимок в {0} от «{1}» — все {2} значений на месте", taken, snap.SourceName,
                         SensorMap.CanonicalCount);
        var hwinfoOnly = missing.Intersect(new[] { "cpu.mhz", "cpu.temp", "cpu.fan" }).ToList();
        var reason = hwinfoOnly.Count > 0
            ? Loc.Tr("их даёт только HWiNFO: запусти HWiNFO и включи Settings -> General -> «Shared Memory Support»")
            : Loc.Tr("проверь, что хелпер датчиков запущен с правами администратора");
        return Loc.T("снимок в {0} от «{1}», но нет: {2} — {3}", taken, snap.SourceName,
                     string.Join(", ", missing), reason);
    }

    private void OnResetExtrema(object sender, RoutedEventArgs e)
    {
        _session?.Extrema.Reset();
        UpdateMetricCards();
        Log(Texts.Tr("мин/макс по датчикам обнулены"));
    }

    /// <summary>
    /// Прогнать реальные пути, которые пишут журнал — для машинной проверки перевода журнала
    /// (`--langcheck`). Раньше аудит пропускал журнал целиком (он намеренно русский), и перевод
    /// строк лога остался непроверенным (замечание человека 18.12 17:53).
    /// </summary>
    public void ProbeLogsForAudit()
    {
        OnResetExtrema(this, null!);
        ComposeSettings(save: true);
        UpdateSlotsHint();
        _ = RefreshStatusAsync();
    }

    /// <summary>Последние строки журнала окна — их читает аудит переводов.</summary>
    public List<string> DebugLogLines(int count)
        => _logRaw.AsEnumerable().Reverse().Take(count).Reverse().ToList();

    /// <summary>
    /// Открыть окно с текущим экраном панели (просьба человека: вместо плитки «Экран сейчас» —
    /// кнопка). Окно одно: повторный клик поднимает уже открытое, а не плодит копии.
    /// </summary>
    private void OnOpenScreenPreview(object sender, RoutedEventArgs e)
    {
        if (_previewWindow is not null)
        {
            _previewWindow.Activate();
            PreviewCaption.Text = Loc.T("окно экрана открыто, снимок в {0}", DateTime.Now.ToString("HH:mm:ss"));
            return;
        }
        _previewWindow = new ScreenPreviewWindow(Log) { Owner = this };
        _previewWindow.Closed += (_, _) => _previewWindow = null;
        _previewWindow.Show();
        PreviewCaption.Text = Loc.T("окно экрана открыто в {0}", DateTime.Now.ToString("HH:mm:ss"));
    }



    /// <summary>Вернуть панели её штатный набор (magic.xml из нашей копии) — через готовый конвейер CLI.</summary>
    private async void OnRestore(object sender, RoutedEventArgs e)
    {
        Log(Texts.Tr("восстанавливаем штатные настройки панели…"));
        var captured = new System.Text.StringBuilder();
        var realOut = Console.Out;
        try
        {
            Console.SetOut(new StringWriter(captured));
            await RestoreCommand.RunAsync(Array.Empty<string>());
        }
        finally { Console.SetOut(realOut); }
        foreach (var line in captured.ToString().Split('\n').Where(l => l.Trim().Length > 0).Take(20))
            Log("  " + line.Trim());
    }

    private void OnOpenLogFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = Path.Combine(AppDir(), "logs");
            Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            LogHint.Text = dir;
        }
        catch (Exception ex)
        {
            Log(Texts.Tr("папка журнала не открылась: ") + ex.Message);
        }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        // «Закрыть» для программы-надзирателя означает «спрятать»: сутки она должна жить в трее
        // . Но только не когда сворачивается сеанс: спрятанное приложение продолжает жить и дёргать
        // adb.exe уже на разрушении сеанса, а процесс, рождённый там, не может инициализировать свои
        // DLL — человек видит «adb.exe — Application Error … (0xc0000142)» (замечание 23.12).
        // Проверено симуляцией 23.12: WM_QUERYENDSESSION/WM_ENDSESSION по всем 7 окнам процесса —
        // приложение только спрятало окно («окно спрятано в трей — сеанс продолжается»), до
        // SystemEvents эти сообщения не дошли, поэтому сверяемся с SM_SHUTTINGDOWN.
        if (!_exiting && SystemIsShuttingDown)
        {
            OnSystemEnding("SM_SHUTTINGDOWN");
            return;                       // _exiting уже true — в трей не прячемся
        }
        if (!_exiting && TrayBox.IsChecked == true)
        {
            e.Cancel = true;
            Hide();
            Log(Texts.Tr("окно спрятано в трей — сеанс продолжается (выход: меню иконки → Выход)"));
            return;
        }
        TrySaveSettings();
        _ticker.Stop();
        _watch.Stop();                 // надзор тоже дёргает adb (`devices`, `kill-server`) — гасим первым
        _tray?.Dispose();
        _tray = null;
        if (_session is not null) await _session.StopAsync();
        await HaltHeartbeatAsync();
        // С этой минуты adb.exe не запускаем: процесс, созданный на разрушении сеанса/домена,
        // не может инициализировать DLL, и Windows показывает «Application Error (0xc0000142)»
        // (замечание человека 23.12; он же подтвердил, что окно появляется на «закрыть»). Штатный
        // `adb forward --remove` уже отработал выше, пока процесс был жив.
        IrisPanel.Core.Tooling.Adb.ShutdownStarted = true;
        base.OnClosing(e);
    }

    /// <summary>Сохранить настройки молча (при закрытии окна), если они проходят проверку.</summary>
    private void TrySaveSettings()
    {
        try
        {
            // пустой список против непустого на диске — то, что теряло порядок показа 17.12:
            // человек жал «Удалить» и не знал, что выход из окна всё равно сохранит результат
            var onDisk = ReadSettingsFile().Slots?.Count ?? 0;
            var settings = ComposeSettings(save: false);
            if (settings.Validate().Count > 0) return;
            if (onDisk > 0 && (settings.Slots?.Count ?? 0) == 0)
                Log(Texts.T("внимание: карусель пуста, а в файле было {0} слотов — записываем пустой список", onDisk));
            settings.Save(SettingsPath());
        }
        catch { /* не роняем закрытие из-за файла настроек */ }
    }
}

/// <summary>Стрoka таблицы слотов: редактируемая версия <see cref="SlotSetting"/>.</summary>
public sealed class SlotVm : INotifyPropertyChanged
{
    private int _id, _dwell, _mode;
    private string _ref = "";
    private SlotKindSetting _kind = SlotKindSetting.Sensor;
    private AssetDisposition _disposition = AssetDisposition.InCarousel;
    // цвет текста, фон и пороги кольца в таблице не показываются, но обязаны выживать при каждом
    // сохранении: иначе «выбрал цвет» — а после сохранения он снова белый
    private SlotSetting _extras;

    public SlotVm(int id, SlotKindSetting kind, string reference, int dwellSeconds, int mode,
        AssetDisposition disposition)
        : this(id, kind, reference, dwellSeconds, mode, disposition,
               new SlotSetting(id, kind, reference, dwellSeconds, Mode: (byte)mode))
    {
    }

    public SlotVm(int id, SlotKindSetting kind, string reference, int dwellSeconds, int mode,
        AssetDisposition disposition, SlotSetting extras)
    {
        _id = id; _kind = kind; _ref = reference; _dwell = dwellSeconds; _mode = mode;
        _disposition = disposition; _extras = extras;
    }

    public static SlotVm From(SlotSetting s) => new(s.Id, s.Kind, s.Ref, s.DwellSeconds, s.Mode,
        s.Disposition switch
        {
            DispositionSetting.Off => AssetDisposition.Off,
            DispositionSetting.Persistent => AssetDisposition.Persistent,
            DispositionSetting.ShowOnce => AssetDisposition.ShowOnce,
            _ => AssetDisposition.InCarousel,
        }, s);

    /// <summary>Те же параметры, что уходят в settings.json — нужны окну настройки слота.</summary>
    /// <summary>Перерисовать текстовые метки (нужно при смене языка: значения берём из Loc).</summary>
    public void RefreshLabels() { Raise(nameof(KindLabel)); Raise(nameof(DispositionLabel)); }

    public SlotSetting Setting => ToSetting();

    /// <summary>Принять параметры из окна настройки (тип, ссылка, пауза, режим, цвета, пороги).</summary>
    public void ApplySetting(SlotSetting s)
    {
        _kind = s.Kind; _ref = s.Ref; _dwell = s.DwellSeconds; _mode = s.Mode; _extras = s;
        _disposition = s.Disposition switch
        {
            DispositionSetting.Off => AssetDisposition.Off,
            DispositionSetting.Persistent => AssetDisposition.Persistent,
            DispositionSetting.ShowOnce => AssetDisposition.ShowOnce,
            _ => AssetDisposition.InCarousel,
        };
        foreach (var name in new[] { nameof(Kind), nameof(KindLabel), nameof(Ref), nameof(DwellSeconds),
                    nameof(Mode), nameof(Disposition), nameof(DispositionLabel) })
            Raise(name);
    }

    public SlotSetting ToSetting() => new(
        _id, _kind, _ref, Math.Max(5, _dwell),
        _disposition switch
        {
            AssetDisposition.Off => DispositionSetting.Off,
            AssetDisposition.Persistent => DispositionSetting.Persistent,
            AssetDisposition.ShowOnce => DispositionSetting.ShowOnce,
            _ => DispositionSetting.InCarousel,
        },
        (byte)Math.Clamp(_mode, 0, 255),
        _extras.LowThreshold, _extras.HighThreshold, _extras.RoundSpeed,
        _extras.TextColorArgb, _extras.BackgroundState, _extras.BackgroundColorArgb);

    public int Id { get => _id; set { _id = value; Raise(nameof(Id)); } }
    public SlotKindSetting Kind
    {
        get => _kind;
        set
        {
            _kind = value;
            Raise(nameof(Kind)); Raise(nameof(KindLabel)); Raise(nameof(KindTag));
        }
    }

    /// <summary>Тип слота для выпадашки таблицы: имя enum, не переводимая подпись.</summary>
    public string KindTag
    {
        get => _kind.ToString();
        set { if (System.Enum.TryParse<SlotKindSetting>(value, out var k)) Kind = k; }
    }

    /// <summary>
    /// Тип слота по-русски: в таблице светились «Sensor/Media/Text», и в выпадашке Media и Text
    /// выглядели выключенными (просьба человека от 16.12 — «смотри артефакты»).
    /// </summary>
    public string KindLabel
    {
        get => _kind switch
        {
            SlotKindSetting.Media => Loc.Tr("медиа"),
            SlotKindSetting.Text => Loc.Tr("текст"),
            SlotKindSetting.Clock => Loc.Tr("часы панели"),
            _ => Loc.Tr("датчик"),
        };
        set
        {
            Kind = value switch
            {
                "медиа" => SlotKindSetting.Media,
                "текст" => SlotKindSetting.Text,
                "часы" or "часы панели" => SlotKindSetting.Clock,
                _ => SlotKindSetting.Sensor,
            };
        }
    }
    public string Ref { get => _ref; set { _ref = value; Raise(nameof(Ref)); } }
    public int DwellSeconds { get => _dwell; set { _dwell = value; Raise(nameof(DwellSeconds)); } }
    public int Mode { get => _mode; set { _mode = value; Raise(nameof(Mode)); } }
    public AssetDisposition Disposition
    {
        get => _disposition;
        set
        {
            _disposition = value;
            Raise(nameof(Disposition)); Raise(nameof(DispositionLabel)); Raise(nameof(DispositionTag));
        }
    }

    /// <summary>Судьба ассета для выпадашки таблицы: имя enum, не переводимая подпись.</summary>
    public string DispositionTag
    {
        get => _disposition.ToString();
        set { if (System.Enum.TryParse<AssetDisposition>(value, out var d)) Disposition = d; }
    }

    public string DispositionLabel
    {
        get => _disposition switch
        {
            AssetDisposition.Persistent => Loc.Tr("постоянно"),
            AssetDisposition.ShowOnce => Loc.Tr("один раз"),
            AssetDisposition.Off => Loc.Tr("выключено"),
            _ => Loc.Tr("в карусели"),
        };
        set
        {
            Disposition = value switch
            {
                "постоянно" => AssetDisposition.Persistent,
                "один раз" => AssetDisposition.ShowOnce,
                "выключено" => AssetDisposition.Off,
                _ => AssetDisposition.InCarousel,
            };
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
