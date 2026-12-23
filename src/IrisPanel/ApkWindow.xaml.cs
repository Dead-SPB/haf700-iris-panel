using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using IrisPanel.Core.Tooling;

namespace IrisPanel.App;

/// <summary>
/// Окно работы с прошивкой экрана (просьба человека от 16.12: «нужна кнопка, которая открывает окно
/// работы с APK — там должно быть: снять бэкап, залить бэкап, залить нашу модификацию»).
/// Всё делается теми же шагами, что и `tools/apk-patch/install.ps1`, только из программы:
/// push → remount /system → cp в /system/priv-app → chmod → reboot → дождаться панели.
/// </summary>
public partial class ApkWindow : Window
{
    private const string InstalledApk = "/system/priv-app/app_pd12.apk";
    private const string StagePath = "/data/local/tmp/app_pd12.iris.apk";
    private const string StockOnPanel = "/data/local/tmp/app_pd12.stock.apk";

    private readonly Action<string> _log;
    private bool _busy;

    public ApkWindow(Action<string> log)
    {
        InitializeComponent();
        _log = log;
        Loaded += async (_, _) => await RefreshAsync();
        // пункты списка «что установить» собираются кодом, а не лежат в XAML: при смене языка их
        // надо перестроить, иначе в английском окне остаётся русский пункт (замечание 18.12 17:00)
        Loc.Changed += OnLangChanged;
        Closed += (_, _) => Loc.Changed -= OnLangChanged;
    }

    private void OnLangChanged() => _ = Dispatcher.InvokeAsync(async () => await RefreshListOnly());

    private static string BackupDir => Path.Combine(AppPaths.Dir, "apk-backup");

    /// <summary>
    /// Корень проекта для дев-сборки: рядом с EXE лежат только релизные файлы, а собранные APK —
    /// в artifacts рядом с решением. Поднимаемся до папки, где виден `IrisPanel.sln`.
    /// </summary>
    private static string? ProjectRoot()
    {
        var dir = new DirectoryInfo(AppPaths.Dir);
        for (int i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "IrisPanel.sln"))) return dir.FullName;
        }
        return null;
    }

    private void Say(string line)
    {
        LogList.Items.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + line);
        if (LogList.Items.Count > 400) LogList.Items.RemoveAt(0);
        LogScroll.ScrollToEnd();
        _log("APK: " + line);
    }

    private static (string? Path, string? Label)[] Empty => Array.Empty<(string, string)>();

    private sealed record PackageOption(string Path, string Label)
    {
        public override string ToString() => Label;
    }

    private Adb? Link()
    {
        var path = Adb.Locate();
        if (path is null)
        {
            Say("adb не найден — панель недоступна");
            return null;
        }
        return new Adb(path);
    }

    private async void OnRefresh(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var adb = Link();
            if (adb is null) return;

            var ls = await adb.ShellAsync($"ls -l {InstalledApk} {StockOnPanel} 2>&1");
            InstalledInfo.Text = Loc.Tr("на панели: ") + ls.Output.Trim().Replace("\n", "   |   ");

            var options = new List<PackageOption>();

            // 1) наша модификация: в релизе — runtime\app_pd12.iris.apk, в исходниках — artifacts\apk-work
            var roots = new List<string> { AppPaths.Dir };
            var project = ProjectRoot();
            if (project is not null) roots.Add(project);

            foreach (var root in roots)
            foreach (var candidate in new[]
                     {
                         Path.Combine(root, "runtime", "app_pd12.iris.apk"),
                         Path.Combine(root, "artifacts", "apk-work", "app_pd12.iris.apk"),
                     })
            {
                if (File.Exists(candidate))
                {
                    options.Add(new PackageOption(candidate,
                        Loc.T("наша модификация — {0}  [{1}]", Size(candidate),
                             Path.GetFileName(Path.GetDirectoryName(candidate)!))));
                    break;
                }
            }

            // 2) пресеты колец (готовые APK с разной палитрой дуги)
            var presetDirs = new List<string>();
            foreach (var root in roots)
            {
                presetDirs.Add(Path.Combine(root, "runtime", "rings"));
                presetDirs.Add(Path.Combine(root, "artifacts", "apk", "presets"));
            }
            foreach (var dir in presetDirs)
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.GetFiles(dir, "*.apk").OrderBy(f => Path.GetFileName(f)))
                {
                    var name = Path.GetFileNameWithoutExtension(f);
                    if (name.Equals("stock", StringComparison.OrdinalIgnoreCase))
                        options.Add(new PackageOption(f, Loc.T("сток прошивка (оригинал) — {0}", Size(f))));
                    else
                        options.Add(new PackageOption(f, Loc.T("кольцо: {0} — {1}", name, Size(f))));
                }
            }

            // 3) наши бэкапы панели
            if (Directory.Exists(BackupDir))
            {
                foreach (var f in Directory.GetFiles(BackupDir, "*.apk")
                             .OrderByDescending(f => File.GetLastWriteTimeUtc(f)).Take(6))
                {
                    // подпись пункта списка обязана переводиться: в английском окне оставался
                    // русский пункт (замечание человека 18.12 17:00)
                    options.Add(new PackageOption(f,
                        Loc.T("бэкап панели {0} — {1}",
                              File.GetLastWriteTime(f).ToString("yyyy-MM-dd HH:mm"), Size(f))));
                }
            }

            PackageBox.ItemsSource = options;
            PackageBox.SelectedIndex = options.Count > 0 ? 0 : -1;
            InstallButton.IsEnabled = options.Count > 0;
            if (options.Count == 0)
                Say("нет ни одного APK рядом с программой: снимите бэкап или положите app_pd12.iris.apk в runtime");
        }
        catch (Exception ex)
        {
            Say("сбой сведений: " + ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    // единицы тоже должны переводиться: в английском окне пункт списка был «27,1 МБ» (18.12 17:05)
    private static string Size(string path) =>
        Loc.T("{0} МБ", (new FileInfo(path).Length / (1024 * 1024.0)).ToString("0.0"));

    private async void OnBackup(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        BackupButton.IsEnabled = false;
        try
        {
            var adb = Link();
            if (adb is null) return;
            Directory.CreateDirectory(BackupDir);
            var target = Path.Combine(BackupDir, $"panel-{DateTime.Now:yyyy-MM-dd-HH-mm-ss}.apk");
            Say("снимаю бэкап с панели (это ~27 МБ, минута)…");
            var res = await adb.PullAsync(InstalledApk, target);
            if (!res.Ok || !File.Exists(target))
            {
                Say("бэкап не снялся: " + res.Output.Trim());
                return;
            }
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(target);
            var hash = Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
            Say($"бэкап снят: {target}  {Size(target)}, sha256 {hash[..12]}…");
            BackupHint.Text = Loc.T("последний бэкап: {0}",
                                    File.GetLastWriteTime(target).ToString("yyyy-MM-dd HH:mm"));
            await RefreshListOnly();
        }
        catch (Exception ex)
        {
            Say("сбой бэкапа: " + ex.Message);
        }
        finally
        {
            BackupButton.IsEnabled = true;
            _busy = false;
        }
    }

    private async Task RefreshListOnly()
    {
        var keep = PackageBox.SelectedItem as PackageOption;
        await RefreshAsync();
        if (keep is not null) PackageBox.SelectedItem = keep;
    }

    private async void OnInstall(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (PackageBox.SelectedItem is not PackageOption opt)
        {
            Status.Text = Loc.Tr("выберите, что установить");
            return;
        }
        await InstallAsync(opt.Path);
    }

    private async Task InstallAsync(string localFile)
    {
        var adb = Link();
        if (adb is null) return;
        _busy = true;
        InstallButton.IsEnabled = false;
            Status.Text = Loc.Tr("устанавливаю; панель перезагрузится");
        try
        {
            Say("ставлю: " + localFile + $" ({Size(localFile)})");
            Say("1) загоняю файл на панель (минута)…");
            var push = await adb.PushAsync(localFile, StagePath);
            if (!push.Ok) { Say("push не вышел: " + push.Output.Trim()); return; }

            Say("2) /system на запись…");
            var rem = await adb.ShellAsync("mount -o remount,rw /system; mount | grep ' /system '");
            Say("   " + rem.Output.Trim().Replace("\n", " | "));

            Say("3) заменяю " + InstalledApk + "…");
            var cp = await adb.ShellAsync(
                $"cp {StagePath} {InstalledApk}; chmod 644 {InstalledApk}; ls -l {InstalledApk}");
            Say("   " + cp.Output.Trim().Replace("\n", " | "));

            Say("4) перегружаю панель… первый запуск после замены APK — 2–3 минуты (dexopt)");
            await adb.ShellAsync("reboot");

            var serial = Adb.PanelSerial;
            var deadline = DateTime.UtcNow.AddMinutes(5);
            bool seen = false;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(5000);
                var dev = await adb.DevicesAsync();
                if (dev.Output.Contains(serial)) { seen = true; break; }
            }
            if (!seen)
            {
                Say("панель не вернулась в adb за 5 минут — проверьте кабель и включение корпуса");
                return;
            }
            await Task.Delay(8000);
            var check = await adb.ShellAsync($"ls -l {InstalledApk}; pm list packages | grep magic");
            Say("готово: " + check.Output.Trim().Replace("\n", " | "));
            Status.Text = Loc.Tr("установлено; если экран чёрный — подождите 2–3 минуты, панель пересобирает кэш");
        }
        catch (Exception ex)
        {
            Say("сбой установки: " + ex.Message);
        }
        finally
        {
            InstallButton.IsEnabled = true;
            _busy = false;
            await RefreshListOnly();
        }
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(BackupDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{BackupDir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Say("папка не открылась: " + ex.Message);
        }
    }
}
