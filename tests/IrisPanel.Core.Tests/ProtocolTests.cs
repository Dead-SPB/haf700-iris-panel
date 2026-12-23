using IrisPanel.Core.Protocol;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>Юнит-тесты кодирования кадров (docs/PROTOCOL.md §2). Железо не нужно.</summary>
public class ProtocolTests
{
    [Fact]
    public void Encode_PustogoKadra_SoderzhitShapkuINulievoyLen()
    {
        var frame = IrisFrame.EncodeEmpty(IrisFrame.CmdGetVersion);
        Assert.Equal(new byte[] { 0x19, 0x80, 0x00, 0x01, 0x00, 0x00 }, frame);
    }

    [Fact]
    public void Encode_DLinaTela_BE16()
    {
        var body = new byte[300];
        var frame = IrisFrame.Encode(IrisFrame.CmdLedCarousel, body);
        Assert.Equal(0x01, frame[4]);
        Assert.Equal(0x2C, frame[5]);
        Assert.Equal(6 + 300, frame.Length);
    }

    [Fact]
    public void Encode_Otkazyvaet_OpasnuDlinuTela()
    {
        // > 32767 — на панели парсится в знаковый short (SRC).
        Assert.Throws<ArgumentException>(() => IrisFrame.Encode(0x12, new byte[32768]));
    }

    [Fact]
    public void ExpectedAck_RovnoShestBait()
    {
        Assert.Equal(new byte[] { 0x12, 0x80, 0x00, 0x01, 0x00, 0x00 }, IrisFrame.ExpectedAck(0x12));
        Assert.Equal(new byte[] { 0x10, 0x80, 0x00, 0x01, 0x00, 0x00 }, IrisFrame.ExpectedAck(0x10));
    }

    [Fact]
    public void TryDecode_ChitaetOdinKadrIGovoritChtoNedocitano()
    {
        var frame = IrisFrame.Encode(0x19, new byte[] { 0x01, 0x02 });
        Assert.True(IrisFrame.TryDecode(frame, out var cmd, out var body, out var consumed));
        Assert.Equal(0x19, cmd);
        Assert.Equal(new byte[] { 0x01, 0x02 }, body);
        Assert.Equal(frame.Length, consumed);

        Assert.False(IrisFrame.TryDecode(frame[..(frame.Length - 1)], out _, out _, out _));
    }

    [Fact]
    public void TryDecode_Otkazyvaet_CHuzhuyuSHapku()
    {
        var bogus = new byte[] { 0x19, 0x00, 0x00, 0x00, 0x00, 0x00 };
        Assert.False(IrisFrame.TryDecode(bogus, out _, out _, out _));
    }

    [Theory]
    [InlineData("12 80 00 01 00 00")]
    [InlineData("128000010000")]
    [InlineData("12-80-00-01-00-00")]
    public void ParseHex_TerpitProbely_IDeshiki(string hex)
    {
        var bytes = IrisFrame.ParseHex(hex);
        Assert.Equal(0x12, bytes[0]);
        Assert.Equal(0x80, bytes[1]);
    }

    [Fact]
    public void Hex_ObratnoParseHex()
    {
        var frame = IrisFrame.Encode(0x15, new byte[] { 0xAA, 0xBB });
        Assert.Equal(frame, IrisFrame.ParseHex(IrisFrame.Hex(frame)));
        Assert.Equal("15 80 00 01 00 02 AA BB", IrisFrame.Hex(frame));
    }

    /// <summary>
    /// Команда 0xFA — наша (её понимает только правленый APK: handlerCommand → LinkPolicy.level).
    /// Форма кадра закреплена тестом, потому что на панели парсер читает длину как знаковый short,
    /// а тело здесь ровно один байт — уровень подсветки (просьба человека 17.12 00:19).
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(150)]
    [InlineData(255)]
    public void EncodeBacklight_FAOdinBaitTela(byte level)
    {
        var frame = IrisFrame.EncodeBacklight(level);
        Assert.Equal(new byte[] { 0xFA, 0x80, 0x00, 0x01, 0x00, 0x01, level }, frame);
        Assert.True(IrisFrame.TryDecode(frame, out var cmd, out var body, out var used));
        Assert.Equal(IrisFrame.CmdBacklight, cmd);
        Assert.Equal(new[] { level }, body);
        Assert.Equal(frame.Length, used);
    }
}
