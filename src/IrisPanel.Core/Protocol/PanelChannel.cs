using System.Net.Sockets;
using IrisPanel.Core.Tooling;

namespace IrisPanel.Core.Protocol;

/// <summary>
/// Один постоянный TCP-канал к панели через adb-forward (localhost:18888 → device:9900).
/// Правила (§3 PROMPT.md, docs/PROTOCOL.md §1): соединение одно и то же для живых 0x15-кадров;
/// для 0x12 ждём ровно ACK; для 0x15 ACK не ждём вообще.
/// Уровень знаний: TCP (подтверждается спайками).
/// </summary>
public sealed class PanelChannel : IAsyncDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    // TcpClient.Connected обновляется только после неудачной операции, а панель роняет соединение
    // молча (force-stop, перезапуск приложения, перезагрузка). Без этого флага цикл может вечно
    // «читать» из мёртвого сокета: замер 2026-12-15 — после force-stop REQ перестали приходить совсем.
    private bool _dead;

    private PanelChannel(TcpClient client, NetworkStream stream)
    {
        _client = client;
        _stream = stream;
    }

    public bool IsConnected => !_dead && _client.Connected;

    /// <summary>Канал умер (EOF или ошибка сокета) — его надо выбросить и поднять новый.</summary>
    public bool Dead => _dead;

    /// <summary>Подключиться к уже настроенному forward'у (см. <see cref="EnsureForwardAsync"/>).</summary>
    public static async Task<PanelChannel> ConnectAsync(int localPort = Adb.LocalPanelPort, CancellationToken ct = default)
    {
        var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync("127.0.0.1", localPort, ct);
        return new PanelChannel(client, client.GetStream());
    }

    /// <summary>Настроить СВОЙ forward (единственный, который мы имеем право создавать).</summary>
    public static async Task<bool> EnsureForwardAsync(Adb adb, CancellationToken ct = default)
    {
        var r = await adb.ForwardTcpAsync(ct: ct);
        return r.Ok;
    }

    public Task SendAsync(byte[] frame, CancellationToken ct = default) =>
        WriteSafeAsync(frame, ct);

    /// <summary>
    /// Запись с распознаванием мёртвого канала: панель роняет сокет молча, и иначе цикл пишется в
    /// несуществующее соединение весь остаток суток.
    /// </summary>
    private async Task WriteSafeAsync(byte[] frame, CancellationToken ct)
    {
        try
        {
            await _stream.WriteAsync(frame, ct);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            _dead = true;
            throw new ChannelDeadException("канал к панели закрыт: " + ex.Message, ex);
        }
    }

    /// <summary>Канал умер посреди отправки — вызывающий обязан переподключиться, а не ронять сеанс.</summary>
    public sealed class ChannelDeadException : IOException
    {
        public ChannelDeadException(string message, Exception? inner) : base(message, inner) { }
    }

    public readonly record struct AckResult(bool Ok, string Description, byte[]? Body = null);

    /// <summary>
    /// Отправить кадр 0x12 и дождаться РОВНО ожидаемого ACK (`12 80 00 01 00 00`).
    /// Уровень: TCP (кадр дошёл) — про что показал экран судить по screencap, не по ACK.
    /// </summary>
    /// <summary>
    /// Отправить кадр 0x12 и дождаться РОВНО ожидаемого ACK (`12 80 00 01 00 00`), пропуская чужие
    /// кадры в том же потоке. Правленый APK шлёт свой запрос 0x16 раз в секунду по ЭТОМУ ЖЕ
    /// соединению, и первый прочитанный кадр — часто он, а не ACK. Из-за этого «применить экран»
    /// ложно рапортовал отказ (замер 2026-12-16: кадр дошёл, панель показала RAM 89 %, а журнал
    /// писал «кадр не принят»).
    /// </summary>
    public async Task<AckResult> ApplyAndWaitAckAsync(byte[] frame, int timeoutMs = 3000, CancellationToken ct = default)
    {
        await SendAsync(frame, ct);
        var expected = IrisFrame.ExpectedAck(frame[0]);
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        var others = new List<string>();

        while (true)
        {
            var left = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
            if (left <= 0)
                return new AckResult(false,
                    $"ACK не пришёл за {timeoutMs} мс (кадр: {IrisFrame.Hex(frame)})" +
                    (others.Count > 0 ? $"; в потоке вместо него: {string.Join(", ", others)}" : ""));

            var answer = await ReadFrameAsync(left, ct);
            if (answer is null)
                return new AckResult(false,
                    $"ACK не пришёл за {timeoutMs} мс (кадр: {IrisFrame.Hex(frame)})" +
                    (others.Count > 0 ? $"; в потоке вместо него: {string.Join(", ", others)}" : ""));

            var len = (ushort)answer.Value.Body.Length;
            var got = new byte[] { answer.Value.Cmd, 0x80, 0x00, 0x01, (byte)(len >> 8), (byte)(len & 0xFF) };
            if (answer.Value.Cmd == expected[0] && answer.Value.Body.Length == 0)
                return new AckResult(true,
                    $"ожидан {IrisFrame.Hex(expected)} | получен {IrisFrame.Hex(got)}" +
                    (others.Count > 0 ? $" (пропущено чужих кадров: {others.Count})" : ""),
                    answer.Value.Body);

            others.Add($"{IrisFrame.Hex(got)} body={IrisFrame.Hex(answer.Value.Body)}");
        }
    }

    /// <summary>Живой кадр 0x15: отправляем и НЕ ждём ответа (иначе повиснем).</summary>
    public Task SendLiveAsync(ModeFrame mode, CancellationToken ct = default) =>
        SendAsync(IrisFrameBuilder.BuildLiveFrame(mode), ct);

    /// <summary>
    /// Прочитать ровно один кадр (заголовок + len байт тела). null — если за таймаут ничего не пришло
    /// целиком. Для 0x15 этот метод не вызывается (ACK нет).
    /// </summary>
    public async Task<(byte Cmd, byte[] Body)?> ReadFrameAsync(int timeoutMs = 3000, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        var head = new byte[6];
        if (!await ReadExactAsync(head, cts.Token)) return null;

        var len = (head[4] << 8) | head[5];
        var body = new byte[len];
        if (len > 0 && !await ReadExactAsync(body, cts.Token)) return null;

        // Проверка шапки: если это не 80 00 01 — данные не наши, сообщаем как есть.
        if (head[1] != 0x80 || head[2] != 0x00 || head[3] != 0x01)
            return (head[0], Array.Empty<byte>());

        return (head[0], body);
    }

    private async Task<bool> ReadExactAsync(byte[] buffer, CancellationToken ct)
    {
        int pos = 0;
        while (pos < buffer.Length)
        {
            int n;
            try
            {
                n = await _stream.ReadAsync(buffer.AsMemory(pos, buffer.Length - pos), ct);
            }
            catch (IOException)
            {
                _dead = true;
                return false;
            }
            catch (OperationCanceledException)
            {
                // Тихий таймаут: ответ не пришёл (для 0x15 и для «молчаливых» команд это норма).
                return false;
            }
            if (n <= 0)
            {
                _dead = true;                 // EOF: вторую сторону закрыли
                return false;
            }
            pos += n;
        }
        return true;
    }

    /// <summary>
    /// Пробник «отправил — посмотрел, что ответили» для read-only команд (0x19/0xF0/0xF1/0xF3).
    /// Возвращает hex ответного кадра или текст ошибки. Ничего не меняем на панели.
    /// </summary>
    public async Task<string> ProbeAsync(byte cmd, byte[]? body = null, int timeoutMs = 3000, CancellationToken ct = default)
    {
        var frame = IrisFrame.Encode(cmd, body ?? Array.Empty<byte>());
        await SendAsync(frame, ct);
        var answer = await ReadFrameAsync(timeoutMs, ct);
        return answer is null
            ? $"(нет ответа за {timeoutMs} мс) отправлен кадр: {IrisFrame.Hex(frame)}"
            : $"отправлен: {IrisFrame.Hex(frame)} | ответ: cmd={answer.Value.Cmd:X2} body={IrisFrame.Hex(answer.Value.Body)} ({answer.Value.Body.Length} байт)";
    }

    public ValueTask DisposeAsync()
    {
        _stream.Dispose();
        _client.Dispose();
        return ValueTask.CompletedTask;
    }
}
