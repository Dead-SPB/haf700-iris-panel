using System.ComponentModel;
using IrisPanel.Core.Media;

namespace IrisPanel.App;

/// <summary>
/// Строка списка «Медиа на панели»: сам файл + отметка «удалять». Отдельный класс, чтобы галка в
/// таблице не путалась с данными библиотеки.
/// </summary>
public sealed class MediaRow : INotifyPropertyChanged
{
    private bool _marked;

    public MediaRow(PanelMediaFile file) => File = file;

    public PanelMediaFile File { get; }

    public string Name => File.Name;
    public string SizeText => File.SizeText;

    public bool Marked
    {
        get => _marked;
        set { _marked = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Marked))); }
    }

    /// <summary>Что это за файл человеческим языком — чтобы человек не удалил нужное вслепую.</summary>
    public string StatusText
    {
        get
        {
            if (File.IsPlaying) return Loc.Tr("играет сейчас");
            if (File.InLibrary) return Loc.Tr("наш (в библиотеке)");
            if (File.IsOurs) return Loc.Tr("наш старый");
            return Loc.Tr("прошивка");
        }
    }

    /// <summary>Перерисовать переводимые пометки (нужно при смене языка).</summary>
    public void RefreshLabels() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));

    public event PropertyChangedEventHandler? PropertyChanged;
}
