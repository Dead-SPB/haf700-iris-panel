using IrisPanel.Core.Media;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>M4-хвосты: имена по хэшу и разбор листинга files/ (защита от перезаписи играющего файла).</summary>
public class MediaNamingTests
{
    [Fact]
    public void одноисодержимоеодиниодноимя()
    {
        var path = Path.Combine(Path.GetTempPath(), "iris_" + Guid.NewGuid().ToString("N") + ".mp4");
        try
        {
            File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
            var a = MediaNaming.NameForFile(path);
            var b = MediaNaming.NameForFile(path);
            Assert.Equal(a, b);
            Assert.Matches("^[0-9]{1,19}\\.mp4$", a);       // проходит проверку CurrentTypeCodec
            Assert.True(MediaNaming.IsValid(a));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void разноесодержимоеразныеимена()
    {
        var p1 = Path.Combine(Path.GetTempPath(), "iris_a_" + Guid.NewGuid().ToString("N") + ".mp4");
        var p2 = Path.Combine(Path.GetTempPath(), "iris_b_" + Guid.NewGuid().ToString("N") + ".mp4");
        try
        {
            File.WriteAllBytes(p1, new byte[] { 1, 2, 3 });
            File.WriteAllBytes(p2, new byte[] { 1, 2, 4 });
            Assert.NotEqual(MediaNaming.NameForFile(p1), MediaNaming.NameForFile(p2));
        }
        finally { File.Delete(p1); File.Delete(p2); }
    }

    [Fact]
    public void занятоесловообходитсядетерминированно()
    {
        var sha = "1a2b3c4d5e6f708192a3b4c5d6e7f809";
        var direct = MediaNaming.PanelNameFor(sha);
        Assert.Equal("439041101.mp4", direct);                       // 0x1a2b3c4d
            var taken = new[] { direct };
            var alt = MediaNaming.PanelNameFor(sha, taken);
        Assert.NotEqual(direct, alt);
        Assert.Matches("^[0-9]{1,19}\\.mp4$", alt);
    }

    [Fact]
    public void чужоeимянеприемлемо()
    {
        Assert.False(MediaNaming.IsValid("1764859023_thumb.jpg"));
        Assert.False(MediaNaming.IsValid("../evil.mp4"));
        Assert.False(MediaNaming.IsValid("123.mp4.txt"));
        Assert.True(MediaNaming.IsValid("1797173149.mp4"));
    }
}

public class PanelFilesTests
{
    private const string Ls = """
        total 1974
        -rw------- system     system      51054 2025-12-04 17:37 1764859023_thumb.jpg
        -rw------- system     system      35682 2026-12-13 17:45 1797173149.mp4
        -rw------- system     system        669 2026-12-14 16:20 1234567890.mp4
        -rw------- system     system          3 2025-12-04 17:37 \x00\x00\x00\x01
        drwxrwx--x system     system          - 2026-12-14 16:00 cache
        """;

    [Fact]
    public void разбираетls_il_minus_l()
    {
        var files = PanelFiles.ParseLs(Ls);
        Assert.Equal(5, files.Count);
        Assert.Equal(35682, PanelFiles.SizeOf(files, "1797173149.mp4"));
        Assert.Null(PanelFiles.SizeOf(files, "нет-такого.mp4"));
    }

    [Fact]
    public void нашиичужиефайлыразделяются()
    {
        var files = PanelFiles.ParseLs(Ls);
        var ours = PanelFiles.Ours(files).Select(f => f.Name).ToList();
        Assert.Equal(new[] { "1797173149.mp4", "1234567890.mp4" }, ours);
        Assert.DoesNotContain("1764859023_thumb.jpg", ours);   // чужой MasterPlus+ — не трогаем
    }

    [Fact]
    public void пустойивредныйвыводнепадает()
    {
        Assert.Empty(PanelFiles.ParseLs(""));
        Assert.Empty(PanelFiles.ParseLs("ls: /data/x: No such file or directory"));
    }
}

public class MediaLibraryTests
{
    [Fact]
    public void индекссохраняетсяичитается()
    {
        var path = Path.Combine(Path.GetTempPath(), "iris_lib_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var lib = MediaLibrary.Load(path);
            lib.Remember("abc123", "111222333.mp4", 4242, "C:\\x\\enc.mp4");
            var again = MediaLibrary.Load(path);
            Assert.Equal("111222333.mp4", again.FindBySha("abc123")!.Name);
            Assert.Equal(4242, again.FindByName("111222333.mp4")!.Size);

            // тот же хэш ещё раз — не плодит дублей
            again.Remember("abc123", "999888777.mp4", 4300, "C:\\x\\enc2.mp4");
            var third = MediaLibrary.Load(path);
            Assert.Single(third.Entries);
            Assert.Equal("999888777.mp4", third.FindBySha("abc123")!.Name);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void битыйjsonнероняет()
    {
        var path = Path.Combine(Path.GetTempPath(), "iris_lib_bad_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{ это не json");
            var lib = MediaLibrary.Load(path);
            Assert.Empty(lib.Entries);
        }
        finally { File.Delete(path); }
    }
}
