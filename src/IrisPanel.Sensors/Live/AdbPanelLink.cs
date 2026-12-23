using IrisPanel.Core.Protocol;
using IrisPanel.Core.Tooling;

namespace IrisPanel.Sensors.Live;

/// <summary>
/// Реальный `IPanelLink`: adb-forward `tcp:18888 -> tcp:9900` + TCP-сессия. Используется и CLI
/// (`IrisCli live|pulled`), и GUI (M6). `dry = true` ничего не отправляет — можно прогонять весь
/// конвейер без панели и без риска. `ReadFrameAsync` добавлен для pulled-режима: правленый MagicBox
/// сам шлёт запрос `0x16`, и канал обязан его увидеть (RESEARCH §11.7).
/// </summary>
public sealed class AdbPanelLink : IRequestingPanelLink
                                    , IKeepAliveLink
                                    , IHeartbeatLink
{
    private readonly Adb? _adb;
    private PanelChannel? _ch;
    public bool Dry { get; init; }

    /// <summary>Что реально ушло (для логов, превью и тестов).</summary>
    public List<string> Sent { get; } = new();

    public AdbPanelLink(Adb? adb) => _adb = adb;

    /// <summary>Панель видна в adb? (GUI показывает это как статус «подключено/нет».)</summary>
    public async Task<bool> PanelPresentAsync(CancellationToken ct = default)
    {
        if (Dry) return true;
        if (_adb is null) return false;
        var devices = await _adb.DevicesAsync(ct);
        return devices.Output.Contains(Adb.PanelSerial);
    }

    public async Task<bool> EnsureConnectedAsync(CancellationToken ct = default)
    {
        if (Dry) return true;
        if (_ch is not null) return true;
        if (_adb is null) return false;
        if (!await PanelChannel.EnsureForwardAsync(_adb, ct)) return false;
        try
        {
            _ch = await PanelChannel.ConnectAsync(ct: ct);
            return true;
        }
        catch
        {
            _ch = null;
            await SafeRemoveForwardAsync();
            return false;
        }
    }

    public Task SendLiveAsync(ModeFrame frame, CancellationToken ct = default)
    {
        Sent.Add($"0x15 mode={frame.Mode} value={frame.Value} text='{frame.Text}' media='{frame.MediaName}'");
        if (_ch is null) return Task.CompletedTask;
        return SendGuardedAsync(frame, ct);
    }

    // 0xFA (ручная яркость подсветки) из приложения убрана 18.12 20:25 — человек: «яркость не робит,
    // удаляй её нахуй». Кадр и команда остались в IrisFrame (протокол) и в IrisCli raw: проверено,
    // что панель принимает 0xFA, но ползунок в окне человек считать полезным не стал.

    /// <summary>
    /// Молчаливый keepalive: `0x19` («версия») — панель отвечает 2 байта, экран от него не меняется.
    /// Нужен, чтобы политика «компьютер пропал → погасить подсветку» не сработала, когда мы сознательно
    /// не шлём повторных живых кадров (замер 18.12 20:56: без трафика панель гаснет через ~15 с).
    /// </summary>
    public async Task<bool> SendKeepaliveAsync(CancellationToken ct = default)
    {
        if (_ch is null) return false;
        try
        {
            await _ch.SendAsync(IrisFrame.EncodeEmpty(IrisFrame.CmdGetVersion), ct);
            Sent.Add("0x19 keepalive");
            return true;
        }
        catch (PanelChannel.ChannelDeadException) { await DropChannelAsync(); return false; }
        catch (System.IO.IOException) { await DropChannelAsync(); return false; }
    }
    /// <summary>
    /// Живой кадр в умерший канал — не катастрофа, а повод переподключиться: панель перезапускается
    /// сама (лаунчер) и после этого снова слушает 9900. Без этого сеанс замолкал навсегда
    /// (замер 2026-12-15: после `am force-stop` REQ перестали приходить, процесс панели при этом живой).
    /// </summary>
    private async Task SendGuardedAsync(ModeFrame frame, CancellationToken ct)
    {
        try
        {
            await _ch!.SendLiveAsync(frame, ct);
        }
        catch (PanelChannel.ChannelDeadException)
        {
            await DropChannelAsync();
        }
        catch (System.IO.IOException)
        {
            await DropChannelAsync();
        }
    }

    /// <summary>Выбросить мёртвый сокет: следующий EnsureConnectedAsync поднимет новый.</summary>
    private async Task DropChannelAsync()
    {
        if (_ch is null) return;
        var dead = _ch;
        _ch = null;
        try { await dead.DisposeAsync(); } catch { /* сокет уже дохнет */ }
    }

    public async Task<bool> ApplyAsync(ModeFrame frame, CancellationToken ct = default)
    {
        Sent.Add($"0x12 mode={frame.Mode} media='{frame.MediaName}'");
        if (_ch is null) return true;
        try
        {
            var ack = await _ch.ApplyAndWaitAckAsync(IrisFrameBuilder.BuildApplyFrame(frame), 4000, ct);
            return ack.Ok;
        }
        catch (System.IO.IOException)
        {
            await DropChannelAsync();
            return false;
        }
    }

    public async Task DisconnectAsync()
    {
        if (_ch is not null)
        {
            await _ch.DisposeAsync();
            _ch = null;
        }
        await SafeRemoveForwardAsync();
    }

    /// <summary>
    /// Один кадр от панели (запрос `0x16`, ACK'и). null — за таймаут тишина. В dry-режиме сами
    /// изображаем панель несколько раз, чтобы pulled-цикл можно было прогнать без железа.
    /// </summary>
    public Task<(byte Cmd, byte[] Body)?> ReadFrameAsync(int timeoutMs, CancellationToken ct = default)
    {
        if (Dry)
        {
            _dryRequests++;
            return Task.FromResult<(byte Cmd, byte[] Body)?>(
                _dryRequests <= 5 ? ((byte)PulledLoop.RequestCmd, Array.Empty<byte>()) : null);
        }
        return ReadGuardedAsync(timeoutMs, ct);
    }

    private async Task<(byte Cmd, byte[] Body)?> ReadGuardedAsync(int timeoutMs, CancellationToken ct)
    {
        if (_ch is null) return null;
        var frame = await _ch.ReadFrameAsync(timeoutMs, ct);
        if (_ch.Dead || !_ch.IsConnected)
        {
            // EOF или ошибка: панель перезапустилась/упала. Роняем канал, чтобы следующий шаг
            // EnsureConnectedAsync поднял новый — иначе сеанс молчит до вечного таймаута.
            await DropChannelAsync();
        }
        return frame;
    }

    private int _dryRequests;

    private async Task SafeRemoveForwardAsync()
    {
        if (!Dry && _adb is not null)
        {
            try { await _adb.RemoveForwardAsync(); } catch { /* панель могла отвалиться — не критично */ }
        }
    }
}
