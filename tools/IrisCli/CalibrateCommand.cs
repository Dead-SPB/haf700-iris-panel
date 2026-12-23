using System.Globalization;
using System.Text.Json;
using IrisPanel.Core.Media;
using IrisPanel.Core.Tooling;

namespace IrisCli;

/// <summary>
/// M5 — калибровка круга и проверка маски. Ключевой факт (2026-12-13): край СТЕКЛА по `screencap`
/// не измеряется — фреймбуфер прямоугольный. Поэтому измерение края делается по фото с тест-паттерном
/// (tools/calibration_pattern.py → человек фотографирует → tools/measure_photo_circle.py), а `calibrate`
/// собирает из этого `calibration.json` и умеет показывать/проверять запечённую маску на панели.
/// </summary>
public static class CalibrateCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var o = Options.Parse(args);
        var r = new Report();
        r.Line($"IrisCli calibrate — этап M5, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        CircleGeometry? geo = null;
        string evidence = "";

        // 1. явные числа от человека (самый честный путь: он прочитал паттерн на стекле)
        var set = o.Rest.Where(s => s.StartsWith("set:", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
        var setArgs = (o.Get("set") ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
        if (setArgs.Length >= 3 &&
            double.TryParse(setArgs[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var cx) &&
            double.TryParse(setArgs[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var cy) &&
            double.TryParse(setArgs[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var rad))
        {
            geo = new CircleGeometry(cx, cy, rad,
                SafeMargin: o.GetInt("safe", 12),
                Source: "ручной ввод по фото паттерна (--set)");
            evidence = "--set " + string.Join(" ", setArgs);
            r.Section("1. геометрия из ручного ввода");
            r.Kv("центр", $"{cx};{cy}");
            r.Kv("радиус", rad);
            r.Kv("safe_margin", geo.SafeMargin);
        }

        // 2. разбор замера по фото (tools/measure_photo_circle.py --json …)
        if (geo is null && o.Get("from-json") is string mj && File.Exists(mj))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(mj));
            var root = doc.RootElement;
            double D(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN;
            var glassR = D("glass_radius_frame_px");
            var c = root.TryGetProperty("disc_center_photo", out var cp) && cp.ValueKind == JsonValueKind.Array
                ? new[] { cp[0].GetDouble(), cp[1].GetDouble() } : new[] { double.NaN, double.NaN };
            var scale = D("frame_px_per_photo_px");
            r.Section("1. геометрия из замера фото");
            r.Kv("файл", Path.GetFullPath(mj));
            if (!double.IsNaN(glassR))
            {
                // центр в пикселях кадра: смещение центра яркого пятна по фото пересчитывается масштабом
                double ccx = double.IsNaN(c[0]) || double.IsNaN(scale) ? 240 : c[0] * scale;
                double ccy = double.IsNaN(c[1]) || double.IsNaN(scale) ? 240 : c[1] * scale;
                geo = new CircleGeometry(Math.Round(ccx, 1), Math.Round(ccy, 1), Math.Round(glassR, 1),
                    SafeMargin: o.GetInt("safe", 12), Source: "замер по фото (measure_photo_circle.py)");
                evidence = mj;
                r.Kv("радиус в пикселях кадра", glassR);
                r.Kv("центр (пересчёт)", $"{ccx:F1};{ccy:F1}");
            }
            else r.Note("в файле нет glass_radius_frame_px — обнови tools/measure_photo_circle.py");
        }

        geo ??= CircleGeometry.Provisional;
        if (!geo.IsSane)
        {
            r.Note($"геометрия выглядит подозрительно: {geo}");
            return 2;
        }

        r.Section("2. итоговая геометрия");
        r.Kv("центр", $"{geo.CenterX};{geo.CenterY}");
        r.Kv("радиус стекла", geo.Radius);
        r.Kv("безопасный радиус", geo.SafeRadius);
        var box = geo.SafeBox();
        r.Kv("вписанный квадрат safe", $"{box.W}×{box.H} в ({box.X};{box.Y})");
        r.Kv("источник", geo.Source);

        var outPath = o.Get("calibration") ?? Calibration.DefaultFileName;
        new Calibration(geo, DateTimeOffset.Now, evidence.Length > 0 ? evidence : "docs/HARDWARE_NOTES.md 2026-12-13")
            .Save(outPath);
        r.Note("сохранено: " + Path.GetFullPath(outPath));

        // 3. показать паттерн (чтобы человек сфоткал) или проверить маску на панели
        if (o.Has("show-pattern"))
        {
            var pattern = o.Get("pattern") ?? "tests/media/calibrate.png";
            if (!File.Exists(pattern))
            {
                r.Note($"нет паттерна {pattern} — сгенерируй: python tools/calibration_pattern.py --out tests/media/calibrate.png");
                return 3;
            }
            r.Section("3. показ паттерна на панели (для фото)");
            int code = await ShowCommand.RunAsync(new[]
            {
                pattern, "--via-frame", "--seconds", o.GetInt("seconds", 30).ToString(CultureInfo.InvariantCulture),
            });
            r.Line("  show завершился кодом " + code);
            r.Note("фотографируй экран (вспышку выключи), потом: " +
                   "python tools/measure_photo_circle.py <фото> --json evidence/… . Затем " +
                   "IrisCli calibrate --from-json evidence/… --out calibration.json");
        }

        if (o.Has("mask-test"))
        {
            var src = o.Get("mask-src") ?? "tests/media/corners.png";
            if (!File.Exists(src)) { r.Note($"нет файла {src}"); return 4; }
            var ff = Ffmpeg.Locate();
            if (ff is null) { r.Note("ffmpeg не найден (fetch-runtime.ps1)"); return 4; }

            r.Section("4. запечённая маска круга: кодируем и показываем");
            var req = new EncodeRequest(Path.GetFullPath(src), Path.GetFullPath("artifacts/media/mask-test.mp4"),
                FitMode.Cover, DurationSeconds: o.GetInt("seconds", 12), LoopInput: true,
                MaskCircle: geo);
            var enc = await Ffmpeg.EncodeAsync(ff, FfmpegArgs.Build(req));
            r.Line("  " + FfmpegArgs.ToCommandLine(FfmpegArgs.Build(req)));
            if (!enc.Ok) { r.Note("кодирование не удалось: " + enc.Output); return 5; }
            r.Kv("готово", $"{enc.OutputFile} ({new FileInfo(enc.OutputFile).Length / 1024:N0} КБ)");

            int code = await ShowCommand.RunAsync(new[]
            {
                enc.OutputFile, "--via-frame", "--encoded", enc.OutputFile,
                "--seconds", o.GetInt("seconds", 12).ToString(CultureInfo.InvariantCulture), "--keep",
            });
            r.Line("  show завершился кодом " + code);
            var adbPath = o.AdbPath ?? Adb.Locate();
            if (adbPath is not null)
            {
                var shot = o.Get("shot") ?? $"evidence/{DateTime.Now:yyyy-MM-dd}_M5_mask-test.png";
                var cap = await new Adb(adbPath).ScreencapAsync(shot, CancellationToken.None);
                r.Line("  снимок: " + Path.GetFullPath(shot) + (cap.Ok ? "" : " — НЕ снят"));
                r.Note("ОТКРОЙ СНИМОК: все 4 угла должны стать чёрными (маска запечена). Это уровень SHOT.");
            }
        }

        if (o.OutPath is not null) r.Line("отчёт: " + r.Save(o.OutPath));
        return 0;
    }
}
