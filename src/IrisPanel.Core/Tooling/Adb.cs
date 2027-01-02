using System.Diagnostics;
using System.Text;

namespace IrisPanel.Core.Tooling;

/// <summary>
/// Обёртка над adb.exe. Железобезопасность (§6 PROMPT.md): любая команда к панели идёт
/// СТРОГО серийнику <see cref="PanelSerial"/> — никогда «первому найденному» устройству.
/// Никаких adb tcpip, своих forward'ов снимаем при выходе.
/// </summary>
public sealed class Adb
{
    /// <summary>Фиксированный serial панели (RESEARCH.md §1, уровень TCP).</summary>
    public const string PanelSerial = "1234567890ABCDEF";

    /// <summary>Наш порт loopback-forward'а. Штатный MasterPlus+ ищет 8888 — не конфликтует.</summary>
    public const int LocalPanelPort = 18888;
    public const int DevicePanelPort = 9900;

    /// <summary>
    /// Порт НАШЕГО adb-сервера. Общепринятый 5037 занимают все подряд: на машине человека в PATH
    /// лежит `C:\adb\adb.exe` (platform-tools 36.0.0), а мы возим свой 37.0.3. Клиент другой версии
    /// видит чужой сервер, убивает его и поднимает свой («server version doesn't match, killing
    /// existing server») — из-за этого список устройств пустел, а надзор каждые пару минут запускал
    /// `kill-server`, который ронял adb.exe с 0xc0000409 (WER 01.01 17:19:10). Сидим на 5038: нас
    /// чужой adb не трогает, и нам не нужно его убивать.
    /// </summary>
    public const int ServerPort = 5038;

    /// <summary>
    /// Оборачивает команды в `-P <наш порт>`. Если вызывающий сам указал `-P` (диагностика, `IrisCli`),
    /// не трогаем.
    /// </summary>
    public static IReadOnlyList<string> WithPort(IReadOnlyList<string> args)
    {
        if (args.Contains("-P")) return args;
        var list = new List<string>(args.Count + 2) { "-P", ServerPort.ToString() };
        list.AddRange(args);
        return list;
    }

    /// <summary>
    /// Windows сворачивает сеанс: выключение, перезагрузка или выход из учётки. Ставит это UI-слой
    /// на `SessionEnding`; `Environment.HasShutdownStarted` подхватывает случай, когда нас убивают
    /// без спросу; `ShutdownGuard.OsIsShuttingDown()` подхватывает гонку — когда вызов уже летит в
    /// `Process.Start`, а наш обработчик ещё не выполнился (фото человека 29.12 01:55:22 и ровно та
    /// же секунда в журнале). Пока что-то из этого стоит, `adb.exe` не запускаем вообще: процесс,
    /// рождённый на разрушении сеанса, не может инициализировать свои DLL, и Windows показывает
    /// человеку окно «adb.exe — Application Error … (0xc0000142)» (замечание 23.12: «при выключении
    /// компа всегда вылезает ошибка adb 0xc0000142», 01.01: «и так каждый раз при выключении»).
    /// </summary>
    public static bool ShutdownStarted
    {
        get => ShutdownGuard.Stopping;
        set => ShutdownGuard.Stopping = value;
    }

    /// <summary>Можно ли ещё запускать дочерние процессы (false = система завершает работу).</summary>
    public static bool SpawnAllowed => ShutdownGuard.ChildProcessesAllowed;

    private readonly string _exe;

    public Adb(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            throw new FileNotFoundException("adb.exe не найден", exePath);
        _exe = exePath;
    }

    /// <summary>
    /// Ищем adb.exe: сначала sidecar рядом с исполняемым файлом/рабочей папкой (релизная раскладка
    /// §2.4: &lt;папка&gt;\runtime\adb.exe), затем PATH, затем типичные места.
    /// </summary>
    public static string? Locate(string? baseDir = null)
    {
        baseDir ??= AppContext.BaseDirectory;
        // явный путь важнее всех поисков: так настраивает себя CI и любой, у кого adb в необычном месте
        var fromEnv = Environment.GetEnvironmentVariable("IRIS_ADB");
        if (!string.IsNullOrWhiteSpace(fromEnv) && File.Exists(fromEnv)) return fromEnv;
        // для single-file-публикации BaseDirectory — временная папка распаковки, поэтому обязательно
        // смотрим папку самого EXE: иначе запуск из ярлыка с другой рабочей папкой остаётся без adb
        var dirs = new List<string> { baseDir, Environment.CurrentDirectory };
        var exeDir = Path.GetDirectoryName(Environment.ProcessPath ?? "");
        if (!string.IsNullOrEmpty(exeDir)) dirs.Insert(0, exeDir);
        var parent = Directory.GetParent(baseDir.TrimEnd(Path.DirectorySeparatorChar))?.FullName;
        if (parent is not null) dirs.Add(parent);
        // тесты запускаются из bin\Release\… и рабочая папка у testhost — не корень репозитория,
        // а `runtime/adb.exe` лежит в корне: поднимаемся вверх (23.12, так падал CI)
        for (var up = new DirectoryInfo(baseDir); up is not null && dirs.Count < 24; up = up.Parent)
            dirs.Add(up.FullName);

        var candidates = new List<string>();
        foreach (var d in dirs)
        {
            candidates.Add(Path.Combine(d, "runtime", "adb.exe"));
            candidates.Add(Path.Combine(d, "adb.exe"));
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            candidates.Add(Path.Combine(dir.Trim(), "adb.exe"));
        }

        candidates.Add(Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "", @"Android\Sdk\platform-tools\adb.exe"));
        candidates.Add(@"C:\adb\adb.exe");

        foreach (var c in candidates)
        {
            if (!string.IsNullOrEmpty(c) && File.Exists(c)) return c;
        }
        return null;
    }

    public readonly record struct AdbResult(int Code, string StdOut, string StdErr)
    {
        public bool Ok => Code == 0;

        /// <summary>stdout + stderr одним текстом (для логов и печати).</summary>
        public string Output =>
            string.IsNullOrWhiteSpace(StdErr) ? StdOut.TrimEnd()
            : string.IsNullOrWhiteSpace(StdOut) ? StdErr.TrimEnd()
            : StdOut.TrimEnd() + Environment.NewLine + StdErr.TrimEnd();
    }

    public Task<AdbResult> RunAsync(IReadOnlyList<string> args, int timeoutMs = 30_000, CancellationToken ct = default)
        => RunInternalAsync(args, timeoutMs, ct);

    private async Task<AdbResult> RunInternalAsync(IReadOnlyList<string> args, int timeoutMs, CancellationToken ct)
    {
        if (!SpawnAllowed)
            return new AdbResult(-3, "", "система завершает работу — adb не запускаем");

        var psi = new ProcessStartInfo(_exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in WithPort(args)) psi.ArgumentList.Add(a);

        Process? p;
        try
        {
            // второй раз прямо перед спавном: между проверкой выше и этой строкой выключение может
            // начаться, а окно ошибки человек получит именно за этот spawn
            if (!SpawnAllowed)
                return new AdbResult(-3, "", "система завершает работу — adb не запускаем");
            p = Process.Start(psi);
        }
        catch (Exception ex)
        {
            return new AdbResult(-2, "", $"Не удалось запустить {Path.GetFileName(_exe)}: {ex.Message}");
        }
        if (p is null) return new AdbResult(-2, "", "Process.Start вернул null");

        var stdoutTask = p.StandardOutput.ReadToEndAsync();
        var stderrTask = p.StandardError.ReadToEndAsync();

        // `adb devices` и `start-server`, не застав сервера, форкают adb-сервер, и тот наследует наши
        // трубки: EOF по stdout может не наступить никогда. `WaitForExit()`/`Dispose()` ждут дренажа
        // потоков и на такой команде висят вечности (02.01: тест «сервер на нашем порту отвечает»
        // положил прогон намертво). Поэтому выход процесса ждём на отдельном потоке, а сами
        // возвращаемся по таймауту, сколько успели прочитать — то и отдаём.
        var exitWait = Task.Run(() => { try { p.WaitForExit(); } catch { /* уже мёртв */ } });
        if (await Task.WhenAny(exitWait, Task.Delay(timeoutMs, ct)) != exitWait)
        {
            // убиваем только клиента: форкнутый сервер нам нужен живой
            try { p.Kill(entireProcessTree: false); } catch { /* уже мёртв */ }
            var to = $"[таймаут {timeoutMs} мс] adb {string.Join(' ', args)}";
            return new AdbResult(-1, SafeResult(stdoutTask), SafeResult(stderrTask) + Environment.NewLine + to);
        }

        // процесс вышел; обычно трубка закрывается вместе с ним. Ждём дренаж коротко: если его держит
        // форкнутый сервер, больше не ждём — иначе виснет до конца жизни процесса.
        await Task.WhenAny(Task.WhenAll(stdoutTask, stderrTask), Task.Delay(5_000));

        int code;
        try { code = p.ExitCode; } catch { code = -1; }
        try { p.Dispose(); } catch { /* трубку держит сервер — финализатор разберётся */ }
        return new AdbResult(code, SafeResult(stdoutTask), SafeResult(stderrTask));

        static string SafeResult(Task<string> t) => t.IsCompletedSuccessfully ? t.Result : "";
    }

    /// <summary>Команда в shell панели. Кавычки внутри — одинарные (shell на устройстве их понимает).</summary>
    public Task<AdbResult> ShellAsync(string command, int timeoutMs = 30_000, CancellationToken ct = default)
        => RunAsync(new[] { "-s", PanelSerial, "shell", command }, timeoutMs, ct);

    /// <summary>Команда через su (панель укомплектована root; проверяем в M1).</summary>
    public Task<AdbResult> SuAsync(string command, int timeoutMs = 30_000, CancellationToken ct = default)
        => ShellAsync($"su -c '{command}'", timeoutMs, ct);

    public Task<AdbResult> DevicesAsync(CancellationToken ct = default)
        => RunAsync(new[] { "devices", "-l" }, 20_000, ct);

    public Task<AdbResult> ForwardTcpAsync(int localPort = LocalPanelPort, int devicePort = DevicePanelPort, CancellationToken ct = default)
        => RunAsync(new[] { "-s", PanelSerial, "forward", $"tcp:{localPort}", $"tcp:{devicePort}" }, 20_000, ct);

    public Task<AdbResult> ListForwardsAsync(CancellationToken ct = default)
        => RunAsync(new[] { "-s", PanelSerial, "forward", "--list" }, 20_000, ct);

    /// <summary>Снимаем СВОЙ forward (§6). Порт чужой не трогаем.</summary>
    public Task<AdbResult> RemoveForwardAsync(int localPort = LocalPanelPort, CancellationToken ct = default)
        => RunAsync(new[] { "-s", PanelSerial, "forward", "--remove", $"tcp:{localPort}" }, 20_000, ct);

    public Task<AdbResult> PullAsync(string remotePath, string localPath, CancellationToken ct = default)
        => RunAsync(new[] { "-s", PanelSerial, "pull", remotePath, localPath }, 60_000, ct);

    public Task<AdbResult> PushAsync(string localPath, string remotePath, CancellationToken ct = default)
        => RunAsync(new[] { "-s", PanelSerial, "push", localPath, remotePath }, 120_000, ct);

    /// <summary>
    /// Снимок буфера панели (уровень SHOT): screencap в /sdcard, pull, удалить временный файл.
    /// Это главный инструмент разработки: PNG нужно ОТКРЫТЬ и посмотреть, а не только записать.
    /// </summary>
    public async Task<AdbResult> ScreencapAsync(string localPath, CancellationToken ct = default)
    {
        const string remote = "/sdcard/iris_screencap.png";
        var cap = await ShellAsync($"screencap -p {remote}", 30_000, ct);
        if (!cap.Ok) return cap;

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(localPath)) ?? ".");
        var pull = await PullAsync(remote, localPath, ct);
        await ShellAsync($"rm -f {remote}", 15_000, CancellationToken.None);
        return pull;
    }
}
