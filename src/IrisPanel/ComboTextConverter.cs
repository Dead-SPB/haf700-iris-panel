using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace IrisPanel.App;

/// <summary>
/// Подпись выбранного пункта комбобокса для поля выбора в стиле `ComboBox` (Theme.xaml).
///
/// Пункты у нас разные: в XAML это `ComboBoxItem` (текст лежит в `Content`), из кода — строки
/// (`PackageBox.ItemsSource`) и перечисления. Показывать сам элемент в поле нельзя: контейнер
/// кочует между всплывающим списком и полем, поле не перерисовывается и отстаёт на щелчок
/// (замер 18.12 21:25: сеанс ведёт `hwinfo`, а в поле подписано `demo`; человек: «выбрано hwinfo,
/// но по-прежнему показывает composite»). Поэтому в поле рисуем ТЕКСТ.
///
/// Реализует и `IMultiValueConverter`: привязка идёт сразу к `SelectedItem` и к
/// `SelectedItem.Content`, потому что `Loc.Apply` подменяет подпись ПУНКТА, а привязка только к
/// `SelectedItem` этого не замечает — в английском интерфейсе поле продолжало показывать русскую
/// подпись (нашёл аудит `--langcheck` 18.12 21:33).
/// </summary>
public sealed class ComboTextConverter : IValueConverter, IMultiValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Text(value);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => System.Windows.Data.Binding.DoNothing;

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        // вторая нога (SelectedItem.Content) важнее: она обновляется, когда Loc меняет подпись пункта
        foreach (var v in new[] { values.Length > 1 ? values[1] : null, values.Length > 0 ? values[0] : null })
            if (v is not null && v != DependencyProperty.UnsetValue)
                return Text(v);
        return "";
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();

    private static string Text(object item)
        => item switch
        {
            ContentControl cc => cc.Content?.ToString() ?? "",
            _ => item.ToString() ?? "",
        };
}
