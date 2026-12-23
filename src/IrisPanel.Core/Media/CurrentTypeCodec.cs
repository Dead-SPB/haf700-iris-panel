using System.Text;
using System.Text.RegularExpressions;

namespace IrisPanel.Core.Media;

/// <summary>
/// Кодек ключа <c>currentType</c> из <c>/data/data/com.magic.box/shared_prefs/magic.xml</c>
/// (docs/MEDIA_PIPELINE.md §3). Значение — hex-blob:
/// [29 байт заголовка конфигурации][1 байт длины имени][ASCII имя файла].
/// Меняем ТОЛЬКО хвост (длину + имя), заголовок переносим как есть. Уровень: SRC/PREF.
/// </summary>
public static partial class CurrentTypeCodec
{
    public const int HeaderBytes = 29;

    /// <summary>Типовой заголовок видео из наблюдений донора #3 (уровень SRC).</summary>
    public const string TypicalVideoHeaderHex = "128000010026110000000000000000000001FFFFFFFF0003FF00000000";

    /// <summary>Разрешённый шаблон имени: только своя метка времени и .mp4 (§6 PROMPT.md: без /, .., пробелов).</summary>
    public static readonly Regex SafeMediaName = MyRegex();

    /// <summary>
    /// Разобранный currentType. Header — первые 29 байт blob'а = кадр 0x12 целиком
    /// ([cmd][80 00 01][body_len BE][фиксированная часть тела режима, 23 байт]) —
    /// байт [29] = длина имени медиа, дальше ASCII имя. Это подтверждено на нашей панели (M1):
    /// наш currentType = сохранённый кадр 0x12 режима 1 (CPU MHz 1500, пороги 1100/6000).
    /// </summary>
    /// <summary>Фиксированная часть тела режима до имени медиа: 24 байта (docs/PROTOCOL.md §4).</summary>
    public const int FixedBodyBytes = 24;

    public sealed record CurrentTypeValue(byte[] Header, string Name, string RawHex)
    {
        public string HeaderHex => Convert.ToHexString(Header);

        /// <summary>Длина тела режима, записанная внутри blob'а (байты 4..5, BE16).</summary>
        public int DeclaredBodyLength => (Header[4] << 8) | Header[5];

        /// <summary>Согласована ли внутренняя длина тела с длиной имени (24 + len(name)).</summary>
        public bool InternallyConsistent => DeclaredBodyLength == FixedBodyBytes + Name.Length;

        /// <summary>ID режима, зашитый в currentType (байт 6 blob'а).</summary>
        public byte ModeId => Header[6];

        public override string ToString() =>
            $"currentType: mode={ModeId} name='{Name}' header={HeaderHex} (raw {RawHex.Length / 2} байт, inner body_len={DeclaredBodyLength}, consistent={InternallyConsistent})";
    }

    public static bool TryParse(string hexValue, out CurrentTypeValue? value, out string error)
    {
        value = null;
        error = "";
        if (string.IsNullOrWhiteSpace(hexValue))
        {
            error = "пустое значение currentType";
            return false;
        }

        byte[] raw;
        try
        {
            raw = Protocol.IrisFrame.ParseHex(hexValue);
        }
        catch (Exception ex)
        {
            error = $"не hex: {ex.Message}";
            return false;
        }

        if (raw.Length < HeaderBytes + 1)
        {
            error = $"слишком коротко: {raw.Length} байт (надо минимум {HeaderBytes + 1})";
            return false;
        }

        var nameLen = raw[HeaderBytes];
        if (raw.Length != HeaderBytes + 1 + nameLen)
        {
            error = $"длина имени {nameLen} не согласована с размером blob ({raw.Length} байт)";
            return false;
        }

        var header = raw[..HeaderBytes];
        var name = Encoding.ASCII.GetString(raw[(HeaderBytes + 1)..]);
        value = new CurrentTypeValue(header, name, hexValue.Trim());
        return true;
    }

    /// <summary>Собрать новое значение blob'а: старый заголовок + новое имя.</summary>
    public static string Build(CurrentTypeValue current, string newName)
    {
        if (!SafeMediaName.IsMatch(newName))
            throw new ArgumentException($"Небезопасное имя файла '{newName}' (ожидается вид 1234567890.mp4)", nameof(newName));
        if (newName.Length > 127)
            throw new ArgumentException($"Имя слишком длинное: {newName.Length} > 127", nameof(newName));

        var bytes = new byte[HeaderBytes + 1 + newName.Length];
        current.Header.CopyTo(bytes, 0);
        bytes[HeaderBytes] = (byte)newName.Length;
        Encoding.ASCII.GetBytes(newName).CopyTo(bytes, HeaderBytes + 1);
        // Внутренняя длина тела кадра (байты 4..5, BE16) ОБЯЗАНА соответствовать длине имени:
        // тело = 24 фиксированных байта + имя. Без этого панель может прочитать кадр неверно
        // (наш currentType на M1: body_len=24 при пустом имени; шаблон видео из RESEARCH: 38 при имени 14).
        var bodyLen = FixedBodyBytes + newName.Length;
        bytes[4] = (byte)((bodyLen >> 8) & 0xFF);
        bytes[5] = (byte)(bodyLen & 0xFF);
        return Convert.ToHexString(bytes);
    }

    [GeneratedRegex(@"^[0-9]{1,19}\.mp4$", RegexOptions.CultureInvariant)]
    private static partial Regex MyRegex();
}

/// <summary>
/// Терпимый парсер Android shared_prefs XML (только чтение нужных значений; уровень PREF).
/// Не разбираем структуру полностью: панель может писать что угодно, а ломать нам ничего нельзя.
/// </summary>
public static class PrefsParser
{
    public static string? GetString(string xml, string key)
    {
        var m = Regex.Match(xml, $"<string\\s+name=\"{Regex.Escape(key)}\"\\s*>(.*?)</string>",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);
        return m.Success ? m.Groups[1].Value : null;
    }

    public static IReadOnlyList<string> Keys(string xml)
    {
        var keys = new List<string>();
        foreach (Match m in Regex.Matches(xml, "name=\"([^\"]+)\""))
            keys.Add(m.Groups[1].Value);
        return keys;
    }
}
