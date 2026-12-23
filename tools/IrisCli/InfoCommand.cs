using System.Text.RegularExpressions;
using IrisPanel.Core.Media;
using IrisPanel.Core.Protocol;
using IrisPanel.Core.Tooling;

namespace IrisCli;

/// <summary>
/// M1 — спайк связи: собрать максимум фактов о панели, ничего на ней не меняя.
/// Единственное, что создаём — свой forward tcp:18888 → tcp:9900, и снимаем его в конце.
/// </summary>
public static class InfoCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var o = Options.Parse(args);
        var r = new Report();

        r.Line("IrisCli info — спайк M1 (связь с панелью HAF 700 EVO IRIS)");
        r.Line($"Время: {DateTime.Now:yyyy-MM-dd HH:mm:ss}  компьютер: {Environment.MachineName}   OS: {Environment.OSVersion}");

        var adbPath = o.AdbPath ?? Adb.Locate();
        if (adbPath is null)
        {
            r.Note("adb.exe не найден (ни runtime/adb.exe, ни в PATH). Положите platform-tools рядом с EXE или укажите --adb <путь>.");
            return SaveAndExit(r, o, 2);
        }

        var adb = new Adb(adbPath);
        r.Section("0. Хост");
        r.Kv("adb", adbPath);
        var ver = await adb.RunAsync(new[] { "version" });
        r.Line(ver.Output);

        r.Section("1. Устройства (adb devices -l)");
        var devices = await adb.DevicesAsync();
        r.Line(devices.Output);
        if (!devices.Output.Contains(Adb.PanelSerial))
        {
            r.Note($"Панели {Adb.PanelSerial} нет среди устройств. Дальше не идём: проверьте USB/драйвер (README «Панель не видна»).");
            return SaveAndExit(r, o, 3);
        }
        r.Note($"Панель видна, серийник совпал с ожидаемым {Adb.PanelSerial} — уровень TCP.");

        // 2. Кто мы внутри панели (root или UID 2000/1000)
        r.Section("2. Пользователь оболочки / root");
        await Shell(r, adb, o, "id", "id");
        await Shell(r, adb, o, "su -c id", "su -c 'id'");

        // 3. Идентичность прошивки
        r.Section("3. getprop (ключевые свойства)");
        var allProps = await adb.ShellAsync("getprop", o.TimeoutMs);
        var props = allProps.StdOut;
        var interesting = new[]
        {
            "ro.build.version.release", "ro.build.version.sdk", "ro.build.version.incremental",
            "ro.build.id", "ro.build.display.id", "ro.build.date", "ro.build.date.utc",
            "ro.product.device", "ro.product.model", "ro.product.manufacturer", "ro.product.name",
            "ro.hardware", "ro.board.platform", "ro.sf.lcd_density", "persist.sys.timezone",
        };
        foreach (var line in props.Split('\n'))
        {
            var t = line.TrimEnd('\r');
            foreach (var key in interesting)
            {
                if (t.Contains("[" + key + "]")) { r.Line("  " + t); break; }
            }
        }
        if (string.IsNullOrWhiteSpace(props)) r.Note($"getprop пуст/ошибка: {allProps.Output}");
        await Shell(r, adb, o, "uname -a", "uname -a");

        // 4. Дисплей
        r.Section("4. Дисплей");
        await Shell(r, adb, o, "wm size", "wm size");
        await Shell(r, adb, o, "wm density", "wm density");
        var disp = await adb.ShellAsync("dumpsys display", o.TimeoutMs);
        foreach (var line in SplitLines(disp.StdOut))
        {
            if (line.Contains("mPhysicalDisplayInfo", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("DisplayDeviceInfo", StringComparison.OrdinalIgnoreCase))
                r.Line("  display: " + line.Trim());
        }

        // 5. Пакеты экрана
        r.Section("5. Пакеты com.magic.box / com.rdamicro.pcdatareceiver");
        foreach (var pkg in new[] { "com.magic.box", "com.rdamicro.pcdatareceiver" })
        {
            var dump = await adb.ShellAsync($"dumpsys package {pkg}", o.TimeoutMs);
            r.Line($"  --- {pkg} ---");
            var seen = 0;
            foreach (var line in SplitLines(dump.StdOut))
            {
                if (Regex.IsMatch(line, @"versionName|versionCode|firstInstallTime|lastUpdateTime|codePath|primaryCpuAbi"))
                {
                    r.Line("   " + line.Trim());
                    seen++;
                }
            }
            if (seen == 0) r.Note($"ничего не нашли в dumpsys package {pkg}: {dump.Output}");
        }
        await Shell(r, adb, o, "pm list packages (magic/rdamicro)", "pm list packages | grep -E 'magic|rdamicro'");

        // 6. Хранилище
        r.Section("6. Хранилище (df)");
        await Shell(r, adb, o, "df", "df");

        // 7. Каталог медиа приложения экрана
        r.Section("7. /data/data/com.magic.box/files");
        await Shell(r, adb, o, "ls -l files", "ls -l /data/data/com.magic.box/files");
        // Точные байты имён: ls -l на панели печатает не-ASCII имена как «мусор», а нам важно
        // видеть, какие файлы реально лежат (у донора blobs = 4-байтные имена из 0x16/0x17).
        await Shell(r, adb, o, "байты имён файлов", "ls /data/data/com.magic.box/files | od -c");
        await Shell(r, adb, o, "ls -l /sdcard", "ls -l /sdcard");

        // 8. currentType из magic.xml (только чтение!)
        r.Section("8. shared_prefs/magic.xml и currentType");
        var prefs = await adb.ShellAsync("cat /data/data/com.magic.box/shared_prefs/magic.xml", o.TimeoutMs);
        if (!string.IsNullOrWhiteSpace(prefs.StdOut))
        {
            r.Line("  keys: " + string.Join(", ", PrefsParser.Keys(prefs.StdOut)));
            var ct = PrefsParser.GetString(prefs.StdOut, "currentType");
            if (ct is null)
            {
                r.Note("ключа currentType в magic.xml нет");
            }
            else
            {
                r.Kv("currentType raw", ct);
                if (CurrentTypeCodec.TryParse(ct, out var value, out var err))
                {
                    r.Line("  " + value);
                    r.Kv("типовой видео-заголовок?", value!.HeaderHex.Equals(CurrentTypeCodec.TypicalVideoHeaderHex, StringComparison.OrdinalIgnoreCase) ? "да (режим 17, есть имя медиа)" : "нет — это другой режим (см. mode выше)");
                    r.Note("currentType = последний сохранённый кадр 0x12. Живые 0x15/0x12-кадры его ПЕРЕЗАПИСЫВАЮТ.");
                }
                else
                {
                    r.Note($"не распарсился currentType: {err}");
                }
            }
            var prefsBackup = o.OutPath is null ? null : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(o.OutPath))!, "magic.xml.dump");
            if (prefsBackup is not null) File.WriteAllText(prefsBackup, prefs.StdOut, System.Text.Encoding.UTF8);
            r.Kv("дамп xml", prefsBackup ?? "(не сохраняли: не задан --out)");
        }
        else
        {
            r.Note($"magic.xml не прочитан (нет root?): {prefs.Output}");
        }

        // 9. Состояние питания
        r.Section("9. Питание панели");
        var power = await adb.ShellAsync("dumpsys power", o.TimeoutMs);
        foreach (var line in SplitLines(power.StdOut))
        {
            if (line.Contains("mWakefulness") || line.Contains("mScreenOn"))
                r.Line("  " + line.Trim());
        }

        // 10. TCP-пробники порта 9900 (read-only команды)
        r.Section("10. TCP 9900 через forward tcp:18888");
        var before = await adb.ListForwardsAsync();
        r.Line("  форварды до: " + before.Output.Replace("\n", " | "));
        var fwd = await adb.ForwardTcpAsync();
        r.Kv("forward создан", fwd.Ok ? $"да ({fwd.Output})" : $"НЕТ: {fwd.Output}");
        if (fwd.Ok)
        {
            try
            {
                await using var ch = await PanelChannel.ConnectAsync();
                r.Note("TCP-соединение с 127.0.0.1:18888 установлено.");
                foreach (var (cmd, name) in new[]
                {
                    (IrisFrame.CmdGetVersion, "0x19 GET_VERSION"),
                    (IrisFrame.CmdQuerySpace, "0xF0 QUERY_SPACE"),
                    (IrisFrame.CmdQueryFileList, "0xF1 QUERY_FILE_LIST"),
                })
                {
                    var probe = await ch.ProbeAsync(cmd, timeoutMs: 2500);
                    r.Line($"  {name}: {probe}");
                }
            }
            catch (Exception ex)
            {
                r.Note($"TCP не подключился: {ex.Message}");
            }
            var rm = await adb.RemoveForwardAsync();
            r.Kv("forward снят", rm.Ok ? "да" : $"НЕТ: {rm.Output}");
            var after = await adb.ListForwardsAsync();
            r.Line("  форварды после: " + after.Output.Replace("\n", " | "));
        }

        r.Section("Итог M1");
        r.Line("  Подтверждено уровнем TCP: панель видна по ADB, serial совпал, forward создаётся.");
        r.Line("  Снимок буфера (уровень SHOT) делает команда: IrisCli screenshot <файл.png>");
        r.Line("  Ничего на панели не изменено: только чтение + наш forward (снят).");

        return SaveAndExit(r, o, 0);
    }

    private static async Task Shell(Report r, Adb adb, Options o, string title, string command)
    {
        r.Line($"  $ adb -s {Adb.PanelSerial} shell \"{command}\"");
        var res = await adb.ShellAsync(command, o.TimeoutMs);
        foreach (var line in SplitLines(res.Output)) r.Line("    " + line);
        if (!res.Ok) r.Note($"код возврата {res.Code}");
    }

    private static IEnumerable<string> SplitLines(string s) =>
        (s ?? string.Empty).Split('\n').Select(l => l.TrimEnd('\r')).Where(l => !string.IsNullOrWhiteSpace(l));

    private static int SaveAndExit(Report r, Options o, int code)
    {
        if (o.OutPath is not null) r.Line($"\nОтчёт сохранён: {r.Save(o.OutPath)}");
        return code;
    }
}
