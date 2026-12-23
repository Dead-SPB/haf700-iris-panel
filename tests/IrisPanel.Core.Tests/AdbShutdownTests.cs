using IrisPanel.Core.Tooling;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>
/// Гейт завершения сеанса (замечание человека 23.12: «при выключении компа всегда вылезает ошибка
/// adb 0xc0000142»). Пока Windows рвёт сеанс, запускать `adb.exe` нельзя: процесс, созданный на
/// разрушении сеанса, не может инициализировать свои DLL, и Windows показывает окно
/// «Application Error … (0xc0000142)». Все наши циклы (сеанс, надзор, сердцебиение) дёргают adb,
/// поэтому их должен останавливать общий флаг `Adb.ShutdownStarted`.
/// </summary>
public class AdbShutdownTests
{
    private static string NeedAdb() => Adb.Locate() ?? throw new InvalidOperationException("adb.exe не найден");

    [Fact]
    public async Task Без_гейта_adb_запускается_с_гейтом_нет()
    {
        var adb = new Adb(NeedAdb());

        Adb.ShutdownStarted = false;
        var live = await adb.RunAsync(new[] { "devices" }, 8000);
        Assert.True(live.Ok, "без гейта adb обязан работать: " + live.Output);

        Adb.ShutdownStarted = true;
        try
        {
            Assert.False(Adb.SpawnAllowed, "гейт поднят — SpawnAllowed обязан быть false");
            var gated = await adb.RunAsync(new[] { "devices" }, 8000);
            Assert.Equal(-3, gated.Code);
            Assert.Contains("завершает работу", gated.Output);
            Assert.False(gated.Ok);
        }
        finally
        {
            Adb.ShutdownStarted = false;
        }

        Assert.True(Adb.SpawnAllowed, "после снятия гейта запуск снова разрешён");
    }

    /// <summary>Дочерние классы (панельный канал, надзор) читают тот же гейт — проверяем, что
    /// он статический и общий для процесса.</summary>
    [Fact]
    public void Гейт_один_на_весь_процесс()
    {
        Adb.ShutdownStarted = true;
        try
        {
            Assert.False(Adb.SpawnAllowed);
            Assert.False(Adb.SpawnAllowed);
        }
        finally { Adb.ShutdownStarted = false; }
    }
}
