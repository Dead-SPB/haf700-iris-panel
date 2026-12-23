using System.Globalization;
using IrisPanel.Core.Media;
using IrisPanel.Core.Protocol;
using IrisPanel.Core.Tooling;

namespace IrisCli;

/// <summary>
/// M2 — ручной кадр телеметрии: `raw-frame <режим> <значение> [опции]`.
/// По умолчанию шлёт 0x12 (применить+сохранить) и ждёт РОВНО ACK; --live шлёт 0x15 и ACK не ждёт.
/// Перед любой отправкой делаем резервную копию magic.xml (0x12 перезаписывает currentType).
/// </summary>
public static class RawFrameCommand
{
    private const string Usage = """
      Использование: IrisCli raw-frame <режим> <значение> [опции]
        --low N --high N          пороги кольца
        --text STR --scroll       текст/прокрутка (режим 18)
        --color AARRGGBB          цвет текста (по умолчанию белый)
        --bgcolor AARRGGBB        цвет фона (работает при --bgstate 0)
        --bgstate N               3 = штатный фон, 0 = свой цвет (EYE у доноров)
        --round                   roundSpeed != 0 (средняя скорость кольца)
        --media NAME.mp4          имя медиа в теле кадра (эксперимент M4)
        --image NAME              имя картинки в теле кадра (эксперимент M4)
        --live                    кадр 0x15 (живой), ACK не ждать
        --shot FILE               куда снять экран после кадра (по умолчанию evidence/…_M2_modeNN.png)
        --bak FILE                куда положить копию magic.xml на ПК
        --out FILE                сохранить текстовый отчёт
        --no-shot                 не снимать экран
      Примеры:
        IrisCli raw-frame 3 -7 --high 100
        IrisCli raw-frame 5 63 --live
        IrisCli raw-frame 18 0 --text "IRIS PANEL" --scroll
      """;

    public static async Task<int> RunAsync(string[] args)
    {
        var o = Options.Parse(args);
        var r = new Report();
        r.Line($"IrisCli raw-frame — M2, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        if (o.Rest.Count < 2 ||
            !byte.TryParse(o.Rest[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mode) ||
            !short.TryParse(o.Rest[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            r.Line(Usage);
            return 1;
        }

        var f = ModeFrame.Default(mode, value);
        if (o.Named.Count > 0)
        {
            f = f with
            {
                LowThreshold = o.GetInt("low", f.LowThreshold),
                HighThreshold = o.GetInt("high", f.HighThreshold),
                Scroll = (byte)o.GetInt("scroll", o.Has("scroll") ? 1 : f.Scroll),
                RoundSpeed = o.Has("round") ? (byte)1 : (byte)o.GetInt("round", f.RoundSpeed),
                Text = o.Get("text") ?? f.Text,
                TextColorArgb = ParseColor(o.Get("color")) ?? f.TextColorArgb,
                BackgroundColorArgb = ParseColor(o.Get("bgcolor")) ?? f.BackgroundColorArgb,
                BackgroundState = (byte)o.GetInt("bgstate", f.BackgroundState),
                MediaName = o.Get("media") ?? f.MediaName,
                ImageName = o.Get("image") ?? f.ImageName,
            };
        }

        if (!IrisFrameBuilder.TryValidate(f, out var verr))
        {
            r.Note("значения не проходят валидацию: " + verr);
            r.Note("это проверка по правилам docs/PROTOCOL.md §5; на панели такие кадры ведут себя непредсказуемо");
            return 4;
        }

        var body = IrisFrameBuilder.BuildBody(f);
        r.Section("кадр");
        r.Kv("режим", f.Mode);
        r.Kv("значение", f.Value);
        r.Kv("пороги", $"{f.LowThreshold}…{f.HighThreshold}");
        r.Kv("цвет текста", f.TextColorArgb.ToString("X8"));
        r.Kv("фон", $"state={f.BackgroundState} color={f.BackgroundColorArgb:X8}");
        if (f.Text.Length > 0) r.Kv("текст", f.Text);
        r.Line("  тело: " + IrisFrame.Hex(body));

        var adbPath = o.AdbPath ?? Adb.Locate();
        if (adbPath is null) { r.Note("adb.exe не найден"); return 2; }
        var adb = new Adb(adbPath);
        var devices = await adb.DevicesAsync();
        if (!devices.Output.Contains(Adb.PanelSerial))
        {
            r.Note($"панель {Adb.PanelSerial} не видна:\n{devices.Output}");
            return 3;
        }

        bool live = o.Has("live");

        // Резервная копия ПЕРЕД вторжением (PROMPT.md §0.5).
        r.Section("резервная копия magic.xml");
        var bakLocal = o.Get("bak") ?? $"evidence/{DateTime.Now:yyyy-MM-dd}_M2_magic-before-{mode}.xml";
        var bak = await PanelBackup.BackupMagicXmlAsync(adb, bakLocal);
        r.Line("  " + bak.Note);
        if (!bak.Ok) { r.Note("без копии дальше не идём"); return 5; }

        r.Section("отправка");
        if (!await PanelChannel.EnsureForwardAsync(adb))
        {
            r.Note("не удалось создать forward tcp:18888 → tcp:9900");
            return 6;
        }

        int exit = 0;
        try
        {
            await using var ch = await PanelChannel.ConnectAsync();
            if (live)
            {
                var frame = IrisFrameBuilder.BuildLiveFrame(f);
                await ch.SendAsync(frame);
                r.Line("  отправлен живой кадр 0x15 (ACK не ждём): " + IrisFrame.Hex(frame));
                r.Note("уровень: TCP (ушёл). Что показал экран — видно только по снимку.");
            }
            else
            {
                var frame = IrisFrameBuilder.BuildApplyFrame(f);
                r.Line("  отправлен кадр 0x12: " + IrisFrame.Hex(frame));
                var ack = await ch.ApplyAndWaitAckAsync(frame);
                r.Line($"  ACK: {ack.Description}");
                if (!ack.Ok)
                {
                    r.Note("ACK не совпал с ожидаемым — считать, что панель кадр НЕ приняла (уровень: только TCP-подозрение)");
                    exit = 7;
                }
                else
                {
                    r.Note("уровень TCP: кадр принят панелью");
                }
            }
        }
        catch (Exception ex)
        {
            r.Note("TCP ошибка: " + ex.Message);
            return 6;
        }
        finally
        {
            var rm = await adb.RemoveForwardAsync();
            r.Kv("forward снят", rm.Ok ? "да" : $"НЕТ: {rm.Output}");
        }

        if (!o.Has("no-shot"))
        {
            var shot = o.Get("shot") ?? $"evidence/{DateTime.Now:yyyy-MM-dd}_M2_mode{mode:D2}-{value}.png";
            var s = await adb.ScreencapAsync(shot);
            if (s.Ok && PngInfo.TryGetSize(shot, out var w, out var h, out _))
                r.Line($"  снимок: {Path.GetFullPath(shot)} ({w}×{h}) — ОТКРОЙ И ПОСМОТРИ: это уровень SHOT");
            else
                r.Note("снимок не получился: " + s.Output);
        }

        r.Line("  уровень после этого шага: TCP (кадр принят). SHOT — только когда снимок просмотрен.");
        if (o.OutPath is not null) r.Line("отчёт: " + r.Save(o.OutPath));
        return exit;
    }

    private static uint? ParseColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        var h = hex.Trim().Replace("#", "");
        if (h.Length == 6) h = "FF" + h;
        return uint.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : null;
    }
}
