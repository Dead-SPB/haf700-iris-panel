using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Windows;                       // Rect (в проекте включён WinForms — иначе неоднозначно)
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IrisPanel.Core.Media;

namespace IrisPanel.App;

/// <summary>
/// Кольца и циферблат панели — это КАРТИНКИ внутри приложения MagicBox, а не код и не кадр
/// (RESEARCH §11, docs/HARDWARE_NOTES.md 2026-12-16: дуга = вращаемое полотно `dial_bg_*`,
/// видимое сквозь окно в маске `*_dial`; часы = `dial` + `dial_min_N`/`dial_hr_N`).
/// Класс перечисляет заменяемые картинки стокового APK и подгоняет свою под нужный размер,
/// а дальше работает тот же путь, что и палитра кольца: `tools/apk-patch/build.ps1 -Res` +
/// `install.ps1`. Никакого второго конвейера.
/// </summary>
public static class DialArt
{
    /// <summary>Заменяемые картинки: что за что отвечает — в подсказке окна.</summary>
    private static readonly Regex Allowed = new(
        @"^res/mipmap-(mdpi|hdpi|xhdpi)(-v\d+)?/" +
        @"(dial|dial_bg_\d+|dial_min_\d+|dial_hr_\d+|line_\d+|(temp|ghz|fan|apm|ping)_dial|" +
        @"logo|mic_on|mic_off|use_\d+_\d+|demo_\d+)\.png$");

    public sealed record Entry(string Name, string Path, int Width, int Height, int Bytes);

    /// <summary>Список картинок, которые можно заменить, из стокового APK.</summary>
    public static IReadOnlyList<Entry> ListEntries(string apkPath)
    {
        var list = new List<Entry>();
        if (!File.Exists(apkPath)) return list;
        using var zip = ZipFile.OpenRead(apkPath);
        foreach (var e in zip.Entries)
        {
            if (!Allowed.IsMatch(e.FullName)) continue;
            var (w, h) = PngSize(e);
            if (w <= 0) continue;
            list.Add(new Entry(NameOf(e.FullName), e.FullName, w, h, (int)e.Length));
        }
        // dial_bg_1..7, dial, *_dial, стрелки — по алфавиту, но крупные смысловые группы первыми
        return list.OrderBy(e => Group(e.Name)).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static int Group(string name) => name switch
    {
        "dial" => 0,
        "logo" => 1,
        "mic_on" or "mic_off" => 2,
        _ when name.StartsWith("dial_bg") => 3,
        _ when name.EndsWith("_dial") => 4,
        _ when name.StartsWith("dial_min") => 5,
        _ when name.StartsWith("dial_hr") => 6,
        _ when name.StartsWith("line_") => 7,
        _ when name.StartsWith("use_") => 8,
        _ => 9,
    };

    private static string NameOf(string entryPath) =>
        Path.GetFileNameWithoutExtension(entryPath);

    /// <summary>Размер PNG прямо из zip (IHDR), без распаковки дерева.</summary>
    private static (int W, int H) PngSize(ZipArchiveEntry e)
    {
        var buf = new byte[24];
        try
        {
            using var s = e.Open();
            int read = 0;
            while (read < buf.Length)
            {
                int n = s.Read(buf, read, buf.Length - read);
                if (n <= 0) break;
                read += n;
            }
            if (read < 24 || buf[1] != 'P' || buf[2] != 'N' || buf[3] != 'G') return (0, 0);
            return ((buf[16] << 24) | (buf[17] << 16) | (buf[18] << 8) | buf[19],
                    (buf[20] << 24) | (buf[21] << 16) | (buf[22] << 8) | buf[23]);
        }
        catch (IOException) { return (0, 0); }
    }

    /// <summary>
    /// Подогнать свою картинку под размер записи APK: cover (заполнить, обрезать) + опционально
    /// круговая маска (за кругом — чёрный, как в прошивке). Один и тот же рендер идёт и в
    /// предпросмотр, и в файл, который ляжет в APK.
    /// </summary>
    public static byte[] Fit(string sourcePath, int width, int height, CircleGeometry geo,
                             bool mask, double zoom = 1.0, int panX = 0, int panY = 0)
    {
        var src = new BitmapImage();
        src.BeginInit();
        src.CacheOption = BitmapCacheOption.OnLoad;
        // относительный путь (из флага --dialfit, например) Uri не принимает
        src.UriSource = new Uri(System.IO.Path.GetFullPath(sourcePath));
        src.EndInit();
        src.Freeze();

        double iw = src.PixelWidth, ih = src.PixelHeight;
        if (iw <= 0 || ih <= 0) throw new InvalidOperationException("картинка не читается: " + sourcePath);

        double scale = Math.Max(width / iw, height / ih) * Math.Clamp(zoom, 0.1, 10);
        double dw = iw * scale, dh = ih * scale;

        var vis = new DrawingVisual();
        using (var dc = vis.RenderOpen())
        {
            dc.DrawRectangle(System.Windows.Media.Brushes.Black, null, new Rect(0, 0, width, height));
            dc.DrawImage(src, new Rect((width - dw) / 2 + panX, (height - dh) / 2 + panY, dw, dh));
        }
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(vis);

        if (!mask) return Png(rtb);

        // маска: радиус из calibration.json (или предварительный 240), за кругом — чёрный
        var conv = new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        var px = new byte[w * h * 4];
        conv.CopyPixels(px, w * 4, 0);
        double cx = geo.CenterX, cy = geo.CenterY, r = geo.Radius;
        double kx = (double)w / 480, ky = (double)h / 480;     // геометрия размечена для кадра 480×480
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                double dx = x / kx - cx, dy = y / ky - cy;
                if (Math.Sqrt(dx * dx + dy * dy) > r)
                {
                    int i = (y * w + x) * 4;
                    px[i] = 0; px[i + 1] = 0; px[i + 2] = 0; px[i + 3] = 255;
                }
            }
        }
        var wb = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        wb.WritePixels(new System.Windows.Int32Rect(0, 0, w, h), px, w * 4, 0);
        return Png(wb);
    }

    private static byte[] Png(BitmapSource src)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }
}
