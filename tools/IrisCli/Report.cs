using System.Text;

namespace IrisCli;

/// <summary>Журнал отчёта: печатает в консоль и копит полный текст для файла в evidence/.</summary>
public sealed class Report
{
    private readonly StringBuilder _sb = new();

    public void Line(string text = "")
    {
        Console.WriteLine(text);
        _sb.AppendLine(text);
    }

    public void Section(string title)
    {
        Line();
        Line("=== " + title + " ===");
    }

    public void Kv(string key, object value) => Line($"  {key}: {value}");

    public void Note(string text) => Line("  ! " + text);

    public string Text => _sb.ToString();

    public string Save(string path)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, _sb.ToString(), Encoding.UTF8);
        return full;
    }
}

/// <summary>
/// Мелкий разбор опций CLI: именованные --опции [--значение], позиционные — в Rest.
/// Флаги (без значения) попадают в Named со значением null.
/// </summary>
public sealed class Options
{
    public string? AdbPath;
    public string? OutPath;
    public int TimeoutMs = 20_000;
    public List<string> Rest { get; } = new();
    public Dictionary<string, string?> Named { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public bool Has(string name) => Named.ContainsKey(name);
    public string? Get(string name) => Named.TryGetValue(name, out var v) ? v : null;
    public int GetInt(string name, int def) =>
        Named.TryGetValue(name, out var v) && int.TryParse(v, out var i) ? i : def;
    public double GetDouble(string name, double def) =>
        Named.TryGetValue(name, out var v) &&
        double.TryParse(v, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : def;

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a.StartsWith("--", StringComparison.Ordinal))
            {
                var name = a[2..];
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    var value = args[++i];
                    o.Named[name] = value;
                    switch (name)
                    {
                        case "adb": o.AdbPath = value; break;
                        case "out": o.OutPath = value; break;
                        case "timeout" when int.TryParse(value, out var ms): o.TimeoutMs = ms; break;
                    }
                }
                else
                {
                    o.Named[name] = null;
                }
            }
            else
            {
                o.Rest.Add(a);
            }
        }
        return o;
    }
}
