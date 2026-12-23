using IrisPanel.Sensors.Live;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>
/// Молчаливое сердцебиение к панели (правка 21.12, человек: «вчера экран не выключился»).
/// Патчёный MagicBox с этой правки гасит подсветку, когда к 9900 нет клиента, поэтому остановленная
/// карусель должна держать канал и слать 0x19 сама — и обязательно отпускать канал, когда стартует
/// сеанс (панель обслуживает один клиент).
/// </summary>
public class PanelHeartbeatTests
{
    private sealed class FakeLink : IHeartbeatLink
    {
        public int Keeps;
        public int Connects;
        public int Disconnects;
        public bool Available = true;

        public Task<bool> EnsureConnectedAsync(CancellationToken ct = default)
        {
            Connects++;
            return Task.FromResult(Available);
        }

        public Task<bool> SendKeepaliveAsync(CancellationToken ct = default)
        {
            if (!Available) return Task.FromResult(false);
            Keeps++;
            return Task.FromResult(true);
        }

        public Task DisconnectAsync() { Disconnects++; return Task.CompletedTask; }
    }

    /// <summary>Правило: сердцебиение нужно, только пока приложение живо, а сеанс данных не ведёт.</summary>
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void Правило_гасит_сердцебиение_когда_сеанс_жив(bool app, bool session, bool want)
        => Assert.Equal(want, HeartbeatRule.ShouldRun(app, session));

    /// <summary>AdbPanelLink годится под интерфейс без правок — иначе окно не поднимет heartbeat.</summary>
    [Fact]
    public void AdbPanelLink_годится_как_ссылка_сердцебиения()
        => Assert.NotNull((IHeartbeatLink)new AdbPanelLink(null));

    [Fact]
    public async Task Пока_живёт_шлёт_keepalive_а_после_остановки_нет()
    {
        var link = new FakeLink();
        var hb = new PanelHeartbeat(link, everyMs: 20, retryMs: 20);

        hb.Start();
        Assert.True(hb.IsRunning);
        await Task.Delay(200);
        var sentWhileRunning = link.Keeps;
        Assert.True(sentWhileRunning >= 3, $"за 200 мс ушло всего {sentWhileRunning} keepalive");

        await hb.StopAsync();
        Assert.False(hb.IsRunning);
        await Task.Delay(120);
        Assert.Equal(sentWhileRunning, link.Keeps);      // после остановки трафика больше нет
        Assert.Equal(1, link.Disconnects);               // канал закрыт ровно один раз — сеанс стартует чистым
    }

    [Fact]
    public async Task Без_панели_молчит_в_одну_строку_и_возобновляется()
    {
        var link = new FakeLink { Available = false };
        var log = new List<string>();
        var hb = new PanelHeartbeat(link, everyMs: 20, retryMs: 20);
        hb.Log += m => { lock (log) log.Add(m); };

        hb.Start();
        await Task.Delay(200);
        Assert.Equal(0, link.Keeps);
        Assert.True(link.Connects >= 3, "без панели тоже надо пробовать подключиться");
        lock (log) Assert.Equal(1, log.Count(m => m.Contains("не достала")));   // без шума на каждую попытку

        link.Available = true;
        await Task.Delay(150);
        Assert.True(link.Keeps >= 1, "панель вернулась — keepalive обязан пойти");
        lock (log) Assert.Contains(log, m => m.Contains("снова отвечает"));
        await hb.StopAsync();
    }

    /// <summary>Повторный Start не плодит второй цикл: иначе на 9900 встанут два клиента подряд.</summary>
    [Fact]
    public async Task Повторный_старт_не_плодит_второй_цикл()
    {
        var link = new FakeLink();
        var hb = new PanelHeartbeat(link, everyMs: 20, retryMs: 20);
        hb.Start();
        hb.Start();
        await Task.Delay(150);
        await hb.StopAsync();
        Assert.Equal(1, link.Disconnects);
    }
}
