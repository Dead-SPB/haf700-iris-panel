using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Windows.Media.Imaging;
using IrisPanel.Core.Tooling;

namespace IrisPanel.App;

/// <summary>
/// Применение выбранной палитры кольца и фона. Панель рисует их картинками внутри своего приложения
/// (docs/HARDWARE_NOTES.md, 2026-12-16: дуга = вращаемое полотно `dial_bg_*`, видимое сквозь окно
/// в маске `*_dial`), поэтому «сменить цвет» здесь = сгенерировать PNG, подменить его в APK и
/// поставить APK на панель. Никакого второго конвейера: сборка идёт тем же `tools/apk-patch/build.ps1`.
/// </summary>
public static class RingStyleApplier
{
    private const string BaseApk = "artifacts/apk/app_pd12.apk";
    private const string CanvasEntryFormat = "res/mipmap-mdpi-v4/dial_bg_{0}.png";
    private static readonly int[] CanvasIndexes = { 1, 2, 3, 4, 5, 6, 7 };

    /// <summary>Кадры, у которых фон-диск в центре (use_1_3, demo_2 …).</summary>
    private static readonly System.Text.RegularExpressions.Regex BgFrameRegex =
        new(@"res/mipmap-mdpi-v4/(use_\d+_\d+|demo_\d+)\.png$");

    /// <summary>Радиус «диска» в долях ширины: дальше начинается кольцевая зона дуги.</summary>
    private const double DiscRadius = 0.34;
    // Маска = ЧЁРНЫЙ квадрат с прозрачным окном-кольцом (замер по пикселям из APK, 16.12:
    // 93% пикселей a=255 чёрные, кольцо a=0). Значит «цвет фона» — это и есть цвет маски;
    // окно кольца не трогаем. dial/logo/mic_on не красим: это циферблат часов и логотип.
    // Часы рисует диск картинкой `dial`, экран текста — `logo` (шестиугольник), экран
    // микрофона — `mic_on`/`mic_off`. Окно-фигура в них прозрачное, поэтому красим целиком:
    // прозрачные пиксели — это окно, оно и так не тронется (замечание человека 17.12 17:45).
    private static readonly string[] MaskEntries =
    {
        "res/mipmap-mdpi-v4/dial.png",
        "res/mipmap-mdpi-v4/logo.png",
        "res/mipmap-mdpi-v4/mic_on.png",
        "res/mipmap-mdpi-v4/mic_off.png",
        "res/mipmap-mdpi-v4/temp_dial.png",
        "res/mipmap-mdpi-v4/ghz_dial.png",
        "res/mipmap-mdpi-v4/fan_dial.png",
        "res/mipmap-mdpi-v4/apm_dial.png",
        "res/mipmap-mdpi-v4/ping_dial.png",
    };

    /// <summary>
    /// Семейство циферблата часов. Чёрный круг на экране часов рисует НЕ кадр и НЕ
    /// `TimeView.setBgColor`: зонд 17.12 19:07 (`IrisCli raw-frame 16 --bgstate 0 --bgcolor FF00FF00`
    /// и `--bgstate 1/3`, снимки evidence/2026-12-17_CLK_*.py + разбор artifacts/clk_probe.py) дал
    /// разницу только в узком кольце r≈200 px, а чёрный диск r<170 px остался. По картам стокового
    /// APK (artifacts/apk_maps.py) этот диск — картинка `dial_min_1..60` (сплошной чёрный круг со
    /// стрелкой), поверх неё `dial_hr_*`. Поэтому красим именно эти файлы.
    /// Светлые пиксели (деления, стрелки) не трогаем, иначе циферблат станет однотонным.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex DialFamily =
        new(@"^res/mipmap-mdpi-v4/(dial_min_\d+|dial_hr_\d+|line_\d+)\.png$");

    public static bool Available() =>
        File.Exists(Path.Combine(AppPaths.Dir, "tools", "apk-patch", "build.ps1")) ||
        File.Exists(Path.Combine(ProjectRoot(), "tools", "apk-patch", "build.ps1"));

    private static string ProjectRoot()
    {
        var dir = new DirectoryInfo(AppPaths.Dir);
        for (int i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "IrisPanel.sln"))) return dir.FullName;
        }
        return AppPaths.Dir;
    }

    /// <summary>Корень проекта (рядом с ним лежат tools/apk-patch и artifacts/apk).</summary>
    public static string Root => ProjectRoot();

    /// <summary>Полотно для дуги: сплошной цвет, два цвета, радуга, сектор со срезом.
    /// Если задан `stencilPng` (оригинал из APK), палитра умножается на его яркость: форма и
    /// тёмные зоны остаются штатные, меняется только цвет. Без этого полотно заливает весь
    /// квадрат — на стекле это выглядело как «экран поломал» (фото человека 17.12 23:13).</summary>
    public static byte[] MakeCanvas(string style, uint colorA, uint colorB, int size,
                                    byte[]? stencilPng = null)
    {
        var wb = new WriteableBitmap(size, size, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
        var px = new byte[size * size * 4];
        double cx = size / 2.0, cy = size / 2.0;
        (byte r, byte g, byte b) A = Split(colorA), B = Split(colorB);
        var relief = Relief(stencilPng, size);
        // Почему так (замеры 17.12 23:13–23:25, фото человека «экран поломал»): `dial_bg_N` — это
        // фон-мойринг под числами, а не кольцо. Стоковый `dial_bg_1` тёмный (средняя яркость 73,
        // peak всего 112, ярких пикселей 15%). Радуга «по всему квадрату» давала 87% ярких —
        // пёстрое пятно вместо цифр. Умножение на рельеф либо глушило цвет (0% ярких), либо
        // разводило его по всему диску (46–52%). Замена оттенка при штатной яркости даёт
        // распределение остаётся штатным, а цвет появляется только там, где у прошивки светло.

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                (byte r, byte g, byte b) c;
                switch (style)
                {
                    case "solid":
                        c = A;
                        break;
                    case "sector":
                        {
                            // КЛИН С ЧЁРНЫМ РАЗРЫВОМ.look как сломанное кольцо: полотно вращается,
                            // и разрыв бегает по кругу (замечание человека 16.12). Поэтому здесь
                            // полный круг без разрыва, но с плавным затемнением — «шкала» читается
                            // по яркости, а не по дырке.
                            double ang = (Math.Atan2(y - cy, x - cx) * 180 / Math.PI + 360) % 360;
                            double t2 = ang / 360.0;
                            (byte r, byte g, byte b) base2 = Lerp(A, B, t2);
                            double fade = 0.45 + 0.55 * (1 - Math.Abs(Math.Sin(Math.PI * t2)));
                            c = ((byte)Math.Round(base2.r * fade), (byte)Math.Round(base2.g * fade),
                                 (byte)Math.Round(base2.b * fade));
                            break;
                        }
                    case "rainbow":
                        {
                            double ang = (Math.Atan2(y - cy, x - cx) * 180 / Math.PI + 360) % 360;
                            c = Hsv(ang, 1.0, 1.0);
                            break;
                        }
                    default:   // gradient
                        c = Lerp(A, B, (x + y) / (2.0 * (size - 1)));
                        break;
                }
                int o = (y * size + x) * 4;
                if (relief is not null)
                {
                    int p = o / 4;
                    // Берём ОТТЕНОК из палитры, а ЯРКОСТЬ — из оригинала: тогда распределение
                    // яркости кадра остаётся штатным (диск тёмный там, где он и был тёмный),
                    // меняются только цвета. Проверка: `python tools/canvas_cmp.py`.
                    double want = relief.Value.lum[p] / 255.0;
                    double have = (c.r * 299 + c.g * 587 + c.b * 114) / 255000.0;
                    double k = have > 1e-4 ? want / have : 0.0;
                    int r1 = (int)Math.Clamp((int)Math.Round(c.r * k), 0, 255);
                    int g1 = (int)Math.Clamp((int)Math.Round(c.g * k), 0, 255);
                    int b1 = (int)Math.Clamp((int)Math.Round(c.b * k), 0, 255);
                    // Оттенок не всегда может вытянуть яркость оригинала (синий упирается в 255),
                    // поэтому недостающую яркость добираем равной прибавкой по каналам: 17.12 23:28
                    // без этого `dial_bg_5` (штатный белый, 255) становился 152 — экран тусклее сток.
                    int haveLum = (r1 * 299 + g1 * 587 + b1 * 114) / 1000;
                    int add = (int)Math.Round(want * 255) - haveLum;
                    if (add > 0)
                    {
                        r1 = Math.Min(255, r1 + add);
                        g1 = Math.Min(255, g1 + add);
                        b1 = Math.Min(255, b1 + add);
                    }
                    c = ((byte)r1, (byte)g1, (byte)b1);
                }
                px[o] = c.b; px[o + 1] = c.g; px[o + 2] = c.r; px[o + 3] = 255;
            }
        }
        wb.WritePixels(new System.Windows.Int32Rect(0, 0, size, size), px, size * 4, 0);
        return Png(wb);
    }

    /// <summary>Яркостный рельеф оригинала (по одному байту на пиксель). null, если оригинала
    /// нет или его размер не совпадает с полотном — тогда палитра ложится на весь квадрат.</summary>
    private static (byte[] lum, byte[] px)? Relief(byte[]? originalPng, int size)
    {
        if (originalPng is null) return null;
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = new MemoryStream(originalPng);
            img.EndInit();
            var conv = new FormatConvertedBitmap(img, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            if (conv.PixelWidth != size || conv.PixelHeight != size) return null;
            var px = new byte[size * size * 4];
            conv.CopyPixels(px, size * 4, 0);
            var lum = new byte[size * size];
            for (int k = 0; k < lum.Length; k++)
            {
                int o = k * 4;
                lum[k] = (byte)((px[o] * 114 + px[o + 1] * 587 + px[o + 2] * 299) / 1000);
            }
            return (lum, px);
        }
        catch { return null; }
    }

    /// <summary>
    /// Маска-«шайба»: меняем цвет тёмного диска, окно-кольцо (прозрачные пиксели) не трогаем.
    /// Полупрозрачный диск = сквозь фон будет видно полотно кольца.
    /// </summary>
    public static byte[] TintMask(byte[] maskPng, uint color, byte alpha, bool fillDisc = false,
                                  bool keepLight = false, int keepEdgePx = 0,
                                  bool tintOpaque = true, bool[]? keepPixels = null) =>
        TintDisc(maskPng, color, alpha, 9.0, fillDisc, keepLight, keepEdgePx, tintOpaque, keepPixels);

    /// <summary>
    /// Перекрашивает пиксели маски/кадра в color с альфой alpha, но только внутри радиуса
    /// radiusFrac·W от центра (окно кольца и сама дуга не трогаются).
    /// ВАЖНО: снимок экрана панели слой маски НЕ показывает (17.12: после покраски маски в красный
    /// кадр был байт-в-байт прежний) — проверять можно только фотографией корпуса.
    /// </summary>
    public static byte[] TintDisc(byte[] png, uint color, byte alpha, double radiusFrac,
                                  bool fillDisc = false, bool keepLight = false, int keepEdgePx = 0,
                                  bool tintOpaque = true, bool[]? keepPixels = null)
    {
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = new MemoryStream(png);
        img.EndInit();
        var src = new FormatConvertedBitmap(img, System.Windows.Media.PixelFormats.Bgra32, null, 0);
        int w = src.PixelWidth, h = src.PixelHeight;
        var px = new byte[w * h * 4];
        src.CopyPixels(px, w * 4, 0);
        // ВАЖНО (16.12, 20:15): снимок экрана панели НЕ показывает слой маски — два разных
        // состояния дали байт-в-байт одинаковый кадр, а человек глазами видит красный фон.
        // Значит и цвет, и альфу маски менять можно, но проверять этотолько глазами человека.
        (byte r, byte g, byte b) c = Split(color);
        double cx = w / 2.0, cy = h / 2.0, rmax = w * radiusFrac;
        // 17.12 19:52: когда семейство циферблата покрасили целиком в цвет фона, экран часов
        // стал пустым зелёным кругом — деления, цифры и стрелки слились с фоном (SHOT:
        // evidence/2026-12-17_AFTER_install_clock.png против …_CLK_p1_bgstate3.png).
        // Значит красить надо только «тело» фигуры, а тонкие штрихи оставлять: расстояние до
        // прозрачного пикселя меньше keepEdgePx = штрих (стрелка, цифра, деление, край).
        bool[]? stroke = keepEdgePx > 0 ? StrokeMask(px, w, h, keepEdgePx) : null;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                bool inside = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) <= rmax;
                if (inside && fillDisc)
                {
                    // заполняем и прозрачное нутро (часы): иначе там видно вращаемое полотно
                    if (px[i + 3] != 0 && !tintOpaque) continue;    // рамку обода не трогаем вовсе
                    if (color != 0) { px[i] = c.b; px[i + 1] = c.g; px[i + 2] = c.r; }
                    px[i + 3] = alpha;
                    continue;
                }
                if (px[i + 3] == 0) continue;                       // прозрачное окно — не трогаем
                if (!inside) continue;
                if (!tintOpaque) continue;
                if (keepPixels is not null && keepPixels[y * w + x]) continue;
                if (keepLight)
                {
                    // светлое (деления циферблата, стрелки) оставляем как есть: иначе от циферблата
                    // останется однотонное пятно
                    int luma = (px[i] * 114 + px[i + 1] * 587 + px[i + 2] * 299) / 1000;
                    if (luma > 120) continue;
                }
                if (stroke is not null && stroke[y * w + x]) continue;
                if (color != 0) { px[i] = c.b; px[i + 1] = c.g; px[i + 2] = c.r; }
                px[i + 3] = alpha;
            }
        }
        var wb = new WriteableBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
        wb.WritePixels(new System.Windows.Int32Rect(0, 0, w, h), px, w * 4, 0);
        return Png(wb);
    }

    private static byte[] Png(WriteableBitmap wb)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(wb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// Полный цикл: вытащить оригинальные картинки из стокового APK, сгенерировать новые,
    /// пересобрать APK (`build.ps1 -Res`) и поставить его (`install.ps1`).
    /// </summary>
    public static async Task<(bool Ok, string Note)> ApplyAsync(RingLook look, Action<string> log,
        CancellationToken ct = default, bool install = true)
    {
        var root = ProjectRoot();
        var build = Path.Combine(root, "tools", "apk-patch", "build.ps1");
        var installScript = Path.Combine(root, "tools", "apk-patch", "install.ps1");
        var baseApk = Path.Combine(root, BaseApk);
        if (!File.Exists(build) || !File.Exists(installScript) || !File.Exists(baseApk))
        {
            const string miss = "нет исходного набора (tools/apk-patch и артефакты рядом с программой) — " +
                                "цвет кольца и фона можно поменять только там, где собран проект";
            log(miss);
            return (false, miss);
        }
        if (!look.IsCustom)
        {
            log(Texts.Tr("палитра как в прошивке — менять нечего"));
            return (false, "как в прошивке");
        }

        // 1) оригиналы из APK (нужны размеры и маска-шайба)
        var outDir = Path.Combine(root, "artifacts", "rings", "out");
        Directory.CreateDirectory(outDir);
        var res = new List<string>();
        using (var zip = ZipFile.OpenRead(baseApk))
        {
            foreach (var i in (look.Style == "stock" ? Array.Empty<int>() : CanvasIndexes))
            {
                var entryName = string.Format(CanvasEntryFormat, i);
                var entry = zip.GetEntry(entryName);
                if (entry is null) continue;
                int size = SizeOf(entry);
                // 17.12 23:13, фото человека (уровень EYE): `dial_bg_N` — фон-мойринг под числами,
                // а не само кольцо. Стоковый `dial_bg_1` тёмный (средняя яркость 73, ярких пикселей
                // 15%), наша радуга по всему квадрату давала 87% ярких — диск становился пёстрым,
                // цифры нечитаемы. Поэтому полотно строим по яркостному рельефу оригинала.
                byte[] original;
                using (var s = entry.Open())
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    original = ms.ToArray();
                }
                var png = MakeCanvas(look.Style, look.ColorA, look.ColorB, size, original);
                var file = Path.Combine(outDir, $"canvas-{i}.png");
                File.WriteAllBytes(file, png);
                res.Add($"{entryName}={Path.GetRelativePath(root, file)}");
            }

            if (look.BackgroundAlpha != 0)
            {
                // Две семьи экранов (фото-зонд 17.12, уровень EYE):
                //  · температура/частоты/вентиляторы — диск рисует маска *_dial, красим её целиком;
                //  · проценты (CPU %, RAM, …) — диск рисует кадр use_N_M, причём та же группа рисует
                //    и дугу. У них красим ТОЛЬКО центр (радиус 0.34·W), кольцевая зона остаётся штатной.
                var bgEntries = MaskEntries.Concat(
                    zip.Entries.Where(e => BgFrameRegex.IsMatch(e.FullName)).Select(e => e.FullName))
                    // диск циферблата часов (чёрный круг) — это dial_min_*/dial_hr_*/line_*:
                    // без них экран часов остаётся чёрным при любом выборе фона (зонд 17.12 19:07)
                    .Concat(zip.Entries.Where(e => DialFamily.IsMatch(e.FullName)).Select(e => e.FullName))
                    .ToArray();
                foreach (var entryName in bgEntries)
                {
                    var entry = zip.GetEntry(entryName);
                    if (entry is null) continue;
                    byte[] original;
                    using (var s = entry.Open())
                    using (var ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        original = ms.ToArray();
                    }
                    // У часов (`dial`) внутренняя область в картинке прозрачная — там вообще нет
                    // пикселей, поэтому фон надо ЗАПОЛНИТЬ, иначе в центре видно полотно (17.12 17:47).
                    var fill = entryName.EndsWith("/dial.png", System.StringComparison.OrdinalIgnoreCase);
                    // Разбор 17.12 19:52–20:00 (снимки …_AFTER_install_clock.png, …_B2_clock.png и
                    // исходник artifacts/stock_dial_on_green.png): `dial` — это обод, в котором
                    // цифры и деления ВЫРЕЗАНЫ (дырки), а `dial_min_*` — диск со стрелкой. Если
                    // красить обод, цифры исчезают; если красить диск целиком, исчезает стрелка.
                    bool frame = fill;
                    bool minute = entryName.Contains("/dial_min_", System.StringComparison.OrdinalIgnoreCase);
                    if (entryName.Contains("/dial_hr_", System.StringComparison.OrdinalIgnoreCase))
                        continue;                       // часовая стрелка: закрасим — её не станет
                    var png = BgFrameRegex.IsMatch(entryName)
                        ? TintDisc(original, look.BackgroundColor, look.BackgroundAlpha, DiscRadius, fill)
                        : frame
                            ? TintMask(original, look.BackgroundColor, look.BackgroundAlpha,
                                       fillDisc: true, tintOpaque: false)
                            : TintMask(original, look.BackgroundColor, look.BackgroundAlpha,
                                       fillDisc: fill, keepLight: minute,
                                       keepPixels: minute ? MinuteHandMask(zip) : null);
                    var file = Path.Combine(outDir, Path.GetFileName(entryName));
                    File.WriteAllBytes(file, png);
                    res.Add($"{entryName}={Path.GetRelativePath(root, file)}");
                }
            }
        }
        if (res.Count == 0)
        {
            log(Texts.Tr("в стоковом APK не нашёл картинок кольца — менять нечего"));
            return (false, "нет записей");
        }

        // циферблат часов — это 130 файлов: полная строка имён тонула в журнале
        log(Texts.T("картинки сгенерированы: {0} шт — ", res.Count) +
            string.Join(", ", res.Take(6).Select(r => Path.GetFileNameWithoutExtension(r.Split('=')[0]))) +
            (res.Count > 6 ? " …" : ""));

        // 2) пересобрать APK
        var buildOut = await RunPwsh(build, await ResArgsAsync(root, res, log, ct), log, ct);
        if (buildOut != 0) return (false, "сборка APK не вышла (код " + buildOut + ")");

        // 3) поставить на панель
        if (!install)
        {
            log(Texts.Tr("сборка готова, установка НЕ запрошена: artifacts/apk-work/app_pd12.iris.apk"));
            return (true, "APK собран (не установлен)");
        }
        var installOut = await RunPwsh(installScript, "", log, ct);
        if (installOut != 0) return (false, "установка не завершилась (код " + installOut + ")");
        return (true, "кольцо и фон обновлены на панели");
    }

    /// <summary>
    /// Тот же цикл «подменить картинки → пересобрать APK → поставить», но со списком пар
    /// «имя-в-apk=файл» напрямую: так работает окно «Кольца и циферблат» (просьба человека 17.12).
    /// Пустой список = собрать как в прошивке (возврат к стоковым картинкам).
    /// </summary>
    public static async Task<(bool Ok, string Note)> ApplyPairsAsync(IReadOnlyList<string> pairs,
        Action<string> log, CancellationToken ct = default)
    {
        var root = ProjectRoot();
        var build = Path.Combine(root, "tools", "apk-patch", "build.ps1");
        var install = Path.Combine(root, "tools", "apk-patch", "install.ps1");
        if (!File.Exists(build) || !File.Exists(install))
        {
            const string miss = "нет исходного набора (tools/apk-patch рядом с программой) — " +
                                "картинки кольца можно менять только там, где собран проект";
            log(miss);
            return (false, miss);
        }
        var code = await RunPwsh(build, await ResArgsAsync(root, pairs, log, ct), log, ct);
        if (code != 0) return (false, "сборка APK не вышла (код " + code + ")");
        code = await RunPwsh(install, "", log, ct);
        if (code != 0) return (false, "установка не завершилась (код " + code + ")");
        return (true, pairs.Count == 0 ? "картинки возвращены как в прошивке"
                                       : $"подменено картинок: {pairs.Count}");
    }

    private static int SizeOf(ZipArchiveEntry entry)
    {
        using var s = entry.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        var bytes = ms.ToArray();
        // PNG: ширина/высота в IHDR (смещение 16 и 20)
        if (bytes.Length > 24 && bytes[1] == 'P' && bytes[2] == 'N' && bytes[3] == 'G')
            return (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
        return 480;
    }

    /// <summary>
    /// Запуск ps1 из GUI-процесса. Важно: RedirectStandardOutput (= труба) в связке
    /// powershell → java ломается («Невозможно запустить документ в среде конвертера», java.exe),
    /// поэтому вывод перенаправляем в файл средствами cmd, а не трубой.
    /// </summary>
    private static async Task<int> RunPwsh(string script, string args, Action<string> log, CancellationToken ct)
    {
        var logFile = Path.Combine(Path.GetTempPath(), "iris-ring-" + Path.GetFileNameWithoutExtension(script) + ".log");
        // старый лог дочерней программы хуже, чем его отсутствие: если команда не запустилась,
        // в журнал уехало бы прошлое содержание и «сборка не вышла (код 1)» выглядело бы как
        // успех с продолжением (17.12 19:24)
        try { File.Delete(logFile); } catch (IOException) { }
        var psi = new ProcessStartInfo("cmd.exe",
            "/c \"\"powershell\" -NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" " + args +
            " > \"" + logFile + "\" 2>&1\"")
        {
            WorkingDirectory = ProjectRoot(),
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        log(Texts.Tr("запускаю ") + Path.GetFileName(script) + "…");
        using var p = Process.Start(psi)!;
        await p.WaitForExitAsync(ct);
        try
        {
            var text = await File.ReadAllTextAsync(logFile, ct);
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length is > 0 and < 300) log("   " + line);
            }
        }
        catch (IOException) { /* лог дочерней программы не важнее её кода выхода */ }
        return p.ExitCode;
    }

    /// <summary>
    /// Аргумент со списком подмен для build.ps1: короткий кладём в строку, длинный — файлом.
    /// cmd.exe режет командную строку на ~8 КБ, а циферблат часов — это 130 картинок (~11 КБ):
    /// без файла сборка умирала, даже не начавшись.
    /// </summary>
    private static async Task<string> ResArgsAsync(string root, IReadOnlyList<string> pairs,
        Action<string> log, CancellationToken ct)
    {
        if (pairs.Count == 0) return "";
        var joined = string.Join(",", pairs);
        if (joined.Length <= 1500) return $"-Res \"{joined}\"";
        var listFile = Path.Combine(root, "artifacts", "apk-work", "res-pairs.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(listFile)!);
        await File.WriteAllTextAsync(listFile, string.Join("\n", pairs), new System.Text.UTF8Encoding(false), ct);
        log(Texts.T("подмен: {0} шт, строка {1} символов — передаю списком через файл", pairs.Count, joined.Length));
        return "-ResFile \"artifacts/apk-work/res-pairs.txt\"";
    }

    private static (byte r, byte g, byte b) Split(uint argb) =>
        ((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    /// <summary>
    /// Маска «тонких штрихов»: пиксель помечается, если рядом (манхэттенов радиус r) есть
    /// прозрачный пиксель или пиксель сильно другой яркости. Так при перекраске циферблата
    /// остаются стрелки, цифры и деления, а заливается только тело фигуры (диск).
    /// Считается за два separable-прохода (мин/макс по окну), а не перебором по квадрату.
    /// </summary>
    /// <summary>
    /// Маска минутной стрелки: чем отличаются два штатных снимка `dial_min_N`, отстоящих на
    /// 30 минут. Диск у них одинаковый, разнятся только стрелка и метка минуты — их и не красим.
    /// Маска расширена на 2 px, чтобы не съесть антиалиасинг края.
    /// </summary>
    private static bool[]? MinuteHandMask(ZipArchive zip)
    {
        var ea = zip.GetEntry("res/mipmap-mdpi-v4/dial_min_1.png");
        var eb = zip.GetEntry("res/mipmap-mdpi-v4/dial_min_31.png");
        if (ea is null || eb is null) return null;
        var a = Decode(ea);
        var b = Decode(eb);
        if (a is null || b is null || a.Value.w != b.Value.w || a.Value.h != b.Value.h) return null;
        int w = a.Value.w, h = a.Value.h;
        var diff = new bool[w * h];
        for (int k = 0; k < w * h; k++)
        {
            int i = k * 4;
            int d = Math.Abs(a.Value.px[i] - b.Value.px[i]) + Math.Abs(a.Value.px[i + 1] - b.Value.px[i + 1])
                  + Math.Abs(a.Value.px[i + 2] - b.Value.px[i + 2]) + Math.Abs(a.Value.px[i + 3] - b.Value.px[i + 3]);
            diff[k] = d > 40;
        }
        var grown = new bool[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                if (!diff[y * w + x]) continue;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int yy = y + dy, xx = x + dx;
                        if (yy < 0 || yy >= h || xx < 0 || xx >= w) continue;
                        grown[yy * w + xx] = true;
                    }
            }
        return grown;
    }

    /// <summary>Запись APK → BGRA + размеры (null, если это не PNG).</summary>
    private static (int w, int h, byte[] px)? Decode(ZipArchiveEntry entry)
    {
        byte[] bytes;
        using (var s = entry.Open())
        using (var ms = new MemoryStream())
        {
            s.CopyTo(ms);
            bytes = ms.ToArray();
        }
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = new MemoryStream(bytes);
        img.EndInit();
        var conv = new FormatConvertedBitmap(img, System.Windows.Media.PixelFormats.Bgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        var px = new byte[w * h * 4];
        conv.CopyPixels(px, w * 4, 0);
        return (w, h, px);
    }

    private static bool[] StrokeMask(byte[] bgra, int w, int h, int radius)
    {
        int r = Math.Max(1, radius * Math.Max(w, h) / 480);      // 480 — эталонный кадр панели
        var lum = new byte[w * h];
        var alphaEmpty = new bool[w * h];
        for (int k = 0; k < w * h; k++)
        {
            int i = k * 4;
            lum[k] = (byte)((bgra[i] * 114 + bgra[i + 1] * 587 + bgra[i + 2] * 299) / 1000);
            alphaEmpty[k] = bgra[i + 3] < 8;
        }

        // расстояние до ближайшего прозрачного пикселя (манхэттенское, два прохода)
        var dist = new int[w * h];
        int big = w + h + 2;
        for (int k = 0; k < dist.Length; k++) dist[k] = alphaEmpty[k] ? 0 : big;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                if (dist[idx] == 0) continue;
                int best = dist[idx];
                if (x > 0) best = Math.Min(best, dist[idx - 1] + 1);
                if (y > 0) best = Math.Min(best, dist[idx - w] + 1);
                dist[idx] = best;
            }
        for (int y = h - 1; y >= 0; y--)
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                if (dist[idx] == 0) continue;
                int best = dist[idx];
                if (x + 1 < w) best = Math.Min(best, dist[idx + 1] + 1);
                if (y + 1 < h) best = Math.Min(best, dist[idx + w] + 1);
                dist[idx] = best;
            }

        // разброс яркости в окне: separable min/max (горизонталь, потом вертикаль)
        var rowMin = new int[w * h];
        var rowMax = new int[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int mn = 255, mx = 0;
                for (int dx = -r; dx <= r; dx++)
                {
                    int xx = x + dx;
                    if (xx < 0 || xx >= w) continue;
                    int v = lum[y * w + xx];
                    if (v < mn) mn = v;
                    if (v > mx) mx = v;
                }
                rowMin[y * w + x] = mn;
                rowMax[y * w + x] = mx;
            }
        }
        var edge = new bool[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                if (dist[idx] <= r) { edge[idx] = true; continue; }
                int mn = 255, mx = 0;
                for (int dy = -r; dy <= r; dy++)
                {
                    int yy = y + dy;
                    if (yy < 0 || yy >= h) continue;
                    int v0 = rowMin[yy * w + x], v1 = rowMax[yy * w + x];
                    if (v0 < mn) mn = v0;
                    if (v1 > mx) mx = v1;
                }
                if (mx - mn > 90) edge[idx] = true;
            }
        }
        return edge;
    }

    private static (byte r, byte g, byte b) Lerp((byte r, byte g, byte b) a, (byte r, byte g, byte b) b2, double t) =>
        ((byte)Math.Round(a.r + (b2.r - a.r) * t), (byte)Math.Round(a.g + (b2.g - a.g) * t),
         (byte)Math.Round(a.b + (b2.b - a.b) * t));

    private static (byte r, byte g, byte b) Hsv(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = v - c, r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; } else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; } else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; } else { r = c; b = x; }
        return ((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}
