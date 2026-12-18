using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace MouseTray.Gui;

/// <summary>Asks what one button should do. Closes with the new binding, or null when cancelled.</summary>
public sealed class BindingDialog : Window
{
    private static readonly string[] Kinds = { "Click", "Keys", "Media", "Function", "Off" };
    private static readonly string[] KindHelp =
    {
        "Acts as a mouse button.", "Presses a key or a shortcut.", "Presses a media or app key.",
        "Does something inside the mouse: changes the DPI or the profile.", "The button does nothing.",
    };

    private readonly List<int> _mouseValues = Names.MouseButtons.Keys.ToList();
    private readonly List<int> _mediaValues = Names.Media.Keys.ToList();
    private readonly List<int> _functionValues = Names.Functions.Keys.ToList();
    private readonly List<byte> _keyValues = new() { 0 };

    private readonly ButtonBinding _current;
    private readonly Segmented _kind = new();
    private readonly TextBlock _help = new() { FontSize = 12, Opacity = 0.65, TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _mouse = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _media = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _function = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _key = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CheckBox _ctrl = new() { Content = "Ctrl" }, _shift = new() { Content = "Shift" }, _alt = new() { Content = "Alt" }, _super = new() { Content = "Super" };
    private readonly TextBox _capture = new() { IsReadOnly = true, Watermark = "Click here, then press the shortcut" };
    private readonly StackPanel _keyPanel = new() { Spacing = 8 };
    private readonly TextBlock _keep = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };

    public BindingDialog(string buttonLabel, string? outOfTheBox, ButtonBinding current, ButtonBinding? factory)
    {
        _current = current;
        Title = buttonLabel;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _mouse.ItemsSource = _mouseValues.Select(v => Names.MouseButtons[v]).ToList();
        _media.ItemsSource = _mediaValues.Select(v => Names.Media[v]).ToList();
        _function.ItemsSource = _functionValues.Select(v => Names.Functions[v]).ToList();
        var keyNames = new List<string> { "(modifiers only)" };
        for (int usage = 0x04; usage <= 0x73; usage++)
        {
            string name = Names.KeyName((byte)usage);
            if (name.StartsWith("Key 0x", System.StringComparison.Ordinal)) continue;
            _keyValues.Add((byte)usage);
            keyNames.Add(name);
        }
        _key.ItemsSource = keyNames;

        var modifiers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        modifiers.Children.AddRange(new Control[] { _ctrl, _shift, _alt, _super });
        _keyPanel.Children.AddRange(new Control[] { _capture, modifiers, _key });
        _capture.AddHandler(KeyDownEvent, OnCapture, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        var reset = new Button { Content = "Factory setting", IsVisible = factory != null };
        ok.Click += (_, _) => Close(Result());
        cancel.Click += (_, _) => Close(null);
        reset.Click += (_, _) => Close(factory);

        ok.Classes.Add("accent");
        var buttons = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(reset, Dock.Left);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.AddRange(new Control[] { cancel, ok });
        buttons.Children.AddRange(new Control[] { reset, right });

        var heading = new StackPanel { Spacing = 3, Margin = new Thickness(0, 0, 0, 6) };
        heading.Children.Add(new TextBlock { Text = buttonLabel, FontSize = 20, FontWeight = FontWeight.SemiBold });
        heading.Children.Add(new TextBlock
        {
            Text = "Now: " + current.Describe() + (outOfTheBox == null ? "" : "  ·  Out of the box: " + outOfTheBox),
            Opacity = 0.65, FontSize = 12, TextWrapping = TextWrapping.Wrap,
        });
        _kind.SetItems(Kinds, -1);
        var choice = new StackPanel { Spacing = 10, Margin = new Thickness(16, 14), MinHeight = 118 };
        choice.Children.AddRange(new Control[] { _help, _mouse, _keyPanel, _media, _function, _keep });

        var root = new StackPanel { Margin = new Thickness(22, 20), Spacing = 12 };
        root.Children.AddRange(new Control[]
        {
            heading, _kind,
            new Border { CornerRadius = new CornerRadius(12), Background = Ui.Surface, Child = choice },
            buttons,
        });
        Content = root;

        Show(current);
        _kind.Changed += _ => ShowPanels();
    }

    private void Show(ButtonBinding b)
    {
        _mouse.SelectedIndex = 0;
        _media.SelectedIndex = 0;
        _function.SelectedIndex = 0;
        _key.SelectedIndex = 0;
        switch (b.Kind)
        {
            case BindingKind.MouseButton when _mouseValues.Contains(b.MouseMask):
                _kind.SelectedIndex = 0;
                _mouse.SelectedIndex = _mouseValues.IndexOf(b.MouseMask);
                break;
            case BindingKind.Key:
                _kind.SelectedIndex = 1;
                _ctrl.IsChecked = (b.Modifiers & 0x11) != 0;
                _shift.IsChecked = (b.Modifiers & 0x22) != 0;
                _alt.IsChecked = (b.Modifiers & 0x44) != 0;
                _super.IsChecked = (b.Modifiers & 0x88) != 0;
                _key.SelectedIndex = System.Math.Max(0, _keyValues.IndexOf(b.KeyUsage));
                break;
            case BindingKind.Media when _mediaValues.Contains(b.MediaUsage):
                _kind.SelectedIndex = 2;
                _media.SelectedIndex = _mediaValues.IndexOf(b.MediaUsage);
                break;
            case BindingKind.Function when _functionValues.Contains(b.FunctionCode):
                _kind.SelectedIndex = 3;
                _function.SelectedIndex = _functionValues.IndexOf(b.FunctionCode);
                break;
            case BindingKind.Disabled:
                _kind.SelectedIndex = 4;
                break;
            default:
                // A macro or something this app has no name for: left alone unless the user picks something else.
                _kind.SelectedIndex = -1;
                _keep.Text = "This button has a setting this app cannot edit. Choose a type above to replace it, or cancel to keep it.";
                break;
        }
        ShowPanels();
    }

    private void ShowPanels()
    {
        _mouse.IsVisible = _kind.SelectedIndex == 0;
        _keyPanel.IsVisible = _kind.SelectedIndex == 1;
        _media.IsVisible = _kind.SelectedIndex == 2;
        _function.IsVisible = _kind.SelectedIndex == 3;
        _keep.IsVisible = _kind.SelectedIndex < 0;
        _help.IsVisible = _kind.SelectedIndex >= 0;
        if (_kind.SelectedIndex >= 0) _help.Text = KindHelp[_kind.SelectedIndex];
    }

    private ButtonBinding? Result()
    {
        switch (_kind.SelectedIndex)
        {
            case 0: return ButtonBinding.Mouse(_mouseValues[System.Math.Max(0, _mouse.SelectedIndex)]);
            case 1:
                byte mods = 0;
                if (_ctrl.IsChecked == true) mods |= ButtonBinding.ModCtrl;
                if (_shift.IsChecked == true) mods |= ButtonBinding.ModShift;
                if (_alt.IsChecked == true) mods |= ButtonBinding.ModAlt;
                if (_super.IsChecked == true) mods |= ButtonBinding.ModSuper;
                byte usage = _keyValues[System.Math.Max(0, _key.SelectedIndex)];
                if (mods == 0 && usage == 0) return null;
                return ButtonBinding.Key(mods, usage);
            case 2: return ButtonBinding.Media(_mediaValues[System.Math.Max(0, _media.SelectedIndex)]);
            case 3: return ButtonBinding.Function((byte)_functionValues[System.Math.Max(0, _function.SelectedIndex)]);
            case 4: return ButtonBinding.Disabled;
            default: return null;
        }
    }

    /// <summary>Takes the shortcut from the keys pressed in the capture box.</summary>
    private void OnCapture(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab) return; // leave the box with the keyboard
        e.Handled = true;
        _ctrl.IsChecked = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        _shift.IsChecked = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        _alt.IsChecked = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        _super.IsChecked = e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        string? name = KeyName(e.Key);
        if (name != null)
        {
            int index = _keyValues.IndexOf(Names.KeyUsage(name));
            if (index > 0) _key.SelectedIndex = index;
        }
        var b = Result();
        _capture.Text = b?.Describe() ?? "";
    }

    /// <summary>The toolkit's key as one of the names in <see cref="Names.KeyName"/>; null for keys that are only modifiers.</summary>
    internal static string? KeyName(Key key)
    {
        if (key is >= Key.A and <= Key.Z) return ((char)('A' + (key - Key.A))).ToString();
        if (key is >= Key.D0 and <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        if (key is >= Key.F1 and <= Key.F24) return "F" + (key - Key.F1 + 1);
        if (key is >= Key.NumPad0 and <= Key.NumPad9) return "Num " + (key - Key.NumPad0);
        return key switch
        {
            Key.Enter => "Enter", Key.Escape => "Esc", Key.Back => "Backspace", Key.Space => "Space",
            Key.OemMinus => "-", Key.OemPlus => "=", Key.OemOpenBrackets => "[", Key.OemCloseBrackets => "]",
            Key.OemPipe or Key.OemBackslash => "\\", Key.OemSemicolon => ";", Key.OemQuotes => "'", Key.OemTilde => "`",
            Key.OemComma => ",", Key.OemPeriod => ".", Key.OemQuestion => "/", Key.CapsLock => "Caps Lock",
            Key.PrintScreen => "Print Screen", Key.Scroll => "Scroll Lock", Key.Pause => "Pause", Key.Insert => "Insert",
            Key.Home => "Home", Key.PageUp => "Page Up", Key.Delete => "Delete", Key.End => "End", Key.PageDown => "Page Down",
            Key.Right => "Right", Key.Left => "Left", Key.Down => "Down", Key.Up => "Up", Key.NumLock => "Num Lock",
            Key.Divide => "Num /", Key.Multiply => "Num *", Key.Subtract => "Num -", Key.Add => "Num +", Key.Decimal => "Num .",
            Key.Apps => "Menu",
            _ => null,
        };
    }
}
