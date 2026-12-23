using IrisPanel.Core.Tooling;

namespace IrisPanel.Core.Media;

/// <summary>Один файл в каталоге `files/` панели.</summary>
/// <param name="Name">Имя как на панели (для наших — `<хэш>.mp4`).</param>
/// <param name="Size">Размер в байтах.</param>
/// <param name="ModifiedText">Дата изменения как её показывает панель (`yyyy-MM-dd HH:mm`, часы панели).</param>
/// <param name="IsVideo">Похож на ролик панели (.mp4).</param>
/// <param name="IsPlaying">Показан в currentType — удалать нельзя, плеер упадёт.</param>
/// <param name="InLibrary">Есть в нашей библиотеке медиа (то есть мы его заливали).</param>
public sealed record PanelMediaFile(string Name, long Size, string? ModifiedText, bool IsVideo,
    bool IsPlaying, bool InLibrary)
{
    /// <summary>
    /// Мусор: наш старый файл (заливали мы, но его нет в библиотеке) и он не играет. Именно такие
    /// файлы чистит кнопка «Удалить старьё». Файлы прошивки (thumb.jpg, служебные блобы) — не мусор:
    /// панель создала их сама, и её плеер их же читает.
    /// </summary>
    public bool IsJunk => IsOurs && !InLibrary && !IsPlaying;

    /// <summary>Имя в нашем формате (`<цифры>.mp4`) — то есть файл заливали мы, а не прошивка.</summary>
    public bool IsOurs => MediaNaming.IsValid(Name);

    /// <summary>Единицы нейтральные (MB/KB): этот текст уходит и в таблицу главного окна, и в
    /// журнал, а Core про переводы не знает — в английском интерфейсе «3,4 МБ» выглядел чужим.</summary>
    public string SizeText => Size >= 1024 * 1024
        ? $"{Size / (1024.0 * 1024.0):0.0} MB"
        : $"{Size / 1024.0:0} KB";
}

/// <summary>
/// Список медиа на панели и его разбор (M4/M6): человек жалуется на «старые фотки (мусор)» на экране —
/// чтобы их удалять, надо отличать наши файлы от чужих и не трогать играющий.
/// </summary>
public static class PanelMediaList
{
    public static async Task<IReadOnlyList<PanelMediaFile>> ListAsync(Adb adb,
        MediaLibrary? library = null, string? playingName = null,
        int timeoutMs = 20_000, CancellationToken ct = default)
    {
        var ls = await adb.ShellAsync($"ls -l {PanelBackup.FilesDir}", timeoutMs, ct);
        var current = playingName;
        if (current is null)
        {
            var prefs = await adb.ShellAsync($"cat {PanelBackup.MagicXmlPath}", timeoutMs, ct);
            var hex = PrefsParser.GetString(prefs.StdOut, "currentType");
            if (hex is not null && Core.Media.CurrentTypeCodec.TryParse(hex, out var v, out _) && v is not null)
                current = v.Name;
        }
        return Parse(ls.StdOut, current, library);
    }

    /// <summary>Разбор вывода `ls -l` (чистая функция, покрыта тестом на реальном выводе панели).</summary>
    public static IReadOnlyList<PanelMediaFile> Parse(string lsOutput, string? playingName = null,
        MediaLibrary? library = null)
    {
        var known = new HashSet<string>(
            (library?.Entries ?? Array.Empty<MediaLibrary.Entry>()).Select(e => e.Name),
            StringComparer.OrdinalIgnoreCase);
        var files = PanelFiles.ParseLs(lsOutput);
        var list = new List<PanelMediaFile>(files.Count);
        foreach (var f in files)
        {
            if (f.IsDirectory) continue;            // каталоги панели — не медиа
            bool video = f.Name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
            list.Add(new PanelMediaFile(
                f.Name,
                f.Size,
                f.Date,
                video,
                IsPlaying: string.Equals(f.Name, playingName, StringComparison.OrdinalIgnoreCase),
                InLibrary: known.Contains(f.Name)));
        }
        return list;
    }

    /// <summary>Что безопасно удалять: не играет и либо не наш, либо помечен на удаление.</summary>
    public static IReadOnlyList<PanelMediaFile> Removable(IEnumerable<PanelMediaFile> files) =>
        files.Where(f => !f.IsPlaying).ToList();

    /// <summary>
    /// Старьё, которое можно удалить без риска для прошивки: наши файлы (формат `<цифры>.mp4`),
    /// которых нет в библиотеке и которые не играют. Чужие файлы (thumb.jpg, служебные блобы
    /// прошивки) не трогаем: панель их создала сама.
    /// </summary>
    public static IReadOnlyList<PanelMediaFile> Junk(IEnumerable<PanelMediaFile> files) =>
        files.Where(f => f.IsJunk).ToList();
}
