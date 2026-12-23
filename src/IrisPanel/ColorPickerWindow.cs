using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
// в проекте включён UseWindowsForms: эти имена иначе неоднозначны (Forms/Drawing против WPF)
using Border = System.Windows.Controls.Border;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using FontFamily = System.Windows.Media.FontFamily;
using Orientation = System.Windows.Controls.Orientation;
using Color = System.Windows.Media.Color;
using ControlsGrid = System.Windows.Controls.Grid;
using Ellipse = System.Windows.Shapes.Ellipse;
using Line = System.Windows.Shapes.Line;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;
using TextBox = System.Windows.Controls.TextBox;

namespace IrisPanel.App;

/// <summary>
/// Окно выбора цвета в old-school стиле (человек показал пример: квадрат тон/насыщенность,
/// полоса оттенка, поля значений). Сделано кодом, без XAML: так меньше шансов словить
/// XamlParseException на пустом месте.
/// Возвращает цвет в формате ARGB (непрозрачный); прозрачность решает вызывающая сторона.
/// </summary>
public sealed class ColorPickerWindow : Window
{
    private const double SquareSize = 250;
    private readonly Rectangle _square;
    private readonly Rectangle _hueBar;
    private readonly Ellipse _marker;
    private readonly Line _hueMarker;
    private readonly Border _preview;
    private readonly TextBox _hex;
    private readonly TextBlock _numbers;
    private double _h;   // 0..360
    private double _s;   // 0..1
    private double _v;   // 0..1

    public uint Picked { get; private set; }

    public ColorPickerWindow(Window? owner, uint initial, string title)
    {
        Title = title;
        Width = 700;
        Height = 400;
        MinWidth = 640;
        MinHeight = 380;
        Background = (Brush)Application.Current.FindResource("BgBrush");
        Foreground = (Brush)Application.Current.FindResource("FgBrush");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.CanResize;
        if (owner is not null) Owner = owner;
        DarkTitleBar.Apply(this, dark: ThemeManager.IsDark);

        var root = new Grid { Margin = new Thickness(14) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // --- квадрат «оттенок × насыщенность/яркость» -------------------------------------------
        var squareHost = new Grid { Width = SquareSize, Height = SquareSize };
        _square = new Rectangle { Width = SquareSize, Height = SquareSize };
        var whiteFade = new Rectangle { Width = SquareSize, Height = SquareSize };
        whiteFade.Fill = new LinearGradientBrush(Colors.White, Colors.Transparent, new Point(0, 0.5), new Point(1, 0.5));
        var blackFade = new Rectangle { Width = SquareSize, Height = SquareSize };
        blackFade.Fill = new LinearGradientBrush(Colors.Transparent, Colors.Black, new Point(0.5, 0), new Point(0.5, 1));
        squareHost.Children.Add(_square);
        squareHost.Children.Add(whiteFade);
        squareHost.Children.Add(blackFade);
        _marker = new Ellipse
        {
            Width = 14, Height = 14, Stroke = Brushes.White, StrokeThickness = 1.5,
            Fill = Brushes.Transparent, IsHitTestVisible = false,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            VerticalAlignment = System.Windows.VerticalAlignment.Top,
        };
        squareHost.Children.Add(_marker);
        squareHost.MouseLeftButtonDown += OnSquarePointer;
        squareHost.MouseMove += (s, e) => { if (e.LeftButton == MouseButtonState.Pressed) OnSquarePointer(s, e); };
        Grid.SetColumn(squareHost, 0);
        root.Children.Add(squareHost);

        // --- правая часть: полоса оттенка + поля ------------------------------------------------
        var right = new StackPanel();
        var hueHost = new Grid { Width = 260, Height = 22 };
        _hueBar = new Rectangle { Width = 260, Height = 14, RadiusX = 3, RadiusY = 3 };
        var hue = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        for (int i = 0; i <= 6; i++)
            hue.GradientStops.Add(new GradientStop(FromHsv(i * 60, 1, 1), i / 6.0));
        _hueBar.Fill = hue;
        _hueMarker = new Line
        {
            X1 = 0, X2 = 0, Y1 = -2, Y2 = 18, Stroke = Brushes.White, StrokeThickness = 2,
            IsHitTestVisible = false,
        };
        hueHost.Children.Add(_hueBar);
        hueHost.Children.Add(_hueMarker);
        hueHost.MouseLeftButtonDown += OnHuePointer;
        hueHost.MouseMove += (s, e) => { if (e.LeftButton == MouseButtonState.Pressed) OnHuePointer(s, e); };
        right.Children.Add(hueHost);

        var previewRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        _preview = new Border
        {
            Width = 74, Height = 46, CornerRadius = new CornerRadius(4),
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush2"),
            BorderThickness = new Thickness(1),
        };
        previewRow.Children.Add(_preview);
        var texts = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _hex = new TextBox
        {
            Width = 120, Text = "#000000", FontFamily = new FontFamily("Consolas"), FontSize = 14,
            MaxLength = 7,
        };
        _hex.LostFocus += (s, e) => ParseHex();
        _hex.KeyDown += (s, e) => { if (e.Key == Key.Enter) ParseHex(); };
        texts.Children.Add(_hex);
        _numbers = new TextBlock
        {
            Style = (Style)Application.Current.FindResource("SubtitleText"),
            Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 330,
        };
        texts.Children.Add(_numbers);
        previewRow.Children.Add(texts);
        right.Children.Add(previewRow);

        var quick = new WrapPanel { Margin = new Thickness(0, 14, 0, 0), MaxWidth = 360 };
        foreach (var (label, argb) in new[]
                 {
                     ("белый", 0xFFFFFFFFu), ("чёрный", 0xFF000000u), ("циан", 0xFF00E5FFu),
                     ("малиновый", 0xFFFF2D95u), ("жёлтый", 0xFFFFFF00u), ("салатовый", 0xFF4CC27Au),
                     ("голубой", 0xFF4C9EFFu), ("оранжевый", 0xFFFFA000u), ("сиреневый", 0xFFB07CFFu),
                 })
        {
            var chip = new Border
            {
                Width = 26, Height = 26, Margin = new Thickness(0, 0, 8, 8),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(ToColor(argb)),
                BorderBrush = (Brush)Application.Current.FindResource("BorderBrush2"),
                BorderThickness = new Thickness(1),
                ToolTip = label,
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            var captured = argb;
            chip.MouseLeftButtonUp += (s, e) => SetHsv(ColorToHsv(ToColor(captured)));
            quick.Children.Add(chip);
        }
        right.Children.Add(quick);
        Grid.SetColumn(right, 2);
        root.Children.Add(right);

        // --- кнопки -----------------------------------------------------------------------------
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = System.Windows.VerticalAlignment.Bottom,
        };
        var ok = new Button
        {
            Content = Loc.Tr("Выбрать"), Style = (Style)Application.Current.FindResource("PrimaryButton"),
            Padding = new Thickness(16, 8, 16, 8), IsDefault = true,
        };
        ok.Click += (s, e) => { Accept(); };
        var cancel = new Button
        {
            Content = Loc.Tr("Отмена"), Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(12, 0, 0, 0),
            IsCancel = true,
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var bottom = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        bottom.Children.Add(buttons);
        var outer = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        outer.Children.Add(bottom);
        outer.Children.Add(root);
        Content = outer;

        var c0 = ToColor(initial);
        SetHsv(ColorToHsv(c0));
    }

    private void Accept()
    {
        Picked = ToArgb((int)_h, _s, _v);
        DialogResult = true;
    }

    // ---------- HSV ---------------------------------------------------------------------------
    private void SetHsv((double h, double s, double v) hsv)
    {
        _h = (hsv.h % 360 + 360) % 360;
        _s = Math.Clamp(hsv.s, 0, 1);
        _v = Math.Clamp(hsv.v, 0, 1);
        _square.Fill = new SolidColorBrush(FromHsv(_h, 1, 1));
        Canvas_SetMarker();
        UpdateReadout();
    }

    private void Canvas_SetMarker()
    {
        _marker.Margin = new Thickness(_s * SquareSize - 7, (1 - _v) * SquareSize - 7, 0, 0);
        _hueMarker.X1 = _hueMarker.X2 = _h / 360.0 * 260;
    }

    private void UpdateReadout()
    {
        var c = FromHsv(_h, _s, _v);
        _preview.Background = new SolidColorBrush(c);
        var hex = $"#{c.R:x2}{c.G:x2}{c.B:x2}";
        if (_hex.Text != hex) _hex.Text = hex;
        _numbers.Text = Loc.T("R {0}  G {1}  B {2}   ·   оттенок {3}°, насыщенность {4}%, яркость {5}%",
                              c.R, c.G, c.B, (int)_h, (int)(_s * 100), (int)(_v * 100));
    }

    private void ParseHex()
    {
        var t = _hex.Text.Trim();
        if (t.StartsWith("#")) t = t[1..];
        if (t.Length != 6 || !uint.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
        {
            UpdateReadout();
            return;
        }
        SetHsv(ColorToHsv(Color.FromRgb((byte)((v >> 16) & 0xFF), (byte)((v >> 8) & 0xFF), (byte)(v & 0xFF))));
    }

    private void OnSquarePointer(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition((IInputElement)sender);
        SetHsv((_h, Math.Clamp(p.X / SquareSize, 0, 1), 1 - Math.Clamp(p.Y / SquareSize, 0, 1)));
    }

    private void OnHuePointer(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition((IInputElement)sender);
        SetHsv((Math.Clamp(p.X / 260, 0, 1) * 360, _s, _v));
    }

    private static Color ToColor(uint argb) =>
        Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    private static uint ToArgb(int h, double s, double v)
    {
        var c = FromHsv(h, s, v);
        return (0xFFu << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
    }

    private static Color FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = v - c, r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }
        return Color.FromRgb(
            (byte)Math.Round((r + m) * 255),
            (byte)Math.Round((g + m) * 255),
            (byte)Math.Round((b + m) * 255));
    }

    private static (double h, double s, double v) ColorToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = 0;
        if (d > 0)
        {
            if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * (((b - r) / d) + 2);
            else h = 60 * (((r - g) / d) + 4);
        }
        if (h < 0) h += 360;
        double s = max <= 0 ? 0 : d / max;
        return (h, s, max);
    }
}
