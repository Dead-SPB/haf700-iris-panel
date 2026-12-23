using System.Net;
using System.Net.Sockets;
using IrisPanel.Core.Protocol;
using Xunit;

namespace IrisPanel.Core.Tests;

/// <summary>
/// TCP-канал к панели. Тесты идут против локального слушателя, железа не требуют: важно проверить
/// распознавание обрыва — панель перезапускается молча, и без этого сеанс замолкал навсегда
/// (замер 2026-12-15 после `am force-stop com.magic.box`).
/// </summary>
public class PanelChannelTests
{
    private static async Task<(TcpListener listener, int port)> ListenAsync()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return (l, ((IPEndPoint)l.LocalEndpoint).Port);
    }

    [Fact]
    public async Task ТишинаЭтоНеСмертьКанала()
    {
        var (listener, port) = await ListenAsync();
        try
        {
            var accept = listener.AcceptTcpClientAsync();
            await using var ch = await PanelChannel.ConnectAsync(port);
            var client = await accept;

            var nothing = await ch.ReadFrameAsync(300);
            Assert.Null(nothing);                      // тихий таймаут — норма для 0x15
            Assert.False(ch.Dead);                     // и канал при этом жив
            client.Close();
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task ЗакрытиеВторойСтороныПомечаетКаналМёртвым()
    {
        var (listener, port) = await ListenAsync();
        try
        {
            var accept = listener.AcceptTcpClientAsync();
            await using var ch = await PanelChannel.ConnectAsync(port);
            var client = await accept;
            client.Close();                            // панель «перезапустилась»

            var nothing = await ch.ReadFrameAsync(500);
            Assert.Null(nothing);
            Assert.True(ch.Dead);
            Assert.False(ch.IsConnected);
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task ЗаписьВМёртвыйКаналБросаетChannelDead()
    {
        var (listener, port) = await ListenAsync();
        try
        {
            var accept = listener.AcceptTcpClientAsync();
            await using var ch = await PanelChannel.ConnectAsync(port);
            var client = await accept;

            // читаем до EOF — после этого канал помечен мёртвым
            client.Close();
            await ch.ReadFrameAsync(500);

            await Assert.ThrowsAsync<PanelChannel.ChannelDeadException>(async () =>
            {
                for (int i = 0; i < 5; i++)           // сокет мог не заметить EOF сразу — пишем несколько раз
                {
                    try { await ch.SendLiveAsync(new ModeFrame { Mode = 5, Value = 10 }); }
                    catch (PanelChannel.ChannelDeadException) { throw; }
                    catch (IOException) { continue; }
                    await Task.Delay(100);
                }
            });
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task КадрПриходитИРазбирается()
    {
        var (listener, port) = await ListenAsync();
        try
        {
            var accept = listener.AcceptTcpClientAsync();
            await using var ch = await PanelChannel.ConnectAsync(port);
            var client = await accept;
            var stream = client.GetStream();

            // кадр-запрос панели: 16 80 00 01 00 00
            await stream.WriteAsync(new byte[] { 0x16, 0x80, 0x00, 0x01, 0x00, 0x00 });

            var f = await ch.ReadFrameAsync(1000);
            Assert.NotNull(f);
            Assert.Equal(0x16, f!.Value.Cmd);
            Assert.Empty(f.Value.Body);
            client.Close();
        }
        finally { listener.Stop(); }
    }

    /// <summary>
    /// ACK ждём сквозь чужие кадры того же соединения: правленый APK шлёт запрос 0x16 раз в секунду,
    /// и иначе «применить экран» ложно считает, что кадр не дошёл (замер 2026-12-16 на стекле:
    /// панель показала RAM 89 %, а журнал писал «кадр не принят»).
    /// </summary>
    [Fact]
    public async Task AckЖдёмСквозьЗапросыПанели()
    {
        var (listener, port) = await ListenAsync();
        try
        {
            var accept = listener.AcceptTcpClientAsync();
            await using var ch = await PanelChannel.ConnectAsync(port);
            var client = await accept;
            var stream = client.GetStream();

            var frame = IrisFrameBuilder.BuildApplyFrame(new ModeFrame { Mode = 7, Value = 89 });
            var sendTask = Task.Run(async () =>
            {
                // панель отвечает своим запросом, и только потом ACK на 0x12
                await stream.WriteAsync(new byte[] { 0x16, 0x80, 0x00, 0x01, 0x00, 0x00 });
                await Task.Delay(150);
                await stream.WriteAsync(new byte[] { 0x12, 0x80, 0x00, 0x01, 0x00, 0x00 });
            });

            var ack = await ch.ApplyAndWaitAckAsync(frame, 2000);
            await sendTask;
            Assert.True(ack.Ok, ack.Description);
            Assert.Contains("пропущено чужих кадров: 1", ack.Description);
            client.Close();
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task ЕслиACKнетаВовсеТоОтказСРазборомПотока()
    {
        var (listener, port) = await ListenAsync();
        try
        {
            var accept = listener.AcceptTcpClientAsync();
            await using var ch = await PanelChannel.ConnectAsync(port);
            var client = await accept;
            var stream = client.GetStream();

            var frame = IrisFrameBuilder.BuildApplyFrame(new ModeFrame { Mode = 7, Value = 10 });
            var sendTask = Task.Run(async () =>
            {
                for (int i = 0; i < 3; i++)
                {
                    await stream.WriteAsync(new byte[] { 0x16, 0x80, 0x00, 0x01, 0x00, 0x00 });
                    await Task.Delay(120);
                }
            });

            var ack = await ch.ApplyAndWaitAckAsync(frame, 700);
            await sendTask;
            Assert.False(ack.Ok);
            Assert.Contains("в потоке вместо него", ack.Description);
            client.Close();
        }
        finally { listener.Stop(); }
    }
}
