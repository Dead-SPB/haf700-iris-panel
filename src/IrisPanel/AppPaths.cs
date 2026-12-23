using System.IO;

namespace IrisPanel.App;

/// <summary>
/// Папка, рядом с которой живут все файлы программы: настройки, библиотека медиа, калибровка,
/// журнал, `runtime\`. Для single-file это НЕ та папка, из которой что-то разворачивается:
/// `AppContext.BaseDirectory` указывает во временный каталог распаковки, и файлы «пропадали»
/// при каждом запуске (проверено на релизе v0.0.8). Поэтому — каталог самого exe.
/// </summary>
public static class AppPaths
{
    public static string Dir { get; } = Resolve();

    private static string Resolve()
    {
        var exe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exe))
        {
            var d = Path.GetDirectoryName(exe);
            if (!string.IsNullOrEmpty(d)) return d;
        }
        return AppContext.BaseDirectory;
    }

    public static string Logs => Path.Combine(Dir, "logs");
}
