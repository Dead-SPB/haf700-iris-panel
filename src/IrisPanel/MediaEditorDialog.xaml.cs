using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
// в проекте включён UseWindowsForms: эти типы иначе неоднозначны между WPF и WinForms
using ComboBox = System.Windows.Controls.ComboBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using Slider = System.Windows.Controls.Slider;
using CheckBox = System.Windows.Controls.CheckBox;
using System.Windows.Threading;
using IrisPanel.Core.Media;
using IrisPanel.Core.Tooling;

namespace IrisPanel.App;

/// <summary>
/// Отдельное окно редактора картинок и видео (просьба человека от 16.12: «редактор фоток сделай
/// в отдельное окно, всплывающее при нажатии на кнопку добавления фотки»). Показывает исходник и
/// то, как он ляжет на круглый экран, и только потом зовёт готовый конвейер импорта.
/// Фильтры строит FfmpegArgs — окно лишь собирает настройки и вызывает его же для предпросмотра,
/// иначе «как будет на экране» расходится с тем, что реально импортируется.
/// </summary>
public partial class MediaEditorDialog : Window
{
    private readonly Action<string> _log;
    private readonly DispatcherTimer _debounce;
    private string? _source;
    private string? _previewFile;
    private bool _busy;
    private bool _ready;
    private int _previewSeq;

    public MediaEditorDialog(Action<string> log)
    {
        InitializeComponent();
        _ready = true;
        _log = log;
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _debounce.Tick += async (_, _) =>
        {
            _debounce.Stop();
            await RenderPreviewAsync();
        };
        Closed += (_, _) => _debounce.Stop();
    }

    /// <summary>Файл, который будем импортировать.</summary>
    public string? SourcePath => _source;

    /// <summary>
    /// Флаги для команды импорта (ShowCommand). Окно не duplicated конвейер: оно передаёт настройки
    /// теми же флагами, которыми мы проверяли импорт из CLI.
    /// </summary>
    public List<string> Flags { get; } = new();

    private static string TagOf(ComboBox box) =>
        box.SelectedItem is ComboBoxItem { Tag: string t } ? t : "";

    // 300 с по умолчанию: короткий цикл статичной картинки = постоянное перезапускание плеера
    // панели, а это роняет MagicBox (замер 18.12 00:16, tombstone_08) — экран «мигает».
    private int Seconds => int.TryParse(TagOf(SecondsBox), out var s) ? s : 300;

    private void OnPickFile(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.Tr("Что показать на панели"),
            Filter = Loc.Tr("Картинки, gif и видео") + "|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.tif;*.tiff;*.gif;*.mp4;*.mov;*.avi;*.mkv|" +
                     Loc.Tr("Все файлы") + "|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) != true) return;
        LoadSource(dlg.FileName);
    }

    /// <summary>Загрузить файл без диалога — для флага `--editmedia <файл>` (проверка интерфейса).</summary>
    public void LoadFile(string path) => LoadSource(path);

    private void LoadSource(string path)
    {
        _source = path;
        PathBox.Text = path;
        ImportButton.IsEnabled = true;
        Status.Text = Loc.T("файл выбран: {0} — считаю предпросмотр…", Path.GetFileName(path));
        try
        {
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            OriginalImage.Source = bmp;
            NoOriginal.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            // для видео исходник как картинка не читается — это нормально, покажем только предпросмотр
            OriginalImage.Source = null;
            NoOriginal.Text = Loc.Tr("это видео: первый кадр покажу справа");
            NoOriginal.Visibility = Visibility.Visible;
            _log(Texts.Tr("редактор: исходное видео как картинка не читается — ") + ex.Message);
        }
        _ = RenderPreviewAsync();
    }

    private void OnStyleChanged(object sender, SelectionChangedEventArgs e) => SchedulePreview();
    private void OnMaskToggled(object sender, RoutedEventArgs e) => SchedulePreview();
    private void OnSliderChanged(object sender, RoutedEventArgs e)
    {
        // значения слайдеров применяются ещё во время InitializeComponent: тогда SliderValues и BgBox
        // ещё null, и окно падало с NullReferenceException прямо при открытии (crash.log 17:53)
        if (!_ready) return;
        SliderValues.Text = Loc.T("яркость {0} · контраст {1} · насыщенность {2}",
                                BrightSlider.Value.ToString("0.00"), ContrastSlider.Value.ToString("0.00"),
                                SatSlider.Value.ToString("0.00"));
        BgBox.IsEnabled = TagOf(FitBox) == "contain";
        SchedulePreview();
    }

    private void SchedulePreview()
    {
        if (_source is null) return;
        _debounce.Stop();
        _debounce.Start();
    }

    private void OnPreview(object sender, RoutedEventArgs e) => _ = RenderPreviewAsync();

    /// <summary>Один кадр PNG теми же фильтрами, что у настоящего импорта.</summary>
    private async Task RenderPreviewAsync()
    {
        if (_source is null) return;
        if (_busy) { SchedulePreview(); return; }

        var ff = Ffmpeg.Locate();
        if (ff is null)
        {
            PreviewState.Text = Loc.Tr("ffmpeg не найден — предпросмотр не построить");
            return;
        }

        _busy = true;
        var seq = ++_previewSeq;
        var fit = TagOf(FitBox) switch
        {
            "contain" => FitMode.Contain,
            "stretch" => FitMode.Stretch,
            _ => FitMode.Cover,
        };
        var rotate = int.TryParse(TagOf(RotateBox), out var deg) ? deg : 0;
        var bg = TagOf(BgBox);
        if (bg.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            bg = "0x" + bg[2..];

        var geometry = MaskBox.IsChecked == true ? Geometry() : null;
        _previewFile = Path.Combine(AppPaths.Logs, $"editor-preview-{DateTime.Now:HH-mm-ss}-{seq}.png");

        var req = new EncodeRequest(_source, _previewFile, fit, DurationSeconds: 1,
            LoopInput: IsStill(_source))
        {
            RotateDegrees = rotate,
            Brightness = BrightSlider.Value,
            Contrast = ContrastSlider.Value,
            Saturation = SatSlider.Value,
            BackgroundColor = bg,
            MaskCircle = geometry,
            SingleFrame = true,
        };

        try
        {
            PreviewState.Text = Loc.Tr("считаю кадр…");
            var res = await Ffmpeg.EncodeAsync(ff, FfmpegArgs.Build(req));
            if (!res.Ok || !File.Exists(_previewFile))
            {
                PreviewState.Text = Loc.Tr("предпросмотр не получился — подробности в журнале");
                _log(Texts.Tr("редактор: предпросмотр не собрался (код ") + res.ExitCode + "): " +
                     res.Output.Trim().Replace("\n", " | "));
                return;
            }
            var bmp = Load(_previewFile);
            if (bmp is null) { PreviewState.Text = Loc.Tr("кадр прочитаться не смог"); return; }
            ResultImage.Source = bmp;
            PreviewState.Text = Loc.T("480×480, {0}, поворот {1}°, маска {2}", fit, rotate,
                                    geometry is null ? Loc.Tr("нет") : Loc.Tr("да"));
            TrimPreviews();
        }
        catch (Exception ex)
        {
            PreviewState.Text = Loc.Tr("сбой предпросмотра: ") + ex.Message;
            _log(Texts.Tr("редактор: сбой предпросмотра — ") + ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    private static System.Windows.Media.Imaging.BitmapImage? Load(string png)
    {
        try
        {
            using var fs = new FileStream(png, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.StreamSource = fs;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    /// <summary>Геометрия круга: calibration.json рядом с EXE, иначе предварительная (240,240,r=240).</summary>
    private CircleGeometry Geometry()
    {
        var path = Path.Combine(AppPaths.Dir, Calibration.DefaultFileName);
        if (!File.Exists(path))
            return Calibration.Provisional().Geometry;
        try { return Calibration.Load(path).Geometry; }
        catch (Exception ex)
        {
            _log(Texts.Tr("редактор: calibration.json не читается (") + ex.Message + Texts.Tr(") — беру предварительный круг"));
            return Calibration.Provisional().Geometry;
        }
    }

    private static bool IsStill(string path) =>
        Path.GetExtension(path).ToLowerInvariant()
            is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".tif" or ".tiff";

    private static void TrimPreviews()
    {
        try
        {
            var old = Directory.GetFiles(Path.Combine(AppPaths.Logs), "editor-preview-*.png")
                .OrderByDescending(f => f).Skip(12);
            foreach (var f in old) { try { File.Delete(f); } catch { } }
        }
        catch { /* не критично */ }
    }

    private void OnImport(object sender, RoutedEventArgs e)
    {
        if (_source is null) return;
        Flags.Clear();
        Flags.AddRange(new[] { "--fit", TagOf(FitBox) });
        Flags.AddRange(new[] { "--seconds", Seconds.ToString() });
        Flags.AddRange(new[] { "--rotate", TagOf(RotateBox) });
        Flags.AddRange(new[] { "--brightness", BrightSlider.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        Flags.AddRange(new[] { "--contrast", ContrastSlider.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        Flags.AddRange(new[] { "--saturation", SatSlider.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        if (TagOf(FitBox) == "contain") Flags.AddRange(new[] { "--bg", TagOf(BgBox) });
        if (MaskBox.IsChecked == true) Flags.Add("--mask");
        DialogResult = true;
    }
}
