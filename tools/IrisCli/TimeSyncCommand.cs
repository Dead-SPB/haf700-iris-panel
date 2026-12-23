using IrisPanel.Core.Tooling;

namespace IrisCli;

/// <summary>
/// Синхронизация часов панели (M6). Без неё бортовые режимы 12–13 показывают неправильное время,
/// а после перезагрузки панели расхождение только растёт: замер 2026-12-15 — панель спешила на
/// 1 ч 11 мин и жила в GMT.
///
/// IrisCli timesync [--zone Europe/Moscow] [--read] [--out файл]
///   --read — только показать, что сейчас на панели (ничего не меняя)
/// </summary>
public static class TimeSyncCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var o = Options.Parse(args);
        var r = new Report();
        r.Line("IrisCli timesync — часы панели");

        var adbPath = o.AdbPath ?? Adb.Locate();
        if (adbPath is null) { r.Note("adb не найден (runtime/adb.exe)"); return 5; }
        var adb = new Adb(adbPath);

        var devices = await adb.DevicesAsync();
        if (!devices.Output.Contains(Adb.PanelSerial))
        {
            r.Note("панель не видна в adb: " + devices.Output.Trim());
            return 6;
        }

        var (date, off, tz) = await PanelTimeSync.ReadAsync(adb);
        r.Section("до");
        r.Kv("date на панели", date);
        r.Kv("таймзона", tz + " (смещение " + off + ")");
        r.Kv("время на ПК", DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));

        if (o.Has("read"))
        {
            r.Note("только чтение (--read): ничего не меняли");
            if (o.OutPath is string p) r.Line("отчёт: " + r.Save(p));
            return 0;
        }

        var zone = o.Get("zone");
        r.Section("применяем");
        var res = await PanelTimeSync.SyncAsync(adb, zone);
        r.Kv("таймзона применена", res.TimeZoneApplied);
        if (res.TimeZoneChanged)
            r.Note("зона менялась: MagicBox читает её при старте процесса — нужен перезапуск панели " +
                   "(IrisCli watchdog или am force-stop com.magic.box + HOME), иначе циферблат врёт");
        r.Kv("дрейф до правки", $"{res.DriftSeconds:+0;-0;0} с");
        r.Kv("date после", res.PanelNow);
        r.Kv("смещение после", res.PanelOffset);
        r.Line("  " + res.Note);

        var after = await PanelTimeSync.ReadAsync(adb);
        r.Section("после");
        r.Kv("date на панели", after.Date);
        r.Kv("таймзона (persist)", after.TimeZone);
        r.Kv("смещение", after.Offset);
        r.Note("бортовые часы (режимы 12–13) проверяются только снимком экрана: `IrisCli shot ...`");
        if (o.OutPath is string path) r.Line("отчёт: " + r.Save(path));
        return res.Ok ? 0 : 7;
    }

}
