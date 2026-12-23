using System.Threading;
using System.IO;
using System.Windows;
using IrisPanel.Sensors.Config;

namespace IrisPanel.App;

public partial class App : Application
{
    // §2.4: один экземпляр приложения (mutex).
    private static Mutex? _singleInstance;

    /// <summary>
    /// Свой стабильный AppUserModelID. Нужен, чтобы Windows не заводил отдельного «отправителя
    /// уведомлений» на каждую нашу сборку (просьба человека 23.12: список «Уведомления из приложений
    /// и других отправителей» был забит двенадцатью строками «IrisPanel»).
    /// Без явного AUMID WinForms `NotifyIcon` сам генерирует `NotifyIconGeneratedAumid_<число>` и
    /// регистрирует его в `HKCU\Software\Classes\AppUserModelId\` с `DisplayName` из имени продукта —
    /// то есть на каждый путь к EXE своя запись (релизные папки у нас меняются с каждой версией, плюс
    /// распаковки из архивов в Temp). Имя отправителя Windows тогда берёт из описания самого EXE
    /// (`FileDescription`, его пишет `tools/publish.ps1`), а запись остаётся одна — с номером версии.
    /// </summary>
    private const string OwnAumid = "IrisPanel.Haf700EvoIris";

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode,
                                              SetLastError = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string AppID);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // до первого окна и до любой иконки в трее: кто первый задал AUMID процесса, того и подписи
        try { SetCurrentProcessExplicitAppUserModelID(OwnAumid); } catch { /* shell32 не дал — не критично */ }
        // Тема — до создания первого окна: иначе оно родится в тёмной палитре и мигнёт при смене
        // (просьба человека 18.12 16:19: переключатель светлая/тёмная).
        ThemeManager.Apply(ThemeFromSettings());

        // (шапку каждого окна красим в том же класс-хуке, что и перевод — см. ниже)

        // Самопроверка по флагу не имеет права показывать модальное «уже запущено»: процесс
        // зависает на MessageBox, а машинная проверка молча не выполняется (замер 17.12 22:53 —
        // `--ringlook` висел 7 минут, окно диалога называлось «IRIS Panel»).
        if (IrisPanel.App.MainWindow.IsSelfCheckRun())
        {
            Note("второй экземпляр: режим самопроверки по флагу, мьютекс не спрашиваем");
        }
        else
        {
            _singleInstance = new Mutex(true, "Local\\IrisPanel.SingleInstance", out var isNew);
            if (!isNew)
            {
                MessageBox.Show(
                    (string)(Current.Resources["App_AlreadyRunning"] ?? "Приложение уже запущено."),
                    "IRIS Panel");
                Shutdown();
                return;
            }
        }

        // сутки без присмотра: любое необработанное исключение должно остаться в журнале,
        // а не испаряться вместе с окном
        DispatcherUnhandledException += (_, args) =>
        {
            Crash("Dispatcher", args.Exception);
            args.Handled = true;              // приложение продолжает работать — трей и сеанс важнее одной ошибки UI
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Crash("AppDomain", args.ExceptionObject as System.Exception);

        // локализация: каждое окно при загрузке переводится по текущему языку
        // (ключ — русский текст из XAML, см. Localization.cs)
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s, _) =>
            {
                if (s is not Window w) return;
                Loc.Apply(w);
                // шапка окна по активной теме: до 18.12 её красили только два окна из девяти
                // (MainWindow и ColorPickerWindow), остальные жили с системной полосой.
                // Loaded, а не SourceInitialized: у SourceInitialized нет routed-версии, а класс-хук
                // можно повесить только на routed-событие (замер 18.12: CS0117 Window.SourceInitializedEvent).
                DarkTitleBar.Apply(w, ThemeManager.IsDark);
            }));
    }

    /// <summary>Падения — в отдельный `crash.log`: его читают следующие смены (RESUME §1).</summary>
    private static void Crash(string kind, System.Exception? ex)
    {
        try
        {
            var dir = Path.Combine(
                Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory, "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {kind}: {ex}\n\n");
        }
        catch { /* писать некуда — молча выходим */ }
    }

    /// <summary>Строка в обычный журнал программы (тот же файл, что пишет окно).</summary>
    private static void Note(string text)
    {
        try
        {
            var dir = Path.Combine(
                Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory, "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, $"iris-{DateTime.Now:yyyy-MM-dd}.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}\n");
        }
        catch { /* писать некуда — молча выходим */ }
    }

    /// <summary>Какая тема записана в settings.json; битый файл не должен мешать запуску.</summary>
    private static string ThemeFromSettings()
    {
        try
        {
            var dir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
            var file = Path.Combine(dir, AppSettings.DefaultFileName);
            if (File.Exists(file)) return AppSettings.Load(file).Theme;
        }
        catch (Exception) { /* настройки повреждены — стартуем с тёмной */ }
        return ThemeManager.Dark;
    }
}
