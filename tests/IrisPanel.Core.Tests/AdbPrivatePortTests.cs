using IrisPanel.Core.Tooling;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>
/// Мы сидим на своём adb-порту. Причина (02.01): на машине человека в PATH лежит чужой
/// `C:\adb\adb.exe` (platform-tools 36.0.0), а мы возим свой 37.0.3. Клиент другой версии убивает
/// «чужой» сервер на 5037 и поднимает свой — список устройств пустел, надзор в ответ гонял
/// `kill-server`, который ронял adb.exe с 0xc0000409 (запись WER 01.01 17:19:10). На своём порту
/// нас никто не трогает, и убивать сервер нужно гораздо реже.
/// </summary>
public class AdbPrivatePortTests
{
    [Fact]
    public void Порт_наш_и_не_общий()
    {
        Assert.Equal(5038, Adb.ServerPort);
        Assert.NotEqual(5037, Adb.ServerPort);
    }

    [Fact]
    public void Каждая_команда_идёт_с_нашим_портом()
    {
        Assert.Equal(new[] { "-P", "5038", "devices" }, Adb.WithPort(new[] { "devices" }));

        var fwd = Adb.WithPort(new[] { "-s", Adb.PanelSerial, "forward", "tcp:18888", "tcp:9900" });
        Assert.Equal("-P", fwd[0]);
        Assert.Equal("5038", fwd[1]);
        Assert.Equal("-s", fwd[2]);           // наш флаг встаёт ПЕРЕД подкомандой, остальное не трогаем
    }

    [Fact]
    public void Явный_порт_не_перебивается()
    {
        Assert.Equal(new[] { "-P", "5037", "devices" }, Adb.WithPort(new[] { "-P", "5037", "devices" }));
    }

    /// <summary>Живая проверка: сервер на нашем порту поднимается и отвечает, а вывод доходит до нас
    /// целиком (устройства могут быть не подключены — это не ошибка; важно, что трубка не «залипла»
    /// на форкнутом сервере).</summary>
    [Fact]
    public async Task Сервер_на_нашем_порту_отвечает_и_отдаёт_вывод()
    {
        var path = Adb.Locate();
        Assert.NotNull(path);
        var adb = new Adb(path!);
        var started = System.Diagnostics.Stopwatch.StartNew();
        var r = await adb.RunAsync(new[] { "devices" }, 25_000);
        started.Stop();

        Assert.True(r.Ok, "adb на нашем порту обязан ответить: " + r.Output);
        Assert.Contains("List of devices attached", r.Output);
        Assert.True(started.ElapsedMilliseconds < 15_000,
            $"команда шла {started.ElapsedMilliseconds} мс — похоже, снова ждём EOF от форкнутого сервера");
    }
}
