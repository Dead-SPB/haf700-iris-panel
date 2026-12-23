using System.Text;
using IrisPanel.Core.Media;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>Тесты кодека currentType и мелочей медиа-слоя (docs/MEDIA_PIPELINE.md §3). Без железа.</summary>
public class MediaTests
{
    // Шаблон видео из RESEARCH.md §4: 29 байт заголовка (внутри body_len=0x26=38),
    // затем 0x0E = 14 — длина имени, затем ASCII «1699990000.mp4».
    private static readonly string Sample = CurrentTypeCodec.TypicalVideoHeaderHex + "0E" +
                                  Convert.ToHexString(Encoding.ASCII.GetBytes("1699990000.mp4"));

    // Наш реальный currentType с панели (M1, 2026-12-13): режим 1, имя медиа пустое.
    private const string RealFromPanel = "1280000100180105DC044C17700000000000FFFFFFFF0003FF0000000000";

    [Fact]
    public void CurrentType_Parse_RazdelyaetZagolovokIImya()
    {
        // Формат из RESEARCH.md §4: 29 байт заголовка, 1 байт длины имени, ASCII имя.
        Assert.True(CurrentTypeCodec.TryParse(Sample, out var v, out var err), err);
        Assert.Equal(29, v!.Header.Length);
        Assert.Equal(CurrentTypeCodec.TypicalVideoHeaderHex, v.HeaderHex);
        Assert.Equal("1699990000.mp4", v.Name);
        Assert.Equal(17, v.ModeId);                       // режим 17 = медиа
        Assert.Equal(38, v.DeclaredBodyLength);           // 24 + 14
        Assert.True(v.InternallyConsistent);
    }

    [Fact]
    public void CurrentType_NashPanelniy_RealNO1_PustyHvost()
    {
        Assert.True(CurrentTypeCodec.TryParse(RealFromPanel, out var v, out var err), err);
        Assert.Equal(1, v!.ModeId);            // режим 1 (CPU MHz) — экран показывал «CPU 1.50 GHZ»
        Assert.Equal("", v.Name);
        Assert.Equal(24, v.DeclaredBodyLength);
        Assert.True(v.InternallyConsistent);
    }

    [Fact]
    public void CurrentType_RoundTrip_PerestsvetyayetsyaVnutrennyayaDlina()
    {
        Assert.True(CurrentTypeCodec.TryParse(Sample, out var v, out var err), err);
        var rebuilt = CurrentTypeCodec.Build(v!, "1799990001.mp4");
        Assert.True(CurrentTypeCodec.TryParse(rebuilt, out var v2, out _));
        Assert.NotNull(v2);
        // длина имени 14 → внутренняя длина тела остаётся 38
        Assert.Equal("1799990001.mp4", v2!.Name);
        Assert.Equal(38, v2.DeclaredBodyLength);
        Assert.True(v2.InternallyConsistent);

        var longer = CurrentTypeCodec.Build(v!, "1799990001122.mp4");   // 17 символов
        Assert.True(CurrentTypeCodec.TryParse(longer, out var v3, out _));
        Assert.Equal(41, v3!.DeclaredBodyLength);
        Assert.True(v3.InternallyConsistent);
        Assert.Equal(v!.Header[6..], v3.Header[6..]);                   // тело режима не тронуто
    }

    [Fact]
    public void CurrentType_Otkazyvaet_OpasnyeImena()
    {
        foreach (var bad in new[] { "../evil.mp4", "my file.mp4", "a/b.mp4", "photo.png", "", "x" + new string('9', 130) + ".mp4" })
        {
            Assert.Throws<ArgumentException>(() =>
            {
                CurrentTypeCodec.TryParse(Sample, out var v, out _);
                _ = CurrentTypeCodec.Build(v!, bad);
            });
        }
    }

    [Theory]
    [InlineData("", "пустое")]
    [InlineData("xyz", "не hex")]
    [InlineData("00112233445566778899AABBCCDDEEFF00112233445566778899AABB", "слишком коротко")]
    public void CurrentType_Otkazyvaet_BityeZnachenija(string hex, string expectedFragment)
    {
        Assert.False(CurrentTypeCodec.TryParse(hex, out _, out var err));
        Assert.Contains(expectedFragment, err, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PrefsParser_ChitaetString_IKluchi()
    {
        const string xml = """
            <?xml version='1.0' encoding='utf-8' standalone='yes' ?>
            <map>
                <int name="brightness" value="255" />
                <string name="currentType">128000010026110000000000000000000001FFFFFFFF0003FF000000000D</string>
                <boolean name="first" value="true" />
            </map>
            """;
        Assert.NotNull(PrefsParser.GetString(xml, "currentType"));
        Assert.Null(PrefsParser.GetString(xml, "netakogo"));
        Assert.Contains("brightness", PrefsParser.Keys(xml));
    }

    [Fact]
    public void PngInfo_ChitaetGeometriyu_POZagolovku()
    {
        var path = Path.Combine(Path.GetTempPath(), $"iris-png-test-{Guid.NewGuid():N}.png");
        var bytes = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        bytes.AddRange(new byte[] { 0x00, 0x00, 0x00, 0x0D });
        bytes.AddRange(new byte[] { (byte)'I', (byte)'H', (byte)'D', (byte)'R' });
        bytes.AddRange(new byte[] { 0x00, 0x00, 0x01, 0xE0 }); // 480
        bytes.AddRange(new byte[] { 0x00, 0x00, 0x01, 0xE0 }); // 480
        bytes.AddRange(new byte[] { 8, 6, 0, 0, 0 });
        File.WriteAllBytes(path, bytes.ToArray());
        try
        {
            Assert.True(PngInfo.TryGetSize(path, out var w, out var h, out _));
            Assert.Equal(480, w);
            Assert.Equal(480, h);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
