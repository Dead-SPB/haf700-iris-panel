using System.Globalization;
using System.Text;
using IrisPanel.Core.Media;
using IrisPanel.Core.Protocol;
using IrisPanel.Core.Tooling;

namespace IrisCli;

/// <summary>
/// M4 — медиа-спайк: свой файл на панель. ДВА пути, оба проверяются на железе:
///   (по умолчанию) файл + правка currentType + перезапуск com.magic.box (≈27 с start-анимации);
///   --via-frame    кадр 0x12 с mode=17 и именем медиа (без перезапуска, без нашей записи в prefs).
/// </summary>
public static class ShowCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var o = Options.Parse(args);
        var r = new Report();
        r.Line($"IrisCli show — медиа-спайк M4, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        var input = o.Rest.FirstOrDefault();
        if (input is null || !File.Exists(input))
        {
            r.Line("Использование: IrisCli show <файл|gif|mp4> [--fit cover|contain|stretch] [--seconds 12]");
            r.Line("                 [--profile native|baseline] [--fps N] [--crf N] [--bitrate K]");
            r.Line("                 [--via-frame] [--no-restart] [--name <epoch>.mp4] [--shot файл.png] [--keep]");
            r.Line("                 [--rotate 0|90|180|270] [--brightness -1..1] [--contrast 0..2]");
            r.Line("                 [--saturation 0..3] [--bg black|#101010]");
            return 1;
        }

        var fit = (o.Get("fit")?.ToLowerInvariant()) switch
        {
            "contain" => FitMode.Contain,
            "stretch" => FitMode.Stretch,
            _ => FitMode.Cover,
        };
        // Цикл статичной картинки держим длинным (5 мин): каждый цикл — это новое открытие файла
        // плеером панели, а при освобождении его surface прошивка падает (нативный SIGSEGV:
        // libGAL gcoOS_AtomDecrement ← eglDestroyImageKHR ← GLConsumer::freeBufferLocked в потоке
        // FinalizerDaemon; tombstone_08 и замер 18.12 00:16-00:26 — при цикле 15 с панель падала
        // каждые ~40-60 с и «мигала» стартовым видео). Для видео 12 с достаточно: оно и так своё.
        int seconds = o.GetInt("seconds", IsStill(input) ? 300 : 12);
        var name = o.Get("name") ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) + ".mp4";
        if (!CurrentTypeCodec.SafeMediaName.IsMatch(name))
        {
            r.Note($"имя '{name}' не подходит (нужен вид 1765000000.mp4)");
            return 2;
        }

        // --- 1. перекодирование -------------------------------------------------------------
        string encoded;
        bool weEncoded = false;          // чужой файл (--encoded) при очистке удалять нельзя
        if (o.Get("encoded") is string already && File.Exists(already))
        {
            encoded = already;
            r.Section("1. перекодирование (пропущено: готовый файл)");
            r.Kv("файл", Path.GetFullPath(encoded));
        }
        else
        {
            var ff = Ffmpeg.Locate();
            if (ff is null)
            {
                r.Note("ffmpeg.exe не найден (нужен runtime/ffmpeg.exe — выполните ./fetch-runtime.ps1)");
                return 3;
            }
            int kb = o.GetInt("bitrate", 0);
            // профиль: по умолчанию «родной» для прошивки (main/24), baseline — рецепт донора для замеров
            var profile = (o.Get("profile") ?? "native").ToLowerInvariant() switch
            {
                "baseline" or "donor" => EncodeProfile.DonorBaseline,
                "native" or "main" => EncodeProfile.Native,
                var other => throw new ArgumentException($"неизвестный профиль '{other}' (native|baseline)"),
            };
            var encReq = new EncodeRequest(Path.GetFullPath(input), Path.GetFullPath(TempName(name)), fit,
                Fps: o.GetInt("fps", 0), DurationSeconds: seconds, LoopInput: IsStill(input))
            {
                BitrateKbps = kb > 0 ? kb : null,
                Crf = o.GetInt("crf", 26),
                Profile = profile,
                BackgroundColor = o.Get("bg"),
                // настройки из редактора картинок (окно «Импорт медиа»): поворот и цветокоррекция.
                // Фильтры из них строит FfmpegArgs — здесь только передача.
                RotateDegrees = o.GetInt("rotate", 0),
                Brightness = o.GetDouble("brightness", 0),
                Contrast = o.GetDouble("contrast", 1),
                Saturation = o.GetDouble("saturation", 1),
                // --mask: запечь маску круга по calibration.json (всё вне радиуса — чёрное).
                // --mask-safe: по безопасному (внутреннему) радиусу — для чисел и текста.
                MaskCircle = o.Has("mask") || o.Has("mask-safe") ? LoadGeometry(o, r) : null,
                MaskSafeRadius = o.Has("mask-safe"),
            };
            if (encReq.MaskCircle is { } mg)
                r.Line($"  маска круга: центр ({mg.CenterX};{mg.CenterY}) r={(o.Has("mask-safe") ? mg.SafeRadius : mg.Radius)} " +
                       $"(из {o.Get("calibration") ?? Calibration.DefaultFileName}, alphamerge+overlay)");
            var encArgs = FfmpegArgs.Build(encReq);
            r.Section("1. перекодирование в формат панели");
            r.Line("  " + Ffmpeg.ToCli(encArgs));
            var enc = await Ffmpeg.EncodeAsync(ff, encArgs);
            if (!enc.Ok || !File.Exists(enc.OutputFile))
            {
                r.Note("ffmpeg вернул код " + enc.ExitCode);
                foreach (var line in enc.Output.Split('\n').Take(20)) r.Line("    " + line);
                return 4;
            }
            encoded = enc.OutputFile;
            weEncoded = true;
            r.Kv("готово", $"{Path.GetFullPath(encoded)} ({new FileInfo(encoded).Length / 1024:N0} КБ)");
        }

        // --- 2. панель -----------------------------------------------------------------------
        var adbPath = Adb.Locate();
        if (adbPath is null) { r.Note("adb.exe не найден"); return 5; }
        var adb = new Adb(adbPath);
        var devices = await adb.DevicesAsync();
        if (!devices.Output.Contains(Adb.PanelSerial))
        {
            r.Note($"панель {Adb.PanelSerial} не видна");
            return 6;
        }

        r.Section("2. резервная копия magic.xml (обязательно перед вторжением)");
        var bak = await PanelBackup.BackupMagicXmlAsync(adb, $"evidence/{DateTime.Now:yyyy-MM-dd}_M4_magic-before-{name}.xml");
        r.Line("  " + bak.Note);
        if (!bak.Ok) return 7;

        // 2.5. имя = хэш содержимого + проверка, что мы НЕ перезаписываем файл, который сейчас играет.
        // Именно перезапись играющего файла роняет MagicBox с Native crash (замер 2026-12-13,
        // docs/MEDIA_PIPELINE.md §1.3).
        r.Section("2.5 имя файла и защита от перезаписи");
        var prefsNow = await adb.ShellAsync($"cat {PanelBackup.MagicXmlPath}", o.TimeoutMs);
        string playing = "";
        if (PrefsParser.GetString(prefsNow.StdOut, "currentType") is string hexNow &&
            CurrentTypeCodec.TryParse(hexNow, out var nowVal, out _) && nowVal is not null)
            playing = nowVal.Name;
        var listed = PanelFiles.ParseLs((await adb.ShellAsync($"ls -l {PanelBackup.FilesDir}", o.TimeoutMs)).StdOut);
        var existing = listed.Select(f => f.Name).ToList();
        r.Line($"  на панели: {existing.Count} файлов; сейчас играет: {(playing.Length > 0 ? playing : "не медиа")}");

        var sha = MediaNaming.Sha256(encoded);
        var localSize = new FileInfo(encoded).Length;
        var lib = MediaLibrary.Load(o.Get("library") ?? "artifacts/media/library.json");
        var known = lib.FindBySha(sha);

        if (!o.Has("name") && known is not null && MediaNaming.IsValid(known.Name))
            name = known.Name;                        // тот же контент — то же имя, перезаписи нет
        else if (!o.Has("name"))
            name = MediaNaming.PanelNameForFile(encoded, existing);

        var onPanel = PanelFiles.SizeOf(listed, name);
        bool alreadyThere = onPanel is long sz && sz == localSize;
        if (onPanel is not null && !alreadyThere &&
            string.Equals(name, playing, StringComparison.OrdinalIgnoreCase))
        {
            var fresh = MediaNaming.PanelNameForFile(encoded, existing);
            r.Note($"имя '{name}' играет и отличается по размеру ({onPanel} ≠ {localSize}) — берём новое имя {fresh}" +
                   " (перезапись играющего файла роняет плеер)");
            name = fresh;
            onPanel = PanelFiles.SizeOf(listed, name);
            alreadyThere = onPanel is long s2 && s2 == localSize;
        }
        r.Kv("имя на панели", name);
        r.Kv("размер", localSize);
        r.Kv("sha256", sha[..12] + "…");

        r.Section("3. загрузка файла на панель");
        if (alreadyThere && !o.Has("force-push"))
        {
            r.Note($"файл {name} уже лежит на панели с тем же размером ({onPanel} Б) — push пропущен, " +
                   "чтобы не трогать возможный играющий файл (--force-push, чтобы всё равно залить)");
        }
        else
        {
            var push = await adb.PushAsync(encoded, $"/sdcard/{name}");
            r.Line("  push: " + (push.Ok ? "ok" : push.Output));
            if (!push.Ok) return 8;
            var place = await adb.ShellAsync(
                $"cp /sdcard/{name} {PanelBackup.FilesDir}/{name} && chown system.system {PanelBackup.FilesDir}/{name} && chmod 600 {PanelBackup.FilesDir}/{name} && rm -f /sdcard/{name} && ls -l {PanelBackup.FilesDir}/{name}");
            r.Line("  " + place.Output);
            if (!place.Ok) { r.Note("не удалось положить файл в files/ (root?)"); return 9; }
        }
        lib.Remember(sha, name, localSize, Path.GetFullPath(input));

        bool viaFrame = o.Has("via-frame");
        int exit = 0;

        if (viaFrame)
        {
            r.Section("4. путь «кадром» (0x12, mode=17, media=имя) — без перезапуска приложения");
            var mode = new ModeFrame { Mode = 17, Value = 0, RoundSpeed = 1, MediaName = name };
            var frame = IrisFrameBuilder.BuildApplyFrame(mode);
            r.Line("  кадр: " + IrisFrame.Hex(frame));
            if (!await PanelChannel.EnsureForwardAsync(adb)) { r.Note("forward не создан"); return 10; }
            try
            {
                await using var ch = await PanelChannel.ConnectAsync();
                var ack = await ch.ApplyAndWaitAckAsync(frame);
                r.Line("  ACK: " + ack.Description);
                if (!ack.Ok) exit = 11;
            }
            catch (Exception ex) { r.Note("TCP: " + ex.Message); exit = 11; }
            finally { await adb.RemoveForwardAsync(); }
            r.Note("уровень: TCP/PREF. Ждём 6 с и снимаем экран (SHOT).");
            await Task.Delay(6000);
        }
        else
        {
            r.Section("4. путь «файл + prefs + рестарт»");
            var prefs = await adb.ShellAsync($"cat {PanelBackup.MagicXmlPath}", o.TimeoutMs);
            var ctHex = PrefsParser.GetString(prefs.StdOut, "currentType")
                        ?? throw new InvalidOperationException("currentType не найден —prefs странная");
            if (!CurrentTypeCodec.TryParse(ctHex, out var current, out var err))
            {
                r.Note("currentType не разбирается: " + err);
                return 12;
            }
            // Новый blob = кадр 0x12 с mode=17 и нашим именем медиа (тот же формат, что хранит панель):
            // берём текущий кадр целиком, меняем режим/имя медиа/roundSpeed, остальное как было.
            var currentMode = IrisFrameBuilder.ParseBody(IrisFrame.ParseHex(current!.RawHex).AsSpan(6));
            var mode = currentMode with { Mode = 17, RoundSpeed = 1, MediaName = name, ImageName = "" };
            var newBlob = Convert.ToHexString(IrisFrameBuilder.BuildApplyFrame(mode));
            r.Line("  currentType было : " + ctHex);
            r.Line("  currentType станет: " + newBlob);

            var newXml = Ffmpeg.ReplacePrefString(prefs.StdOut, "currentType", newBlob);
            var localPrefs = Path.Combine(Path.GetTempPath(), "iris-magic.xml");
            await File.WriteAllTextAsync(localPrefs, newXml, new UTF8Encoding(false));
            var pushPrefs = await adb.PushAsync(localPrefs, "/sdcard/iris-magic.xml");
            if (!pushPrefs.Ok) { r.Note("push prefs: " + pushPrefs.Output); return 13; }
            var write = await adb.ShellAsync(
                "cp /sdcard/iris-magic.xml " + PanelBackup.MagicXmlPath +
                " && chown system.system " + PanelBackup.MagicXmlPath +
                " && chmod 660 " + PanelBackup.MagicXmlPath + " && rm -f /sdcard/iris-magic.xml");
            r.Line("  запись prefs: " + (write.Ok ? "ok" : write.Output));
            if (!write.Ok) return 14;

            var after = await adb.ShellAsync($"cat {PanelBackup.MagicXmlPath}", o.TimeoutMs);
            r.Kv("PREF", PrefsParser.GetString(after.StdOut, "currentType") == newBlob
                ? "currentType совпал с ожидаемым"
                : "ВНИМАНИЕ: currentType НЕ совпал: " + PrefsParser.GetString(after.StdOut, "currentType"));

            if (!o.Has("no-restart"))
            {
                r.Note("am force-stop com.magic.box → перезапуск HOME со стартовым видео ≈27 с (SRC+EYE у доноров)");
                await adb.ShellAsync("am force-stop com.magic.box && am start -n com.magic.box/.ui.SplashActivity", 30_000);
                var wait = o.GetInt("wait", 35);
                r.Line($"  ждём {wait} с …");
                await Task.Delay(wait * 1000);
            }
        }

        var shot = o.Get("shot") ?? $"evidence/{DateTime.Now:yyyy-MM-dd}_M4_show-{(viaFrame ? "frame-" : "prefs-")}{name}.png";
        var s = await adb.ScreencapAsync(shot);
        r.Line(s.Ok && PngInfo.TryGetSize(shot, out var w, out var h, out _)
            ? $"  снимок: {Path.GetFullPath(shot)} ({w}×{h}) — ОТКРОЙ И ПОСМОТРИ (это уровень SHOT)"
            : "  снимок не получился: " + s.Output);

        if (weEncoded && !o.Has("keep"))
        {
            try { File.Delete(encoded); } catch { }
            r.Note("временный ролик удалён (--keep, чтобы оставить). Файл на панели остаётся — для отката: IrisCli hide/restore.");
        }
        r.Line($"  имя на панели: {PanelBackup.FilesDir}/{name}");
        return exit;
    }

    private static string TempName(string name)
    {
        var dir = Path.Combine(Path.GetFullPath("artifacts"), "media");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "enc-" + name);
    }

    private static bool IsStill(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".tif" or ".tiff";
    }

    private static bool IsAnimated(string path) => Path.GetExtension(path).ToLowerInvariant() is ".gif" or ".apng" or ".webp";

    /// <summary>Геометрия для маски: calibration.json (рядом с EXE/в рабочей папке), иначе —
    /// измеренная предварительно (docs/HARDWARE_NOTES.md, 2026-12-13).</summary>
    private static CircleGeometry LoadGeometry(Options o, Report r)
    {
        var path = o.Get("calibration") ?? Calibration.DefaultFileName;
        if (!File.Exists(path))
        {
            r.Note($"нет {path} — беру предварительную геометрию (240,240,r=240); " +
                   "свежая: IrisCli calibrate --set 240 240 240");
            return CircleGeometry.Provisional;
        }
        try
        {
            var cal = Calibration.Load(path);
            if (!cal.Geometry.IsSane)
                r.Note($"геометрия из {path} выглядит подозрительно ({cal.Geometry}) — но использую её");
            return cal.Geometry;
        }
        catch (Exception ex)
        {
            r.Note($"не прочитать {path}: {ex.Message} — беру предварительную геометрию");
            return CircleGeometry.Provisional;
        }
    }
}
