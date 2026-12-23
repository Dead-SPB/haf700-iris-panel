using IrisPanel.Core.Media;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>
/// Разбор каталога `files/` панели: кто наш, кто играет, что можно удалить. Вывод `ls -l` —
/// настоящий, снят с панели 2026-12-15 (там же лежат блобы прошивки с недокументированными именами).
/// </summary>
public class PanelMediaListTests
{
    private const string Ls = """
        total 6120
        -rw------- system   system      41570 2026-12-14 20:36 1652401432.mp4
        -rw------- system   system      51054 2025-12-04 20:37 1764859023_thumb.jpg
        -rw------- system   system     319506 2026-12-15 19:31 4021128952.mp4
        -rw------- system   system          3 2025-12-04 20:37 state
        drwx--x--x system   system          - 2025-12-04 20:37 cache
        """;

    private static MediaLibrary Lib(params string[] names)
    {
        var lib = new MediaLibrary(Path.Combine(Path.GetTempPath(), "lib-" + Guid.NewGuid().ToString("N") + ".json"));
        foreach (var n in names) lib.Remember(n + "-sha", n, 100, "C:\\x\\" + n);
        return lib;
    }

    [Fact]
    public void РазборПознаётНашиФайлыПрочиеИКаталоги()
    {
        var files = PanelMediaList.Parse(Ls, playingName: "4021128952.mp4", library: Lib("1652401432.mp4"));

        Assert.Equal(4, files.Count);                       // каталог cache в вывод не попадает как файл
        var ours = files.Single(f => f.Name == "1652401432.mp4");
        Assert.True(ours.IsOurs);
        Assert.True(ours.InLibrary);
        Assert.False(ours.IsJunk);

        var playing = files.Single(f => f.Name == "4021128952.mp4");
        Assert.True(playing.IsPlaying);
        Assert.False(playing.IsJunk);                       // играющий файл мусором не считается

        var thumb = files.Single(f => f.Name == "1764859023_thumb.jpg");
        Assert.False(thumb.IsOurs);
        Assert.False(thumb.IsVideo);

        var blob = files.Single(f => f.Name == "state");
        Assert.False(blob.IsOurs);
        Assert.Equal(3, blob.Size);
    }

    [Fact]
    public void СтарьёЭтоНашиФайлыКоторыхНетВБиблиотекеИОниНеИграют()
    {
        var files = PanelMediaList.Parse(Ls, playingName: "4021128952.mp4", library: Lib("1652401432.mp4"));
        var junk = PanelMediaList.Junk(files);

        // 4021128952.mp4 — наш, но играет → не удаляем; 1652401432.mp4 — наш и в библиотеке → не мусор;
        // thumb.jpg и state — файлы прошивки → их не трогаем вовсе
        Assert.Empty(junk);

        var withoutLib = PanelMediaList.Parse(Ls, playingName: "4021128952.mp4", library: null);
        Assert.Equal(new[] { "1652401432.mp4" }, PanelMediaList.Junk(withoutLib).Select(f => f.Name));
    }

    [Fact]
    public void ИграющийФайлНикогдаНельзяУдалять()
    {
        var files = PanelMediaList.Parse(Ls, playingName: "1652401432.mp4", library: null);
        var removable = PanelMediaList.Removable(files);
        Assert.DoesNotContain(removable, f => f.Name == "1652401432.mp4");
        Assert.Contains(removable, f => f.Name == "4021128952.mp4");
    }

    [Fact]
    public void ПустойВыводЭтоПустойСписок()
    {
        Assert.Empty(PanelMediaList.Parse(""));
        Assert.Empty(PanelMediaList.Parse("total 0"));
    }

    [Fact]
    public void РазмерыЧитаютсяКакЧеловекОжидает()
    {
        var files = PanelMediaList.Parse(Ls);
        Assert.Equal("41 KB", files.Single(f => f.Name == "1652401432.mp4").SizeText);
        Assert.Equal("312 KB", files.Single(f => f.Name == "4021128952.mp4").SizeText);
    }
}
