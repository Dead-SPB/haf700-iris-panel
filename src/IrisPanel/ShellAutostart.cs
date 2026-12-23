using Microsoft.Win32;

namespace IrisPanel.App;

/// <summary>
/// Автозапуск приложения при входе в Windows (M6/M8): ключ Run в HKCU — проще, чем планировщик,
// и не требует прав администратора. Нужен, чтобы суточный тест шёл сам, без кликов.
/// </summary>
public static class ShellAutostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "IRIS Panel";

    public static bool IsEnabled()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, false);
            var v = k?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(v);
        }
        catch
        {
            return false;
        }
    }

    public static string? Error { get; private set; }

    public static bool Set(bool enabled, string? exePath = null)
    {
        Error = null;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled)
            {
                var path = exePath ?? Environment.ProcessPath
                    ?? throw new InvalidOperationException("неизвестен путь к EXE");
                k.SetValue(ValueName, $"\"{path}\"");
            }
            else
            {
                k.DeleteValue(ValueName, false);
            }
            return true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            return false;
        }
    }
}
