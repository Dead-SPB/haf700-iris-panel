namespace IrisPanel.Core.Media;

/// <summary>Режим вписывания в кадр панели (docs/MEDIA_PIPELINE.md §4).</summary>
public enum FitMode
{
    /// <summary>Zoom + center-crop: заполняет весь круг, без полос.</summary>
    Cover,
    /// <summary>Вся картинка целиком + подложка (цвет).</summary>
    Contain,
    /// <summary>Растянуть без сохранения пропорций.</summary>
    Stretch,
    /// <summary>Ручной кроп: панель задаёт crop-прямоугольник в исходнике (зум/панорама).</summary>
    Manual,
    /// <summary>Кадры уже отрендерены модулем CircleFit (PNG-последовательность) — ffmpeg только кодирует.</summary>
    PreRendered,
}

// Геометрия круга (CircleGeometry/Calibration/CircleFit) — в CircleFit.cs: там она теперь
// не только «предварительная догадка», а измеренная (EYE по фото) и с фильтрами маски (M5).

/// <summary>Рамка источника, которую надо взять (для FitMode.Manual), в пикселях исходника.</summary>
public sealed record CropRect(int X, int Y, int Width, int Height);

/// <summary>Что именно кодируем (чистое описание — без UI, без ffmpeg-строк).</summary>
public sealed record EncodeRequest(
    string Input,
    string Output,
    FitMode Fit = FitMode.Cover,
    int Size = 480,
    /// <summary>0 = брать fps из профиля (Native → 24, DonorBaseline → 25).</summary>
    int Fps = 0,
    /// <summary>Длительность ролика в секундах (для статики/GIF — сколько секунд крутить).</summary>
    int DurationSeconds = 10,
    /// <summary>Зацикливать вход (статика/GIF) — добавляет -loop 1.</summary>
    bool LoopInput = false,
    int? BitrateKbps = null,
    int Crf = 26,
    string? BackgroundColor = null,
    CropRect? ManualCrop = null,
    /// <summary>Профиль кодирования. По умолчанию — родной для прошивки (см. <see cref="EncodeProfile"/>).</summary>
    EncodeProfile Profile = EncodeProfile.Native,
    /// <summary>Дополнительные фильтры поверх (например запечённая маска круга от CircleFit).</summary>
    IReadOnlyList<string>? ExtraFilters = null,
    /// <summary>
    /// Запечь маску круга (всё вне радиуса — чёрный). Реализовано альфа-композитингом
    /// (`alphamerge` + `overlay` на чёрный фон), а НЕ `geq` в основной цепи: декодер панели
    /// (IjkPlayer) отвергает битстрим после `geq` в `-vf` — экран остаётся чёрным,
    /// в logcat `FFP_MSG_ERROR`/`Error (-10000,0)`. Замер 2026-12-14, уровни `TCP`+`SHOT`.
    /// </summary>
    CircleGeometry? MaskCircle = null,
    /// <summary>Маску по безопасному (внутреннему) радиусу — для текста и чисел.</summary>
    bool MaskSafeRadius = false,
    /// <summary>Поворот исходника: 0, 90, 180 или 270 по часовой. Делается ДО вписывания, иначе
    /// «Cover» срежет не ту часть кадра.</summary>
    int RotateDegrees = 0,
    /// <summary>Яркость в терминах ffmpeg eq: -1 (чернее) .. 1 (светлее), 0 = без изменения.</summary>
    double Brightness = 0,
    /// <summary>Контраст eq: 0 .. 2, 1 = без изменения.</summary>
    double Contrast = 1,
    /// <summary>Насыщенность eq: 0 (чб) .. 3, 1 = без изменения.</summary>
    double Saturation = 1,
    /// <summary>Один кадр PNG вместо ролика: предпросмотр в окне редактора. Фильтры при этом те же,
    /// что у настоящего импорта, — иначе «как будет на экране» врёт.</summary>
    bool SingleFrame = false)
{

    public static EncodeRequest ForStaticImage(string input, string output, int seconds = 12, FitMode fit = FitMode.Cover)
        => new(input, output, fit, DurationSeconds: seconds, LoopInput: true);

    public static EncodeRequest ForVideo(string input, string output, FitMode fit = FitMode.Cover)
        => new(input, output, fit);

    /// <summary>То же + запечённая маска круга по калибровке.</summary>
    public static EncodeRequest WithCircleMask(EncodeRequest r, CircleGeometry geometry, bool safeRadius = false)
        => r with { MaskCircle = geometry, MaskSafeRadius = safeRadius };
}

/// <summary>
/// Профиль кодирования под плеер панели.
/// <see cref="Native"/> — как закодированы РОДНЫЕ ролики самой прошивки: их распаковали из
/// /system/priv-app/app_pd12.apk (res/raw/start.mp4 = H.264 Main 480×480 24 fps SAR 1:1 628 Кбит/с,
/// sleep_video.mp4 = Main/24/236, shutdown.mp4 = High/24/130). Это лучший кандидат на «формат,
/// который плеер переваривает без падений» (уровень: файловый анализ APK, RESEARCH.md §9).
/// <see cref="DonorBaseline"/> — рецепт донора MasterPlus+ (baseline/25 fps); оставлен для
/// сравнительных замеров: именно на таких клипах наблюдали Native crash (Segmentation fault).
/// </summary>
public enum EncodeProfile
{
    Native,
    DonorBaseline,
}

/// <summary>
/// Сборка аргументов ffmpeg (docs/MEDIA_PIPELINE.md §2). Чистый модуль: фильтры не рождаются в UI,
/// всё покрыто юнит-тестами. Целевой кадр — 480×480, yuv420p, SAR 1:1, без звука.
/// </summary>
public static class FfmpegArgs
{
    public const int PanelSize = 480;
    /// <summary>Родной fps прошивки (start.mp4/sleep_video.mp4 = 24).</summary>
    public const int PanelFps = 24;
    /// <summary>Fps рецепта донора (baseline).</summary>
    public const int DonorFps = 25;
    /// <summary>Потолок битрейта: выше родных роликов прошивки (628 Кбит/с) не полезем.</summary>
    public const int NativeMaxKbps = 700;

    public static int FpsFor(EncodeProfile p) => p == EncodeProfile.Native ? PanelFps : DonorFps;
    public static string CodecProfile(EncodeProfile p) => p == EncodeProfile.Native ? "main" : "baseline";

    public static IReadOnlyList<string> Build(EncodeRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Input)) throw new ArgumentException("не указан вход", nameof(r));
        if (string.IsNullOrWhiteSpace(r.Output)) throw new ArgumentException("не указан выход", nameof(r));
        if (r.Size <= 0 || r.Size > 480)
            throw new ArgumentException($"размер {r.Size}: панель принимает 480 или меньше (DOC)");
        if (r.Fps is < 0 or > 60) throw new ArgumentException($"fps {r.Fps} вне разумного диапазона");
        int fps = r.Fps > 0 ? r.Fps : FpsFor(r.Profile);
        if (r.DurationSeconds is <= 0 or > 600) throw new ArgumentException($"длительность {r.DurationSeconds} с");
        if (r.RotateDegrees is not (0 or 90 or 180 or 270))
            throw new ArgumentException($"поворот {r.RotateDegrees}: только 0/90/180/270");
        if (r.Brightness is < -1 or > 1) throw new ArgumentException($"яркость {r.Brightness}: от -1 до 1");
        if (r.Contrast is < 0 or > 2) throw new ArgumentException($"контраст {r.Contrast}: от 0 до 2");
        if (r.Saturation is < 0 or > 3) throw new ArgumentException($"насыщенность {r.Saturation}: от 0 до 3");
        bool graded = r.Brightness != 0 || r.Contrast != 1 || r.Saturation != 1;

        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-nostdin" };

        if (r.LoopInput)
        {
            args.Add("-loop");
            args.Add("1");
        }

        args.Add("-i");
        args.Add(r.Input);

        // Маска круга — второй вход-источник: nullsrc + geq рисует белый круг на чёрном.
        // Дальше он становится альфа-каналом видео, а видео ложится на сплошной чёрный фон.
        bool masked = r.MaskCircle is not null;
        if (masked)
        {
            var g = r.MaskCircle!;
            double rad = r.MaskSafeRadius ? g.SafeRadius : g.Radius;
            string cx = Num(g.CenterX), cy = Num(g.CenterY), rr = Num(rad);
            if (g.CenterX <= 0 || g.CenterY <= 0 || rad <= 0 || rad > CircleGeometry.FrameSize)
                throw new ArgumentException($"маска вне кадра: центр ({cx};{cy}) r={rr}");
            args.AddRange(new[]
            {
                "-f", "lavfi", "-i",
                $"nullsrc=s={r.Size}x{r.Size}:r={fps}:d={r.DurationSeconds}," +
                $"geq=lum='if(lte(hypot(X-{cx}\\,Y-{cy})\\,{rr})\\,255\\,0)':cb=128:cr=128",
            });
        }

        // Длительность задаём на выходе: так одинаково работает и для зацикленной статики,
        // и для GIF (иначе бесконечный вход), и для видео (обрезка длинного).
        args.Add("-t");
        args.Add(r.DurationSeconds.ToString());

        var filters = new List<string>();

        // Поворот — самым первым: он меняет ориентацию исходника, кроп и вписывание идут после
        if (r.RotateDegrees == 90) filters.Add("transpose=1");
        else if (r.RotateDegrees == 180) filters.Add("transpose=1,transpose=1");
        else if (r.RotateDegrees == 270) filters.Add("transpose=2");

        if (r.ManualCrop is { } c)
        {
            if (c.Width <= 0 || c.Height <= 0) throw new ArgumentException("некорректный manual crop");
            filters.Add($"crop={c.Width}:{c.Height}:{c.X}:{c.Y}");
        }

        switch (r.Fit)
        {
            case FitMode.Cover:
                filters.Add($"scale={r.Size}:{r.Size}:force_original_aspect_ratio=increase");
                filters.Add($"crop={r.Size}:{r.Size}");
                break;
            case FitMode.Contain:
                filters.Add($"scale={r.Size}:{r.Size}:force_original_aspect_ratio=decrease");
                filters.Add($"pad={r.Size}:{r.Size}:(ow-iw)/2:(oh-ih)/2:color={r.BackgroundColor ?? "black"}");
                break;
            case FitMode.Stretch:
                filters.Add($"scale={r.Size}:{r.Size}");
                break;
            case FitMode.Manual:
                if (r.ManualCrop is null)
                    filters.Add($"scale={r.Size}:{r.Size}:force_original_aspect_ratio=increase");
                filters.Add($"crop={r.Size}:{r.Size}");
                break;
            case FitMode.PreRendered:
                // кадры уже нужного размера — только приводим fps
                break;
        }

        // Цветокоррекция — после вписывания (иначе eq трогает пиксели подложки) и до маски круга
        if (graded)
            filters.Add($"eq=brightness={Num(r.Brightness)}:contrast={Num(r.Contrast)}" +
                        $":saturation={Num(r.Saturation)}");

        foreach (var extra in r.ExtraFilters ?? Array.Empty<string>()) filters.Add(extra);
        filters.Add($"fps={fps}");

        if (!masked)
        {
            filters.Add("format=yuv420p");
            // SAR 1:1 как у родных роликов: иначе анаморфный источник панель может растянуть
            filters.Add("setsar=1:1");
            args.Add("-vf");
            args.Add(string.Join(",", filters));
        }
        else
        {
            // Порядок важен: сначала привести источник к rgba, потом маску в gray -> alphamerge,
            // и только затем композитинг на чёрный фон (иначе альфа не подхватится).
            var graph = new List<string>();
            if (filters.Count > 0) graph.Add($"[{0}:v]{string.Join(",", filters)},format=rgba,setsar=1:1[a]");
            else graph.Add($"[0:v]scale={r.Size}:{r.Size},format=rgba,setsar=1:1[a]");
            graph.Add("[1:v]format=gray[m]");
            graph.Add("[a][m]alphamerge[am]");
            graph.Add($"color=c=black:s={r.Size}x{r.Size}:r={fps}[bg]");
            graph.Add("[bg][am]overlay=format=auto:shortest=1,format=yuv420p,setsar=1:1[out]");
            args.Add("-filter_complex");
            args.Add(string.Join(";", graph));
            args.Add("-map");
            args.Add("[out]");
        }

        if (r.SingleFrame)
        {
            // Предпросмотр: один PNG, без H.264 и без контейнера — нужен за долю секунды.
            args.AddRange(new[] { "-frames:v", "1", "-an", r.Output });
            return args;
        }

        args.AddRange(new[]
        {
            "-c:v", "libx264",
            "-profile:v", CodecProfile(r.Profile),
            "-level", "3.0",
            "-pix_fmt", "yuv420p",
            "-r", fps.ToString(),
            "-bf", "0",                  // без B-кадров: держим один переменный фактор между профилями
            "-g", (fps * 2).ToString(), // GOP 2 с — на M4-бисектинге размер GOP на падения не влиял
        });

        if (r.BitrateKbps is { } kbps)
        {
            args.AddRange(new[] { "-b:v", $"{kbps}k", "-maxrate", $"{kbps}k", "-bufsize", $"{kbps * 2}k" });
        }
        else
        {
            args.AddRange(new[] { "-crf", r.Crf.ToString() });
            if (r.Profile == EncodeProfile.Native)
            {
                // потолок как у родных роликов прошивки (≤628 Кбит/с) — меньше нагрузка на декодер
                args.AddRange(new[] { "-maxrate", $"{NativeMaxKbps}k", "-bufsize", $"{NativeMaxKbps * 2}k" });
            }
        }

        args.AddRange(new[] { "-an", "-movflags", "+faststart", r.Output });
        return args;
    }

    /// <summary>Одна строка для логов/CLI (без экранирования — для чтения человеком).</summary>
    public static string ToCommandLine(IReadOnlyList<string> args) =>
        "ffmpeg " + string.Join(' ', args.Select(a => a.Contains(' ') ? "\"" + a + "\"" : a));

    private static string Num(double v) =>
        Math.Round(v, 3).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
}
