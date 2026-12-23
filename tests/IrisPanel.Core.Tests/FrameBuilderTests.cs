using IrisPanel.Core.Protocol;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>
/// Тесты тела режима. Контрольные hex-строки взяты НЕ из головы:
///  • реальное тело из currentType нашей панели (M1, 2026-12-13) — уровень PREF;
///  • шаблон видео из RESEARCH.md §4 (донор #3) — уровень SRC.
/// </summary>
public class FrameBuilderTests
{
    private const string RealBodyFromPanel = "0105DC044C17700000000000FFFFFFFF0003FF0000000000";

    // ДНК шаблона: RESEARCH.md даёт 29-байтный заголовок «...0026 11 … 0003FF00000000»,
    // т.е. фиксированная часть 23 байта + длина имени 0x0E (14) + ASCII имя 14 символов.
    private const string DonorVideoBody =
        "110000000000000000000001FFFFFFFF0003FF00000000" + "0E" + "313639393939303030302E6D7034";

    [Fact]
    public void ParseBody_NastoyashiyKadrPaneli_RasšifrovannyyKakCPU1500()
    {
        var body = IrisFrame.ParseHex(RealBodyFromPanel);
        Assert.Equal(24, body.Length);

        var f = IrisFrameBuilder.ParseBody(body);
        Assert.Equal(1, f.Mode);
        Assert.Equal(1500, f.Value);
        Assert.Equal(1100, f.LowThreshold);
        Assert.Equal(6000, f.HighThreshold);
        Assert.Equal(0xFFFFFFFF, f.TextColorArgb);
        Assert.Equal(3, f.BackgroundState);
        Assert.Equal(0xFF000000, f.BackgroundColorArgb);
        Assert.Equal("", f.Text);
        Assert.Equal("", f.MediaName);
    }

    [Fact]
    public void BuildBody_RoundTripPoPanelnomuKadru()
    {
        var f = IrisFrameBuilder.ParseBody(IrisFrame.ParseHex(RealBodyFromPanel));
        Assert.Equal(RealBodyFromPanel, IrisFrame.Hex(IrisFrameBuilder.BuildBody(f)).Replace(" ", ""));
    }

    [Fact]
    public void BuildBody_RoundTripPoVideoshablonu()
    {
        var f = IrisFrameBuilder.ParseBody(IrisFrame.ParseHex(DonorVideoBody));
        Assert.Equal(17, f.Mode);
        Assert.Equal("1699990000.mp4", f.MediaName);
        Assert.Equal(1, f.RoundSpeed);
        Assert.Equal(DonorVideoBody, IrisFrame.Hex(IrisFrameBuilder.BuildBody(f)).Replace(" ", ""));
    }

    [Fact]
    public void ApplyFrame_DLinaTelaSOotvetstvuetKadru()
    {
        var f = new ModeFrame { Mode = 1, Value = 1500, LowThreshold = 1100, HighThreshold = 6000 };
        var frame = IrisFrameBuilder.BuildApplyFrame(f);
        Assert.Equal("12 80 00 01 00 18", IrisFrame.Hex(frame[..6]));
        Assert.Equal(6 + 24, frame.Length);
        Assert.Equal(IrisFrame.CmdResponseMode, IrisFrameBuilder.BuildLiveFrame(f)[0]);
    }

    [Fact]
    public void Value_OtritsatelnayaTemperatura_KakTwoComplement()
    {
        var f = new ModeFrame { Mode = 3, Value = -7, HighThreshold = 100 };
        var body = IrisFrameBuilder.BuildBody(f);
        Assert.Equal(0xFF, body[1]);
        Assert.Equal(0xF9, body[2]);                       // -7
        Assert.Equal(-7, IrisFrameBuilder.ParseBody(body).Value);
    }

    [Fact]
    public void Validate_RezhetVnezakonomnyyZnacheniya()
    {
        Check(new ModeFrame { Mode = 5, Value = 130, HighThreshold = 100 }, "диапазон");
        Check(new ModeFrame { Mode = 1, Value = 20000 }, "диапазон");
        Check(new ModeFrame { Mode = 42, Value = 1 }, "режим");
        Check(new ModeFrame { Mode = 7, Value = 50, LowThreshold = 80, HighThreshold = 20 }, "порог");
        Check(new ModeFrame { Mode = 18, Value = 0, Text = new string('A', 41) }, "18");
        Check(new ModeFrame { Mode = 18, Value = 0, Text = "Привет" }, "ASCII");
        Check(new ModeFrame { Mode = 17, Value = 0, MediaName = "../evil.mp4" }, "небезопасно");

        static void Check(ModeFrame f, string fragment)
        {
            Assert.False(IrisFrameBuilder.TryValidate(f, out var err));
            Assert.Contains(fragment, err, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Validate_PropuskaetNOrmalnyeRezhimy()
    {
        Assert.True(IrisFrameBuilder.TryValidate(new ModeFrame { Mode = 16, Value = 1 }, out var e1), e1);
        Assert.True(IrisFrameBuilder.TryValidate(new ModeFrame { Mode = 18, Value = 0, Text = "IRIS", Scroll = 1 }, out var e2), e2);
        Assert.True(IrisFrameBuilder.TryValidate(new ModeFrame { Mode = 3, Value = -20, HighThreshold = 100 }, out var e3), e3);
        Assert.True(IrisFrameBuilder.TryValidate(
            new ModeFrame { Mode = 17, Value = 0, MediaName = "1799990001.mp4", RoundSpeed = 1 }, out var e4), e4);
    }
}
