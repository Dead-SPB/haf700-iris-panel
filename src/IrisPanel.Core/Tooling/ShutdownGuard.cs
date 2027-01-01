using System.Runtime.InteropServices;

namespace IrisPanel.Core.Tooling;

/// <summary>
/// Единый признак «сеанс рвётся — дочерние процессы запускать нельзя».
///
/// Замечание человека 23.12: «при выключении компа всегда вылезает ошибка adb 0xc0000142». Фикс v0.0.48
/// поднял наш флаг на `SessionEnding`, но 29.12 человек принёс фото окна с меткой 01:55:22 — и журнал
/// приложения пишет «система завершает работу (Shutdown)» ровно в 01:55:22. То есть обработчик срабатывает
/// своёй секундой ПОЗЖЕ, чем уже летящий в `Process.Start` вызов: процесс рождается на разрушаемом сеансе,
/// не может инициализировать DLL (STATUS_DLL_INIT_FAILED) и Windows показывает человеку окно ошибки.
///
/// Поэтому смотрим не только на свой флаг, но и на признак самой Windows: `SM_SHUTTINGDOWN` nonzero, как
/// только запущен сценарий выключения или логоута. Он поднимается системой, а не нами, и потому закрывает
/// гонку — проверка честна даже в ту миллисекунду, когда наш обработчик ещё не выполнился.
/// </summary>
public static class ShutdownGuard
{
    private const int SM_SHUTTINGDOWN = 0x10C3;

    /// <summary>Наш флаг: SessionEnding, ProcessExit, «Выход» из трея, `--endcheck`.</summary>
    public static volatile bool Stopping;

    /// <summary>Флаг Windows: выключение/логаут уже идёт (не зависит от нашего обработчика).</summary>
    public static bool OsIsShuttingDown()
    {
        try
        {
            return GetSystemMetrics(SM_SHUTTINGDOWN) != 0;
        }
        catch
        {
            // проверка не имеет права валить вызывающий код
            return false;
        }
    }

    /// <summary>Можно ли запускать дочерний процесс (adb, хелпер датчиков, ffmpeg).</summary>
    public static bool ChildProcessesAllowed
        => !Stopping && !Environment.HasShutdownStarted && !OsIsShuttingDown();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
