using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using GroupBox = System.Windows.Controls.GroupBox;

namespace IrisPanel.App;

/// <summary>
/// Локализация интерфейса (RU / EN / DE). Ключ таблицы — русский текст элемента: XAML не
/// переписывали, вместо этого при смене языка обходим дерево и подменяем подписи, запоминая
/// оригинал (ConditionalWeakTable), чтобы возврат в RU работал.
/// Журнальные строки (лог) остаются русскими: это протокольный журнал, а не интерфейс.
/// </summary>
public static class Loc
{
    public const string Ru = IrisPanel.Core.Tooling.Texts.Ru;
    public const string En = IrisPanel.Core.Tooling.Texts.En;
    public const string De = IrisPanel.Core.Tooling.Texts.De;

    public static string Lang { get => IrisPanel.Core.Tooling.Texts.Lang; set => IrisPanel.Core.Tooling.Texts.Lang = value; }

    public static event Action? Changed
    {
        add => IrisPanel.Core.Tooling.Texts.Changed += value;
        remove => IrisPanel.Core.Tooling.Texts.Changed -= value;
    }

    private static readonly ConditionalWeakTable<object, string> Originals = new();

    public static string Tr(string? text) => IrisPanel.Core.Tooling.Texts.Tr(text);

    public static string T(string ruTemplate, params object[] args) => IrisPanel.Core.Tooling.Texts.T(ruTemplate, args);

    /// <summary>Применить язык ко всему окну (вызывается при загрузке окна и при смене языка).</summary>
    public static void Apply(DependencyObject root)
    {
        if (root is null) return;
        Walk(root);
    }

    public static void ApplyAll()
    {
        foreach (Window w in Application.Current.Windows) Apply(w);
    }

    /// <summary>
    /// Подпись можно подменять только если она НЕ привязана к данным: присвоение Text у
    /// связанного TextBlock снимает привязку, и карточка замолкает навсегда (17.12 18:12).
    /// </summary>
    private static bool Free(DependencyObject el, DependencyProperty prop)
        => System.Windows.Data.BindingOperations.GetBinding(el, prop) is null
           && System.Windows.Data.BindingOperations.GetBindingExpression(el, prop) is null;

    private static void Walk(DependencyObject el)
    {
        // Заголовок окна: раньше он не переводился вовсе, и в английском интерфейсе окно
        // «APK панели (MagicBox)» оставалось с русской шапкой (проверка UIA 18.12 17:05).
        if (el is Window window)
        {
            var title = Originals.GetValue(window, _ => window.Title);
            if (Tr(title) != window.Title) window.Title = Tr(title);
        }

        if (el is TextBlock tb)
        {
            if (Free(tb, TextBlock.TextProperty))
            {
                var orig = Originals.GetValue(tb, _ => tb.Text);
                tb.Text = Tr(orig);
            }
        }
        else if (el is ContentControl cc && cc.Content is string cs)
        {
            if (Free(cc, ContentControl.ContentProperty))
            {
                var orig = Originals.GetValue(cc, _ => cs);
                if (Tr(orig) != cs) cc.Content = Tr(orig);
            }
        }

        if (el is GroupBox gb && gb.Header is string gh && Free(gb, GroupBox.HeaderProperty))
        {
            var orig = Originals.GetValue(gb, _ => gh);
            if (Tr(orig) != gh) gb.Header = Tr(orig);
        }

        // Пункты списков, объявленные прямо в XAML (`<ComboBoxItem Content="панель сама запрашивает"/>`),
        // в визуальном дереве появляются только когда раскрыли выпадающий список. Обходили только
        // визуальное дерево — и в английском интерфейсе поле комбобокса показывало русскую подпись,
        // а список — английскую (нашёл аудит `--langcheck` 18.12 21:30, после того как поле комбобокса
        // стали рисовать текстом пункта). Проходим ещё по логическим элементам списка.
        if (el is ItemsControl list)
            foreach (var item in list.Items)
                if (item is ContentControl ic && ic.Content is string icText && Free(ic, ContentControl.ContentProperty))
                {
                    var orig = Originals.GetValue(ic, _ => icText);
                    if (Tr(orig) != ic.Content) ic.Content = Tr(orig);
                }

        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(el);
        for (int i = 0; i < count; i++) Walk(System.Windows.Media.VisualTreeHelper.GetChild(el, i));
    }

    // Ключ = русский текст из XAML. Переводы держим короткими и одинаковыми по длине, чтобы
    // вёрстка не разъезжалась.
}
