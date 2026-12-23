using System.IO;
using System.Windows;
using System.Windows.Threading;
using IrisPanel.Core.Tooling;

namespace IrisPanel.App;

/// <summary>
/// Отдельное окно «что сейчас на экране» (просьба человека от 16.12: вместо постоянной плитки
/// «Экран сейчас» — кнопка, которая открывает кадр). Так главное окно не тратит ~430 пикселей
/// на предпросмотр, а сам кадр виден крупнее (436 px против 256) и adb не дёргается, когда
/// предпросмотр не нужен.
/// </summary>
public partial class ScreenPreviewWindow : Window
{
    private readonly Action<string> _log;
    private readonly DispatcherTimer _timer;
    private bool _busy;

    public ScreenPreviewWindow(Action<string> log)
    {
        InitializeComponent();
        _log = log;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _timer.Tick += async (_, _) =>
        {
            if (!_busy) await RefreshAsync();
        };
        _timer.Start();
        Loaded += async (_, _) => await RefreshAsync();
        Closed += (_, _) => _timer.Stop();
    }

    private async Task RefreshAsync()
    {
        _busy = true;
        var path = Adb.Locate();
        if (path is null)
        {
            Caption.Text = Loc.Tr("adb не найден — экран не показать");
            _busy = false;
            return;
        }

        var file = Path.Combine(AppPaths.Dir, "logs", $"screen-{DateTime.Now:HH-mm-ss}.png");
        try
        {
            var res = await new Adb(path).ScreencapAsync(file);
            if (!res.Ok || !File.Exists(file))
            {
                Caption.Text = Loc.T("снимок не получился: {0}", res.Output.Trim());
                return;
            }

            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.StreamSource = fs;
            bmp.EndInit();
            bmp.Freeze();
            PreviewImage.Source = bmp;
            Caption.Text = Loc.T("экран панели в {0}", DateTime.Now.ToString("HH:mm:ss"));
        }
        catch (Exception ex)
        {
            Caption.Text = Loc.T("снимок: сбой — {0}", ex.Message);
            _log(Texts.Tr("снимок экрана: ") + ex.Message);
        }
        finally
        {
            _busy = false;
            Trim();
        }
    }

    /// <summary>Кадров в logs\ не должно накопиться на гигабайты за сутки: держим последние 40.</summary>
    private static void Trim()
    {
        try
        {
            var dir = Path.Combine(AppPaths.Dir, "logs");
            var old = Directory.GetFiles(dir, "screen-*.png").OrderByDescending(f => f).Skip(40);
            foreach (var f in old) { try { File.Delete(f); } catch { /* файл открыт другим просмотром */ } }
        }
        catch { /* не критично */ }
    }

    private async void OnSnapshot(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        await RefreshAsync();
    }

    private void OnToggleAuto(object sender, RoutedEventArgs e)
    {
        if (_timer.IsEnabled)
        {
            _timer.Stop();
            AutoButton.Content = Loc.Tr("обновлять каждые 8 с");
        }
        else
        {
            _timer.Start();
            AutoButton.Content = Loc.Tr("пауза");
        }
    }
}
