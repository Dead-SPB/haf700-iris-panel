using System.Globalization;
using IrisPanel.Core.Media;
using IrisPanel.Core.Protocol;
using IrisPanel.Core.Tooling;

namespace IrisCli;

/// <summary>
/// M4-хвост: откат того, что мы наделали в `files/` и в `currentType`.
///   restore [--delete 123.mp4,456.mp4] [--delete-ours] [--shot file.png] [--verify]
/// 1) читаем prefs и понимаем, что сейчас играет;
/// 2) восстанавливаем magic.xml из копии magic.xml.irisbak (её делает show/raw-frame перед вторжением);
/// 3) удаляем указанные НАШИ файлы (чужие — thumb.jpg и блобы — не трогаем никогда);
/// 4) возвращаем экран на панель TCP-кадром из восстановленного currentType, без рестарта приложения;
/// 5) --shot / --verify: снимок и повторное чтение prefs.
/// </summary>
public static class RestoreCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var o = Options.Parse(args);
        var r = new Report();
        r.Line($"IrisCli restore — откат изменений на панели, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        var adbPath = o.AdbPath ?? Adb.Locate();
        if (adbPath is null) { r.Note("adb.exe не найден"); return 2; }
        var adb = new Adb(adbPath);

        var devices = await adb.DevicesAsync();
        if (!devices.Output.Contains(Adb.PanelSerial)) { r.Note($"панель {Adb.PanelSerial} не видна"); return 3; }

        // 1. что сейчас
        r.Section("1. текущее состояние");
        var prefsBefore = await adb.ShellAsync($"cat {PanelBackup.MagicXmlPath}", o.TimeoutMs);
        var hexBefore = PrefsParser.GetString(prefsBefore.StdOut, "currentType");
        r.Kv("currentType до", (hexBefore ?? "(нет)").Substring(0, Math.Min(60, (hexBefore ?? "").Length)));
        var listed = PanelFiles.ParseLs((await adb.ShellAsync($"ls -l {PanelBackup.FilesDir}", o.TimeoutMs)).StdOut);
        foreach (var f in listed)
            r.Line($"  {(MediaNaming.IsValid(f.Name) ? "наш  " : "чужой")} {f.Name,-24} {f.Size,9:N0} Б");

        // 2. удаление наших файлов (явно перечисленных или всех наших при --delete-ours)
        var toDelete = (o.Get("delete") ?? "")
            .Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .ToList();
        if (o.Has("delete-ours")) toDelete.AddRange(PanelFiles.Ours(listed).Select(f => f.Name));
        toDelete = toDelete.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (toDelete.Count > 0)
        {
            r.Section("2. удаление наших файлов");
            foreach (var name in toDelete)
            {
                if (!MediaNaming.IsValid(name))
                {
                    r.Note($"'{name}' не похоже на наше имя (<цифры>.mp4) — пропускаем, чужое не удаляем");
                    continue;
                }
                var res = await adb.ShellAsync($"rm -f {PanelBackup.FilesDir}/{name} && ls {PanelBackup.FilesDir}/{name} 2>&1", o.TimeoutMs);
                r.Line($"  {name}: " + res.StdOut.Trim().Replace("\n", " "));
            }
        }

        // 3. восстановление prefs из .irisbak
        r.Section("3. восстановление magic.xml из .irisbak");
        var bakCheck = await adb.ShellAsync($"ls -l {PanelBackup.DeviceBackupPath}", o.TimeoutMs);
        if (!bakCheck.Ok || !bakCheck.StdOut.Contains("irisbak"))
        {
            r.Note("копии magic.xml.irisbak на панели нет — сначала сделай любой шаг с бэкапом (show/raw-frame)");
        }
        else
        {
            var rest = await PanelBackup.RestoreMagicXmlAsync(adb, CancellationToken.None);
            r.Line("  " + rest.Note + (rest.Ok ? "" : " — НЕ восстановлено"));
        }

        // 4. применить восстановленный currentType кадром по TCP (без рестарта приложения)
        r.Section("4. возврат экрана TCP-кадром");
        // список перечитываем: файлы могли быть удалены на шаге 2, и проверка «медиа есть?» должна
        // быть честной (иначе restore молча возвращает кадр на несуществующий файл).
        listed = PanelFiles.ParseLs((await adb.ShellAsync($"ls -l {PanelBackup.FilesDir}", o.TimeoutMs)).StdOut);
        var prefsAfter = await adb.ShellAsync($"cat {PanelBackup.MagicXmlPath}", o.TimeoutMs);
        var hexAfter = PrefsParser.GetString(prefsAfter.StdOut, "currentType");
        r.Kv("currentType после", (hexAfter ?? "(нет)").Substring(0, Math.Min(60, (hexAfter ?? "").Length)));

        int exit = 0;
        string parseError = "";
        CurrentTypeCodec.CurrentTypeValue? val = null;
        bool parsed = hexAfter is not null && CurrentTypeCodec.TryParse(hexAfter, out val, out parseError) && val is not null;
        if (parsed && hexAfter is not null)
        {
            if (val!.Name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) &&
                PanelFiles.SizeOf(listed, val.Name) is null)
                r.Note($"осторожно: currentType ссылается на {val.Name}, а такого файла на панели нет —" +
                       " панель покажет своё дефолтное изображение");

            // currentType — это дословно кадр 0x12/0x15 (M1), поэтому отправляем его как есть:
            // байт-в-байт то состояние, которое панель хранила до нашего вторжения.
            var apply = IrisFrame.ParseHex(hexAfter);
            if (!await PanelChannel.EnsureForwardAsync(adb)) { r.Note("forward не создан"); return 6; }
            try
            {
                await using var ch = await PanelChannel.ConnectAsync();
                var ack = await ch.ApplyAndWaitAckAsync(apply);
                r.Line($"  режим из prefs: {val.ModeId}, медиа '{val.Name}', кадр: " + IrisFrame.Hex(apply));
                r.Line("  ACK: " + ack.Description);
                if (!ack.Ok) exit = 7;
            }
            catch (Exception ex) { r.Note("TCP: " + ex.Message); exit = 7; }
            finally { await adb.RemoveForwardAsync(); }
            await Task.Delay(3500);
        }
        else
        {
            r.Note("currentType не разобран" + (string.IsNullOrEmpty(parseError) ? "" : ": " + parseError) + " — экран не трогаем");
        }
        r.Section("5. проверка");
        var files = PanelFiles.ParseLs((await adb.ShellAsync($"ls -l {PanelBackup.FilesDir}", o.TimeoutMs)).StdOut);
        r.Kv("файлов на панели", files.Count + " (наших: " + PanelFiles.Ours(files).Count() + ")");
        var shot = o.Get("shot") ?? $"evidence/{DateTime.Now:yyyy-MM-dd}_M4_restore-{DateTime.Now:HHmm}.png";
        var cap = await adb.ScreencapAsync(shot, CancellationToken.None);
        r.Line("  снимок: " + Path.GetFullPath(shot) + (cap.Ok ? "" : " — НЕ снят: " + cap.Output));
        r.Note("уровень SHOT: открой снимок и убедись, что вернулся штатный экран");

        if (o.OutPath is not null) r.Line("отчёт: " + r.Save(o.OutPath));
        return exit;
    }
}
