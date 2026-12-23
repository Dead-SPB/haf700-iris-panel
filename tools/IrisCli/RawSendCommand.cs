using IrisPanel.Core.Protocol;
using IrisPanel.Core.Tooling;

namespace IrisCli;

/// <summary>
/// M2/M4 — «сырой кадр»: отправляем произвольный hex поверх forward'а и печатаем ответ панели.
/// Инструмент для спайков, которых ещё нет в коде команд (0x10 поворот, 0xF8 яркость,
/// 0x14 карусель, эксперименты с media/image в теле 0x15).
/// Пример: IrisCli raw 10 80 00 01 00 01 03
/// </summary>
public static class RawSendCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var o = Options.Parse(args);
        var r = new Report();
        r.Line($"IrisCli raw — произвольный кадр, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        var hex = string.Join(' ', o.Rest);
        if (string.IsNullOrWhiteSpace(hex))
        {
            r.Line("Использование: IrisCli raw <hex байтов кадра> [--wait-ack] [--shot файл] [--no-forward]");
            return 1;
        }

        byte[] frame;
        try
        {
            frame = IrisFrame.ParseHex(hex);
        }
        catch (Exception ex)
        {
            r.Note("не разобрать hex: " + ex.Message);
            return 1;
        }

        if (!IrisFrame.TryDecode(frame, out var cmd, out var body, out var consumed) || consumed != frame.Length)
        {
            r.Note("предупреждение: это не целый корректный кадр (шапка/длина не сходятся) — шлём как есть");
        }
        r.Line("кадр: " + IrisFrame.Hex(frame));

        // Самопроверка режима: 2026-12-14 я послал кадр с байтом длины имени 09 вместо 0D (13 символов) —
        // панель получила мусор в хвосте. Пусть CLI сам считает несогласованность ДО отправки.
        if ((cmd == IrisFrame.CmdLedCarousel || cmd == IrisFrame.CmdResponseMode) && body.Length >= 24)
        {
            int declaredNameLen = body[23];   // тело: 23 байт фикса + байт длины имени + имя
            int actualTail = body.Length - 24;
            r.Line($"разбор: mode={body[0]} байт_длины_имени={declaredNameLen} ({declaredNameLen:X2}) реальный_хвост={actualTail}");
            if (declaredNameLen != actualTail)
                r.Note($"НЕСОВПАДЕНИЕ: заявлено {declaredNameLen} байт имени, а в хвосте {actualTail} — " +
                       "для медиа-кадра используй `IrisCli media <имя.mp4>` (собирает кадр сам)");
            try
            {
                var m = IrisFrameBuilder.ParseBody(body);
                r.Line($"          media='{m.MediaName}' text='{m.Text}' value={m.Value} пороги={m.LowThreshold}..{m.HighThreshold}");
            }
            catch (Exception ex) { r.Note("разбор тела не удался: " + ex.Message); }
        }

        if (!o.Has("no-forward"))
        {
            var adbPath = o.AdbPath ?? Adb.Locate();
            if (adbPath is null) { r.Note("adb.exe не найден"); return 2; }
            var adb = new Adb(adbPath);
            var devices = await adb.DevicesAsync();
            if (!devices.Output.Contains(Adb.PanelSerial))
            {
                r.Note($"панель {Adb.PanelSerial} не видна");
                return 3;
            }
            if (!await PanelChannel.EnsureForwardAsync(adb))
            {
                r.Note("forward не создан");
                return 6;
            }
            try
            {
                await using var ch = await PanelChannel.ConnectAsync();
                await ch.SendAsync(frame);
                var answer = await ch.ReadFrameAsync(o.GetInt("timeout", 2500));
                r.Line("ответ: " + (answer is null
                    ? "(ничего не пришло за таймаут — для 0x15 это норма)"
                    : $"cmd={answer.Value.Cmd:X2} body={IrisFrame.Hex(answer.Value.Body)} ({answer.Value.Body.Length} байт)"));
            }
            catch (Exception ex)
            {
                r.Note("TCP ошибка: " + ex.Message);
                return 6;
            }
            finally
            {
                var rm = await adb.RemoveForwardAsync();
                r.Kv("forward снят", rm.Ok ? "да" : "НЕТ: " + rm.Output);
            }

            if (o.Get("shot") is string shot)
            {
                await Task.Delay(o.GetInt("settle", 700));
                var s = await adb.ScreencapAsync(shot);
                r.Line(s.Ok ? "снимок: " + Path.GetFullPath(shot) : "снимок не получился: " + s.Output);
            }
        }
        return 0;
    }
}
