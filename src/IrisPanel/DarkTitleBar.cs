using System.Runtime.InteropServices;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace IrisPanel.App;

/// <summary>
/// Тёмная полоса заголовка окна, как у донора (theme.py: DwmSetWindowAttribute 20).
/// Без неё окно с тёмной темой выглядит чужим: белая шапка на 20 пикселей портит всё сходство.
/// </summary>
public static class DarkTitleBar
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void Apply(Window window, bool dark = true)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int on = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
        }
        catch
        {
            // чисто косметика: не получилось — не роняем приложение
        }
    }

    /// <summary>
     /// Снимок самого окна в PNG (уровень `SHOT` для интерфейса): иначе проверка внешности возможна
    /// только глазами человека, а смотреть надо и агенту.
    /// </summary>
    public static bool SaveWindowPng(Window window, string path)
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(window);
            int w = Math.Max(1, (int)Math.Round(window.ActualWidth * dpi.DpiScaleX));
            int h = Math.Max(1, (int)Math.Round(window.ActualHeight * dpi.DpiScaleY));
            var rtb = new RenderTargetBitmap(w, h, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
            rtb.Render(window);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            enc.Save(fs);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Средняя яркость снимка окна (0..255). Нужна, чтобы проверять ЖИВУЮ смену темы машинно:
    /// скриншот экрана через DWM для этого не годится (в кадр попадает подложка рабочего стола,
    /// и тёмное окно давало 71% «светлых» пикселей — замер 18.12 16:27).
    /// </summary>
    public static double Luminance(Window window)
    {
        try
        {
            int w = Math.Max(1, (int)Math.Round(window.ActualWidth));
            int h = Math.Max(1, (int)Math.Round(window.ActualHeight));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(window);
            var px = new byte[w * h * 4];
            rtb.CopyPixels(px, w * 4, 0);
            long sum = 0; int n = 0;
            for (int i = 0; i + 3 < px.Length; i += 4 * 7)      // по сетке: скорость важнее точности
            {
                sum += (px[i] + px[i + 1] + px[i + 2]) / 3;
                n++;
            }
            return n == 0 ? -1 : (double)sum / n;
        }
        catch { return -1; }
    }
}
