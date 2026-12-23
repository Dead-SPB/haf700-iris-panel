using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IrisPanel.Core.Media;
using IrisPanel.Core.Tooling;

namespace IrisPanel.App;

/// <summary>
/// Окно «Кольца и циферблат» (просьба человека от 16–17.12): список картинок, которые рисуют
/// кольцо, фон-диск, циферблат часов и стрелки внутри приложения панели, предпросмотр своей
/// картинки 480×480 с подгонкой под круг, и одна кнопка «пересобрать и поставить».
/// Путь тот же, что у палитры кольца: `tools/apk-patch/build.ps1 -Res` + `install.ps1`
/// (ресурсы не пересобираются, меняются только записи APK).
/// </summary>
public partial class DialArtWindow : Window
{
    private const string BaseApk = "artifacts/apk/app_pd12.apk";

    private sealed class Row
    {
        public Row(DialArt.Entry e) => E = e;
        public DialArt.Entry E { get; }
        public string Name => E.Name;
        // «Б», а не «байт»: колонка узкая, и «184 546 байт» не влезало — текст обрезался по правому
        // краю списка (снимок 18.12 16:07)
        public string SizeText => $"{E.Width}×{E.Height} · " +
            (Replaced ? Loc.Tr("своя") : Loc.T("{0} Б", E.Bytes.ToString("n0")));
        public bool Replaced { get; set; }

        /// <summary>Иначе в accessibility-дереве строки подписаны «DialArtWindow+Row»: в окно
        /// не попасть ни машинной проверкой, ни с клавиатуры (замер 17.12 20:09).</summary>
        public override string ToString() => E.Name;
    }

    private readonly Action<string> _log;
    private readonly ObservableCollection<string> _logLines = new();
    private readonly List<Row> _all = new();
    private readonly ObservableCollection<Row> _shown = new();

    /// <summary>Что подменяем: имя записи в APK → файл картинки на диске.</summary>
    private readonly Dictionary<string, string> _replacements = new();

    private Row? _current;
    private string? _sourceFile;
    private bool _ready;
    private bool _busy;
    private bool _refill;               // идёт пересборка списка (фильтр или отметка «заменена»)

    public DialArtWindow(Action<string> log)
    {
        _log = log;
        InitializeComponent();
        LogList.ItemsSource = _logLines;
        EntryList.ItemsSource = _shown;
        // единицы («Б») и «своя» — часть подписи строки, а её `Loc.Apply` не трогает: при смене
        // языка список перестраиваем (аудит `--langcheck`, 18.12 17:16)
        Loc.Changed += () => Dispatcher.Invoke(ApplyFilter);
        FilterBox.Text = "";
        _ready = true;
        LoadEntries();
        UpdateStatus();
    }

    private const int MaxLogLines = 200;

    private void Log(string line)
    {
        var stamped = $"{DateTime.Now:HH:mm:ss}  {line}";
        _logLines.Add(stamped);
        while (_logLines.Count > MaxLogLines) _logLines.RemoveAt(0);
        LogScroll.ScrollToEnd();
        _log(line);
    }

    private static string Root() => RingStyleApplier.Root;

    private void LoadEntries()
    {
        var apk = Path.Combine(Root(), BaseApk);
        if (!RingStyleApplier.Available() || !File.Exists(apk))
        {
            Status.Text = Loc.Tr("нет исходного набора рядом с программой — картинки меняются только в папке проекта");
            ApplyButton.IsEnabled = false;
            Log(Texts.Tr("стоковый APK не найден: ") + apk);
            return;
        }
        foreach (var e in DialArt.ListEntries(apk)) _all.Add(new Row(e));
        ApplyFilter();
        Log(Texts.T("картинок в APK, которые можно заменить: {0}", _all.Count));
    }

    private void OnFilter(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        var f = (FilterBox.Text ?? "").Trim();
        // список пересобирается целиком — без возврата выделения окно после каждой подгонки
        // сбрасывало строку и гасило кнопки (замер 17.12 20:15: «Убрать замену» стало неактивным)
        var keep = _current?.Name;
        _shown.Clear();
        foreach (var r in _all)
            if (f.Length == 0 || r.Name.Contains(f, StringComparison.OrdinalIgnoreCase)) _shown.Add(r);
        if (keep is not null)
        {
            var again = _shown.FirstOrDefault(r => r.Name == keep);
            _refill = true;
            try { if (again is not null) EntryList.SelectedItem = again; }
            finally { _refill = false; }
        }
        ListHint.Text = Loc.T("показано {0} из {1}; фильтр — по имени", _shown.Count, _all.Count);
    }

    private void OnPickEntry(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        var row = EntryList.SelectedItem as Row;
        if (row is null) return;          // на мгновение во время пересборки списка выделения нет
        _current = row;
        _sourceFile = _current is not null && _replacements.TryGetValue(_current.E.Path, out var f) ? f : null;
        PickButton.IsEnabled = _current is not null;
        ClearButton.IsEnabled = _sourceFile is not null;
        if (_refill) return;            // предпросмотр уже нарисован, текст перетирать нечем
        ShowCurrent();
        ShowPreview();
    }

    /// <summary>Картинка «как в прошивке» — прямо из стокового APK.</summary>
    private void ShowCurrent()
    {
        if (_current is null) { CurrentImage.Source = null; return; }
        var apk = Path.Combine(Root(), BaseApk);
        try
        {
            using var zip = ZipFile.OpenRead(apk);
            var entry = zip.GetEntry(_current.E.Path);
            if (entry is null) { CurrentImage.Source = null; return; }
            using var s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            CurrentImage.Source = FromBytes(ms.ToArray());
            PreviewState.Text = Loc.T("{0}: {1}×{2}, в APK {3:n0} байт",
                                      _current.Name, _current.E.Width, _current.E.Height, _current.E.Bytes);
        }
        catch (Exception ex)
        {
            Log(Texts.Tr("не прочитал картинку из APK: ") + ex.Message);
        }
    }

    private void OnPickFile(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
        Title = Loc.Tr("Какую картинку поставить вместо") + " " + _current.Name,
            Filter = Loc.Tr("Картинки") + "|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.tif;*.tiff|" + Loc.Tr("Все файлы") + "|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) != true) return;
        _sourceFile = dlg.FileName;
        ClearButton.IsEnabled = true;
        ShowPreview();
    }

    private void OnClearReplacement(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        _replacements.Remove(_current.E.Path);
        _sourceFile = null;
        ClearButton.IsEnabled = false;
        ShowPreview();
        UpdateStatus();
    }

    private void OnSettingsChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;                   // значения слайдеров приходят ещё в InitializeComponent
        ZoomValue.Text = ZoomSlider.Value.ToString("0.00");
        if (_sourceFile is not null) Render();
    }

    private void ShowPreview()
    {
        if (_sourceFile is null)
        {
            PreviewImage.Source = CurrentImage.Source;
            if (_current is not null)
                PreviewState.Text = Loc.T("{0}: замены нет — останется как в прошивке", _current.Name);
            return;
        }
        Render();
    }

    /// <summary>
    /// Рендер = ровно то, что уйдёт в APK: предпросмотр и файл считаются одним кодом (DialArt.Fit),
    /// иначе «как будет на экране» расходится с тем, что реально поставили.
    /// </summary>
    private void Render()
    {
        if (_current is null || _sourceFile is null) return;
        if (_busy) return;
        _busy = true;
        try
        {
            var geo = Geometry();
            int w = _current.E.Width, h = _current.E.Height;
            // WPF-битмапы (BitmapImage, RenderTargetBitmap, WriteableBitmap) привязаны к
            // потоку-владельцу: в Task.Run предпросмотр падал «Вызывающий поток не может получить
            // доступ к данному объекту» (замер 17.12 20:09, проклик окна accessibility-кликами).
            var png = DialArt.Fit(_sourceFile, w, h, geo, MaskBox.IsChecked == true, ZoomSlider.Value);
            var dir = Path.Combine(Root(), "artifacts", "dial-art");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, _current.Name + ".png");
            File.WriteAllBytes(file, png);
            _replacements[_current.E.Path] = file;
            _sourceFile = file;
            PreviewImage.Source = FromBytes(png);
            PreviewState.Text = Loc.T("{0}: своя картинка {1}×{2}, {3:n0} байт — сохранено {4}",
                                      _current.Name, w, h, png.Length, file);
            _current.Replaced = true;
            ApplyFilter();
            UpdateStatus();
        }
        catch (Exception ex)
        {
            PreviewState.Text = Loc.Tr("предпросмотр не получился") + ": " + ex.Message;
            Log(Texts.Tr("картинка не подогналась: ") + ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    private CircleGeometry Geometry()
    {
        var path = Path.Combine(AppPaths.Dir, Calibration.DefaultFileName);
        if (!File.Exists(path)) return Calibration.Provisional().Geometry;
        try { return Calibration.Load(path).Geometry; }
        catch (Exception ex)
        {
            Log(Texts.Tr("calibration.json не читается (") + ex.Message + Texts.Tr(") — беру предварительный круг"));
            return Calibration.Provisional().Geometry;
        }
    }

    private static BitmapImage? FromBytes(byte[] png)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(png);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    private void UpdateStatus()
    {
        Status.Text = _replacements.Count == 0
            ? Loc.Tr("замен нет — панель останется с штатными картинками")
            : Loc.T("подготовлено замен: {0} ({1})", _replacements.Count,
                    string.Join(", ", _replacements.Keys.Select(Path.GetFileNameWithoutExtension)));
        ApplyButton.IsEnabled = _replacements.Count > 0 && RingStyleApplier.Available();
    }

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        if (_busy || _replacements.Count == 0) return;
        _busy = true;
        ApplyButton.IsEnabled = false;
        try
        {
            var pairs = _replacements.Select(p => $"{p.Key}={Path.GetRelativePath(Root(), p.Value)}").ToList();
            Log(Texts.T("пересобираю APK с {0} заменами…", pairs.Count));
            var (ok, note) = await RingStyleApplier.ApplyPairsAsync(pairs, Log);
            Log(ok ? Texts.Tr("кольца и циферблат: ") + note : Texts.Tr("кольца и циферблат не применены: ") + note);
            Status.Text = ok ? Loc.Tr("готово: ") + note : Loc.Tr("не вышло: ") + note;
        }
        finally
        {
            _busy = false;
            UpdateStatus();
        }
    }

    private async void OnRestoreStock(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        RestoreButton.IsEnabled = false;
        try
        {
            Log(Texts.Tr("собираю APK без замен — картинки как в прошивке…"));
            var (ok, note) = await RingStyleApplier.ApplyPairsAsync(Array.Empty<string>(), Log);
            Log(ok ? note : Texts.Tr("не вышло: ") + note);
            Status.Text = ok ? Loc.Tr("готово: ") + note : Loc.Tr("не вышло: ") + note;
            if (ok)
            {
                _replacements.Clear();
                foreach (var r in _all) r.Replaced = false;
                ApplyFilter();
            }
        }
        finally
        {
            _busy = false;
            RestoreButton.IsEnabled = true;
            UpdateStatus();
        }
    }
}
