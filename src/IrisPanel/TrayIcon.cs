using System.Drawing;
using System.Drawing.Drawing2D;
using WinForms = System.Windows.Forms;

namespace IrisPanel.App;

/// <summary>
/// Иконка в трее (M6): программа обязана жить сутки, поэтому окно прячут, а процесс остаётся.
/// WinForms-иконка взята вместо пакета H.NotifyIcon — зависимостей меньше, а задача одна:
/// иконка + меню «Открыть / Запуск / Останов / Выход» и двойной клик для возврата окна.
/// Картинку рисуем сами, чтобы в репозитории не лежать бинарный .ico.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ContextMenuStrip _menu = new();
    private readonly WinForms.ToolStripMenuItem _openItem;
    private readonly WinForms.ToolStripMenuItem _startItem;
    private readonly WinForms.ToolStripMenuItem _stopItem;
    private readonly WinForms.ToolStripMenuItem _quitItem;
    private bool _running;
    private string _note = "";
    private bool _disposed;

    public TrayIcon(Action showWindow, Action startSession, Action stopSession, Action exit)
    {
        _icon = new WinForms.NotifyIcon
        {
            Icon = MakeIcon(),
            Visible = true,
            Text = Trim(WithVersion(Loc.Tr("IRIS Panel — панель корпуса HAF 700 EVO IRIS"))),
        };
        _icon.DoubleClick += (_, _) => showWindow();

        _openItem = new WinForms.ToolStripMenuItem(Loc.Tr("Открыть окно"));
        _openItem.Click += (_, _) => showWindow();
        _startItem = new WinForms.ToolStripMenuItem(Loc.Tr("Запуск сеанса"));
        _startItem.Click += (_, _) => startSession();
        _stopItem = new WinForms.ToolStripMenuItem(Loc.Tr("Остановить сеанс"));
        _stopItem.Click += (_, _) => stopSession();
        _quitItem = new WinForms.ToolStripMenuItem(Loc.Tr("Выход"));
        _quitItem.Click += (_, _) => exit();
        _menu.Items.AddRange(new WinForms.ToolStripItem[] { _openItem, new WinForms.ToolStripSeparator(),
            _startItem, _stopItem, new WinForms.ToolStripSeparator(), _quitItem });
        _icon.ContextMenuStrip = _menu;
    }

    /// <summary>
    /// Перевести меню и подсказку заново. Без этого смена языка касается трея только наполовину:
    /// пункты создаются один раз в конструкторе, и человек видел русское меню в англнйском
    /// интерфейсе (замер 17.12). Вызывается из переключателя языка.
    /// </summary>
    public void Relabel()
    {
        if (_disposed) return;
        _openItem.Text = Loc.Tr("Открыть окно");
        _startItem.Text = Loc.Tr("Запуск сеанса");
        _stopItem.Text = Loc.Tr("Остановить сеанс");
        _quitItem.Text = Loc.Tr("Выход");
        SetRunning(_running, _note);
        _menu.Refresh();
    }

    /// <summary>у ToastText жёсткое ограничение 63 символа — длинную подсказку режем, а не роняем.</summary>
    private static string Trim(string text) => text.Length > 63 ? text[..63] : text;

    /// <summary>
    /// Номер версии в подсказке иконки — та же просьба человека от 23.12, что и для заголовка окна:
    /// приложение сутки живёт в трее без окна, и по подписке видно, какой сборкой пользуешься.
    /// Вставляем в начало уже переведённой строки (все три языка начинаются с «IRIS Panel»), новых
    /// ключей в таблице переводов не плодит. Подсказка короткая: «IRIS Panel v0.0.48 — сеанс идёт».
    /// </summary>
    private static string WithVersion(string text)
    {
        var badge = "IRIS Panel " + IrisPanel.Core.VersionInfo.Badge;
        return text.StartsWith("IRIS Panel", StringComparison.Ordinal)
            ? badge + text["IRIS Panel".Length..]
            : text + " (" + IrisPanel.Core.VersionInfo.Badge + ")";
    }

    /// <summary>Подписи меню одной строкой — для машинной проверки `--traycheck` (меню трея иначе
    /// можно проверить только руками: оно живёт в области уведомлений Windows).</summary>
    public string DebugMenuLabels() =>
        string.Join(" | ", _menu.Items.OfType<WinForms.ToolStripMenuItem>().Select(i => i.Text));

    /// <summary>Подсказка иконки как есть — для той же машинной проверки.</summary>
    public string DebugTooltip() => _icon.Text;

    /// <summary>Состояние сеанса в меню и в подсказке иконки — чтобы было видно без окна.</summary>
    public void SetRunning(bool running, string note = "")
    {
        if (_disposed) return;
        _running = running;
        _note = note;
        _startItem.Enabled = !running;
        _stopItem.Enabled = running;
        var tip = WithVersion(running ? Loc.Tr("IRIS Panel — сеанс идёт")
                                      : Loc.Tr("IRIS Panel — сеанс остановлен"));
        if (!string.IsNullOrEmpty(note)) tip += " · " + note;
        _icon.Text = Trim(tip);
    }

    public void SetTooltip(string text)
    {
        if (_disposed) return;
        _icon.Text = Trim(string.IsNullOrEmpty(text) ? WithVersion("IRIS Panel") : WithVersion(text));
    }

    /// <summary>
    /// Всплывающая подсказка у иконки. Нужна для «Запускать свёрнутым в трей»: окно при старте не
    /// показывается вообще, и без подсказки это выглядит так, будто приложение упало
    /// (просьба человека 18.12 22:50). Windows умеет не показывать такие уведомления — поэтому
    /// дублируем строку в журнал.
    /// </summary>
    public void Balloon(string title, string text, int seconds = 5)
    {
        if (_disposed) return;
        try { _icon.ShowBalloonTip(seconds * 1000, Trim(title), text, ToolTipIcon.Info); }
        catch (Exception) { /* уведомление не критично */ }
    }

    private static Icon MakeIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var ring = new Pen(Color.FromArgb(0, 190, 240), 4);
            g.DrawEllipse(ring, 4, 4, 24, 24);
            using var dot = new SolidBrush(Color.FromArgb(240, 240, 245));
            g.FillEllipse(dot, 12, 12, 8, 8);
        }
        var hicon = bmp.GetHicon();
        return Icon.FromHandle(hicon);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }
}
