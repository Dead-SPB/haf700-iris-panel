using IrisPanel.Sensors;
using IrisPanel.Sensors.Config;
using IrisPanel.Sensors.Carousel;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>M6: настройки приложения (settings.json) — round-trip, дефолты и переход к карусели.</summary>
public class AppSettingsTests
{
    [Fact]
    public void дефолтныеНастройкиВалидныИЕстьСлотыПоУмолчанию()
    {
        var s = new AppSettings();
        Assert.Empty(s.Validate());
        var slots = s.ToCarouselSlots();
        Assert.Equal(3, slots.Count);
        Assert.Equal(new[] { 5, 7, 4 }, slots.Select(x => (int)x.Mode).ToArray());
        Assert.Equal(new[] { SensorIds.CpuLoad, SensorIds.RamLoad, SensorIds.GpuTemp },
                     slots.Select(x => x.SensorId).ToArray());
    }

    /// <summary>Часы — честный слот «без датчика»: пустой ref допустим, режим всегда 16.</summary>
    [Fact]
    public void слотЧасыВалиденБезРефаИДаётРежим16()
    {
        var s = new AppSettings(Slots: new[]
        {
            new SlotSetting(1, SlotKindSetting.Clock, "", 10),
            new SlotSetting(2, SlotKindSetting.Sensor, SensorIds.RamLoad, 10, Mode: 7),
        });
        Assert.Empty(s.Validate());

        var carousel = s.ToCarouselSlots();
        Assert.Equal(SlotKind.Clock, carousel[0].Kind);
        Assert.Equal((byte)16, carousel[0].Mode);
        Assert.Null(carousel[0].SensorId);

        var planner = s.ToPlanner();                       // планировщик обязан принять такой набор
        Assert.Equal(2, planner.Count);
        Assert.Contains(planner.AllSlots, x => x.Kind == SlotKind.Clock);
    }

    /// <summary>А «датчик» с пустым ref — по-прежнему ошибка: иначе ref теряется вслепую.</summary>
    [Fact]
    public void датчикБезРефаОстаётсяОшибкаНастроек()
    {
        var s = new AppSettings(Slots: new[] { new SlotSetting(1, SlotKindSetting.Sensor, "", 10, Mode: 7) });
        Assert.Contains(s.Validate(), e => e.Contains("пусто значение 'ref'"));
    }

    [Fact]
    public void roundTripЧерезФайлСохраняетСлотыИПараметры()
    {
        var path = Path.Combine(Path.GetTempPath(), "iris_settings_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var s = new AppSettings(
                Source: "composite", IntervalMs: 1000, MaskEnabled: true,
                Slots: new[]
                {
                    new SlotSetting(1, SlotKindSetting.Sensor, SensorIds.GpuTemp, 12, Mode: 4,
                        LowThreshold: 30, HighThreshold: 85),
                    new SlotSetting(2, SlotKindSetting.Media, "1652401432.mp4", 20,
                        Disposition: DispositionSetting.Persistent),
                    new SlotSetting(3, SlotKindSetting.Text, "CM IRIS", 8),
                });
            s.Save(path);
            var back = AppSettings.Load(path);
            Assert.Equal("composite", back.Source);
            Assert.Equal(3, back.EffectiveSlots.Count);
            var slots = back.ToCarouselSlots();
            Assert.Equal("1652401432.mp4", slots[1].MediaName);
            Assert.Equal(2, back.ToPlanner().Persistent?.Id);          // «Постоянно» доехало до модели
            Assert.Equal("CM IRIS", slots[2].Text);
            Assert.Equal(30, slots[0].LowThreshold);
        }
        finally { File.Delete(path); }
    }

    /// <summary>
    /// Галка «Запускать свёрнутым в трей» (просьба человека 18.12 22:50): по умолчанию выключена,
    /// иначе человек не найдёт окно после включения; старый settings.json без этого ключа должен
    /// читаться как выключенная.
    /// </summary>
    [Fact]
    public void СтартСвёрнутымВТрейСохраняетсяАСтарыйФайлЧитается()
    {
        Assert.False(new AppSettings().StartMinimizedToTray);

        var path = Path.Combine(Path.GetTempPath(), "iris_tray_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            new AppSettings(StartMinimizedToTray: true).Save(path);
            Assert.True(AppSettings.Load(path).StartMinimizedToTray);

            File.WriteAllText(path, """{"source":"hwinfo","intervalMs":1000}""");
            var old = AppSettings.Load(path);
            Assert.False(old.StartMinimizedToTray);
            Assert.Equal("hwinfo", old.Source);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void валидацияЛовитКривыеНастройки()
    {
        var s = new AppSettings(
            Source: "libre", IntervalMs: 100, BackoffSeconds: 1,
            Slots: new[]
            {
                new SlotSetting(1, SlotKindSetting.Sensor, SensorIds.CpuLoad),
                new SlotSetting(1, SlotKindSetting.Media, "bad name.mp4"),
                new SlotSetting(2, SlotKindSetting.Sensor, ""),
            });
        var errs = s.Validate();
        Assert.Contains(errs, e => e.Contains("interval_ms"));
        Assert.Contains(errs, e => e.Contains("источник"));
        Assert.Contains(errs, e => e.Contains("backoff_seconds"));
        Assert.Contains(errs, e => e.Contains("дублируется id"));
        Assert.Contains(errs, e => e.Contains("пусто значение 'ref'"));
        // правила карусели ( dwell, имя медиа) — на уровне планировщика
        var ex = Assert.Throws<ArgumentException>(() => s.ToPlanner());
        Assert.Contains("имя медиа", ex.Message);
    }

    [Fact]
    public void битыйФайлНеРоняетИНеЛомаетДефолты()
    {
        var path = Path.Combine(Path.GetTempPath(), "iris_settings_bad_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{ это не json ");
            var s = AppSettings.Load(path);
            Assert.Empty(s.Validate());
            Assert.Equal(3, s.EffectiveSlots.Count);          // дефолтные слоты
        }
        finally { File.Delete(path); }
    }
}
