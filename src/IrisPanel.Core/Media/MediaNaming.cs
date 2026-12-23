using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IrisPanel.Core.Media;

/// <summary>
/// Имена файлов на панели: `<цифры>.mp4` (см. <see cref="CurrentTypeCodec.SafeMediaName"/>).
/// Правило из замера 2026-12-13 (падения MagicBox): **играющий файл нельзя перезаписывать** —
/// имя должно быть производным от содержимого, тогда изменённый контент это всегда новое имя,
/// а старый файл остаётся нетронутым, пока играет.
/// </summary>
public static class MediaNaming
{
    /// <summary>SHA-256 файла (hex, нижний регистр).</summary>
    public static string Sha256(string path)
    {
        using var fs = File.OpenRead(path);
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// Детерминированное имя по хэшу: первые 8 hex-разрядов → число (до 10 цифр) + ".mp4".
    /// Один и тот же файл всегда даёт одно и то же имя; изменённый контент — всегда другое имя.
    /// </summary>
    public static string PanelNameFor(string sha256Hex)
    {
        if (string.IsNullOrWhiteSpace(sha256Hex) || sha256Hex.Length < 8)
            throw new ArgumentException("нужен hex SHA-256 длиной >= 8", nameof(sha256Hex));
        var n = uint.Parse(sha256Hex.AsSpan(0, 8), System.Globalization.NumberStyles.HexNumber);
        return n.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".mp4";
    }

    public static string NameForFile(string path) => PanelNameFor(Sha256(path));

    public static bool IsValid(string name) => CurrentTypeCodec.SafeMediaName.IsMatch(name);

    /// <summary>
    /// То же, но с учётом имён, которые уже лежат на панели: если базовое имя занято другим
    /// содержимым, детерминированно сдвигаем (следующие 8 разрядов хэша + счётчик).
    /// </summary>
    public static string PanelNameFor(string sha256Hex, IEnumerable<string> taken)
    {
        var baseName = PanelNameFor(sha256Hex);
        var takenSet = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        if (!takenSet.Contains(baseName)) return baseName;
        var h = long.Parse(sha256Hex.AsSpan(8, 8), System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture);
        for (long i = 1; i < 1000; i++)
        {
            var candidate = ((h + i) % 10_000_000_000L).ToString(System.Globalization.CultureInfo.InvariantCulture) + ".mp4";
            if (!takenSet.Contains(candidate)) return candidate;
        }
        return baseName;
    }

    public static string PanelNameForFile(string path, IEnumerable<string> taken) => PanelNameFor(Sha256(path), taken);
}

/// <summary>
/// Локальный индекс загруженного контента (нужен и нам, и карусели M6): хэш → имя на панели.
/// Хранится рядом с EXE/артефактами, человек может править руками.
/// </summary>
public sealed class MediaLibrary
{
    public sealed record Entry(string Sha256, string Name, long Size, string Local, DateTimeOffset UploadedAt);

    private readonly List<Entry> _entries = new();
    public IReadOnlyList<Entry> Entries => _entries;

    public string Path { get; }

    public MediaLibrary(string path) => Path = path;

    public Entry? FindBySha(string sha) => _entries.FirstOrDefault(e => e.Sha256 == sha);
    public Entry? FindByName(string name) => _entries.FirstOrDefault(e => e.Name == name);

    public Entry Remember(string sha, string name, long size, string local)
    {
        var e = new Entry(sha, name, size, local, DateTimeOffset.Now);
        _entries.RemoveAll(x => x.Sha256 == sha || x.Name == name);
        _entries.Add(e);
        Save();
        return e;
    }

    public static MediaLibrary Load(string path)
    {
        var lib = new MediaLibrary(path);
        if (!File.Exists(path)) return lib;
        try
        {
            // Читаем через десериализатор с PropertyNameCaseInsensitive: файл правит человек руками,
            // а record сериализуется в PascalCase — на этом тест и споткнулся.
            var items = JsonSerializer.Deserialize<List<Entry>>(
                File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (items is null) return lib;
            foreach (var e in items)
                if (!string.IsNullOrWhiteSpace(e.Sha256) && !string.IsNullOrWhiteSpace(e.Name))
                    lib._entries.Add(e);
        }
        catch (JsonException) { /* пустой индекс хуже, чем его отсутствие — начинаем с чистого */ }
        return lib;
    }

    public void Save()
    {
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(_entries, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
        File.WriteAllText(Path, json, new UTF8Encoding(false));
    }

    private static string Str(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString()!,
            // size хранится числом — читаем как есть, парсеры ниже ждут строку
            JsonValueKind.Number => v.GetRawText(),
            _ => "",
        };
    }
}

/// <summary>
/// Разбор листинга `ls -l` каталога files/ — чтобы знать, что уже лежит на панели и какого размера
/// (главная защита от перезаписи играющего файла). Чистая функция, тестируется без железа.
/// </summary>
public static class PanelFiles
{
    /// <param name="IsDirectory">Строка началась с `d` — это каталог, а не файл (удалять его как
    /// медиа нельзя; в `files/` панели такие есть).</param>
    public sealed record FileInfo(string Name, long Size, string? Date, bool IsDirectory = false);

    private static readonly Regex Line = new(
        @"^[-dl]\s*\S+\s+\S+\s+\S+\s+(?<size>\d+|-)\s+(?<date>\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2})\s+(?<name>.+)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static IReadOnlyList<FileInfo> ParseLs(string output)
    {
        var list = new List<FileInfo>();
        if (string.IsNullOrWhiteSpace(output)) return list;
        foreach (var raw in output.Split('\n'))
        {
          var line = raw.TrimEnd('\r');
          if (line.Length == 0 || line.StartsWith("total", StringComparison.OrdinalIgnoreCase)) continue;
          bool isDir = line.Length > 0 && line[0] == 'd';
          var m = Line.Match(line);
          if (!m.Success) continue;
          var name = m.Groups["name"].Value.Trim();
          if (name is "." or "..") continue;
          var sizeText = m.Groups["size"].Value;
          list.Add(new FileInfo(name, sizeText == "-" ? 0 : long.Parse(sizeText), m.Groups["date"].Value, isDir));
        }
        return list;
    }

    public static long? SizeOf(IReadOnlyList<FileInfo> files, string name) =>
        files.FirstOrDefault(f => f.Name == name)?.Size;

    /// <summary>Наши имена — только `<цифры>.mp4`; чужие (thumb.jpg, блобы) не трогаем никогда.</summary>
    public static IEnumerable<FileInfo> Ours(IReadOnlyList<FileInfo> files) =>
        files.Where(f => MediaNaming.IsValid(f.Name));
}
