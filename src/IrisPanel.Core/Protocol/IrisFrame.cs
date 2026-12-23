namespace IrisPanel.Core.Protocol;

/// <summary>
/// Кодирование кадров протокола порта 9900 (docs/PROTOCOL.md §2).
/// Кадр: [cmd:1][80 00 01][body_len:2 BE][body:N]
/// Уровень: SRC (доноры) + TCP (подтверждается спайками M1/M2).
/// </summary>
public static class IrisFrame
{
    /// <summary>Фиксированная «шапка», идущая сразу после байта команды.</summary>
    public static ReadOnlySpan<byte> Header => new byte[] { 0x80, 0x00, 0x01 };

    /// <summary>
    /// Максимальная безопасная длина тела: на панели парсится в знаковый Java short,
    /// поэтому &gt; 32767 опасно. Уровень SRC.
    /// </summary>
    public const int MaxBodyLength = 32767;

    // Команды (полная таблица с уровнями — docs/PROTOCOL.md §3).
    public const byte CmdLedCarousel = 0x12;   // применить+сохранить режим, ждём ACK
    public const byte CmdResponseMode = 0x15;  // живой апдейт режима, ACK НЕ ждём
    public const byte CmdOrientation = 0x10;   // поворот экрана
    public const byte CmdQueryModeData = 0x14; // бортовая карусель (?)
    public const byte CmdGetVersion = 0x19;    // версия прошивки/приложения (?)
    public const byte CmdQuerySpace = 0xF0;    // геометрия накопителя (?)
    public const byte CmdQueryFileList = 0xF1; // список файлов (?)
    public const byte CmdDeleteFile = 0xF2;    // удалить файл (опасно)
    public const byte CmdFileExist = 0xF3;     // файл существует (?)
    public const byte CmdSyncTime = 0xFC;      // время/таймзона (?)
    public const byte CmdLedControl = 0xF8;    // яркость/сон (?)
    public const byte CmdReset = 0xE0;         // сброс (?)
    // Наша команда (в прошивке её знает только правка CM iris: SplashActivity.handlerCommand
    // перехватывает 0xFA ДО стокового разбора и зовёт LinkPolicy.level(body[0])). 0xFA никем в
    // прошивке не используется (замер таблицы команд), тело — один байт уровня 0..255.
    public const byte CmdBacklight = 0xFA;

    /// <summary>Ожидаемый «ровный» ACK для cmd: [cmd][80 00 01][00 00]. Уровень TCP/EYE (доноры).</summary>
    public static byte[] ExpectedAck(byte cmd) => new[] { cmd, (byte)0x80, (byte)0x00, (byte)0x01, (byte)0x00, (byte)0x00 };

    /// <summary>Собрать кадр целиком.</summary>
    public static byte[] Encode(byte cmd, ReadOnlySpan<byte> body)
    {
        if (body.Length > MaxBodyLength)
            throw new ArgumentException($"Длина тела {body.Length} > {MaxBodyLength} — опасно (знаковый short на панели).", nameof(body));

        var frame = new byte[1 + 3 + 2 + body.Length];
        frame[0] = cmd;
        Header.CopyTo(frame.AsSpan(1, 3));
        frame[4] = (byte)((body.Length >> 8) & 0xFF); // big-endian
        frame[5] = (byte)(body.Length & 0xFF);
        body.CopyTo(frame.AsSpan(6));
        return frame;
    }

    /// <summary>Пустой кадр команды (len = 0000), например для пробников 0x19/0xF0/0xF1.</summary>
    public static byte[] EncodeEmpty(byte cmd) => Encode(cmd, ReadOnlySpan<byte>.Empty);

    /// <summary>Кадр «поставить яркость подсветки панели». 0 = погасить, 255 = максимум.
    /// Панель отвечает молча (ACK не ждём), проверка — чтением узла sysfs (`PREF`).</summary>
    public static byte[] EncodeBacklight(byte level) =>
        Encode(CmdBacklight, new[] { level });

    /// <summary>
    /// Разобрать один кадр из буфера. Возвращает false, если кадр ещё не дочитан (нужно больше байт).
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> buffer, out byte cmd, out byte[] body, out int consumed)
    {
        cmd = 0; body = Array.Empty<byte>(); consumed = 0;
        if (buffer.Length < 6) return false;
        if (buffer[1] != 0x80 || buffer[2] != 0x00 || buffer[3] != 0x01) return false; // не наш поток — не интерпретируем
        var len = (buffer[4] << 8) | buffer[5];
        if (buffer.Length < 6 + len) return false;
        cmd = buffer[0];
        body = buffer.Slice(6, len).ToArray();
        consumed = 6 + len;
        return true;
    }

    /// <summary>Hex для логов: «12 80 00 01».</summary>
    public static string Hex(ReadOnlySpan<byte> data) =>
        string.Join(' ', data.ToArray().Select(static b => b.ToString("X2")));

    /// <summary>Разбор hex-строки ("12 80 00 01 00 00" / "128000010026…") в байты — для CLI и тестов.</summary>
    public static byte[] ParseHex(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return Array.Empty<byte>();
        var cleaned = new string(hex.Where(c => !char.IsWhiteSpace(c) && c != '-' && c != '_').ToArray());
        if (cleaned.Length % 2 != 0) throw new FormatException("Нечётное число hex-символов");
        var bytes = new byte[cleaned.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = Convert.ToByte(cleaned.Substring(i * 2, 2), 16);
        return bytes;
    }
}
