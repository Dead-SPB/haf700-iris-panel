using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using IrisPanel.Core.Media;
using IrisPanel.Core.Tooling;
using IrisPanel.Sensors;
using IrisPanel.Sensors.Carousel;
using IrisPanel.Sensors.Config;
using IrisPanel.Sensors.Live;

namespace IrisPanel.App;

/// <summary>
/// Аудит подписей в ЖИВОМ интерфейсе (`--langcheck`): открывает все окна в каждом языке и выписывает
/// то, что при английском/немецком осталось по-русски. Это закрывает дыру, которую не видят
/// `loc_check` (он сверяет таблицу переводов) и скриншот одного окна: подпись можно собрать кодом,
/// привязать к данным (тогда `Loc.Apply` её не трогает) или вообще не занести в таблицу.
/// Журнал программы намеренно русский — строки журнала не проверяются (у элемента должен быть
/// AutomationId `LogList`/`Log` или тип ListBox с именами «журнал»).
/// </summary>
public static class LangAudit
{
    private static readonly System.Text.RegularExpressions.Regex Cyrillic =
        new("[А-Яа-яЁё]");

    public static async Task<string> RunAsync(Window main, Action<string> log)
    {
        var report = new StringBuilder();
        foreach (var lang in new[] { Loc.Ru, Loc.En, Loc.De })
        {
            Loc.Lang = lang;
            Boxes.Clear();          // геометрия сравнивается только внутри одного языка
            EnabledLook.Clear(); DisabledLook.Clear();
            var opened = new List<Window>();
            try
            {
                // те же окна, что человек открывает кнопками; аргументы — как в ручных флагах съёмки
                opened.Add(main);
                opened.Add(new ApkWindow(log));
                opened.Add(new DialArtWindow(log));
                opened.Add(new ShowOnScreenDialog(null, Array.Empty<PanelMediaFile>(), 1, _ => Task.CompletedTask));
                opened.Add(new SlotEditDialog(new SlotVm(1, SlotKindSetting.Clock, "", 10, 16, AssetDisposition.InCarousel)));
                opened.Add(new SlotEditDialog(new SlotVm(2, SlotKindSetting.Text, "caption", 10, 0, AssetDisposition.InCarousel)));
                opened.Add(new SlotEditDialog(new SlotVm(3, SlotKindSetting.Sensor, "ram.load", 10, 5, AssetDisposition.InCarousel)));
                opened.Add(new MediaEditorDialog(log));
                opened.Add(new ScreenPreviewWindow(log));
                opened.Add(new ColorPickerWindow(main, 0xFF2D95FF, Loc.Tr("Цвет кольца")));
            }
            catch (Exception ex)
            {
                report.AppendLine($"  СБОЙ открытия окон для {lang}: {ex.GetType().Name}: {ex.Message}");
            }

            foreach (var w in opened)
            {
                // главное окно переводит само обработчик `Loc.Changed` (он же перестраивает подписи,
                // собранные кодом). Второй `Loc.Apply` сверху только портит: для текстов, поставленных
                // кодом, в кэше `Originals` лежит устаревшая русская строка, и она возвращается назад
                // (замер 18.12 17:24: «слотов: 3 из 12» при том, что в живом окне «slots: 3 of 12»)
                if (ReferenceEquals(w, main)) { await Pump(w); continue; }
                try
                {
                    w.WindowStartupLocation = WindowStartupLocation.Manual;
                    w.Left = -20000; w.Top = 0;
                    w.Show();
                    Loc.Apply(w);
                    await Pump(w);
                }
                catch (Exception ex)
                {
                    report.AppendLine($"  {w.GetType().Name}: окно не открылось — {ex.Message}");
                }
            }

            var seenShared = new HashSet<string>();
            foreach (var w in opened)
            {
                if (ReferenceEquals(w, main)) { Audit(w, lang, report, seenShared); continue; }
                try { Audit(w, lang, report, seenShared); w.Close(); }
                catch { /* закрытие не важнее отчёта */ }
            }

            // второй заход — узкое окно (900×620): переключатели языка и темы в шапке должны
            // переноситься, а не налаживать друг на друга (человек: «там у тебя и с кнопками
            // косяки», 18.12 18:15). Геометрия сравнивается заново, текст — нет (уже проверен)
            Boxes.Clear();
            var savedW = main.Width; var savedH = main.Height;
            main.Width = 900; main.Height = 620;
            await Pump(main);
            AuditGeometryOnly(main, lang, report);
            main.Width = savedW; main.Height = savedH;
            ReportDisabledLook(report);

            // журнал: его окно-аудит раньше не проверял вовсе. Гоняем реальные пути, которые пишут
            // строки (сброс мин/макс, сохранение настроек, статус), даём циклу сеанса написать
            // кадровые строки, и ищем кириллицу в свежих строках (18.12 17:53 — журнал при
            // английском интерфейсе продолжал быть русским)
            if (lang != Loc.Ru && main is MainWindow mw)
            {
                var seenBefore = mw.DebugLogLines(int.MaxValue).Count;   // старые строки — на другом языке
                mw.ProbeLogsForAudit();
                await Task.Delay(3000);
                var fresh = mw.DebugLogLines(int.MaxValue);
                foreach (var line in fresh.Skip(seenBefore))
                {
                    var body = line.Length > 21 ? line[21..] : line;   // отрезаем «2026-12-18 17:59:12  »
                    if (Cyrillic.IsMatch(body)) report.AppendLine($"  {lang}: журнал: «{Shorten(body)}»");
                }
                log(Loc.T("langcheck {0}: свежих строк журнала проверено: {1}", lang, fresh.Count - seenBefore));
            }
        }
        return report.ToString();
    }

    /// <summary>Дать окну отрисоваться и привязкам примениться.</summary>
    private static async Task Pump(Window w)
    {
        w.UpdateLayout();
        await Task.Delay(350);
        w.UpdateLayout();
        await Task.Delay(120);
    }

    private static void Audit(Window w, string lang, StringBuilder report, HashSet<string>? seenShared = null)
    {
        var seen = seenShared ?? new HashSet<string>();
        void Visit(DependencyObject el, string path)
        {
            var kind = el.GetType().Name;
            // журнал намеренно русский во всех языках: у списка журнала имя LogList/LogBox/Log
            var name = (el as FrameworkElement)?.Name ?? "";
            if (name.StartsWith("Log") || name.Contains("LogList")) return;
            if (el is Window win) Describe(win.Title, $"Title", path);
            else if (el is TextBlock tb) Describe(tb.Text, kind, path);
            // кнопки проверяем ДО общей ветки ContentControl: Button тоже ContentControl, и
            // иначе проверки среза текста и выключенного состояния не запускались вовсе
            else if (el is System.Windows.Controls.Button btn && btn.Content is string label)
            {
                Describe(label, "Button", path);
                ClipCheck(btn, label, lang, report);
                BoxOf(btn, label, lang, report);
                StateOf(btn, label, lang, w, report);
            }
            else if (el is ContentControl cc && cc.Content is string cs) Describe(cs, kind, path);
            else if (el is System.Windows.Controls.GroupBox gb && gb.Header is string gh) Describe(gh, "GroupBox.Header", path);
            else if (el is System.Windows.Controls.Control ct && ct.ToolTip is string tt) Describe(tt, "ToolTip", path);
            else if (el is MenuItem mi && mi.Header is string mh) Describe(mh, "MenuItem.Header", path);

            var next = path + "/" + (name.Length > 0 ? name + ":" + kind : kind);
            var n = VisualTreeHelper.GetChildrenCount(el);
            for (int i = 0; i < n; i++) Visit(VisualTreeHelper.GetChild(el, i), next);
        }

        void Describe(string? text, string what, string path)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var t = text.Replace("\n", " ").Trim();
            if (t.Length < 2) return;
            // журнал намеренно русский: у списка журнала есть имя LogList/Log
            if (path.Contains("LogList") || path.Contains("Log/")) return;
            if (lang != Loc.Ru && !Cyrillic.IsMatch(t)) return;      // русский язык — проверять нечего
            if (lang == Loc.Ru) return;                              // для ru сверку делает loc_check
            if (!seen.Add(what + "|" + t)) return;
            report.AppendLine($"  {lang}: {w.GetType().Name} [{what}] «{Shorten(t)}»  ({Tail(path)})");
        }

        Visit(w, "");
    }

    private static string Tail(string path)
    {
        var parts = path.Split('/');
        return parts.Length <= 4 ? path : string.Join("/", parts[^4..]);
    }

    /// <summary>
    /// Срезанный текст в кнопке: перевод длиннее русского, и если кнопка не растягивается, буква
    /// обрывается на правом краю (так уже было с колонкой размера в списке картинок).
    /// </summary>
    private static void ClipCheck(System.Windows.Controls.Button btn, string label, string lang, StringBuilder report)
    {
        TextBlock text = null;
        var n = VisualTreeHelper.GetChildrenCount(btn);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(btn, i);
            if (child is ContentPresenter cp)
            {
                var m = VisualTreeHelper.GetChildrenCount(cp);
                for (int j = 0; j < m; j++)
                    if (VisualTreeHelper.GetChild(cp, j) is TextBlock tb) { text = tb; break; }
            }
            else if (child is TextBlock t2) text = t2;
            if (text is not null) break;
        }
        if (text is null) return;
        var pad = btn.Padding.Left + btn.Padding.Right;
        var have = btn.ActualWidth - pad - 2;                 // 2 px на рамку
        var want = text.DesiredSize.Width;
        if (want > have + 0.5)
            report.AppendLine($"  {lang}: кнопка «{Shorten(label)}» — тексту нужно {want:F0} px, " +
                              $"в кнопке {have:F0} px (окно {btn.GetType().Name})");
    }

    private static string Shorten(string s) => s.Length <= 110 ? s : s[..110] + "…";

    /// <summary>
    /// Геометрия кнопок: вылезла за край окна, наложилась на соседнюю, сжалась до нечитаемой.
    /// Текст переводом длиннее русского — вёрстка на глаз это не ловит (кнопки в шапке, ряды
    /// действий), а человек видит «косяки с кнопками».
    /// </summary>
    private static readonly Dictionary<string, List<(string Label, Rect Box)>> Boxes = new();

    /// <summary>
    /// Чем кнопка «выключена» отличается от включённой: цвет подложки и текста. Если отличие
    /// нулевое, человек жмёт на неактивную кнопку и решает, что программа не отвечает
    /// (18.12 18:22: выключенная акцентная кнопка становилась обычной серой включённой).
    /// </summary>
    private static readonly Dictionary<string, HashSet<string>> EnabledLook = new();
    private static readonly List<(string Tag, string Label, string Look)> DisabledLook = new();

    private static void StateOf(System.Windows.Controls.Button btn, string label, string lang, Window w, StringBuilder report)
    {
        var bg = (btn.Background as System.Windows.Media.SolidColorBrush)?.Color.ToString() ?? "null";
        var fg = (btn.Foreground as System.Windows.Media.SolidColorBrush)?.Color.ToString() ?? "null";
        // учитываем прозрачность подложки из шаблона: именно она теперь отличает выключенную
        // кнопку (Setter TargetName="b" Property="Opacity")
        var b = btn.Template?.FindName("b", btn) as System.Windows.Controls.Border;
        var opacity = (b?.Opacity ?? 1.0).ToString("0.##");
        var winBg = (w.Background as System.Windows.Media.SolidColorBrush)?.Color.ToString() ?? "";
        // цвет текста намеренно не сравниваем: именно «тот же фон, только текст бледнее» и есть
        // неразличимая кнопка (A/B 18.12 18:30: со старым стилем детектор молчал)
        var look = $"{bg}|{opacity}";
        // окно помечаем экземпляром: аудит открывает по три копии диалогов в одной точке, и без
        // этого кнопки сравнивались между копиями (ложные «перекрываются», замер 18.12 18:33)
        var tag = $"{lang}|{w.GetType().Name}#{w.GetHashCode():X}";
        if (!btn.IsEnabled && bg == winBg)
            DisabledLook.Add((tag, label + " — растворилась в фоне окна", look));
        if (btn.IsEnabled)
        {
            if (!EnabledLook.TryGetValue(tag, out var set)) EnabledLook[tag] = set = new HashSet<string>();
            set.Add(look);
        }
        else DisabledLook.Add((tag, label, look));
    }

    private static void ReportDisabledLook(StringBuilder report)
    {
        foreach (var (tag, label, look) in DisabledLook)
            if (EnabledLook.TryGetValue(tag, out var on) && on.Contains(look))
                report.AppendLine($"  {tag.Split('|')[0]}: выключенная кнопка «{Shorten(label)}» в окне " +
                                  $"{tag.Split('|')[1]} выглядит как включённая (фон и прозрачность {look})");
    }

    /// <summary>Обход только ради геометрии кнопок — текст уже проверен на широком окне.</summary>
    private static void AuditGeometryOnly(Window w, string lang, StringBuilder report)
    {
        void Walk(DependencyObject el)
        {
            if (el is System.Windows.Controls.Button b && b.Content is string label) BoxOf(b, label, lang, report);
            var n = VisualTreeHelper.GetChildrenCount(el);
            for (int i = 0; i < n; i++) Walk(VisualTreeHelper.GetChild(el, i));
        }
        Walk(w);
    }

    private static void BoxOf(System.Windows.Controls.Button btn, string label, string lang, StringBuilder report)
    {
        if (btn.ActualWidth < 1 || btn.ActualHeight < 1) return;
        DependencyObject anc = btn;
        bool scrollable = false;
        while (anc != null && anc is not Window) anc = VisualTreeHelper.GetParent(anc);
        for (DependencyObject up = btn; up != null && up is not Window; up = VisualTreeHelper.GetParent(up))
            if (up is System.Windows.Controls.ScrollViewer) { scrollable = true; break; }
        if (anc is not Window top) return;
        var p = btn.TranslatePoint(new System.Windows.Point(0, 0), top);
        var box = new Rect(p.X, p.Y, btn.ActualWidth, btn.ActualHeight);
        var w = top.ActualWidth; var h = top.ActualHeight;
        var tag = $"{lang}|{top.GetType().Name}#{top.GetHashCode():X}";
        if (!Boxes.TryGetValue(tag, out var list)) Boxes[tag] = list = new List<(string, Rect)>();
        // то, что внутри ScrollViewer, до край добирается прокруткой — это не дефект (замер
        // 18.12 18:21: обе колонки главного окна как раз прокручиваются)
        if (!scrollable && (box.Right > w + 0.5 || box.Bottom > h + 0.5 || box.X < -0.5 || box.Y < -0.5))
            report.AppendLine($"  {lang}: кнопка «{Shorten(label)}» вылезла за окно: {box.Width:F0}×{box.Height:F0} " +
                              $"в ({box.X:F0},{box.Y:F0}), окно {w:F0}×{h:F0} — окно {top.GetType().Name}");
        foreach (var (other, ob) in list)
        {
            var inter = Rect.Intersect(box, ob);
            if (inter.IsEmpty) continue;
            var area = inter.Width * inter.Height;
            if (area > 4)
                report.AppendLine($"  {lang}: кнопки «{Shorten(label)}» и «{Shorten(other)}» перекрываются на " +
                                  $"{area:F0} px² (окно {top.GetType().Name})");
        }
        list.Add((label, box));
    }
}
