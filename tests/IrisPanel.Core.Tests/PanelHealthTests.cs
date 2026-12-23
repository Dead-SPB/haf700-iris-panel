using IrisPanel.Core.Tooling;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>
/// Правила надзора за панелью (M6/M8). Именно эти переходы спасают суточный прогон: замер
/// 2026-12-15 показал процесс com.magic.box без LISTEN 9900, когда pull-цикл молчит вечно.
/// </summary>
public class PanelHealthTests
{
    private const bool Yes = true, No = false;

    [Fact]
    public void ПроцессЕстьСервераНетПерезапускПриложения()
    {
        var h = new PanelHealth(SerialVisible: Yes, ProcessAlive: Yes, ListenerUp: No, CrashCount: 0, Awake: Yes);
        Assert.Equal(HealthAction.RestartMagicBox, PanelHealthRules.Decide(h));
        Assert.False(h.ChannelUsable);
        Assert.Contains("9900", PanelHealthRules.Explain(PanelHealthRules.Decide(h)));
    }

    [Fact]
    public void ПроцессаНетТожеПерезапуск()
        => Assert.Equal(HealthAction.StartMagicBox,
            PanelHealthRules.Decide(new PanelHealth(Yes, No, No, 0, Yes)));

    [Fact]
    public void ПанельНеВиднаВAdbЭтоУровеньUsb()
        => Assert.Equal(HealthAction.WaitUsb,
            PanelHealthRules.Decide(new PanelHealth(No, No, No, 0, No)));

    [Fact]
    public void ПанельСпитКадрыНеНужны()
        => Assert.Equal(HealthAction.WaitScreen,
            PanelHealthRules.Decide(new PanelHealth(Yes, Yes, Yes, 0, No)));

    [Fact]
    public void ВсёХорошоДействияНет()
    {
        var h = new PanelHealth(Yes, Yes, Yes, CrashCount: 3, Awake: Yes);
        Assert.Equal(HealthAction.None, PanelHealthRules.Decide(h));
        Assert.True(h.ChannelUsable);       // падения были раньше — канал это не ломает
    }

    [Fact]
    public void UsbВажнееПробужденияАПробуждениеВажнееПроцесса()
    {
        // порядок проверок важен: если панели нет в adb, бессмысленно слать ей force-stop
        Assert.Equal(HealthAction.WaitUsb, PanelHealthRules.Decide(new PanelHealth(No, Yes, No, 0, No)));
        Assert.Equal(HealthAction.WaitScreen, PanelHealthRules.Decide(new PanelHealth(Yes, No, No, 0, No)));
    }

    /// <summary>
    /// Замер 2026-12-18 21:50: приложение 8 минут твердило «панель не видна в adb», а панель стояла
    /// на USB (PnP: VID_18D1 & PID_5D21 — OK). Врёте не провода, а adb-сервер: на машине два adb
    /// разной версии (platform-tools 37.0.3 и C:\adb\adb.exe 36.0.0): клиент чужой версии глушит
    /// чужой сервер, и в этот момент `adb devices` пуст. Такую поломку надзор обязан чинить сам.
    /// </summary>
    [Fact]
    public void ПанельНаUsbЕстьНоAdbЕёНеВидитПерезапускаемСервер()
    {
        var h = new PanelHealth(SerialVisible: No, ProcessAlive: No, ListenerUp: No, CrashCount: 0,
            Awake: No, UsbNodeVisible: Yes);
        var action = PanelHealthRules.Decide(h);
        Assert.Equal(HealthAction.RestartAdbServer, action);
        Assert.Contains("adb-сервер", PanelHealthRules.Explain(action));
    }

    /// <summary>Если панели нет ни в adb, ни на USB — это правда кабель/питание, сервер не трогаем.</summary>
    [Fact]
    public void ПанелиНетНиВAdbНиНаUsbЖдёмКабель()
        => Assert.Equal(HealthAction.WaitUsb,
            PanelHealthRules.Decide(new PanelHealth(No, No, No, 0, No, UsbNodeVisible: No)));

    /// <summary>Чужой adb в PATH нужно показывать человеку; если наш adb и есть тот из PATH — чисто.</summary>
    [Fact]
    public void СвойAdbИзPathНеСчитаетсяЧужим()
    {
        var dir = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.Combine(d.Trim(), "adb.exe"))
            .FirstOrDefault(File.Exists);
        if (dir is null) return;      // на машине вообще нет adb в PATH — проверять нечего
        Assert.Null(PanelHealthProbe.ForeignAdbOnPath(Path.GetFullPath(dir)));
    }

    /// <summary>
    /// Чужой adb из PATH должен находиться, свой — нет. PATH на время теста = только временная
    /// папка с фиктивным adb.exe, чтобы результат не зависел от того, что стоит у человека.
    /// </summary>
    [Fact]
    public void ЧужойAdbВPathНаходитсяАСвойНет()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "iris_adb_path_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        var fake = Path.Combine(tmp, "adb.exe");
        File.WriteAllText(fake, "not really adb");
        var saved = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", tmp);
            Assert.Equal(fake, PanelHealthProbe.ForeignAdbOnPath(Path.Combine(tmp, "own", "adb.exe")));
            Assert.Null(PanelHealthProbe.ForeignAdbOnPath(fake));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", saved);
            try { Directory.Delete(tmp, recursive: true); } catch (Exception) { /* мусор в temp */ }
        }
    }
}
