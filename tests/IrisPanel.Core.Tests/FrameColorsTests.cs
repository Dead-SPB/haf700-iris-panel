using IrisPanel.Core.Protocol;
using IrisPanel.Sensors;
using IrisPanel.Sensors.Carousel;
using IrisPanel.Sensors.Config;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>
/// Цвет текста и фон проходят весь путь: настройка слота → планировщик → кадр → тело режима →
/// разбор обратно. Смещения описаны в docs/PROTOCOL.md §4 (уровень `EYE`).
/// </summary>
public class FrameColorsTests
{
    private static SensorSnapshot Snap() => new(new Dictionary<string, double>
    {
        ["cpu.temp"] = 55.0,
    }, DateTimeOffset.Now, "test", Array.Empty<RawSensor>());

    [Fact]
    public void НастройкиСлотаДоводятЦветТекстаИФонДоКадра()
    {
        var settings = new AppSettings(Slots: new[]
        {
            new SlotSetting(1, SlotKindSetting.Sensor, SensorIds.CpuTemp, 10,
                DispositionSetting.InCarousel, Mode: 3,
                TextColorArgb: 0xFFFF3B30, BackgroundState: 0, BackgroundColorArgb: 0xFF123456),
        });

        var slot = settings.ToCarouselSlots()[0];
        Assert.Equal(0xFFFF3B30u, slot.TextColorArgb);
        Assert.Equal(0, slot.BackgroundState);
        Assert.Equal(0xFF123456u, slot.BackgroundColorArgb);

        var planner = new CarouselPlanner(new[] { slot });
        var frame = planner.FrameFor(slot, Snap(), out _);
        Assert.Equal(0xFFFF3B30u, frame.TextColorArgb);
        Assert.Equal(0, frame.BackgroundState);
        Assert.Equal(0xFF123456u, frame.BackgroundColorArgb);
    }

    [Fact]
    public void ТелоКадраКодируетЦветТекстаНаСмещении12()
    {
        var f = new ModeFrame
        {
            Mode = 5, Value = 42, RoundSpeed = 1, TextColorArgb = 0xFF00FF00,
            BackgroundState = 4, BackgroundColorArgb = 0xFF010203,
        };
        var body = IrisFrameBuilder.BuildBody(f);

        Assert.Equal(0xFF, body[12]);
        Assert.Equal(0x00, body[13]);
        Assert.Equal(0xFF, body[14]);
        Assert.Equal(0x00, body[15]);
        // после текста: состояние фона и его цвет (16 — байт длины текста, дальше сам текст)
        int afterText = 17 + f.Text.Length;
        Assert.Equal(0, body[16]);                       // длина текста
        Assert.Equal(4, body[afterText]);
        Assert.Equal(0xFF, body[afterText + 1]);
        Assert.Equal(0x01, body[afterText + 2]);
        Assert.Equal(0x02, body[afterText + 3]);
        Assert.Equal(0x03, body[afterText + 4]);
    }

    [Fact]
    public void КругЧерезParseBodyВозвращаетТежеЦвета()
    {
        var f = new ModeFrame
        {
            Mode = 18, Text = "PRIVET", Scroll = 1, RoundSpeed = 0,
            TextColorArgb = 0xFFABCDEF, BackgroundState = 5, BackgroundColorArgb = 0xFF0F0F0F,
        };
        var back = IrisFrameBuilder.ParseBody(IrisFrameBuilder.BuildBody(f));
        Assert.Equal(f.TextColorArgb, back.TextColorArgb);
        Assert.Equal(f.BackgroundState, back.BackgroundState);
        Assert.Equal(f.BackgroundColorArgb, back.BackgroundColorArgb);
        Assert.Equal("PRIVET", back.Text);
    }

    [Fact]
    public void МедиаСлотТожеНесётЦветИФон()
    {
        var slot = CarouselSlot.Media(1, "1234567890.mp4") with
        {
            TextColorArgb = 0xFF111111,
            BackgroundState = 0,
            BackgroundColorArgb = 0xFFEE0000,
        };
        var planner = new CarouselPlanner(new[] { slot });
        var frame = planner.FrameFor(slot, Snap(), out _);
        Assert.Equal(17, frame.Mode);
        Assert.Equal("1234567890.mp4", frame.MediaName);
        Assert.Equal(0xFF111111u, frame.TextColorArgb);
        Assert.Equal(0xFFEE0000u, frame.BackgroundColorArgb);
    }
}
