using System.Text;

namespace IrisPanel.Core.Protocol;

/// <summary>
/// Кадр режима (тело для 0x12 «применить+сохранить» и 0x15 «живой»).
/// Layout подтверждён разбором реального currentType нашей панели (M1) и донорским
/// шаблоном видео: docs/PROTOCOL.md §4, §4.1.
/// Порядок байтов: режим, значение, пороги, scroll, 3 неиспользуемых, roundSpeed,
/// цвет текста, [длина текста, текст], состояние фона, цвет фона,
/// [длина имени картинки, имя], [длина имени медиа, имя].
/// </summary>
public sealed record ModeFrame
{
    public required byte Mode { get; init; }
    public short Value { get; init; }
    public int LowThreshold { get; init; }
    public int HighThreshold { get; init; }
    public byte Scroll { get; init; }
    public byte RoundSpeed { get; init; }
    public uint TextColorArgb { get; init; } = 0xFFFFFFFF;
    public string Text { get; init; } = "";
    public byte BackgroundState { get; init; } = 3;
    public uint BackgroundColorArgb { get; init; } = 0xFF000000;
    public string ImageName { get; init; } = "";
    public string MediaName { get; init; } = "";

    public static ModeFrame Default(byte mode, short value) => new()
    {
        Mode = mode,
        Value = value,
        LowThreshold = 0,
        HighThreshold = mode switch
        {
            1 => 9990,
            2 => 6000,
            3 or 4 => 100,
            5 or 6 or 7 => 100,
            8 or >= 9 and <= 13 => 3000,
            _ => 0,
        },
    };
}

/// <summary>
/// Сборка/разбор тела режима + валидация диапазонов (docs/PROTOCOL.md §4, §5).
/// Чистая логика: тестируется без железа.
/// </summary>
public static class IrisFrameBuilder
{
    /// <summary>Фиксированная часть тела при пустых тексте и именах = 24 байта.</summary>
    public const int FixedBodyBytes = 24;

    public const int MaxTextLength = 127;      // байт длины
    public const int MaxMode18Text = 40;       // рендер панели: максимум 40 ASCII (уровень EYE у донора)

    private static readonly (int Min, int Max)?[] Ranges = new (int, int)?[32];

    static IrisFrameBuilder()
    {
        // Диапазоны из docs/PROTOCOL.md §5 (уровень EYE у доноров). Для mode 3/4 — знаковые температуры.
        Set(1, 0, 9990);
        Set(2, 0, 6000);
        Set(3, -50, 150);
        Set(4, -50, 150);
        Set(5, 0, 100);
        Set(6, 0, 100);
        Set(7, 0, 100);
        Set(8, 0, 9999);
        for (byte m = 9; m <= 13; m++) Set(m, 0, 9999);
        Set(14, 0, 9999);
        Set(15, 0, 9999);
        Set(16, 0, 2);   // 1 = крупные цифры, 2 = без цифр (EYE у донора); 0 панель тоже принимает
        Set(19, 0, 9999);

        static void Set(byte mode, int min, int max) => Ranges[mode] = (min, max);
    }

    public static bool TryValidate(ModeFrame f, out string error)
    {
        var sb = new StringBuilder();
        if (f.Mode == 0 || f.Mode > 19)
            sb.Append($"режим {f.Mode} вне известного диапазона 1..19; ");

        if (f.Mode is >= 1 and <= 19 && f.Mode < Ranges.Length && Ranges[f.Mode] is { } rg)
        {
            if (f.Value < rg.Min || f.Value > rg.Max)
                sb.Append($"значение {f.Value} вне диапазона [{rg.Min}..{rg.Max}] для режима {f.Mode}; ");
        }

        if (f.LowThreshold < 0 || f.LowThreshold > ushort.MaxValue ||
            f.HighThreshold < 0 || f.HighThreshold > ushort.MaxValue)
            sb.Append("пороги должны быть в [0..65535]; ");
        if (f.LowThreshold > f.HighThreshold)
            sb.Append($"нижний порог {f.LowThreshold} > верхнего {f.HighThreshold}; ");

        if (f.Text.Length > MaxTextLength)
            sb.Append($"текст длиннее {MaxTextLength} символов; ");
        if (f.Mode == 18 && f.Text.Length > MaxMode18Text)
            sb.Append($"для режима 18 максимум {MaxMode18Text} ASCII-символов (сейчас {f.Text.Length}); ");
        if (f.Text.Any(c => c < '\u0020' || c > '\u007E'))
            sb.Append("текст должен быть печатным ASCII; ");

        if (f.ImageName.Length > 0 && !Media.CurrentTypeCodec.SafeMediaName.IsMatch(f.ImageName))
            sb.Append($"имя картинки '{f.ImageName}' небезопасно (ожидается вид 1234567890.mp4); ");
        if (f.MediaName.Length > 0 && !Media.CurrentTypeCodec.SafeMediaName.IsMatch(f.MediaName))
            sb.Append($"имя медиа '{f.MediaName}' небезопасно (ожидается вид 1234567890.mp4); ");

        error = sb.ToString().TrimEnd(' ', ';');
        return error.Length == 0;
    }

    /// <summary>Собрать тело режима.</summary>
    public static byte[] BuildBody(ModeFrame f)
    {
        if (!TryValidate(f, out var err))
            throw new ArgumentException(err, nameof(f));

        var body = new List<byte>(64);
        body.Add(f.Mode);
        Add16(body, (ushort)f.Value);          // two's complement: отрицательные температуры работают
        Add16(body, (ushort)f.LowThreshold);
        Add16(body, (ushort)f.HighThreshold);
        body.Add(f.Scroll);
        body.AddRange(stackalloc byte[] { 0, 0, 0 });   // 3 байта, парсером не используются
        body.Add(f.RoundSpeed);
        Add32(body, f.TextColorArgb);
        body.Add((byte)f.Text.Length);
        body.AddRange(Encoding.ASCII.GetBytes(f.Text));
        body.Add(f.BackgroundState);
        Add32(body, f.BackgroundColorArgb);
        body.Add((byte)f.ImageName.Length);
        body.AddRange(Encoding.ASCII.GetBytes(f.ImageName));
        body.Add((byte)f.MediaName.Length);
        body.AddRange(Encoding.ASCII.GetBytes(f.MediaName));
        return body.ToArray();
    }

    /// <summary>Кадр 0x12 — применить и сохранить (панель сама перезапишет currentType). Ждём ACK.</summary>
    public static byte[] BuildApplyFrame(ModeFrame f) => IrisFrame.Encode(IrisFrame.CmdLedCarousel, BuildBody(f));

    /// <summary>Кадр 0x15 — живой апдейт того же режима. ACK НЕ ждём, то же соединение.</summary>
    public static byte[] BuildLiveFrame(ModeFrame f) => IrisFrame.Encode(IrisFrame.CmdResponseMode, BuildBody(f));

    /// <summary>Разобрать тело режима (например из currentType) — для диагностики и отката.</summary>
    public static ModeFrame ParseBody(ReadOnlySpan<byte> body)
    {
        if (body.Length < FixedBodyBytes)
            throw new ArgumentException($"тело короче {FixedBodyBytes} байт", nameof(body));

        int p = 0;
        var mode = body[p++];
        var value = (short)((body[p] << 8) | body[p + 1]); p += 2;
        var low = (body[p] << 8) | body[p + 1]; p += 2;
        var high = (body[p] << 8) | body[p + 1]; p += 2;
        var scroll = body[p++];
        p += 3;
        var round = body[p++];
        var textColor = Read32(body, ref p);
        var textLen = body[p++];
        var text = Encoding.ASCII.GetString(body.Slice(p, textLen)); p += textLen;
        var bgState = body[p++];
        var bg = Read32(body, ref p);

        string image = "", media = "";
        if (p < body.Length)
        {
            var il = body[p++];
            image = Encoding.ASCII.GetString(body.Slice(p, il)); p += il;
        }
        if (p < body.Length)
        {
            var ml = body[p++];
            media = Encoding.ASCII.GetString(body.Slice(p, ml)); p += ml;
        }

        return new ModeFrame
        {
            Mode = mode,
            Value = value,
            LowThreshold = low,
            HighThreshold = high,
            Scroll = scroll,
            RoundSpeed = round,
            TextColorArgb = textColor,
            Text = text,
            BackgroundState = bgState,
            BackgroundColorArgb = bg,
            ImageName = image,
            MediaName = media,
        };
    }

    private static void Add16(List<byte> b, ushort v)
    {
        b.Add((byte)((v >> 8) & 0xFF));
        b.Add((byte)(v & 0xFF));
    }

    private static void Add32(List<byte> b, uint v)
    {
        b.Add((byte)((v >> 24) & 0xFF));
        b.Add((byte)((v >> 16) & 0xFF));
        b.Add((byte)((v >> 8) & 0xFF));
        b.Add((byte)(v & 0xFF));
    }

    private static uint Read32(ReadOnlySpan<byte> b, ref int p)
    {
        var v = ((uint)b[p] << 24) | ((uint)b[p + 1] << 16) | ((uint)b[p + 2] << 8) | b[p + 3];
        p += 4;
        return v;
    }
}
