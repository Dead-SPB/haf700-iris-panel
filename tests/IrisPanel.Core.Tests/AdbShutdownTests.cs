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

    /// <summary>Гонка фикса v0.0.48 (фото человека 29.12 01:55:22: окно `adb.exe 0xc0000142` и ровно
    /// та же секунда «система завершает работу» в журнале): spawn улетает раньше, чем наш обработчик
    /// поднимет флаг. Поэтому гейт обязан смотреть и на признак Windows `SM_SHUTTINGDOWN` — его
    /// поднимает система, а не мы.</summary>
    [Fact]
    public void Гейт_смотрит_на_флаг_Windows_а_не_только_на_наш()
    {
        // на живом рабочем столе выключения нет; если признак вдруг true — все прогоны встанут
        Assert.False(ShutdownGuard.OsIsShuttingDown());
        Assert.True(ShutdownGuard.ChildProcessesAllowed);

        ShutdownGuard.Stopping = true;
        try
        {
            Assert.False(ShutdownGuard.ChildProcessesAllowed);
            Assert.False(Adb.SpawnAllowed);
            Assert.True(Adb.ShutdownStarted);
        }
        finally { ShutdownGuard.Stopping = false; }

        Assert.True(ShutdownGuard.ChildProcessesAllowed, "после снятия флага запуск снова разрешён");
        Assert.False(Adb.ShutdownStarted);
    }

    /// <summary>`Adb.ShutdownStarted` больше не поле, а общий флаг со `ShutdownGuard.Stopping`:
    /// UI-слой поднимает его по-старому, а чувствуют все.</summary>
    [Fact]
    public void Флаг_adb_и_флаг_стража_одни_и_те_же()
    {
        Adb.ShutdownStarted = true;
        try
        {
            Assert.True(ShutdownGuard.Stopping);
            ShutdownGuard.Stopping = false;
            Assert.False(Adb.ShutdownStarted);
        }
        finally { ShutdownGuard.Stopping = false; Adb.ShutdownStarted = false; }
    }
}
