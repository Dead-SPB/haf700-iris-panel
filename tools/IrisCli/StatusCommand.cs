using IrisPanel.Core.Media;
using IrisPanel.Core.Protocol;
using IrisPanel.Core.Tooling;

namespace IrisCli;

/// <summary>
/// Диагностика здоровья панели: жив ли ADB-сервис порта 9900, перезапускалось ли приложение,
/// что сейчас должен показывать экран. Это заготовка watchdog'а для GUI (M6/M8):
/// MagicBox падает с Native crash (Segmentation fault) при проигрывании видео — приложение
/// обязано это замечать и восстанавливать состояние (панель после рестарта сама возвращает
/// currentType, но наше TCP-соединение и карусель надо поднимать заново).
/// </summary>
public static class StatusCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var o = Options.Parse(args);
        var r = new Report();
        r.Line($"IrisCli status — здоровье панели, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        var adbPath = o.AdbPath ?? Adb.Locate();
        if (adbPath is null) { r.Note("adb.exe не найден"); return 2; }
        var adb = new Adb(adbPath);

        var devices = await adb.DevicesAsync();
        bool present = devices.Output.Contains(Adb.PanelSerial);
        r.Kv("ADB", present ? $"панель {Adb.PanelSerial} на месте" : "ПАНЕЛЬ НЕ ВИДНА (USB/драйвер/ребут?)");
        if (!present) { return 3; }

        var uptime = await adb.ShellAsync("cat /proc/uptime", o.TimeoutMs);
        r.Kv("uptime панели", uptime.StdOut.Trim().Replace("\n", " / "));

        var ps = await adb.ShellAsync("ps | grep 'com.magic.box$'", o.TimeoutMs);
        var fields = ps.StdOut.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        r.Kv("pid com.magic.box", fields.Length > 1 ? fields[1] : "НЕ ЗАПУЩЕНО");

        var listener = await adb.ShellAsync("netstat -tln | grep 9900", o.TimeoutMs);
        r.Kv("порт 9900", listener.Ok && listener.StdOut.Contains("9900")
            ? "LISTEN (протокол жив)"
            : "НЕ СЛУШАЕТСЯ → приложению нужен am force-stop (HOME поднимет сам), см. docs/HARDWARE_NOTES.md");

        var crashes = await adb.ShellAsync("logcat -d -b events | grep am_crash | grep -c magic", o.TimeoutMs);
        r.Kv("am_crash (magic.box)", crashes.StdOut.Trim());
        var starts = await adb.ShellAsync("logcat -d -b events | grep -c am_proc_start.*magic", o.TimeoutMs);
        r.Kv("am_proc_start (magic.box)", starts.StdOut.Trim());

        var power = await adb.ShellAsync("dumpsys power | grep -E 'mWakefulness|mScreenOn'", o.TimeoutMs);
        r.Kv("питание", power.StdOut.Trim().Replace("\n", " | "));
        r.Note("помни: подсветку screencap/dumpsys не показывают — только глазами (EYE).");

        var prefs = await adb.ShellAsync($"cat {PanelBackup.MagicXmlPath}", o.TimeoutMs);
        var ct = PrefsParser.GetString(prefs.StdOut, "currentType");
        if (ct is not null && CurrentTypeCodec.TryParse(ct, out var v, out _))
        {
            r.Kv("currentType", $"mode={v!.ModeId} media='{v.Name}' consistent={v.InternallyConsistent}");
            if (v.ModeId == 17 && v.Name.Length > 0)
                r.Note("сейчас должен показываться ролик " + v.Name);
        }
        else
        {
            r.Note("currentType не разобран: " + (ct ?? "(нет)"));
        }

        var files = await adb.ShellAsync($"ls -l {PanelBackup.FilesDir} | grep -c mp4", o.TimeoutMs);
        r.Kv("наших .mp4 на панели", files.StdOut.Trim());

        if (o.OutPath is not null) r.Line("отчёт: " + r.Save(o.OutPath));
        return present ? 0 : 3;
    }
}
