using System.Reflection;

namespace IrisPanel.Core;

/// <summary>
/// Номер версии программы (просьба человека 23.12: «хочу, чтобы вместо просто "IRIS Panel" было
/// IRIS Panel и номер версии»). Берём его из самой сборки: `tools/publish.ps1` пишет
/// `-p:Version/-p:AssemblyVersion/-p:FileVersion`, поэтому в релизе это настоящие 0.0.48, а в
/// сборке из исходников версии нет — и мы честно пишем «dev», а не выдумываем число.
/// </summary>
public static class VersionInfo
{
    /// <summary>«0.0.48» из версии сборки; «dev», если версия нулевая (сборка из исходников) или
    /// её нет вовсе. Четвёртый компонент (ревизия) не показываем: publish ставит туда 0.</summary>
    public static string LabelOf(Version? v)
        => v is null || (v.Major == 0 && v.Minor == 0 && v.Build == 0) ? "dev" : $"{v.Major}.{v.Minor}.{v.Build}";

    /// <summary>Версия того EXE, который запущен (для тестов это хост тестов — отсюда «dev»).
    /// Берём <see cref="Assembly.GetEntryAssembly"/>, а не Core.dll: в single-file сборке ссылка
    /// на Core всё равно ведёт на тот же процесс, а номер пишет публикация для всех проектов.</summary>
    public static string Label => LabelOf((Assembly.GetEntryAssembly() ?? typeof(VersionInfo).Assembly).GetName().Version);

    /// <summary>Значок для подписей: «v0.0.48», либо «dev» (без буквы v, чтобы не читалось как
    /// «версия dev»).</summary>
    public static string Badge => Label == "dev" ? "dev" : "v" + Label;
}
