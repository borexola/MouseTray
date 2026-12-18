using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace MouseTray.Gui;

/// <summary>The building blocks every page is made of: cards, setting rows, icons.</summary>
internal static class Ui
{
    // Grey with some transparency sits well on both the light and the dark theme.
    public static IBrush Surface => new SolidColorBrush(Colors.Gray, 0.11);
    public static IBrush SurfaceStrong => new SolidColorBrush(Colors.Gray, 0.20);
    public static IBrush Line => new SolidColorBrush(Colors.Gray, 0.20);

    public static readonly Color Good = Color.Parse("#3FB950"), Warn = Color.Parse("#E3A008"), Bad = Color.Parse("#E5484D");

    public static Color LevelColor(int percent, int low, int critical) => percent <= critical ? Bad : percent <= low ? Warn : Good;

    /// <summary>A rounded panel holding rows, with a hairline between them.</summary>
    public static Border Card(params Control[] rows)
    {
        var stack = new StackPanel();
        FillCard(stack, rows);
        return new Border { CornerRadius = new CornerRadius(12), Background = Surface, Child = stack };
    }

    public static void FillCard(StackPanel stack, IReadOnlyList<Control> rows)
    {
        stack.Children.Clear();
        for (int i = 0; i < rows.Count; i++)
        {
            if (i > 0) stack.Children.Add(new Border { Height = 1, Background = Line, Margin = new Thickness(16, 0) });
            stack.Children.Add(rows[i]);
        }
    }

    /// <summary>One setting: what it is on the left, the control on the right.</summary>
    public static Grid Row(string title, string? description, Control? control, Control? lead = null)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(16, 11), MinHeight = 38 };
        if (lead != null)
        {
            lead.VerticalAlignment = VerticalAlignment.Center;
            lead.Margin = new Thickness(0, 0, 14, 0);
            grid.Children.Add(lead);
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(description)) text.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.62 });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (control != null)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            control.Margin = new Thickness(16, 0, 0, 0);
            Grid.SetColumn(control, 2);
            grid.Children.Add(control);
        }
        return grid;
    }

    public static TextBlock Section(string text) =>
        new() { Text = text, FontSize = 13, FontWeight = FontWeight.SemiBold, Opacity = 0.7, Margin = new Thickness(4, 18, 0, 8) };

    public static StackPanel PageTitle(string title, string subtitle)
    {
        var stack = new StackPanel { Spacing = 4, Margin = new Thickness(4, 0, 0, 6) };
        stack.Children.Add(new TextBlock { Text = title, FontSize = 26, FontWeight = FontWeight.SemiBold });
        stack.Children.Add(new TextBlock { Text = subtitle, Opacity = 0.65, TextWrapping = TextWrapping.Wrap });
        return stack;
    }

    /// <summary>A small round number tag, as on the DPI steps and the buttons.</summary>
    public static Border Badge(string text, bool accent = false)
    {
        var label = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var badge = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = SurfaceStrong, Child = label };
        if (accent)
        {
            badge.Background = new SolidColorBrush(Good);
            label.Foreground = Brushes.White;
        }
        return badge;
    }

    public static ToggleSwitch Switch() => new() { OnContent = null, OffContent = null, MinWidth = 0 };

    public static NumericUpDown Number(int min, int max, int step, int width = 130) =>
        new() { Minimum = min, Maximum = max, Increment = step, FormatString = "0", Width = width, MinHeight = 38, VerticalContentAlignment = VerticalAlignment.Center };
}

/// <summary>A line drawing in the text colour of wherever it is placed. The data is an SVG path on a 24 by 24 grid.</summary>
internal sealed class LineIcon : Control
{
    public const string Overview = "M4,4h6v6h-6z M14,4h6v6h-6z M4,14h6v6h-6z M14,14h6v6h-6z";
    public const string Dpi = "M12,5a7,7 0 1,0 0.01,0 M12,2v5 M12,17v5 M2,12h5 M17,12h5";
    public const string Mouse = "M7,9a5,5 0 0,1 10,0v6a5,5 0 0,1 -10,0z M12,4v5 M7,10h10";
    public const string Settings = "M4,7h10 M18,7h2 M4,12h3 M11,12h9 M4,17h8 M16,17h4 M16,5v4 M9,10v4 M14,15v4";

    private readonly Geometry _geometry;

    static LineIcon() => AffectsRender<LineIcon>(TextElement.ForegroundProperty);

    public LineIcon(string data, double size = 20)
    {
        _geometry = Geometry.Parse(data);
        Width = Height = size;
    }

    public override void Render(DrawingContext context)
    {
        var brush = TextElement.GetForeground(this) ?? Brushes.Gray;
        double scale = Bounds.Width / 24.0;
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
        {
            context.DrawGeometry(null, new Pen(brush, 1.7, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), _geometry);
        }
    }
}

/// <summary>The battery level as a ring that fills clockwise from the top.</summary>
internal sealed class BatteryRing : Control
{
    private double _percent;
    private Color _color = Ui.Good;
    private bool _known;

    public void Set(int percent, Color color)
    {
        _percent = Math.Clamp(percent, 0, 100);
        _color = color;
        _known = true;
        InvalidateVisual();
    }

    public void Clear()
    {
        _known = false;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        const double Thickness = 11;
        double size = Math.Min(Bounds.Width, Bounds.Height);
        double radius = (size - Thickness) / 2;
        var centre = new Point(Bounds.Width / 2, Bounds.Height / 2);
        context.DrawEllipse(null, new Pen(Ui.SurfaceStrong, Thickness), centre, radius, radius);
        if (!_known || _percent <= 0) return;

        var pen = new Pen(new SolidColorBrush(_color), Thickness, lineCap: PenLineCap.Round);
        if (_percent >= 99.9)
        {
            context.DrawEllipse(null, pen, centre, radius, radius);
            return;
        }
        double angle = _percent / 100 * 2 * Math.PI;
        var start = new Point(centre.X, centre.Y - radius);
        var end = new Point(centre.X + radius * Math.Sin(angle), centre.Y - radius * Math.Cos(angle));
        var arc = new StreamGeometry();
        using (var g = arc.Open())
        {
            g.BeginFigure(start, false);
            g.ArcTo(end, new Size(radius, radius), 0, _percent > 50, SweepDirection.Clockwise);
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, arc);
    }
}

/// <summary>A row of choices of which exactly one is on, like a radio group drawn as one control.</summary>
internal sealed class Segmented : Border
{
    private readonly StackPanel _panel = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private int _selected = -1;

    public Segmented()
    {
        CornerRadius = new CornerRadius(8);
        Background = Ui.Surface;
        Padding = new Thickness(3);
        HorizontalAlignment = HorizontalAlignment.Left;
        Child = _panel;
    }

    /// <summary>Raised when the user picks another choice, not when it is set from code.</summary>
    public event Action<int>? Changed;

    public int SelectedIndex
    {
        get => _selected;
        set
        {
            _selected = value;
            for (int i = 0; i < _panel.Children.Count; i++) ((ToggleButton)_panel.Children[i]).IsChecked = i == value;
        }
    }

    public void SetItems(IReadOnlyList<string> items, int selected)
    {
        _panel.Children.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            int index = i;
            var button = new ToggleButton
            {
                Content = items[i], MinWidth = 64, Padding = new Thickness(14, 6), CornerRadius = new CornerRadius(6),
                HorizontalContentAlignment = HorizontalAlignment.Center, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            };
            button.Click += (_, _) =>
            {
                bool changed = _selected != index;
                SelectedIndex = index; // also undoes the toggle-off of a second click on the same choice
                if (changed) Changed?.Invoke(index);
            };
            _panel.Children.Add(button);
        }
        SelectedIndex = selected;
    }
}
