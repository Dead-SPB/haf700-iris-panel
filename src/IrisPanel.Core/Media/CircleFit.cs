using System.Globalization;
using System.Text;
using System.Text.Json;

namespace IrisPanel.Core.Media;

/// <summary>
/// Геометрия видимого круга панели (M5). Единицы — пиксели кадра 480×480 (то, что видно по `screencap`).
/// Важное ограничение, установленное 2026-12-13: <c>screencap</c> читает прямоугольный фреймбуфер,
/// поэтому край СТЕКЛА по нему не измеряется вообще — его меряют только по фото (уровень `EYE`)
/// или по картинке с паттерном. См. docs/MEDIA_PIPELINE.md §4, docs/HARDWARE_NOTES.md.
/// </summary>
public sealed record CircleGeometry(
    double CenterX,
    double CenterY,
    double Radius,
    double SafeMargin = 12,
    double RotationOffsetDeg = 0,
    string Source = "unspecified",
    string? Note = null)
{
    public const int FrameSize = 480;

    /// <summary>Предварительная геометрия: видимая область = вписанная окружность кадра
    /// (центр 240,240, r≈240, углы не видны) — измерено по фото паттерна, уровень `EYE`
    /// (evidence/2026-12-13_M5_calibration-provisional.json). Диск, который рисует само
    /// приложение, — r=234 (`SHOT`), то есть на 6 px внутри стекла.</summary>
    public static CircleGeometry Provisional { get; } =
        new(240, 240, 240, SafeMargin: 12, Source: "photo-pattern EYE 2026-12-13",
            Note: "радиус стекла 240 = вписанная окружность; диск приложения 234; safe 12 px");

    public double SafeRadius => Math.Max(1, Radius - SafeMargin);
    public bool IsSane => Radius > 40 && Radius <= FrameSize / 2.0 + 8 &&
                          CenterX > 0 && CenterY > 0 && CenterX < FrameSize && CenterY < FrameSize;

    /// <summary>Лежит ли точка внутри безопасной области (для раскладки текста/цифр).</summary>
    public bool IsInsideSafe(double x, double y) => MathHypot(x - CenterX, y - CenterY) <= SafeRadius;

    /// <summary>Максимальный прямоугольник, вписанный в безопасный круг (для превью и текста).</summary>
    public (int X, int Y, int W, int H) SafeBox()
    {
        var side = (int)Math.Floor(SafeRadius * Math.Sqrt(2));
        var x = (int)Math.Round(CenterX - side / 2.0);
        var y = (int)Math.Round(CenterY - side / 2.0);
        return (x, y, side, side);
    }

    private static double MathHypot(double a, double b) => Math.Sqrt(a * a + b * b);
}

/// <summary>Калибровка, которую приложение читает/пишет рядом с EXE (calibration.json).</summary>
public sealed record Calibration(CircleGeometry Geometry, DateTimeOffset TakenAt, string Evidence)
{
    public const string DefaultFileName = "calibration.json";

    public static Calibration Provisional() => new(CircleGeometry.Provisional, DateTimeOffset.Now,
        "evidence/2026-12-13_M5_calibration-provisional.json (фото паттерна, уровень EYE)");

    public static Calibration Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        double Get(string name, double def) =>
            root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : def;
        var g = new CircleGeometry(
            Get("center_x", 240), Get("center_y", 240), Get("radius", 240),
            Get("safe_margin", 12), Get("rotation_offset_deg", 0),
            root.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()! : "calibration.json",
            root.TryGetProperty("note", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null);
        var taken = root.TryGetProperty("taken_at", out var t) && t.TryGetDateTimeOffset(out var to) ? to : DateTimeOffset.Now;
        var ev = root.TryGetProperty("evidence", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString()! : "";
        return new Calibration(g, taken, ev);
    }

    public void Save(string path)
    {
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(new
        {
            comment = "Геометрия видимого круга IRIS. Меняется командой `IrisCli calibrate`. Края круга " +
                      "по screencap не видны (фреймбуфер прямоугольный) — значение получает из фото " +
                      "с тест-паттерном (tools/calibration_pattern.py + tools/measure_photo_circle.py).",
            center_x = Geometry.CenterX,
            center_y = Geometry.CenterY,
            radius = Geometry.Radius,
            safe_margin = Geometry.SafeMargin,
            rotation_offset_deg = Geometry.RotationOffsetDeg,
            app_dark_disc_radius = 234.0,
            frame = new[] { CircleGeometry.FrameSize, CircleGeometry.FrameSize },
            source = Geometry.Source,
            note = Geometry.Note,
            taken_at = TakenAt.ToString("O"),
            evidence = Evidence,
        }, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
        File.WriteAllText(path, json, new UTF8Encoding(false));
    }
}

/// <summary>
/// Чистая геометрия M5: подгонка окружности по точкам (метод Каса) и сборка ffmpeg-фильтра
/// «запечь маску круга». Никакого UI и никакого железа — всё покрыто тестами.
/// </summary>
public static class CircleFit
{
    public sealed record Fit(double CenterX, double CenterY, double Radius, double RmsPx, int Points);

    /// <summary>
    /// Подгонка окружности по набору точек (минимизация algebraic distance, затем RMS по радиусу).
    /// Используется для замера края по фото и для проверки результата на screencap.
    /// </summary>
    public static Fit FromPoints(IEnumerable<(double X, double Y)> pts)
    {
        var p = pts as (double X, double Y)[] ?? pts.ToArray();
        if (p.Length < 3) throw new ArgumentException("нужно минимум 3 точки", nameof(p));

        // Kasa: x²+y² + D·x + E·y + F = 0. Нормальные уравнения AᵀA·[D,E,F]ᵀ = Aᵀb, A=[x,y,1],
        // b = −(x²+y²). Центр = (−D/2, −E/2), r = sqrt(D²/4 + E²/4 − F).
        double sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0, sxxy = 0, sxyy = 0, sxxx = 0, syyy = 0;
        foreach (var (x, y) in p)
        {
            double x2 = x * x, y2 = y * y;
            sx += x; sy += y;
            sxx += x2; syy += y2; sxy += x * y;
            sxxx += x2 * x; syyy += y2 * y;
            sxxy += x2 * y; sxyy += x * y2;
        }
        int n = p.Length;

        var a = new[,]
        {
            { sxx, sxy, sx },
            { sxy, syy, sy },
            { sx,  sy,  n  },
        };
        var b = new[]
        {
            -(sxxx + sxyy),
            -(sxxy + syyy),
            -(sxx + syy),
        };

        var sol = Solve3x3(a, b);           // D, E, F
        double cx = -sol[0] / 2, cy = -sol[1] / 2;
        double r2 = cx * cx + cy * cy - sol[2];
        double r = Math.Sqrt(Math.Max(r2, 0));

        double acc = 0;
        foreach (var (x, y) in p)
        {
            var d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - r;
            acc += d * d;
        }
        return new Fit(cx, cy, r, Math.Sqrt(acc / n), n);
    }

    private static double[] Solve3x3(double[,] m, double[] v)
    {
        for (int col = 0; col < 3; col++)
        {
            int piv = col;
            for (int rr = col + 1; rr < 3; rr++)
                if (Math.Abs(m[rr, col]) > Math.Abs(m[piv, col])) piv = rr;
            if (Math.Abs(m[piv, col]) < 1e-9) throw new InvalidOperationException("матрица вырождена — точки на прямой?");
            if (piv != col)
            {
                for (int cc = 0; cc < 3; cc++) (m[col, cc], m[piv, cc]) = (m[piv, cc], m[col, cc]);
                (v[col], v[piv]) = (v[piv], v[col]);
            }
            for (int rr = col + 1; rr < 3; rr++)
            {
                double f = m[rr, col] / m[col, col];
                for (int cc = col; cc < 3; cc++) m[rr, cc] -= f * m[col, cc];
                v[rr] -= f * v[col];
            }
        }
        var x = new double[3];
        for (int i = 2; i >= 0; i--)
        {
            double s = v[i];
            for (int j = i + 1; j < 3; j++) s -= m[i, j] * x[j];
            x[i] = s / m[i, i];
        }
        return x;
    }

    /// <summary>
    /// Старая попытка запечь маску через `geq` внутри `-vf`. Оставлена только для локальных
    /// проверок геометрии: **декодер панели такой битстрим не играет** (2026-12-14: чёрный экран,
    /// `IJKMEDIA: FFP_MSG_ERROR`, `Error (-10000,0)`), хотя ffmpeg сам его декодирует нормально.
    /// Правильный путь — `EncodeRequest.MaskCircle` (alphamerge + overlay), см. FfmpegArgs.Build.
    /// </summary>
    public static IReadOnlyList<string> MaskFilters(CircleGeometry g, bool roundSafe = false)
    {
        if (!g.IsSane) throw new ArgumentException($"геометрия нерелевантна: {g}", nameof(g));
        double r = roundSafe ? g.SafeRadius : g.Radius;
        string cx = Num(g.CenterX), cy = Num(g.CenterY), rr = Num(r);

        // hypot(X-cx,Y-cy) <= r ? оставить пиксель : 0 (чёрный). Запятые внутри выражения экранируются.
        string Cond = $"lte(hypot(X-{cx}\\,Y-{cy})\\,{rr})";
        return new[]
        {
            $"format=rgb24",
            $"geq=r='if({Cond}\\,r(X,Y)\\,0)':g='if({Cond}\\,g(X,Y)\\,0)':b='if({Cond}\\,b(X,Y)\\,0')",
            "format=yuv420p",
        };
    }

    /// <summary>Маска «безопасной зоны»: всё, что ближе к краю, тоже гасится (для текста/цифр).</summary>
    public static IReadOnlyList<string> SafeMaskFilters(CircleGeometry g) => MaskFilters(g, roundSafe: true);

    /// <summary>Рамка-обводка для отладочного паттерна: окружность радиуса r тонкой линией.</summary>
    public static string DebugRingFilter(CircleGeometry g, string color = "yellow", int thickness = 2)
    {
        double r = g.Radius;
        string cx = Num(g.CenterX), cy = Num(g.CenterY);
        string inner = Num(r - thickness), outer = Num(r);
        string cond = $"between(hypot(X-{cx}\\,Y-{cy})\\,{inner}\\,{outer})";
        return $"geq=r='if({cond}\\,255\\,r(X,Y))':g='if({cond}\\,255\\,g(X,Y))':b='if({cond}\\,0\\,b(X,Y))'";
    }

    private static string Num(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);
}
