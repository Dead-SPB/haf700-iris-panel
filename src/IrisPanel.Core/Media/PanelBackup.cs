using IrisPanel.Core.Tooling;

namespace IrisPanel.Core.Media;

/// <summary>
/// Резервные копии файла настроек панели. Правило PROMPT.md §0.5:
/// любая запись в magic.xml / files/ — только с бэкапом и возможностью откатa.
/// Панель сама перезаписывает magic.xml, когда получает кадр 0x12, поэтому бэкап делаем
/// ДО любой отправки 0x12.
/// </summary>
public static class PanelBackup
{
    public const string MagicXmlPath = "/data/data/com.magic.box/shared_prefs/magic.xml";
    public const string FilesDir = "/data/data/com.magic.box/files";

    /// <summary>Наша резервная копия на самой панели (по образцу донора #3, только своим именем).</summary>
    public const string DeviceBackupPath = MagicXmlPath + ".irisbak";

    private const string StagePath = "/sdcard/magic.xml.irisbak";

    public readonly record struct BackupResult(bool Ok, string DeviceBackup, string LocalCopy, string Note);

    public static async Task<BackupResult> BackupMagicXmlAsync(Adb adb, string? localCopyPath = null, CancellationToken ct = default)
    {
        var notes = new List<string>();

        var cp = await adb.ShellAsync($"cp {MagicXmlPath} {DeviceBackupPath}", 30_000, ct);
        if (!cp.Ok) return new BackupResult(false, "", "", $"не удалось сделать копию на панели: {cp.Output}");
        notes.Add($"копия на панели: {DeviceBackupPath}");

        string local = "";
        if (!string.IsNullOrWhiteSpace(localCopyPath))
        {
            var stage = await adb.ShellAsync($"cp {MagicXmlPath} {StagePath} && chmod 644 {StagePath}", 30_000, ct);
            if (!stage.Ok) return new BackupResult(false, DeviceBackupPath, "", $"подготовка /sdcard: {stage.Output}");

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(localCopyPath))!);
            var pull = await adb.PullAsync(StagePath, localCopyPath, ct);
            await adb.ShellAsync($"rm -f {StagePath}", 15_000, CancellationToken.None);
            if (!pull.Ok || !File.Exists(localCopyPath))
                return new BackupResult(false, DeviceBackupPath, "", $"pull не удался: {pull.Output}");

            local = Path.GetFullPath(localCopyPath);
            notes.Add($"копия на ПК: {local}");
        }

        var verify = await adb.ShellAsync($"ls -l {DeviceBackupPath}", 20_000, ct);
        notes.Add("проверка: " + verify.Output.Trim());
        return new BackupResult(verify.Ok, DeviceBackupPath, local, string.Join(" | ", notes));
    }

    /// <summary>
    /// Откат magic.xml из нашей копии на панели. Права выставляются как у исходного файла
    /// (system:system 660), иначе приложение его не дочитается. Уровень: PREF (проверяется в M4).
    /// </summary>
    public static async Task<(bool Ok, string Note)> RestoreMagicXmlAsync(Adb adb, CancellationToken ct = default)
    {
        var check = await adb.ShellAsync($"ls -l {DeviceBackupPath}", 20_000, ct);
        if (!check.Ok) return (false, $"резервной копии {DeviceBackupPath} на панели нет: {check.Output}");

        var cmd = $"cp {DeviceBackupPath} {MagicXmlPath} && " +
                  $"chown system.system {MagicXmlPath} && chmod 660 {MagicXmlPath}";
        var res = await adb.ShellAsync(cmd, 30_000, ct);
        return res.Ok ? (true, $"восстановлен {MagicXmlPath} из {DeviceBackupPath}") : (false, res.Output);
    }
}
