using System.Globalization;
using System.Net.Sockets;
using System.Text;
using IrisPanel.Core.Protocol;
using IrisPanel.Core.Tooling;
using IrisPanel.Sensors;

namespace IrisCli;

/// <summary>
/// M6/новая фича: pull-модель — экран САМ забирает телеметрию из программы на ПК.
///
/// Почему так (замер 2026-12-15): панель не поддерживает `adb reverse` (adbd отвечает «closed»),
/// зато USB-гаджет умеет `rndis,adb` → между ПК и панелью появляется настоящая IP-сеть
/// (панель 169.254.99.99, Windows получает APIPA-адрес). Брандмауэр Windows не пускает соединения
/// НА панель по инициативе панели (направление панель→ПК), но соединение ПК→панель проходит.
/// Поэтому сервер поднимает панель (`irisd.sh`, busybox nc), а мы подключаемся к ней и отвечаем
/// на её `REQ`. Инициатор данных — панель: она спрашивает, когда ей нужно.
///
/// Ответ: {"ok":1,"mode":N,"frames":["<hex кадра 0x15>"]} — панель сама загоняет кадр в свой
/// порт 9900 (MagicBox остаётся стоквым) и по свежесть обмена решает, гасить ли подсветку.
/// </summary>
public static class PullCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var o = Options.Parse(args);
        var r = new Report();
        r.Line($"IrisCli pull — экран сам забирает данные, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        var ep = (o.Get("panel") ?? "169.254.99.99:9501").Split(':', StringSplitOptions.RemoveEmptyEntries);
        if (ep.Length != 2 || !int.TryParse(ep[1], out var port))
        {
            r.Note("формат --panel ИЛИ_IP:ПОРТ, например 169.254.99.99:9501");
            return 2;
        }
        var host = ep[0];
        int seconds = o.GetInt("seconds", 60);
        int gapMs = Math.Max(300, o.GetInt("gap", 2000));
        var kind = (o.Get("source") ?? "demo").ToLowerInvariant();

        var modes = (o.Get("modes") ?? "5,3,1")
            .Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => byte.Parse(s, CultureInfo.InvariantCulture))
            .Select(SlotConfig.ForMode)
            .ToList();

        ISensorSource Lhm() => new LhmSensorSource(
            o.GetInt("port", LhmProtocol.DefaultPort),
            o.Get("helper") ?? "src/IrisPanel.SensorsHost/bin/Release/net8.0-windows/IrisSensors.exe",
            autoStart: !o.Has("no-autostart"),
            mappingFile: o.Get("mapping"));
        ISensorSource Hwinfo() => SensorSources.Hwinfo(
            o.Get("url") ?? "http://127.0.0.1:60000/json.json",
            o.Get("mapping"));
        ISensorSource source = kind switch
        {
            "demo" => new DemoSensorSource(),
            "lhm" => Lhm(),
            "hwinfo" => Hwinfo(),
            "composite" or "auto" => new CompositeSensorSource(Lhm(), Hwinfo()),
            var other => throw new ArgumentException($"источник '{other}' неизвестен (demo|lhm|hwinfo|composite)"),
        };

        var status = await source.StartAsync(CancellationToken.None);
        r.Kv("источник", $"{source.Name}: {status.State} — {status.Message}");
        if (status.State is SourceState.NotRunning or SourceState.Error)
        {
            if (status.Hint is not null) r.Note(status.Hint);
            await source.StopAsync();
            return 4;
        }

        r.Section($"цикл: опрос панели {host}:{port}, шаг {gapMs} мс, {seconds} с, режимы {string.Join(",", modes.Select(m => m.Mode))}");
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        int idx, ok = 0, empty = 0, fails = 0, round = 0;
        idx = 0;
        while (DateTime.UtcNow < deadline)
        {
            round++;
            try
            {
                using var c = new TcpClient();
                var connect = c.ConnectAsync(host, port);
                if (await Task.WhenAny(connect, Task.Delay(4000)) != connect)
                    throw new TimeoutException($"панель не приняла соединение за 4 с ({host}:{port})");
                await connect;

                var st = c.GetStream();
                var req = await ReadLineAsync(st, 4000);
                r.Line($"  [{round:D3}] запрос от панели: '{req.TrimEnd()}'");

                var snap = await source.ReadAsync(CancellationToken.None);
                var plans = SensorMap.Build(snap, modes).Where(p => p.HasValue).ToList();
                if (plans.Count == 0)
                {
                    r.Note("  нет ни одного режима с данными — проверь источник/маппинг");
                    empty++;
                }
                else
                {
                    var pick = plans[idx % plans.Count];
                    idx++;
                    var live = IrisFrameBuilder.BuildLiveFrame(pick.Frame);
                    // Кадр передаём БАЗА64: на панели busybox 1.20 не умеет аккуратно превращать
                    // hex в байты (sed/awk съедают обратные слэши, awk %c выбрасывает нули — замеры
                    // 2026-12-15), а `base64 -d` даёт байт в байт, включая 0x00.
                    var b64 = System.Convert.ToBase64String(live);
                    var json = string.Format(CultureInfo.InvariantCulture,
                        "{{\"ok\":1,\"mode\":{0},\"value\":\"{1}\",\"frame\":\"{2}\"}}\n",
                        pick.Mode, pick.CanonicalId, b64);
                    var bytes = Encoding.ASCII.GetBytes(json);
                    await st.WriteAsync(bytes, 0, bytes.Length);
                    await st.FlushAsync();
                    ok++;
                    r.Line($"      → режим {pick.Mode} ({pick.CanonicalId}) кадр {live.Length} Б ({b64})");
                }
                st.Close();
            }
            catch (Exception ex)
            {
                fails++;
                r.Line($"  [{round:D3}] обмена не было: {ex.Message}");
            }
            await Task.Delay(gapMs);
        }
        await source.StopAsync();

        r.Section("итог");
        r.Kv("раундов", round);
        r.Kv("обменов с кадром", ok);
        r.Kv("пустых", empty);
        r.Kv("сбоев", fails);
        r.Note("если обменов 0: на панели должен работать демон (nohup sh /data/local/tmp/irisd.sh &) " +
               "и интерфейс rndis0 с IP (ifconfig rndis0 169.254.99.99 netmask 255.255.0.0 up)");
        if (o.OutPath is not null) r.Line("отчёт: " + r.Save(o.OutPath));
        return fails == round ? 5 : 0;
    }

    /// <summary>Строка до \n с таймаутом: демон панели шлёт «REQ» сразу после соединения.</summary>
    private static async Task<string> ReadLineAsync(NetworkStream st, int timeoutMs)
    {
        var sb = new StringBuilder(64);
        var buf = new byte[1];
        var start = DateTime.UtcNow;
        while (DateTime.UtcNow - start < TimeSpan.FromMilliseconds(timeoutMs))
        {
            if (!st.DataAvailable)
            {
                await Task.Delay(30);
                continue;
            }
            int n = await st.ReadAsync(buf, 0, 1);
            if (n <= 0) break;
            if (buf[0] == (byte)'\n') break;
            sb.Append((char)buf[0]);
        }
        return sb.ToString();
    }
}
