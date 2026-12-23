using System.Globalization;
using System.Text;
using IrisPanel.Core.Media;
using IrisPanel.Core.Protocol;
using IrisPanel.Core.Tooling;

namespace IrisCli;

/// <summary>
/// M6/M8 — watchdog: следит за живостью приложения экрана и удерживает заданное состояние.
/// Панель лечится сама (после Native crash поднимает com.magic.box и восстанавливает currentType),
/// но наше TCP-соединение и намерение («показывать вот этот клип») она не помнит — это наша работа.
///
/// Логика цикла (каждые --interval секунд, всего --seconds секунд):
///   1. читаем pid com.magic.box, есть ли LISTEN :::9900, счётчик am_crash;
///   2. если pid сменился или am_crash вырос — событие APP_RESTART (и, если задан --name,
///      заново высылаем кадр 0x12 mode=17 media=&lt;имя&gt;);
///   3. если порт не слушается — событие NO_LISTENER, лечим am force-stop (HOME поднимется сам);
///   4. всё пишем в JSONL (для статистики падений на M8).
/// </summary>
public static class WatchdogCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var o = Options.Parse(args);
        var r = new Report();

        int total = o.GetInt("seconds", 600);
        int interval = o.GetInt("interval", 15);
        string clip = o.Get("name") ?? "";
        string logPath = o.Get("log") ?? $"evidence/{DateTime.Now:yyyy-MM-dd}_watchdog-{DateTime.Now:HHmm}.jsonl";
        bool restore = !o.Has("no-restore");

        var adbPath = o.AdbPath ?? Adb.Locate();
        if (adbPath is null) { r.Note("adb.exe не найден"); return 2; }
        var adb = new Adb(adbPath);

        r.Line($"watchdog: {total} с, шаг {interval} с, клип='{clip}', restore={(restore && clip.Length > 0)}, лог={logPath}");

        string pid0 = await PidAsync(adb);
        int crash0 = await CrashCountAsync(adb);
        r.Line($"исходно: pid={pid0} am_crash={crash0} время {DateTime.Now:HH:mm:ss}");

        var events = new List<string>();
        var sb = new StringBuilder();
        int restarts = 0, noListener = 0, repairs = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();

        while (sw.Elapsed.TotalSeconds < total)
        {
            await Task.Delay(interval * 1000);
            var pid = await PidAsync(adb);
            int crashes = await CrashCountAsync(adb);
            bool listening = await ListenerAsync(adb);

            if (pid.Length == 0)
            {
                Add("APP_GONE", pid, crashes, listening);
            }
            else if (pid != pid0)
            {
                restarts++;
                Add("APP_RESTART", pid, crashes, listening);
                // сверяем новый baseline
                pid0 = pid; crash0 = crashes;
                if (restore && clip.Length > 0)
                {
                    await Task.Delay(3000);
                    bool ok = await ApplyClipAsync(adb, clip, r);
                    repairs += ok ? 1 : 0;
                    Add(ok ? "STATE_REAPPLIED" : "STATE_REAPPLY_FAILED", pid, crashes, ok);
                }
            }

            if (!listening)
            {
                noListener++;
                Add("NO_LISTENER", pid, crashes, false);
                r.Note("порт 9900 не слушается → am force-stop com.magic.box (HOME поднимется сам)");
                await adb.ShellAsync("am force-stop com.magic.box", 20_000);
                await Task.Delay(40_000);
                bool ok = await ApplyClipAsync(adb, clip.Length > 0 ? clip : "", r);
                repairs += ok ? 1 : 0;
                pid0 = await PidAsync(adb);
                Add("REPAIRED", pid0, await CrashCountAsync(adb), await ListenerAsync(adb));
            }

            r.Line($"[{sw.Elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture),5} с] pid={pid} am_crash={crashes} listen={(listening ? "да" : "НЕТ")} restarts={restarts} noListener={noListener}");
        }

        sw.Stop();
        int crashEnd = await CrashCountAsync(adb);
        r.Section("итог");
        r.Kv("наблюдали", $"{sw.Elapsed.TotalSeconds:N0} с");
        r.Kv("перезапусков приложения", restarts);
        r.Kv("эпизодов без LISTEN 9900", noListener);
        r.Kv("наших восстановлений состояния", repairs);
        r.Kv("прирост am_crash за окно", crashEnd - crash0);
        r.Kv("событий", events.Count);
        File.AppendAllText(logPath, string.Join(Environment.NewLine, sb) + Environment.NewLine, new UTF8Encoding(false));
        r.Kv("jsonl-лог", Path.GetFullPath(logPath));
        if (o.OutPath is not null) r.Line("отчёт: " + r.Save(o.OutPath));
        return 0;

        void Add(string kind, string pid, int crashes, bool listening)
        {
            var line = $"{{\"t\":\"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\",\"event\":\"{kind}\",\"pid\":\"{pid}\",\"am_crash\":{crashes},\"listen\":{(listening ? "true" : "false")}}}";
            events.Add(line);
            sb.AppendLine(line);
            r.Note("СОБЫТИЕ " + kind);
        }
    }

    private static async Task<string> PidAsync(Adb adb)
    {
        var ps = await adb.ShellAsync("ps | grep 'com.magic.box$'", 20_000);
        var f = ps.StdOut.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        return f.Length > 1 ? f[1] : "";
    }

    private static async Task<int> CrashCountAsync(Adb adb)
    {
        var c = await adb.ShellAsync("logcat -d -b events | grep am_crash | grep -c magic", 20_000);
        return int.TryParse(c.StdOut.Trim(), out var v) ? v : -1;
    }

    private static async Task<bool> ListenerAsync(Adb adb)
    {
        var l = await adb.ShellAsync("netstat -tln | grep 9900", 20_000);
        return l.Ok && l.StdOut.Contains("9900");
    }

    /// <summary>Выслать кадр «показывать клип» (0x12 mode=17 media=имя). Порт должен слушаться.</summary>
    private static async Task<bool> ApplyClipAsync(Adb adb, string name, Report r)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (!await PanelChannel.EnsureForwardAsync(adb)) { r.Note("forward не создан"); return false; }
        try
        {
            await using var ch = await PanelChannel.ConnectAsync();
            var mode = new ModeFrame { Mode = 17, Value = 0, RoundSpeed = 1, MediaName = name };
            var ack = await ch.ApplyAndWaitAckAsync(IrisFrameBuilder.BuildApplyFrame(mode), 4000);
            r.Line("  повторный кадр: " + ack.Description);
            return ack.Ok;
        }
        catch (Exception ex)
        {
            r.Note("TCP при восстановлении: " + ex.Message);
            return false;
        }
        finally
        {
            await adb.RemoveForwardAsync();
        }
    }
}
