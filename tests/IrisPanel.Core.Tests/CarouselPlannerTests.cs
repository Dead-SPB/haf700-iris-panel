using IrisPanel.Core.Protocol;
using IrisPanel.Sensors;
using IrisPanel.Sensors.Carousel;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>M6: планировщик карусели — правила из замеров и ротация слотов (чистая логика).</summary>
public class CarouselPlannerTests
{
    private static SensorSnapshot Snap(params (string Id, double V)[] v) =>
        new(v.ToDictionary(x => x.Id, x => x.V), DateTimeOffset.Now, "test", new List<RawSensor>());

    [Fact]
    public void валидацияловитслишкоммногоСлотовИСлишкомБыструюДвелку()
    {
        var many = Enumerable.Range(1, CarouselRules.MaxSlots + 1)
            .Select(i => CarouselSlot.Sensor(i, 5, SensorIds.CpuLoad, dwellSeconds: 10)).ToList();
        var manyErrs = CarouselRules.Validate(many);
        Assert.Contains(manyErrs, e => e.Contains("максимум"));

        var fast = new[] { CarouselSlot.Sensor(1, 5, SensorIds.CpuLoad, dwellSeconds: 2) };
        var errs = CarouselRules.Validate(fast);
        Assert.Contains(errs, e => e.Contains("dwell 2 с"));
    }

    [Fact]
    public void валидациятребуетимямедиаитекстпоразмеру()
    {
        var bad = new[]
        {
            new CarouselSlot(1, "плохое имя", SlotKind.Media, MediaName: "cover .mp4"),
            new CarouselSlot(2, "длинный текст", SlotKind.Text, Text: new string('A', IrisFrameBuilder.MaxMode18Text + 1)),
            new CarouselSlot(3, "сенсор без id", SlotKind.Sensor, Mode: 99),
        };
        var errs = CarouselRules.Validate(bad);
        Assert.Contains(errs, e => e.Contains("имя медиа"));
        Assert.Contains(errs, e => e.Contains("длиннее"));
        Assert.Contains(errs, e => e.Contains("режим 99"));
    }

    [Fact]
    public void планировщикотказываетнаневалидномнаборе()
        => Assert.Throws<ArgumentException>(() =>
            new CarouselPlanner(new[] { CarouselSlot.Sensor(1, 5, SensorIds.CpuLoad, dwellSeconds: 1) }));

    /// <summary>Часы (режим 16) — слот без датчика: валиден с пустым SensorId, кадр строится
    /// и на пустом снимке, чужой режим запрещён. Раньше такой слот оформляли как «датчик»
    /// с фальшивым ref = panel.clock (замечание человека 17.12).</summary>
    [Fact]
    public void часыЭтоСлотБезДатчика()
    {
        var clock = new CarouselSlot(1, "часы", SlotKind.Clock, Mode: 16, DwellSeconds: 10);
        Assert.Empty(CarouselRules.Validate(new[] { clock, CarouselSlot.Sensor(2, 7, SensorIds.RamLoad) }));

        var p = new CarouselPlanner(new[] { clock, CarouselSlot.Sensor(2, 7, SensorIds.RamLoad,
                                            dwellSeconds: 10) });
        p.Start(DateTimeOffset.Now);
        var frame = p.FrameFor(p.Current, Snap(), out var note);   // снимок пуст: часы не должны падать
        Assert.Equal(16, (int)frame.Mode);
        Assert.Equal(0, frame.Value);
        Assert.Contains("часы", note);

        var wrong = new CarouselSlot(3, "часы", SlotKind.Clock, Mode: 5, DwellSeconds: 10);
        Assert.Contains(CarouselRules.Validate(new[] { wrong }), e => e.Contains("режим должен быть 16"));
    }

    [Fact]
    public void ротацияциклическаяиуважаетdwell()
    {
        var slots = new[]
        {
            CarouselSlot.Sensor(1, 5, SensorIds.CpuLoad, dwellSeconds: 10),
            CarouselSlot.Media(2, "1112223334.mp4", dwellSeconds: 20),
            CarouselSlot.Sensor(3, 7, SensorIds.RamLoad, dwellSeconds: 10),
        };
        var p = new CarouselPlanner(slots);
        var t0 = DateTimeOffset.Now;
        p.Start(t0);                                    // первый слот показан в t0

        Assert.Equal(1, p.Current.Id);
        Assert.False(p.IsSwitchDue(t0.AddSeconds(4)));       // меньше минимума 5 с
        Assert.False(p.IsSwitchDue(t0.AddSeconds(9)));       // dwell 10 ещё не прошёл
        Assert.True(p.IsSwitchDue(t0.AddSeconds(10)));

        var a = p.Advance(t0.AddSeconds(10), Snap((SensorIds.CpuLoad, 20)));
        Assert.Equal(2, a.Slot.Id);
        var b = p.Advance(t0.AddSeconds(31), Snap());
        Assert.Equal(3, b.Slot.Id);
        var c = p.Advance(t0.AddSeconds(45), Snap((SensorIds.RamLoad, 60)));
        Assert.Equal(1, c.Slot.Id);                          // цикл замкнулся
    }

    [Fact]
    public void кадрымедиаитекстаисенсорастроятсяправильно()
    {
        var p = new CarouselPlanner(new[]
        {
            CarouselSlot.Media(1, "1112223334.mp4"),
            new CarouselSlot(2, "логотип", SlotKind.Text, Text: "CM IRIS"),
            new CarouselSlot(3, "длинная строка", SlotKind.Text, Text: new string('B', 25)),
            CarouselSlot.Sensor(4, 5, SensorIds.CpuLoad),
        });

        var media = p.FrameFor(p.AllSlots[0], Snap(), out var n1);
        Assert.Equal((byte)17, media.Mode);
        Assert.Equal("1112223334.mp4", media.MediaName);
        Assert.Contains("медиа", n1);

        var text = p.FrameFor(p.AllSlots[1], Snap(), out _);
        Assert.Equal((byte)18, text.Mode);
        Assert.Equal("CM IRIS", text.Text);
        Assert.Equal((byte)0, text.Scroll);

        var longText = p.FrameFor(p.AllSlots[2], Snap(), out _);
        Assert.Equal((byte)1, longText.Scroll);              // длинный текст скроллится

        var sensor = p.FrameFor(p.AllSlots[3], Snap((SensorIds.CpuLoad, 42.4)), out var n4);
        Assert.Equal((byte)5, sensor.Mode);
        Assert.Equal((short)42, sensor.Value);
        Assert.Contains("CPU %", n4);
    }

    [Fact]
    public void сенсораНетвкадреДвеЧертые()
    {
        var p = new CarouselPlanner(new[] { CarouselSlot.Sensor(1, 3, SensorIds.CpuTemp) });
        var frame = p.FrameFor(p.AllSlots[0], Snap(), out var note);
        Assert.Equal((byte)18, frame.Mode);
        Assert.Equal("--", frame.Text);
        Assert.Contains("не найден", note);
    }

    [Fact]
    public void записифайловтолькоразв30секунд()
    {
        var p = new CarouselPlanner(new[] { CarouselSlot.Sensor(1, 5, SensorIds.CpuLoad) });
        var t0 = DateTimeOffset.Now;
        Assert.True(p.CanWriteFiles(t0));
        p.MarkFileWrite(t0);
        Assert.False(p.CanWriteFiles(t0.AddSeconds(10)));
        Assert.False(p.CanWriteFiles(t0.AddSeconds(CarouselRules.MinFileWriteGapSeconds - 0.5)));
        Assert.True(p.CanWriteFiles(t0.AddSeconds(CarouselRules.MinFileWriteGapSeconds + 1)));
    }

    [Fact]
    public void постоянныйассетневращаетсявкарусели()
    {
        var slots = new[]
        {
            CarouselSlot.Sensor(1, 5, SensorIds.CpuLoad),
            CarouselSlot.Media(2, "1112223334.mp4", dwellSeconds: 30) with { Disposition = AssetDisposition.Persistent },
            CarouselSlot.Sensor(3, 7, SensorIds.RamLoad),
        };
        var p = new CarouselPlanner(slots);
        p.Start(DateTimeOffset.Now);
        Assert.Equal(2, p.Count);                                   // в ротации только два
        Assert.Equal(2, p.Persistent?.Id);
        Assert.Equal(3, p.Advance(DateTimeOffset.Now.AddSeconds(10), Snap((SensorIds.RamLoad, 10))).Slot.Id);
    }
}
