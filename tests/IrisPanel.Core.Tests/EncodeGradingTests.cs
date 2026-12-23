using System.Linq;
using IrisPanel.Core.Media;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>
/// Цветокоррекция и поворот в задании на кодирование. Фильтры рождаются здесь, в чистом модуле,
/// а не в окне редактора: редактор только собирает настройки и показывает кадр (правило репозитория).
/// Порядок важен: поворот → вписывание → eq → маска круга. Цепочка склеивается в один
/// `-filter_complex`, поэтому проверяем подстроки и их порядок внутри него.
/// </summary>
public class EncodeGradingTests
{
    /// <summary>Цепочка фильтров: без маски это `-vf`, с маской — `-filter_complex`.</summary>
    private static string Chain(EncodeRequest r)
    {
        var args = FfmpegArgs.Build(r).ToArray();
        int i = System.Array.FindIndex(args, a => a is "-filter_complex" or "-vf");
        Assert.True(i >= 0 && i + 1 < args.Length, "нет цепочки фильтров: " + FfmpegArgs.ToCommandLine(args));
        return args[i + 1];
    }

    private static EncodeRequest Req() =>
        new("in.png", "out.mp4", FitMode.Cover, DurationSeconds: 5, LoopInput: true);

    [Fact]
    public void БезПравокФильтровКоррекцииНет()
    {
        var c = Chain(Req());
        Assert.DoesNotContain("eq=", c);
        Assert.DoesNotContain("transpose", c);
    }

    [Fact]
    public void Поворот90ИдётПередВписыванием()
    {
        var c = Chain(Req() with { RotateDegrees = 90 });
        Assert.Contains("transpose=1", c);
        Assert.True(c.IndexOf("transpose=1") < c.IndexOf("scale="), "поворот должен быть до scale/crop: " + c);
    }

    [Fact]
    public void Поворот180ДелаетсяДвумяТранспозициями()
    {
        Assert.Contains("transpose=1,transpose=1", Chain(Req() with { RotateDegrees = 180 }));
        Assert.Contains("transpose=2", Chain(Req() with { RotateDegrees = 270 }));
    }

    [Fact]
    public void ЭквИдётПослеВписыванияОднимФильтром()
    {
        var c = Chain(Req() with { Brightness = 0.2, Contrast = 1.1, Saturation = 0.5 });
        Assert.Contains("eq=brightness=0.2:contrast=1.1:saturation=0.5", c);
        Assert.True(c.IndexOf("scale=") < c.IndexOf("eq="), "eq должен идти после вписывания: " + c);
        // ровно один eq, а не три
        Assert.Equal(1, c.Split("eq=").Length - 1);
    }

    [Fact]
    public void КоррекцияПередМаскойКруга()
    {
        var c = Chain(Req() with { Brightness = 0.1, MaskCircle = new CircleGeometry(240, 240, 236) });
        Assert.Contains("eq=brightness=0.1", c);
        Assert.Contains("alphamerge", c);
        Assert.True(c.IndexOf("eq=") < c.IndexOf("alphamerge"), "маска поверх готовой картинки: " + c);
    }

    [Fact]
    public void НеправильныеЗначенияОтвергаются()
    {
        Assert.Throws<ArgumentException>(() => Chain(Req() with { RotateDegrees = 45 }));
        Assert.Throws<ArgumentException>(() => Chain(Req() with { Brightness = 2 }));
        Assert.Throws<ArgumentException>(() => Chain(Req() with { Contrast = -0.5 }));
        Assert.Throws<ArgumentException>(() => Chain(Req() with { Saturation = 4 }));
    }

    [Fact]
    public void НасыщенностьНольЭтоЧБ()
    {
        Assert.Contains("eq=brightness=0:contrast=1:saturation=0", Chain(Req() with { Saturation = 0 }));
    }

    /// <summary>
    /// Кадр предпросмотра в окне редактора: те же фильтры, но один PNG — без H.264 и без контейнера,
    /// иначе редактор показывает не то, что потом ляжет на экран, и ждёт секунды.
    /// </summary>
    [Fact]
    public void КадрПредпросмотраЭтоОдинPNGСТемиЖеФильтрами()
    {
        var r = Req() with
        {
            Output = "prev.png", RotateDegrees = 90, Brightness = 0.3, Saturation = 0.5, SingleFrame = true,
        };
        var args = FfmpegArgs.Build(r).ToArray();
        var joined = string.Join(' ', args);

        Assert.Contains("-frames:v 1", joined);
        Assert.DoesNotContain("libx264", joined);
        Assert.DoesNotContain("+faststart", joined);
        Assert.Contains("transpose=1", Chain(r));
        Assert.Contains("eq=brightness=0.3", Chain(r));
        Assert.EndsWith("prev.png", joined);
    }
}
