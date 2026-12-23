namespace IrisPanel.Core.Media;

/// <summary>
/// Мини-читалка PNG (по IHDR), чтобы проверять геометрию снимков панели без графических библиотек.
/// Используется в CLI: «снимок действительно 480×480?» — это часть доказательства уровня SHOT.
/// </summary>
public static class PngInfo
{
    private static readonly byte[] Signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    public static bool TryGetSize(string pngPath, out int width, out int height, out string error)
    {
        width = height = 0;
        error = "";
        try
        {
            using var fs = File.OpenRead(pngPath);
            var head = new byte[24];
            if (fs.Read(head, 0, head.Length) < head.Length)
            {
                error = "файл короче 24 байт";
                return false;
            }

            for (int i = 0; i < Signature.Length; i++)
            {
                if (head[i] != Signature[i])
                {
                    error = "это не PNG (сигнатура не совпала)";
                    return false;
                }
            }

            // 4 байт длина IHDR, "IHDR", затем width(BE32), height(BE32)
            if (head[12] != (byte)'I' || head[13] != (byte)'H' || head[14] != (byte)'D' || head[15] != (byte)'R')
            {
                error = "первый чанк не IHDR";
                return false;
            }

            width = (head[16] << 24) | (head[17] << 16) | (head[18] << 8) | head[19];
            height = (head[20] << 24) | (head[21] << 16) | (head[22] << 8) | head[23];
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
