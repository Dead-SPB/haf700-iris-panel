namespace IrisPanel.Core.Tooling;

/// <summary>Результат синхронизации часов панели.</summary>
/// <param name="Ok">Время выставлено (строка `date` на панели совпала с нашим).</param>
/// <param name="TimeZoneApplied">Зона применена (без неё панель показывает чужое время).</param>
/// <param name="TimeZoneChanged">Зону пришлось МЕНЯТЬ: MagicBox читает её при старте процесса, поэтому
/// после смены нужен перезапуск приложения панели — иначе циферблат (режим 16) продолжает рисовать
/// время в старой зоне (замер 2026-12-15: после смены зоны циферблат показывал 02:44 при 18:44,
/// после `am force-stop` + HOME — ровно 06:45).</param>
/// <param name="PanelNow">Что показали часы панели после операции (сырая строка `date`).</param>
/// <param name="PanelOffset">Смещение, которое панель сейчас использует (`date +%z`).</param>
/// <param name="DriftSeconds">Насколько часы панели ошибались до правки (по UTC).</param>
/// <param name="Note">Что именно сделано или почему не вышло.</param>
public sealed record TimeSyncResult(bool Ok, bool TimeZoneApplied, bool TimeZoneChanged, string PanelNow,
    string PanelOffset, double DriftSeconds, string Note);

/// <summary>
/// Синхронизация часов панели (M6). Нужна, потому что бортовые режимы 12–13 показывают время, а часы
/// панели идут сами по себе: замер 2026-12-15 — панель спешила на 4285 с (1 ч 11 мин) и жила в GMT.
///
/// Рабочий рецепт (проверен на этой панели 2026-12-15, Android 4.4 с root-оболочкой):
///  1) зона: `setprop persist.sys.timezone <зона>` + `service call alarm 3 s16 <зона>`.
///     Только `settings put global time_zone` НЕ работает: значение сохраняется, но часы не меняются.
///  2) время: `date <unix-секунд>`. Формат `MMDDhhmmCCYY.ss` эту busybox-`date` понимает криво —
///     она принимает аргумент как секунды эпохи (замер: `date 121518392026.26` дало 2009 год).
///
/// Зона по умолчанию — `Etc/GMT-3` (фиксированное +03:00), а НЕ `Europe/Moscow`: tzdata в Android 4.4
/// старше переноса Москвы на UTC+3, и с `Europe/Moscow` панель показывала на час вперёд (замер:
/// ПК 18:39, панель 19:39 MSK). POSIX-знак в `Etc/GMT-3` перевёрнут: это восток, +03:00.
/// </summary>
public static class PanelTimeSync
{
    /// <summary>Зона по умолчанию: фиксированные +03:00 (обход устаревшей tzdata панели).</summary>
    public static string DefaultTimeZoneId { get; set; } = "Etc/GMT-3";

    public static async Task<TimeSyncResult> SyncAsync(Adb adb, string? timeZoneId = null,
        int timeoutMs = 20_000, CancellationToken ct = default)
    {
        var zone = string.IsNullOrWhiteSpace(timeZoneId) ? DefaultTimeZoneId : timeZoneId!;

        var epochNow = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var before = await adb.ShellAsync("date +%s", timeoutMs, ct);
        double drift = long.TryParse(before.StdOut.Trim(), out var e0) ? e0 - epochNow : double.NaN;

        // 1) зона. compare-and-set: без смены зоны не трогаем persist-свойство
        var current = await adb.ShellAsync("getprop persist.sys.timezone", timeoutMs, ct);
        bool tzApplied = current.StdOut.Trim() == zone;
        bool tzChanged = false;
        if (!tzApplied)
        {
            tzChanged = true;
            await adb.ShellAsync($"setprop persist.sys.timezone {zone}", timeoutMs, ct);
            await adb.ShellAsync($"service call alarm 3 s16 {zone}", timeoutMs, ct);   // IAlarmManager.setTimeZone
            await adb.ShellAsync($"settings put global time_zone {zone}", timeoutMs, ct);
            await Task.Delay(1200, ct);
            tzApplied = (await adb.ShellAsync("getprop persist.sys.timezone", timeoutMs, ct)).StdOut.Trim() == zone;
        }

        // 2) время: секунды эпохи
        await adb.ShellAsync($"date {epochNow}", timeoutMs, ct);

        var after = await adb.ShellAsync("date", timeoutMs, ct);
        var offset = await adb.ShellAsync("date +%z", timeoutMs, ct);
        var check = await adb.ShellAsync("date +%s", timeoutMs, ct);
        double residual = long.TryParse(check.StdOut.Trim(), out var e1) ? Math.Abs(e1 - DateTimeOffset.UtcNow.ToUnixTimeSeconds()) : 999;

        var ok = residual <= 5;
        var note = $"зона {zone}: {(tzApplied ? "применена" : "НЕ применена")}; date {epochNow} → {after.StdOut.Trim()}; " +
                   $"погрешность после правки {residual:0} с";
        return new TimeSyncResult(ok, tzApplied, tzChanged, after.StdOut.Trim(), offset.StdOut.Trim(),
            drift, note);
    }

    /// <summary>Только прочитать, что сейчас на панели (для диагностики и журнала).</summary>
    public static async Task<(string Date, string Offset, string TimeZone)> ReadAsync(Adb adb,
        int timeoutMs = 15_000, CancellationToken ct = default)
    {
        var d = await adb.ShellAsync("date", timeoutMs, ct);
        var off = await adb.ShellAsync("date +%z", timeoutMs, ct);
        var prop = await adb.ShellAsync("getprop persist.sys.timezone", timeoutMs, ct);
        return (d.StdOut.Trim(), off.StdOut.Trim(),
                prop.StdOut.Trim().Length == 0 ? "пусто" : prop.StdOut.Trim());
    }
}
