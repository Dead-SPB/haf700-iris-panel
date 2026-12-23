using IrisPanel.Core.Media;
using IrisPanel.Core.Tooling;

namespace IrisCli;

/// <summary>
/// M1 — снимок буфера панели (уровень SHOT). Главный инструмент разработки: PNG нужно открыть
/// и посмотреть, а не только записать файл (PROMPT.md §0.4).
/// </summary>
public static class ScreenshotCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var o = Options.Parse(args);
        var r = new Report();
        r.Line("IrisCli screenshot — снимок буфера панели (adb shell screencap)");

        var adbPath = o.AdbPath ?? Adb.Locate();
        if (adbPath is null)
        {
            r.Note("adb.exe не найден. Положите platform-tools в runtime/ или укажите --adb <путь>.");
            return 2;
        }

        var adb = new Adb(adbPath);
        var devices = await adb.DevicesAsync();
        if (!devices.Output.Contains(Adb.PanelSerial))
        {
            r.Note($"панели {Adb.PanelSerial} нет среди устройств:\n{devices.Output}");
            return 3;
        }

        var target = o.Rest.FirstOrDefault()
                     ?? o.OutPath
                     ?? $"evidence/{DateTime.Now:yyyy-MM-dd}_M1_screencap-{DateTime.Now:HHmmss}.png";

        var res = await adb.ScreencapAsync(target);
        if (!res.Ok || !File.Exists(target))
        {
            r.Note($"screencap не получился: {res.Output}");
            return 4;
        }

        var ok = PngInfo.TryGetSize(target, out var w, out var h, out var err);
        r.Kv("файл", Path.GetFullPath(target));
        r.Kv("размер", $"{new FileInfo(target).Length:N0} байт");
        r.Kv("геометрия", ok ? $"{w}×{h}" : $"не прочитана: {err}");
        if (ok && w == 480 && h == 480)
            r.Note("кадр ровно 480×480 — ожидаемая геометрия панели (уровень SHOT).");
        else if (ok)
            r.Note($"ВНИМАНИЕ: кадр {w}×{h}, ожидали 480×480 — фиксировать в docs/HARDWARE_NOTES.md.");
        r.Note("Не забудьте открыть PNG и посмотреть на него (это изображение, а не бинарь).");
        return 0;
    }
}
