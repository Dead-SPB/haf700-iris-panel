using System.Text;
using IrisPanel.Core.Tooling;

namespace IrisCli;

/// <summary>
/// Зонд Shared Memory API HWiNFO Pro (мануал §11). Задача шага — не угадать структуру, а увидеть
/// её: размер секции, заголовок, все строки с смещениями (по ним виден шаг записи), дампы и
/// наблюдение «какие поля меняются со временем». Дальше по этим смещениям пишется парсер с тестами.
///
/// IrisCli hwinfo-shm [--name Local\\HMSharedMemory] [--save файл.bin] [--watch 5] [--bytes 512]
/// </summary>
public static class ShmCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var r = new Report();
        r.Line("IrisCli hwinfo-shm — разбор объекта разделения HWiNFO");
        var only = Opt(args, "--name");
        var doEnum = args.Any(a => a is "--enum" or "--list");
        var save = Opt(args, "--save");
        var watch = OptInt(args, "--watch", 0);
        var bytes = OptInt(args, "--bytes", 768);

        if (doEnum)
        {
            // имена объектов HWiNFO в мануале нет, поэтому сначала смотрим, что вообще висит в сессии
            r.Section("именованные объекты сессии (каталог \\BaseNamedObjects)");
            var objs = NamedSection.EnumerateSessionObjects();
            r.Kv("объектов всего", objs.Count);
            var sections = objs.Where(o => o.Type.Contains("section", StringComparison.OrdinalIgnoreCase))
                               .ToList();
            r.Kv("из них Section", sections.Count);
            foreach (var o in sections)
            {
                var s = NamedSection.TryOpen(@"Local\" + o.Name) ?? NamedSection.TryOpen(@"Global\" + o.Name)
                        ?? NamedSection.TryOpen(o.Name);
                r.Line($"  {o.Name,-46} " + (s is null ? "— не открылось" : $"— открылось, регион {s.Size} Б"));
                s?.Dispose();
            }
            var others = objs.Where(o => !o.Type.Contains("section", StringComparison.OrdinalIgnoreCase) &&
                                         (o.Name.Contains("hm", StringComparison.OrdinalIgnoreCase) ||
                                          o.Name.Contains("hw", StringComparison.OrdinalIgnoreCase) ||
                                          o.Name.Contains("sensor", StringComparison.OrdinalIgnoreCase) ||
                                          o.Name.Contains("shared", StringComparison.OrdinalIgnoreCase)));
            foreach (var o in others)
                r.Line($"  [{o.Type}] {o.Name}");
            return 0;
        }

        NamedSection? sec = null;
        if (only is not null)
        {
            sec = NamedSection.TryOpen(only);
            r.Line($"пробую имя «{only}»: " + (sec is null ? "НЕ ОТКРЫТО" : "открыто"));
        }
        else
        {
            r.Section("перебор имён-кандидатов");
            foreach (var c in NamedSection.Candidates)
            {
                var s = NamedSection.TryOpen(c);
                r.Line($"  {c,-34} — " + (s is null ? "нет" : $"ЕСТЬ, регион {s.Size} Б"));
                if (s is not null) { sec = s; break; }
            }
        }

        if (sec is null)
        {
            r.Note("объект не найден. В HWiNFO нужно включить: главное окно → Settings → категория " +
                   "General / User Interface → галка «Shared Memory Support» (Pro-функция; в не-Pro " +
                   "отключается через 12 часов), затем перезапустить HWiNFO и открыть экран Sensors.");
            return 4;
        }

        using (sec)
        {
            r.Section("заголовок");
            r.Kv("имя", sec.Name);
            r.Kv("размер региона", sec.Size + " Б");
            var head = new StringBuilder();
            for (int i = 0; i < 16; i++)
                head.Append($"[{i * 4:D4}]=0x{sec.U32(i * 4):X8} ");
            r.Line("  uint32: " + head);
            r.Line("  uint64: " + string.Join(" ", Enumerable.Range(0, 4)
                .Select(i => $"[{i * 8:D4}]=0x{BitConverter.ToUInt64(sec.Read(i * 8, 8), 0):X16}")));

            r.Section("строки (имена сенсоров, единицы, источники)");
            var strings = sec.Strings(3);
            r.Kv("всего строк", strings.Count);
            foreach (var (off, text) in strings.Take(40))
                r.Line($"  {off,6}: {text}");

            r.Section("шаг записи");
            var offs = strings.Select(s => s.Offset).ToList();
            var deltas = new Dictionary<long, int>();
            for (int i = 1; i < offs.Count; i++)
            {
                long d = offs[i] - offs[i - 1];
                if (d > 0) deltas[d] = deltas.GetValueOrDefault(d) + 1;
            }
            foreach (var (d, n) in deltas.OrderByDescending(kv => kv.Value).Take(10))
                r.Line($"  шаг {d,5} Б встречается {n} раз");

            if (save is not null)
            {
                var data = sec.Read(0, (int)sec.Size);
                await File.WriteAllBytesAsync(save, data);
                r.Line($"дамп: {save} ({data.Length} Б)");
            }

            r.Section("первые байты");
            r.Line(Dump(sec.Read(0, Math.Min(bytes, (int)sec.Size))));

            if (watch > 0)
            {
                r.Section($"наблюдение: какие 8-байтовые поля меняются ({watch} отсчётов по 1 с)");
                var prev = new Dictionary<long, double>();
                for (int n = 0; n < watch; n++)
                {
                    await Task.Delay(1000);
                    int changed = 0;
                    for (long off = 0; off + 8 <= sec.Size; off += 8)
                    {
                        var v = sec.F64(off);
                        if (double.IsFinite(v) && Math.Abs(v) < 1e9 && (!prev.TryGetValue(off, out var p) || Math.Abs(p - v) > 1e-9))
                        {
                            prev[off] = v;
                            if (n > 0 && Math.Abs(p - v) > 1e-9)
                            {
                                changed++;
                                if (changed <= 25) r.Line($"  смещение {off,6}: {p:0.###} → {v:0.###}");
                            }
                            else if (n == 0) prev[off] = v;
                        }
                    }
                    if (n == 0) r.Line("  (первый отсчёт — базовый, изменений не показываем)");
                    else r.Line($"  изменившихся полей за отсчёт №{n}: {changed}");
                }
            }
        }
        return 0;
    }

    /// <summary>Классический дамп 16 байт на строку: оффсет, hex, ASCII.</summary>
    private static string Dump(byte[] data)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < data.Length; i += 16)
        {
            int n = Math.Min(16, data.Length - i);
            var hex = string.Join(' ', data[i..(i + n)].Select(b => b.ToString("x2")));
            var ascii = new string(data[i..(i + n)].Select(b => b is >= 0x20 and < 0x7f ? (char)b : '.').ToArray());
            sb.AppendLine($"{i,6:X6}  {hex,-47}  {ascii}");
        }
        return sb.ToString().TrimEnd();
    }

    private static string? Opt(string[] a, string name)
    {
        for (int i = 0; i < a.Length - 1; i++) if (a[i] == name) return a[i + 1];
        return null;
    }

    private static int OptInt(string[] a, string name, int dflt)
        => int.TryParse(Opt(a, name), out var v) ? v : dflt;
}
