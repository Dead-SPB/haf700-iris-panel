using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace IrisPanel.Core.Tooling;

/// <summary>
/// Поиск и запуск ffmpeg.exe (sidecar, GPL-сборка). Аргументы всегда строит
/// <see cref="Media.FfmpegArgs"/> — здесь только запуск и сбор вывода.
/// </summary>
public static class Ffmpeg
{
    public static string? Locate(string? baseDir = null)
    {
        baseDir ??= AppContext.BaseDirectory;
        var dirs = new List<string> { baseDir, Environment.CurrentDirectory };
        // папка самого EXE — первая: в single-file-публикации BaseDirectory указывает на временную
        // папку распаковки, а runtime\ffmpeg.exe лежит рядом с EXE
        var exeDir = Path.GetDirectoryName(Environment.ProcessPath ?? "");
        if (!string.IsNullOrEmpty(exeDir)) dirs.Insert(0, exeDir);
        var parent = Directory.GetParent(baseDir.TrimEnd(Path.DirectorySeparatorChar))?.FullName;
        if (parent is not null) dirs.Add(parent);

        var candidates = new List<string>();
        foreach (var d in dirs)
        {
            candidates.Add(Path.Combine(d, "runtime", "ffmpeg.exe"));
            candidates.Add(Path.Combine(d, "ffmpeg.exe"));
        }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            candidates.Add(Path.Combine(dir.Trim(), "ffmpeg.exe"));

        foreach (var c in candidates)
            if (!string.IsNullOrEmpty(c) && File.Exists(c)) return c;
        return null;
    }

    public readonly record struct EncodeResult(bool Ok, int ExitCode, string Output, string CommandLine, string OutputFile);

    /// <summary>Перекодировать в формат панели. Синхроно: клип короткий, UI-слоя здесь нет.</summary>
    public static async Task<EncodeResult> EncodeAsync(string ffmpegPath, IReadOnlyList<string> args, CancellationToken ct = default)
    {
        // тот же риск, что и с adb.exe: процесс, рождённый на разрушении сеанса, не инициализирует
        // DLL, и человек получает окно «0xc0000142» (фото 29.12). Кодирование при выключении не нужно.
        if (!ShutdownGuard.ChildProcessesAllowed)
            throw new InvalidOperationException("система завершает работу — ffmpeg не запускаем");

        var psi = new ProcessStartInfo(ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start вернул null");
        var outT = p.StandardOutput.ReadToEndAsync();
        var errT = p.StandardError.ReadToEndAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            return new EncodeResult(false, -1, "ffmpeg: таймаут 5 минут", ToCli(args), args[^1]);
        }

        var output = (await outT).Trim() + Environment.NewLine + (await errT).Trim();
        return new EncodeResult(p.ExitCode == 0, p.ExitCode, output, ToCli(args), args[^1]);
    }

    public static string ToCli(IReadOnlyList<string> args) =>
        "ffmpeg " + string.Join(' ', args.Select(a => a.Contains(' ') ? "\"" + a + "\"" : a));

    /// <summary>Простая замена значения key в тексте prefs-XML (без разбора XML: панель пишет что угодно).</summary>
    public static string ReplacePrefString(string xml, string key, string newValue)
    {
        var pattern = $"(<string\\s+name=\"{Regex.Escape(key)}\"\\s*>)(.*?)(</string>)";
        var re = new Regex(pattern, RegexOptions.Singleline);
        if (!re.IsMatch(xml))
            throw new InvalidOperationException($"в тексте prefs нет строки <string name=\"{key}\"> — нечего менять");
        return re.Replace(xml, m => m.Groups[1].Value + newValue + m.Groups[3].Value);
    }
}
