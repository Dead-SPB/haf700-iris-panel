namespace IrisPanel.App;

using System;
using System.Windows;
using Microsoft.Win32;

/// <summary>
/// Живая смена темы окна (просьба человека 18.12 16:19: «хочу переключатель светлая/тёмная»).
///
/// Как это устроено: стили в `Theme.xaml` ссылаются на кисти через `DynamicResource`, а палитра
/// живёт отдельным словарём под индексом 0 в `Application.Resources` (его кладёт туда `App.xaml`).
/// Менять нужно именно его: `StaticResource` связывается один раз при разборе словаря, поэтому с
/// ним интерфейс остался бы тёмным даже после подмены цветов.
///
/// Шапки окон (DWM) перекрашиваем следом — иначе тёмное окно живёт под светлой полосой заголовка.
/// </summary>
public static class ThemeManager
{
    public const string Dark = "dark";
    public const string Light = "light";
    public const string Auto = "auto";

    /// <summary>Что выбрано в настройках (dark|light|auto) — как есть, для отката кнопки.</summary>
    public static string Requested { get; private set; } = Dark;

    /// <summary>Какая тема действует после разворачивания `auto`.</summary>
    public static string Active { get; private set; } = Dark;

    public static bool IsDark => Active != Light;

    /// <summary>`auto` = как у Windows (реестр `AppsUseLightTheme`), как донорский `auto` в theme.py.</summary>
    public static string Resolve(string mode) => mode switch
    {
        Light => Light,
        Auto => SystemPrefersLight() ? Light : Dark,
        _ => Dark,
    };

    private static bool SystemPrefersLight()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v != 0;
        }
        catch (Exception) { return false; }      // реестра может не быть (Windows 10 до 1809)
    }

    /// <summary>
    /// Применить тему. Вызывается при старте (до создания окон) и по нажатию кнопки — интерфейс
    /// перекрашивается сразу, без перезапуска.
    /// </summary>
    public static void Apply(string mode)
    {
        Requested = mode switch { Light => Light, Auto => Auto, _ => Dark };
        Active = Resolve(Requested);

        var pack = Active == Light ? "pack://application:,,,/Palette.Light.xaml"
                                   : "pack://application:,,,/Palette.Dark.xaml";
        var dicts = Application.Current.Resources.MergedDictionaries;
        var palette = new ResourceDictionary { Source = new Uri(pack, UriKind.Absolute) };
        if (dicts.Count == 0) dicts.Add(palette); else dicts[0] = palette;

        // шапки окон: у новых окон ставит класс-хук в App.OnStartup, здесь — у уже открытых
        foreach (Window w in Application.Current.Windows)
        {
            try { DarkTitleBar.Apply(w, IsDark); } catch (Exception) { /* окно могло закрыться */ }
        }
    }
}
