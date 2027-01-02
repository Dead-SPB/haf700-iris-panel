using System.Diagnostics;

namespace IrisPanel.Core.Tooling;

/// <summary>Что приложение знает о здоровье панели в данный момент (снимок по adb).</summary>
/// <param name="SerialVisible">Панель видна в `adb devices`.</param>
/// <param name="ProcessAlive">`com.magic.box` запущен.</param>
/// <param name="ListenerUp">Кто-то слушает 9900 (это сервер MagicBox — наш канал).</param>
/// <param name="CrashCount">Число am_crash в events-буфере для magic.box.</param>
/// <param name="Awake">Экран панели в состоянии Awake (иначе кадр всё равно не увидят).</param>
public sealed record PanelHealth(bool SerialVisible, bool ProcessAlive, bool ListenerUp,
    int CrashCount, bool Awake, bool UsbNodeVisible = false)
{
    public bool ChannelUsable => SerialVisible && ProcessAlive && ListenerUp;
}

/// <summary>Действие надзора. Отдельно от IO, чтобы решение можно было покрыть тестами.</summary>
public enum HealthAction
{
    /// <summary>Всё хорошо — ничего не делаем.</summary>
    None,
    /// <summary>Процесс есть, а сервера нет: лечим `am force-stop com.magic.box`, HOME поднимет сам.</summary>
    RestartMagicBox,
    /// <summary>Процесса нет: тоже нужен force-stop + HOME (обычный путь запуска — лаунчер панели).</summary>
    StartMagicBox,
    /// <summary>Панель не видна в adb: это USB-уровень, перезапуском приложения не лечится.</summary>
    WaitUsb,
    /// <summary>
    /// Панель на USB есть (Windows её перечисляет), но `adb devices` её не показывает — значит врут
    /// не провода, а adb-сервер. Лечится `adb kill-server` + `adb start-server`.
    /// Случай 2026-12-18 21:50: приложение 8 минут писало «панель не видна в adb», надзор разводил
    /// руками, а панель была на месте (PnP: VID_18D1 & PID_5D21 OK). На машине два adb разной версии
    /// (наш platform-tools 37.0.3 и `C:\adb\adb.exe` 36.0.0) — клиент другой версии глушит чужой
    /// сервер, и в момент переглядки список устройств пустой.
    /// </summary>
    RestartAdbServer,
    /// <summary>Панель спит/выключена: кадры слать бессмысленно, ждём пробуждения.</summary>
    WaitScreen,
}

/// <summary>
/// Правила надзора за панелью (M6/M8). Заметено 2026-12-15: у живого процесса MagicBox может
/// пропасть LISTEN на 9900 (процесс есть, UI рисует, am_crash=0, а в /proc/net/tcp6 нет 26AC).
/// В этом состоянии pull-цикл висит без канала, а лечится только перезапуском приложения панели —
/// поэтому суточный прогон обязан это замечать и чинить сам.
/// </summary>
public static class PanelHealthRules
{
    public static HealthAction Decide(PanelHealth h)
    {
        if (!h.SerialVisible) return h.UsbNodeVisible ? HealthAction.RestartAdbServer : HealthAction.WaitUsb;
        if (!h.Awake) return HealthAction.WaitScreen;
        if (!h.ProcessAlive) return HealthAction.StartMagicBox;
        if (!h.ListenerUp) return HealthAction.RestartMagicBox;
        return HealthAction.None;
    }

    /// <summary>Человеческое объяснение действия — для журнала окна и CLI.</summary>
    public static string Explain(HealthAction a) => a switch
    {
        HealthAction.None => "панель в порядке",
        HealthAction.RestartMagicBox => "процесс панели жив, но порт 9900 не слушается → am force-stop com.magic.box",
        HealthAction.StartMagicBox => "процесса com.magic.box нет → force-stop + HOME поднимет лаунчер панели",
        HealthAction.WaitUsb => "панель не видна в adb — это USB-уровень, приложение тут не поможет",
        HealthAction.RestartAdbServer =>
            "панель на USB есть, но adb её не показывает → перезапускаем adb-сервер (kill-server/start-server)",
        HealthAction.WaitScreen => "панель не в Awake — ждём, кадры всё равно не увидят",
        _ => "неизвестное действие",
    };
}

/// <summary>Сбор показателей по adb и лечение перезапуском приложения панели.</summary>
public static class PanelHealthProbe
{
    public static async Task<PanelHealth> ReadAsync(Adb adb, int timeoutMs = 15_000, CancellationToken ct = default)
    {
        var devices = await adb.DevicesAsync(ct);
        if (!devices.Output.Contains(Adb.PanelSerial))
            return new PanelHealth(false, false, false, 0, false, await UsbNodeVisibleAsync(ct: ct));

        var ps = await adb.ShellAsync("ps | grep 'com.magic.box$'", timeoutMs, ct);
        var net = await adb.ShellAsync("netstat -tln | grep 9900", timeoutMs, ct);
        var crashes = await adb.ShellAsync("logcat -d -b events | grep am_crash | grep -c magic", timeoutMs, ct);
        var power = await adb.ShellAsync("dumpsys power | grep mWakefulness=", timeoutMs, ct);

        int.TryParse(crashes.StdOut.Trim(), out var crashCount);
        return new PanelHealth(
            SerialVisible: true,
            ProcessAlive: ps.StdOut.Contains("com.magic.box"),
            ListenerUp: net.StdOut.Contains("9900"),
            CrashCount: crashCount,
            Awake: power.StdOut.Contains("Awake"));
    }

    /// <summary>Перезапуск приложения панели: force-stop, затем HOME (лаунчер поднимает SplashActivity).</summary>
    public static async Task RestartMagicBoxAsync(Adb adb, int timeoutMs = 20_000, CancellationToken ct = default)
    {
        await adb.ShellAsync("am force-stop com.magic.box", timeoutMs, ct);
        await Task.Delay(2_000, ct);
        await adb.ShellAsync("input keyevent KEYCODE_HOME", timeoutMs, ct);
    }

    /// <summary>
    /// Видит ли Windows панель как USB-устройство. Отличает «вылетел кабель/панель» от «врёте adb».
    /// pnputil печатает экземпляры устройств на любом языке локализации, а VID_18D1 (наш гад) и
    /// VID_2516 (стковой состав) — ASCII.
    /// </summary>
    public static async Task<bool> UsbNodeVisibleAsync(int timeoutMs = 12_000, CancellationToken ct = default)
    {
        try
        {
            using var p = new Process
            {
                StartInfo = new ProcessStartInfo("pnputil.exe", "/enum-devices /connected")
                {
                    RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
                },
            };
            p.Start();
            var output = await p.StandardOutput.ReadToEndAsync(ct);
            // к этому моменту поток уже дочитан до EOF, осталось дождаться выхода процесса
            if (!p.WaitForExit(Math.Min(timeoutMs, 5_000)))
            {
                try { p.Kill(entireProcessTree: true); } catch { /* уже завершился */ }
                return false;
            }
            return output.Contains("VID_18D1", StringComparison.OrdinalIgnoreCase)
                || output.Contains("VID_2516", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Починка потерянного adb-списка — лесенкой, от дешёвого к дорогому. Панель это не касается:
    /// рвётся только наш USB-туннель. Возвращает, появилась ли панель в списке.
    ///
    /// Раньше первым шагом всегда шёл `kill-server`, и именно он ронял adb.exe с 0xc0000409 (WER
    /// 01.01 17:19:10): убивать сервер — тянет убить и свой же. Поэтому сначала идемпотентный
    /// `start-server` (он ничего не убивает, а наш сервер на порту `Adb.ServerPort` либо есть, либо
    /// поднимается), и только если панель так и не появилась — убиваем и поднимаем заново.
    /// </summary>
    public static async Task<bool> RestartAdbServerAsync(Adb adb, CancellationToken ct = default)
    {
        await adb.RunAsync(new[] { "start-server" }, 30_000, ct);
        await Task.Delay(2_500, ct);
        if ((await adb.DevicesAsync(ct)).Output.Contains(Adb.PanelSerial)) return true;

        await adb.RunAsync(new[] { "kill-server" }, 20_000, ct);
        await Task.Delay(1_500, ct);
        await adb.RunAsync(new[] { "start-server" }, 30_000, ct);
        await Task.Delay(2_500, ct);
        return (await adb.DevicesAsync(ct)).Output.Contains(Adb.PanelSerial);
    }

    /// <summary>
    /// Чужой adb в PATH. Раньше это была вероятная причина пустого списка (клиент другой версии убивает
    /// чужой сервер); теперь мы сидим на своём порту (`Adb.ServerPort`), поэтому это справочная
    /// информация, а не обвинение — человеку всё равно стоит о ней знать.
    /// </summary>
    public static string? ForeignAdbOnPath(string? ourAdbPath)
    {
        var ours = Path.GetFullPath(ourAdbPath ?? "").TrimEnd(Path.DirectorySeparatorChar);
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate;
            try { candidate = Path.GetFullPath(Path.Combine(dir.Trim(), "adb.exe")); }
            catch (Exception) { continue; }
            if (File.Exists(candidate) && !string.Equals(candidate, ours, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }
        return null;
    }
}
