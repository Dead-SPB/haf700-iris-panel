using IrisPanel.Core.Media;
using IrisPanel.Core.Protocol;
using IrisPanel.Core.Tooling;

namespace IrisCli;

/// <summary>
/// M4/M6 — кадр «показывать такой-то файл» без ручного hex. Сегодня (2026-12-14) ручная сборка
/// кадра дала неверный байт длины имени (09 вместо 0D) — панель получила мусор в хвосте.
/// Команда строит кадр через IrisFrameBuilder и печатает разбор, а `--dry` не отправляет вообще.
/// </summary>
public static class MediaQueryCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var o = Options.Parse(args);
        var r = new Report();
        r.Line($"IrisCli media — кадр режима 17, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        var name = o.Rest.FirstOrDefault() ?? o.Get("name") ?? "";
        if (!MediaNaming.IsValid(name))
        {
            r.Note($"имя '{name}' недопустимо (нужен вид 1234567890.mp4)");
            return 2;
        }

        var mode = new ModeFrame { Mode = 17, Value = 0, RoundSpeed = 1, MediaName = name };
        if (!IrisFrameBuilder.TryValidate(mode, out var verr))
        {
            r.Note("кадр невалиден: " + verr);
            return 3;
        }

        bool live = o.Has("live");
        var frame = live ? IrisFrameBuilder.BuildLiveFrame(mode) : IrisFrameBuilder.BuildApplyFrame(mode);
        r.Kv("режим", "17 (медиа)");
        r.Kv("имя", $"{name} ({name.Length} симв., байт длины 0x{name.Length:X2})");
        r.Kv("кадр", IrisFrame.Hex(frame));
        var decoded = Describe(frame);
        r.Kv("разбор", decoded);

        if (o.Has("dry"))
        {
            r.Note("--dry: кадр не отправлялся");
            if (o.OutPath is not null) r.Line("отчёт: " + r.Save(o.OutPath));
            return 0;
        }

        var adbPath = o.AdbPath ?? Adb.Locate();
        if (adbPath is null) { r.Note("adb.exe не найден"); return 4; }
        var adb = new Adb(adbPath);
        var devices = await adb.DevicesAsync();
        if (!devices.Output.Contains(Adb.PanelSerial))
        {
            r.Note($"панель {Adb.PanelSerial} не видна в adb — сначала adb kill-server; adb start-server, " +
                   "и проверь питание/кабель");
            return 5;
        }
        if (!await PanelChannel.EnsureForwardAsync(adb)) { r.Note("forward не создан"); return 6; }

        int exit = 0;
        try
        {
            await using var ch = await PanelChannel.ConnectAsync();
            if (live)
            {
                await ch.SendLiveAsync(mode);
                r.Note("живой 0x15 отправлен (ACK не ожидается). Проверка — не раньше, чем через 2 с.");
                await Task.Delay(Math.Max(2000, o.GetInt("settle", 3000)));
            }
            else
            {
                var bak = await PanelBackup.BackupMagicXmlAsync(adb,
                    $"evidence/{DateTime.Now:yyyy-MM-dd}_M4_magic-before-{name}.xml");
                r.Line("  " + bak.Note);
                var ack = await ch.ApplyAndWaitAckAsync(frame, 4000);
                r.Kv("ACK", ack.Description);
                if (!ack.Ok) exit = 7;
                await Task.Delay(Math.Max(2500, o.GetInt("settle", 4000)));
            }

            var prefs = await adb.ShellAsync($"cat {PanelBackup.MagicXmlPath}", o.TimeoutMs);
            var ct = PrefsParser.GetString(prefs.StdOut, "currentType");
            if (ct is not null && CurrentTypeCodec.TryParse(ct, out var v, out _))
                r.Kv("currentType", $"mode={v!.ModeId} media='{v.Name}' consistent={v.InternallyConsistent}");
            else
                r.Note("currentType: " + (ct ?? "(нет)"));

            if (o.Get("shot") is string shot)
            {
                var cap = await adb.ScreencapAsync(shot, CancellationToken.None);
                r.Kv("снимок", Path.GetFullPath(shot) + (cap.Ok ? " — ОТКРОЙ И ПОСМОТРИ (SHOT)" : " — не снят: " + cap.Output.Trim()));
            }
        }
        catch (Exception ex)
        {
            r.Note("TCP: " + ex.Message);
            exit = 8;
        }
        finally { await adb.RemoveForwardAsync(); }

        if (o.OutPath is not null) r.Line("отчёт: " + r.Save(o.OutPath));
        return exit;
    }

    /// <summary>Разбор отправленного кадра — чтобы видеть режим/пороги/имена до отправки.</summary>
    private static string Describe(byte[] frame)
    {
        try
        {
            var body = frame[6..];
            var m = IrisFrameBuilder.ParseBody(body);
            return $"mode={m.Mode} value={m.Value} пороги={m.LowThreshold}..{m.HighThreshold} " +
                   $"round={m.RoundSpeed} текст='{m.Text}' медиа='{m.MediaName}' картинка='{m.ImageName}'";
        }
        catch (Exception ex) { return "разбор не удался: " + ex.Message; }
    }
}
