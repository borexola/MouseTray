using System;
using System.Globalization;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace MouseTray.Gui;

/// <summary>
/// The pill that shows on the desktop when the DPI changes: the new value, which step it is, and the battery.
/// A window with no frame that never takes the keyboard. The tray app starts it with the first reading and
/// sends later ones on standard input, one a line; it leaves by itself shortly after the last one.
///
/// A reading is "dpi|step|step values, comma separated|battery percent or -1|1 when charging".
/// </summary>
public sealed class ToastWindow : Window
{
    private static readonly TimeSpan Stay = TimeSpan.FromMilliseconds(1700);

    private readonly TextBlock _dpi = new() { FontSize = 30, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _battery = new() { FontSize = 14, Foreground = new SolidColorBrush(Colors.White, 0.7), VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _batteryDot = new() { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _divider = new() { Width = 1, Height = 26, Background = new SolidColorBrush(Colors.White, 0.18), Margin = new Thickness(4, 0) };
    private readonly DispatcherTimer _timer = new() { Interval = Stay };

    public ToastWindow(string first)
    {
        Title = "MouseTray DPI";
        SystemDecorations = SystemDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        // "Dock" is the window kind the desktop leaves alone: no focus, no place in the window list, shown on every
        // workspace, and it stays where it is put.
        X11Properties.SetNetWmWindowType(this, Avalonia.Controls.Platform.X11NetWmWindowType.Dock);
        X11Properties.SetWmClass(this, "mousetray-osd");

        var unit = new TextBlock { Text = "DPI", FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Colors.White, 0.6), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 6, 7) };
        var batteryPart = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        batteryPart.Children.AddRange(new Control[] { _batteryDot, _battery });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.AddRange(new Control[] { new Image { Source = AppIcon.Render(72), Width = 36, Height = 36 }, _dpi, unit, _dots, _divider, batteryPart });
        Content = new Border
        {
            Margin = new Thickness(6), Padding = new Thickness(18, 12, 24, 12), CornerRadius = new CornerRadius(34),
            Background = new SolidColorBrush(Color.Parse("#F2181B22")), BorderBrush = new SolidColorBrush(Colors.White, 0.14), BorderThickness = new Thickness(1),
            Child = row,
        };

        Show(first);
        _timer.Tick += (_, _) => Close();
        Opened += (_, _) =>
        {
            Place();
            _timer.Start();
        };
        SizeChanged += (_, _) => Place();

        var reader = new Thread(() =>
        {
            try
            {
                while (Console.In.ReadLine() is { } line)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        Show(line);
                        _timer.Stop();
                        _timer.Start();
                    });
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException or ObjectDisposedException) { }
        }) { IsBackground = true, Name = "readings" };
        reader.Start();
    }

    private void Show(string reading)
    {
        string[] parts = reading.Split('|');
        if (parts.Length < 5) return;
        _dpi.Text = parts[0];
        int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int step);
        int steps = parts[2].Length == 0 ? 0 : parts[2].Split(',').Length;
        _dots.Children.Clear();
        for (int i = 0; i < steps; i++)
        {
            bool on = i == step;
            _dots.Children.Add(new Border
            {
                Width = on ? 22 : 9, Height = 9, CornerRadius = new CornerRadius(5),
                Background = on ? new SolidColorBrush(Ui.Good) : new SolidColorBrush(Colors.White, 0.28),
            });
        }
        _dots.IsVisible = steps > 1;

        int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int percent);
        bool known = percent >= 0;
        var settings = Settings.Load();
        _divider.IsVisible = _batteryDot.IsVisible = _battery.IsVisible = known;
        _battery.Text = percent.ToString(CultureInfo.InvariantCulture) + "%" + (parts[4] == "1" ? " ⚡" : "");
        _batteryDot.Background = new SolidColorBrush(parts[4] == "1" ? Ui.Good : Ui.LevelColor(percent, settings.LowPercent, settings.CriticalPercent));
    }

    /// <summary>Bottom centre of the main screen, where the desktop's own volume pill shows.</summary>
    private void Place()
    {
        var screen = Screens.Primary ?? (Screens.All.Count > 0 ? Screens.All[0] : null);
        if (screen == null) return;
        var area = screen.WorkingArea;
        double scale = screen.Scaling;
        int width = (int)(Bounds.Width * scale), height = (int)(Bounds.Height * scale);
        Position = new PixelPoint(area.X + (area.Width - width) / 2, area.Y + area.Height - height - (int)(area.Height * 0.11));
    }
}
