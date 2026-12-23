using IrisPanel.Core.Media;
using IrisPanel.Core.Protocol;
using IrisPanel.Core.Tooling;

namespace IrisCli;

/// <summary>
/// M2 — прогон по режимам: для каждого режима шлём кадр 0x12, ждём ACK, снимаем экран.
/// В конце возвращаем панель в исходное состояние (тот же кадр, что лежал в currentType).
/// </summary>
public static class SweepCommand
{
    private record Step(byte Mode, short Value, string Note, ModeFrame? Override = null);

    private static readonly Step[] DefaultSteps =
    {
        new(1, 1500, "CPU MHz"),
        new(2, 1200, "GPU MHz"),
        new(3, 45, "CPU °C"),
        new(4, -7, "GPU °C (отрицательное значение — проверка two's complement)"),
        new(5, 63, "CPU %"),
        new(6, 37, "GPU %"),
        new(7, 55, "RAM %"),
        new(8, 1180, "CPU fan RPM"),
        new(9, 890, "case fan 1"),
        new(14, 25, "ping ms"),
        new(16, 1, "часы"),
        new(18, 0, "логотип/текст", new ModeFrame { Mode = 18, Value = 0, Text = "IRIS PANEL", Scroll = 1, HighThreshold = 100 }),
    };

    public static async Task<int> RunAsync(string[] args)
    {
        var o = Options.Parse(args);
        var r = new Report();
        r.Line($"IrisCli sweep — прогон режимов (M2), {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        var adbPath = o.AdbPath ?? Adb.Locate();
        if (adbPath is null) { r.Note("adb.exe не найден"); return 2; }
        var adb = new Adb(adbPath);
        var devices = await adb.DevicesAsync();
        if (!devices.Output.Contains(Adb.PanelSerial))
        {
            r.Note($"панель {Adb.PanelSerial} не видна:\n{devices.Output}");
            return 3;
        }

        var steps = DefaultSteps.ToList();
        if (o.Get("modes") is string mlist)
        {
            steps = mlist.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                         .Select(s => byte.Parse(s))
                         .Select(m => new Step(m, m switch { 3 or 4 => 45, 5 or 6 or 7 => 60, 16 => 1, 18 => 0, _ => (short)(m * 100 + 37) }, $"режим {m}"))
                         .ToList();
        }

        int settle = o.GetInt("settle", 900);
        var dir = o.Get("dir") ?? "evidence";
        var day = DateTime.Now.ToString("yyyy-MM-dd");

        r.Section("исходное состояние");
        var prefs = await adb.ShellAsync($"cat {PanelBackup.MagicXmlPath}", o.TimeoutMs);
        ModeFrame? original = null;
        var ctHex = PrefsParser.GetString(prefs.StdOut, "currentType");
        string parseError = "(currentType не найден в magic.xml)";
        if (ctHex is not null && CurrentTypeCodec.TryParse(ctHex, out var ctv, out parseError))
        {
            // Тело режима начинается с байта 6 blob'а (после [cmd][80 00 01][len BE]).
            original = IrisFrameBuilder.ParseBody(IrisFrame.ParseHex(ctv!.RawHex).AsSpan(6));
            r.Line($"  currentType: mode={ctv.ModeId} name='{ctv.Name}' — это и вернём в конце");
        }
        else
        {
            r.Note("currentType не прочитан: " + parseError + " | " + prefs.Output);
        }

        var bak = await PanelBackup.BackupMagicXmlAsync(adb, o.Get("bak") ?? $"evidence/{day}_M2_magic-before-sweep.xml");
        r.Line("  бэкап: " + bak.Note);
        if (!bak.Ok) return 5;

        if (!await PanelChannel.EnsureForwardAsync(adb))
        {
            r.Note("forward не создан");
            return 6;
        }

        int failed = 0;
        try
        {
            await using var ch = await PanelChannel.ConnectAsync();
            foreach (var st in steps)
            {
                var frame = st.Override ?? ModeFrame.Default(st.Mode, st.Value);
                if (!IrisFrameBuilder.TryValidate(frame, out var verr))
                {
                    r.Note($"режим {st.Mode}: пропущен — {verr}");
                    failed++;
                    continue;
                }

                // На нашей панели (M2, 2026-12-13) проверено: 0x12 = СОХРАНЯЕТ currentType (PREF),
                // но экран перерисовывается кадром 0x15 (SHOT). Поэтому шлём и то, и то.
                if (!o.Has("live-only"))
                {
                    var ack = await ch.ApplyAndWaitAckAsync(IrisFrameBuilder.BuildApplyFrame(frame));
                    r.Line($"--- режим {st.Mode} ({st.Note}) знач={st.Value}: 0x12 ACK {ack.Description}");
                    if (!ack.Ok) failed++;
                }
                await ch.SendLiveAsync(frame);
                r.Line($"           0x15 (живой) отправлен: {IrisFrame.Hex(IrisFrameBuilder.BuildLiveFrame(frame))}");

                await Task.Delay(settle);
                var shot = $"{dir}/{day}_M2_mode{st.Mode:D2}.png";
                var s = await adb.ScreencapAsync(shot);
                r.Line(s.Ok && PngInfo.TryGetSize(shot, out var w, out var h, out _)
                    ? $"    снимок: {shot} ({w}×{h})"
                    : "    снимок НЕ получился: " + s.Output);
            }

            if (original is not null)
            {
                var ack = await ch.ApplyAndWaitAckAsync(IrisFrameBuilder.BuildApplyFrame(original));
                await ch.SendLiveAsync(original);
                r.Line($"--- возврат исходного кадра (mode={original.Mode} value={original.Value}): {ack.Description}");
                await Task.Delay(settle);
                var shot = $"{dir}/{day}_M2_mode-back.png";
                await adb.ScreencapAsync(shot);
                r.Line("    снимок после возврата: " + shot);
            }
        }
        catch (Exception ex)
        {
            r.Note("TCP ошибка: " + ex.Message);
            failed++;
        }
        finally
        {
            var rm = await adb.RemoveForwardAsync();
            r.Kv("forward снят", rm.Ok ? "да" : "НЕТ: " + rm.Output);
        }

        r.Section("итог");
        r.Line($"  режимов отправлено: {steps.Count}, проблем с ACK: {failed}");
        r.Line("  снимки лежат в evidence/ — каждый нужно открыть и посмотреть: это уровень SHOT");
        if (o.OutPath is not null) r.Line("отчёт: " + r.Save(o.OutPath));
        return failed == 0 ? 0 : 7;
    }
}
