using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;

namespace MouseTray.Gui;

/// <summary>
/// The window: a sidebar with four pages (overview, DPI, buttons, settings). Device I/O runs off the UI thread,
/// one request at a time. Nothing is written to the mouse's memory until "Write to mouse" is pressed.
/// </summary>
public sealed class MainWindow : Window
{
    /// <summary>Marks this program's requests to the mouse; the tray app uses another number.</summary>
    private const byte SoftwareId = 0x0B;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    // The third one is the desktop theme's battery picture, which Windows does not have.
    private static readonly string[] TrayIconNames = OperatingSystem.IsWindows() ? new[] { "Mouse with level", "Plain mouse" } : new[] { "Mouse with level", "Plain mouse", "Battery" };
    private static readonly string[] TrayIconValues = OperatingSystem.IsWindows() ? new[] { "mouse", "outline" } : new[] { "mouse", "outline", "battery" };

    private readonly string? _screenshots;
    private readonly object _gate = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    /// <summary>Looks whether the mouse has said something (a DPI or profile button), which costs it nothing.</summary>
    private readonly DispatcherTimer _listen = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private bool _listening;
    private LogiDevice? _device;
    private Settings _settings = Settings.Load();
    private bool _filling, _busy;

    // shell
    private readonly ListBox _nav = new();
    private readonly Control[] _pages;
    private readonly TextBlock _sideName = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _sideState = new() { FontSize = 12, Opacity = 0.65, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _profileBox = new() { Spacing = 6, IsVisible = false };
    private readonly ComboBox _profilePick = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _activate = new() { Content = "Make active", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Border _changeBar = new() { IsVisible = false };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7, Margin = new Thickness(32, 0, 32, 10) };
    private readonly Button _write = new() { Content = "Write to mouse" };
    private readonly Button _revert = new() { Content = "Discard" };

    // overview
    private readonly BatteryRing _ring = new() { Width = 150, Height = 150 };
    private readonly TextBlock _percent = new() { FontSize = 38, FontWeight = FontWeight.Light, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _ringNote = new() { FontSize = 12, Opacity = 0.65, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _heroName = new() { FontSize = 24, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Text = "Looking for your mouse…" };
    private readonly TextBlock _heroState = new() { FontSize = 15, Opacity = 0.8, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _heroHint = new() { FontSize = 12, Opacity = 0.6, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _tileDpi = Tile(), _tileRate = Tile(), _tileProfile = Tile();
    private readonly Segmented _quickSteps = new();
    private readonly Control _quickCard;

    // dpi
    private readonly StackPanel _stepRows = new();
    private readonly Button _addStep = new() { Content = "Add a step" };
    private readonly Segmented _rate = new();

    // buttons
    private readonly StackPanel _buttonRows = new();
    private readonly Segmented _layer = new();
    private readonly Button _factory = new() { Content = "Load", IsEnabled = false };
    private readonly Button _restore = new() { Content = "Load", IsEnabled = false };

    // settings
    private readonly Slider _low = PercentSlider(), _critical = PercentSlider();
    private readonly TextBlock _lowText = ValueText(), _criticalText = ValueText();
    private readonly NumericUpDown _remind = Ui.Number(0, 1440, 5, 150), _criticalRemind = Ui.Number(0, 1440, 5, 150);
    private readonly ToggleSwitch _full = Ui.Switch(), _showPercent = Ui.Switch(), _showDpi = Ui.Switch(), _dpiPopup = Ui.Switch(), _autostart = Ui.Switch(), _updates = Ui.Switch();
    private readonly Segmented _trayIcon = new();

    // which pages need a profile, and what to show instead when there is none
    private readonly Control _dpiBody, _buttonsBody;
    private readonly StackPanel _dpiDirect = new();
    private readonly TextBlock _dpiNone = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.75, IsVisible = false, Margin = new Thickness(4, 12) };
    private readonly TextBlock _buttonsNone = new() { TextWrapping = TextWrapping.Wrap, Opacity = 0.75, IsVisible = false, Margin = new Thickness(4, 12) };

    private List<ProfileEntry> _entries = new();
    private List<int> _rates = new();
    private OnboardProfile? _profile, _factoryProfile;
    private byte[]? _original;
    private int _sector, _activeSector, _liveIndex = -1;
    private int? _liveDpi;
    private BatteryState? _battery;

    public MainWindow(string? screenshots)
    {
        _screenshots = screenshots;
        Title = "MouseTray";
        Icon = AppIcon.ForWindow();
        Width = 940;
        Height = 680;
        MinWidth = 780;
        MinHeight = 520;

        Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(8)),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(12, 10)),
                new Setter(MarginProperty, new Thickness(0, 2)),
            },
        });

        _quickCard = Ui.Card(Ui.Row("DPI step", "Switch now. The DPI button on the mouse does the same.", _quickSteps));
        _dpiBody = BuildDpiBody();
        _dpiDirect.IsVisible = false;
        _buttonsBody = BuildButtonsBody();
        _pages = new Control[]
        {
            Page(Ui.PageTitle("Overview", "Your mouse at a glance."), BuildOverview()),
            Page(Ui.PageTitle("DPI", "Pointer speed steps and report rate, stored in the mouse."), _dpiNone, _dpiDirect, _dpiBody),
            Page(Ui.PageTitle("Buttons", "What each button does. Stored in the mouse, so it works on any computer with no software running."), _buttonsNone, _buttonsBody),
            Page(Ui.PageTitle("Settings", "Charge prompts and the tray icon. Changes apply at once."), BuildSettings()),
        };

        var pageHost = new Panel();
        pageHost.Children.AddRange(_pages);

        var main = new DockPanel();
        BuildChangeBar();
        DockPanel.SetDock(_changeBar, Dock.Bottom);
        DockPanel.SetDock(_status, Dock.Bottom);
        main.Children.AddRange(new Control[] { _changeBar, _status, pageHost });

        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("230,*") };
        var side = BuildSidebar();
        Grid.SetColumn(main, 1);
        root.Children.AddRange(new Control[] { side, main });
        Content = root;

        FillSettings();
        ShowPage(0);

        _nav.SelectionChanged += (_, _) => ShowPage(Math.Max(0, _nav.SelectedIndex));
        _write.Click += async (_, _) => await WriteAsync();
        _revert.Click += (_, _) => Revert();
        _factory.Click += (_, _) => UseFactory();
        _restore.Click += (_, _) => UseBackup();
        _activate.Click += async (_, _) => await ActivateAsync();
        _addStep.Click += (_, _) => AddStep();
        _profilePick.SelectionChanged += async (_, _) =>
        {
            if (!_filling && _profilePick.SelectedIndex >= 0 && _profilePick.SelectedIndex < _entries.Count) await LoadProfileAsync(_entries[_profilePick.SelectedIndex].Sector);
        };
        _layer.Changed += _ => FillButtons();
        _rate.Changed += index =>
        {
            if (_profile == null || index >= _rates.Count) return;
            _profile.ReportRateMs = _rates[index];
            MarkDirty();
        };
        _quickSteps.Changed += async index => await SwitchStepAsync(index);
        _timer.Tick += async (_, _) => await RefreshLiveAsync();
        _listen.Tick += async (_, _) => await ListenAsync();
        // Minimising puts the window away: no task bar entry, nothing asked of the mouse. The tray icon, the
        // start menu entry or starting the program again brings it back (see Front).
        PropertyChanged += (_, e) =>
        {
            if (e.Property != WindowStateProperty || WindowState != WindowState.Minimized || _screenshots != null) return;
            _timer.Stop();
            _listen.Stop();
            Hide();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty || !IsVisible || _device == null) return;
            _timer.Start();
            _listen.Start();
        };
        Opened += async (_, _) => await StartAsync();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _listen.Stop();
            var device = _device;
            _device = null;
            if (device != null) Task.Run(() => { lock (_gate) device.Dispose(); });
        };
    }

    // ---- shell ----

    private static TextBlock Tile() => new() { FontSize = 22, FontWeight = FontWeight.SemiBold, Text = "–" };

    private static TextBlock ValueText() => new() { Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold };

    private static Slider PercentSlider() => new() { Minimum = 0, Maximum = 95, Width = 220, TickFrequency = 1, IsSnapToTickEnabled = true };

    private static ScrollViewer Page(params Control[] children)
    {
        var stack = new StackPanel { Margin = new Thickness(32, 26, 32, 20), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Stretch };
        stack.Children.AddRange(children);
        return new ScrollViewer { Content = stack, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsVisible = false };
    }

    private void ShowPage(int index)
    {
        for (int i = 0; i < _pages.Length; i++) _pages[i].IsVisible = i == index;
        if (_nav.SelectedIndex != index) _nav.SelectedIndex = index;
    }

    private Control BuildSidebar()
    {
        static Control Item(string icon, string text)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            row.Children.Add(new LineIcon(icon));
            row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            return row;
        }

        _nav.ItemsSource = new[] { Item(LineIcon.Overview, "Overview"), Item(LineIcon.Dpi, "DPI"), Item(LineIcon.Mouse, "Buttons"), Item(LineIcon.Settings, "Settings") };
        _nav.Background = Brushes.Transparent;
        _nav.SelectedIndex = 0;

        var device = new StackPanel { Spacing = 3, Margin = new Thickness(8, 4, 8, 18) };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Margin = new Thickness(0, 0, 0, 14) };
        brand.Children.Add(new Image { Source = AppIcon.Render(56), Width = 28, Height = 28 });
        brand.Children.Add(new TextBlock { Text = "MouseTray", FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        device.Children.Add(brand);
        device.Children.Add(_sideName);
        device.Children.Add(_sideState);
        if (_settings.CheckForUpdates && Updates.Known() is { } update)
        {
            var get = new Button
            {
                Content = "Version " + update.Version + " is out", FontSize = 12, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(14),
                Margin = new Thickness(0, 10, 0, 0), Background = new SolidColorBrush(Ui.Good, 0.22),
            };
            ToolTip.SetTip(get, "Open the download page");
            get.Click += (_, _) => Updates.Open(update.Url);
            device.Children.Add(get);
        }

        _profileBox.Margin = new Thickness(8, 0, 8, 4);
        _profileBox.Children.Add(new TextBlock { Text = "Profile being edited", FontSize = 12, Opacity = 0.65 });
        _profileBox.Children.Add(_profilePick);
        _profileBox.Children.Add(_activate);

        var dock = new DockPanel { Margin = new Thickness(12, 18, 12, 16) };
        DockPanel.SetDock(device, Dock.Top);
        DockPanel.SetDock(_profileBox, Dock.Bottom);
        dock.Children.AddRange(new Control[] { device, _profileBox, _nav });
        return new Border { Background = Ui.Surface, Child = dock };
    }

    private void BuildChangeBar()
    {
        _write.Classes.Add("accent");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.AddRange(new Control[] { _revert, _write });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        text.Children.Add(new TextBlock { Text = "Changes not on the mouse yet", FontWeight = FontWeight.SemiBold });
        text.Children.Add(new TextBlock { Text = "The current profile is backed up before it is replaced.", FontSize = 12, Opacity = 0.65 });
        var dock = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        dock.Children.AddRange(new Control[] { buttons, text });
        _changeBar.Child = dock;
        _changeBar.Background = Ui.SurfaceStrong;
        _changeBar.CornerRadius = new CornerRadius(12);
        _changeBar.Padding = new Thickness(18, 12);
        _changeBar.Margin = new Thickness(32, 0, 32, 18);
    }

    // ---- pages ----

    private Control BuildOverview()
    {
        var ringText = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 0 };
        ringText.Children.AddRange(new Control[] { _percent, _ringNote });
        var ring = new Panel { Width = 150, Height = 150 };
        ring.Children.AddRange(new Control[] { _ring, ringText });

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 6, Margin = new Thickness(28, 0, 0, 0) };
        words.Children.AddRange(new Control[] { _heroName, _heroState, _heroHint });
        var hero = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(26, 24) };
        Grid.SetColumn(words, 1);
        hero.Children.AddRange(new Control[] { ring, words });

        static Control TileCard(string caption, TextBlock value)
        {
            var stack = new StackPanel { Spacing = 4, Margin = new Thickness(18, 14) };
            stack.Children.Add(new TextBlock { Text = caption, FontSize = 12, Opacity = 0.65 });
            stack.Children.Add(value);
            return new Border { CornerRadius = new CornerRadius(12), Background = Ui.Surface, Child = stack };
        }

        var tiles = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*,12,*"), Margin = new Thickness(0, 12, 0, 12) };
        var t1 = TileCard("DPI right now", _tileDpi);
        var t2 = TileCard("Report rate", _tileRate);
        var t3 = TileCard("Active profile", _tileProfile);
        Grid.SetColumn(t2, 2);
        Grid.SetColumn(t3, 4);
        tiles.Children.AddRange(new[] { t1, t2, t3 });

        var stack = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        stack.Children.AddRange(new Control[] { new Border { CornerRadius = new CornerRadius(12), Background = Ui.Surface, Child = hero }, tiles, _quickCard });
        _quickCard.IsVisible = false;
        return stack;
    }

    private Control BuildDpiBody()
    {
        var steps = new Border { CornerRadius = new CornerRadius(12), Background = Ui.Surface, Child = _stepRows };
        _addStep.Margin = new Thickness(0, 10, 0, 0);
        var stack = new StackPanel();
        stack.Children.AddRange(new Control[]
        {
            Ui.Section("Steps"),
            new TextBlock
            {
                Text = "The DPI button on the mouse moves through these. Start is the step the mouse begins on; Shift is the one used while a DPI shift button is held.",
                FontSize = 12, Opacity = 0.62, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 0, 10),
            },
            steps,
            _addStep,
            Ui.Section("Report rate"),
            Ui.Card(Ui.Row("Reports per second", "Higher is smoother and uses a little more battery.", _rate)),
        });
        return stack;
    }

    private Control BuildButtonsBody()
    {
        _layer.SetItems(new[] { "Normal", "While G-Shift is held" }, 0);
        _layer.Margin = new Thickness(0, 12, 0, 12);
        var stack = new StackPanel();
        stack.Children.AddRange(new Control[]
        {
            _layer,
            new Border { CornerRadius = new CornerRadius(12), Background = Ui.Surface, Child = _buttonRows },
            Ui.Section("Start over"),
            Ui.Card(
                Ui.Row("Factory profile", "Loads the settings the mouse shipped with into this window.", _factory),
                Ui.Row("Last backup", "Loads the profile as it was before the last write.", _restore)),
        });
        return stack;
    }

    private Control BuildSettings()
    {
        static Control WithValue(Slider slider, TextBlock value)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.AddRange(new Control[] { slider, value });
            return row;
        }

        static Control Minutes(NumericUpDown number)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.AddRange(new Control[] { number, new TextBlock { Text = "min", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.65 } });
            return row;
        }

        _trayIcon.SetItems(TrayIconNames, 0);
        _low.ValueChanged += (_, _) => SaveSettings();
        _critical.ValueChanged += (_, _) => SaveSettings();
        _remind.ValueChanged += (_, _) => SaveSettings();
        _criticalRemind.ValueChanged += (_, _) => SaveSettings();
        foreach (var s in new[] { _full, _showPercent, _showDpi, _dpiPopup, _updates }) s.IsCheckedChanged += (_, _) => SaveSettings();
        _trayIcon.Changed += _ => SaveSettings();
        _autostart.IsCheckedChanged += (_, _) =>
        {
            if (_filling) return;
            try
            {
                Autostart.Set(_autostart.IsChecked == true, Path.Combine(AppContext.BaseDirectory, Host.Current.ProgramFile("mousetray")));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                _status.Text = "Could not change the login setting: " + ex.Message;
            }
        };

        var stack = new StackPanel();
        stack.Children.AddRange(new Control[]
        {
            Ui.Section("Charge prompts"),
            Ui.Card(
                Ui.Row("Prompt me to charge at", "A notification when the battery drops to this level.", WithValue(_low, _lowText)),
                Ui.Row("Prompt urgently at", "Stays on screen until you dismiss it.", WithValue(_critical, _criticalText)),
                Ui.Row("Repeat the prompt every", "While the mouse keeps running down. 0 = once only.", Minutes(_remind)),
                Ui.Row("Repeat the urgent prompt every", "0 = once only.", Minutes(_criticalRemind)),
                Ui.Row("Tell me when it is fully charged", null, _full)),
            Ui.Section("Tray"),
            // Windows has no text next to a tray icon; there, hovering over the icon shows the battery and the DPI.
            OperatingSystem.IsWindows()
                ? Ui.Card(Ui.Row("Icon", "The mouse fills up with the charge: green, amber at the low mark, red at the urgent one. Hover over it for the battery and DPI.", _trayIcon))
                : Ui.Card(
                    Ui.Row("Icon", "The mouse fills up with the charge: green, amber at the low mark, red at the urgent one.", _trayIcon),
                    Ui.Row("Show the battery percentage", "As text next to the icon.", _showPercent),
                    Ui.Row("Show the current DPI", "As text next to the icon.", _showDpi)),
            Ui.Section("On the desktop"),
            Ui.Card(Ui.Row("Show a pill when the DPI changes", "For a moment, at the bottom of the screen: the new DPI, the step and the battery. Middle-click the tray icon to see it any time.", _dpiPopup)),
            Ui.Section("Startup"),
            Ui.Card(
                Ui.Row("Start MouseTray when I log in", "Only the tray icon. This window opens when you ask for it.", _autostart),
                Ui.Row("Tell me when there is a new version", "Asks GitHub once a day for the newest release. This is version " + Updates.Current + ".", _updates)),
        });
        return stack;
    }

    // ---- settings ----

    private void FillSettings()
    {
        _filling = true;
        _low.Value = _settings.LowPercent;
        _critical.Value = _settings.CriticalPercent;
        _lowText.Text = _settings.LowPercent.ToString(Inv) + "%";
        _criticalText.Text = _settings.CriticalPercent.ToString(Inv) + "%";
        _remind.Value = _settings.RemindMinutes;
        _criticalRemind.Value = _settings.CriticalRemindMinutes;
        _full.IsChecked = _settings.NotifyWhenFull;
        _showPercent.IsChecked = _settings.ShowPercent;
        _showDpi.IsChecked = _settings.ShowDpi;
        _dpiPopup.IsChecked = _settings.ShowDpiPopup;
        _updates.IsChecked = _settings.CheckForUpdates;
        _trayIcon.SelectedIndex = Math.Max(0, Array.IndexOf(TrayIconValues, _settings.TrayIcon));
        _autostart.IsChecked = Autostart.Enabled;
        _filling = false;
    }

    private void SaveSettings()
    {
        if (_filling) return;
        _settings.LowPercent = Math.Max(1, (int)Math.Round(_low.Value));
        _settings.CriticalPercent = Math.Min((int)Math.Round(_critical.Value), _settings.LowPercent);
        _settings.RemindMinutes = (int)(_remind.Value ?? 30);
        _settings.CriticalRemindMinutes = (int)(_criticalRemind.Value ?? 10);
        _settings.NotifyWhenFull = _full.IsChecked == true;
        _settings.ShowPercent = _showPercent.IsChecked == true;
        _settings.ShowDpi = _showDpi.IsChecked == true;
        _settings.ShowDpiPopup = _dpiPopup.IsChecked == true;
        _settings.CheckForUpdates = _updates.IsChecked == true;
        _settings.TrayIcon = TrayIconValues[Math.Clamp(_trayIcon.SelectedIndex, 0, TrayIconValues.Length - 1)];

        // The urgent level cannot be above the normal one: the sliders follow each other.
        _filling = true;
        _low.Value = _settings.LowPercent;
        _critical.Value = _settings.CriticalPercent;
        _lowText.Text = _settings.LowPercent.ToString(Inv) + "%";
        _criticalText.Text = _settings.CriticalPercent.ToString(Inv) + "%";
        _filling = false;
        try
        {
            _settings.Save();
            _status.Text = "";
            ShowBattery();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.Text = "Could not save the settings: " + ex.Message;
        }
    }

    // ---- device ----

    /// <summary>Runs device work off the UI thread, one piece at a time.</summary>
    private Task<T> Io<T>(Func<LogiDevice, T> work)
    {
        var device = _device ?? throw new IOException("no device");
        return Task.Run(() =>
        {
            lock (_gate)
            {
                try
                {
                    return work(device);
                }
                finally
                {
                    device.Hid.Events.Clear();
                }
            }
        });
    }

    private static bool IsDeviceError(Exception ex) => ex is HidppException or TimeoutException or IOException;

    private async Task StartAsync()
    {
        _busy = true;
        try
        {
            _device = await Task.Run(() =>
            {
                foreach (var where in Host.Current.Scan())
                {
                    LogiDevice? candidate = null;
                    try
                    {
                        candidate = new LogiDevice(where, SoftwareId);
                        if (candidate.Connect()) return candidate;
                    }
                    catch (IOException) { }
                    candidate?.Dispose();
                }
                return null;
            });
            if (_device == null)
            {
                _heroName.Text = "No mouse found";
                _heroState.Text = "No Logitech device answered.";
                _heroHint.Text = "If the mouse is asleep, move it and open this window again.";
                _sideName.Text = "No mouse found";
                ShowNoProfiles("There is no device to set up.");
                if (_screenshots != null) await TakeScreenshotsAsync(_screenshots);
                return;
            }
            _heroName.Text = _sideName.Text = _device.Name;
            await RefreshLiveCoreAsync();
            await LoadProfilesAsync();
            _timer.Start();
            _listen.Start();
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            _status.Text = "The mouse stopped answering: " + ex.Message;
        }
        finally
        {
            _busy = false;
        }
        if (_screenshots != null) await TakeScreenshotsAsync(_screenshots);
    }

    /// <summary>Shows a change made on the mouse itself at once, instead of at the next look every few seconds.</summary>
    private async Task ListenAsync()
    {
        if (_busy || _listening || _device == null) return;
        _listening = true;
        try
        {
            bool spoke = await Io(d =>
            {
                d.Hid.Pump();
                return d.Hid.Events.Count > 0;
            });
            if (spoke) await RefreshLiveAsync();
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            // The slow look says what is wrong.
        }
        finally
        {
            _listening = false;
        }
    }

    private async Task RefreshLiveAsync()
    {
        if (_busy || _device == null) return;
        _busy = true;
        try
        {
            await RefreshLiveCoreAsync();
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            _heroState.Text = "Asleep or switched off";
            _sideState.Text = "asleep or off";
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task RefreshLiveCoreAsync()
    {
        bool steps = _entries.Count > 0;
        var (battery, dpi, index) = await Io(d => (
            d.HasBattery ? d.ReadBattery() : (BatteryState?)null,
            d.HasDpi ? d.ReadDpi() : (int?)null,
            steps && d.HasOnboardProfiles ? d.ReadDpiIndex() : -1));
        _battery = battery;
        _liveDpi = dpi;
        bool stepChanged = index != _liveIndex;
        _liveIndex = index;
        ShowBattery();
        _tileDpi.Text = dpi is { } now ? now.ToString(Inv) : "–";
        if (stepChanged)
        {
            ShowQuickSteps();
            FillSteps();
        }
    }

    private void ShowBattery()
    {
        if (_device == null) return;
        string link = _device.Ref.ViaReceiver ? "Wireless" : "On its cable";
        if (_battery is not { } b)
        {
            _ring.Clear();
            _percent.Text = "–";
            _ringNote.Text = "";
            _heroState.Text = link + " · this device reports no battery";
            _sideState.Text = link.ToLowerInvariant();
            return;
        }
        string percent = (b.Estimated ? "~" : "") + b.Percent.ToString(Inv) + "%";
        string state = b.Charge switch
        {
            ChargeState.Charging => "Charging",
            ChargeState.Full => "Fully charged",
            ChargeState.Error => "Charging error",
            _ => "On battery",
        };
        _ring.Set(b.Percent, b.OnPower ? Ui.Good : Ui.LevelColor(b.Percent, _settings.LowPercent, _settings.CriticalPercent));
        _percent.Text = percent;
        _ringNote.Text = state.ToLowerInvariant();
        _heroState.Text = state + " · " + link;
        _heroHint.Text = b.OnPower
            ? "Prompts are paused while it charges."
            : b.Percent <= _settings.LowPercent
                ? "Time to charge."
                : $"You will be prompted to charge at {_settings.LowPercent}%, and urgently at {_settings.CriticalPercent}%.";
        _sideState.Text = percent + " · " + state.ToLowerInvariant();
    }

    private void ShowQuickSteps()
    {
        var steps = ActiveSteps();
        _quickCard.IsVisible = steps.Count > 1;
        if (steps.Count > 1) _quickSteps.SetItems(steps.Select(s => s.ToString(Inv)).ToList(), _liveIndex);
    }

    /// <summary>The DPI steps of the profile the mouse is running, when that is the one loaded here and unchanged.</summary>
    private List<int> ActiveSteps()
    {
        var list = new List<int>();
        if (_original == null || _sector != _activeSector) return list;
        var p = new OnboardProfile(_original);
        for (int i = 0; i < OnboardProfile.DpiSlots; i++)
        {
            int dpi = p.GetDpi(i);
            if (dpi is 0 or 0xFFFF) break;
            list.Add(dpi);
        }
        return list;
    }

    private async Task SwitchStepAsync(int index)
    {
        if (_device == null) return;
        while (_busy) await Task.Delay(50);
        _busy = true;
        try
        {
            await Io(d =>
            {
                d.SetDpiIndex(index);
                return true;
            });
            await RefreshLiveCoreAsync();
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            _status.Text = "Could not switch the step: " + ex.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    private void ShowNoProfiles(string why)
    {
        bool none = why.Length > 0;
        _dpiNone.Text = _buttonsNone.Text = why;
        _dpiNone.IsVisible = _buttonsNone.IsVisible = none;
        _dpiBody.IsVisible = _buttonsBody.IsVisible = !none;
        ShowDirectDpi(none);
        _profileBox.IsVisible = !none;
    }

    /// <summary>
    /// For a mouse whose DPI cannot be set through stored profiles (it has none, or is not running from them):
    /// one slider that sets the sensor directly.
    /// </summary>
    private void ShowDirectDpi(bool wanted)
    {
        _dpiDirect.Children.Clear();
        _dpiDirect.IsVisible = false;
        if (!wanted || _device is not { HasDpi: true, DpiRange: { } range } || _liveDpi is not { } current) return;

        var number = new NumericUpDown
        {
            Minimum = range.Min, Maximum = range.Max, Increment = range.Step, FormatString = "0", Value = current,
            ShowButtonSpinner = false, Width = 104, MinHeight = 40, FontSize = 17, FontWeight = FontWeight.SemiBold,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center,
        };
        var unit = new TextBlock { Text = "DPI", FontSize = 12, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 18, 0) };
        var slider = new Slider { Minimum = 0, Maximum = 1000, Value = ToSlider(current, range), VerticalAlignment = VerticalAlignment.Center, MinWidth = 120 };
        // Sent a moment after the last movement, so that dragging does not flood the mouse.
        var send = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        int wantedDpi = current;
        bool syncing = false;
        send.Tick += async (_, _) =>
        {
            send.Stop();
            if (_busy || _device == null)
            {
                send.Start();
                return;
            }
            _busy = true;
            try
            {
                int dpi = wantedDpi;
                await Io(d =>
                {
                    d.SetDpi(dpi);
                    return 0;
                });
                _liveDpi = dpi;
                _tileDpi.Text = dpi.ToString(Inv);
                _settings.Save(); // the tray app reads the mouse again when this file changes
            }
            catch (Exception ex) when (IsDeviceError(ex) || ex is UnauthorizedAccessException)
            {
                _status.Text = "The DPI was not set: " + ex.Message;
            }
            finally
            {
                _busy = false;
            }
        };
        slider.ValueChanged += (_, e) =>
        {
            if (syncing) return;
            syncing = true;
            wantedDpi = FromSlider(e.NewValue, range);
            number.Value = wantedDpi;
            syncing = false;
            send.Stop();
            send.Start();
        };
        number.ValueChanged += (_, e) =>
        {
            if (syncing || e.NewValue is not { } value) return;
            syncing = true;
            wantedDpi = range.Snap((int)value);
            slider.Value = ToSlider(wantedDpi, range);
            syncing = false;
            send.Stop();
            send.Start();
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), Margin = new Thickness(16, 12) };
        Control[] cells = { number, unit, slider };
        for (int c = 0; c < cells.Length; c++)
        {
            Grid.SetColumn(cells[c], c);
            row.Children.Add(cells[c]);
        }
        _dpiDirect.Children.Add(Ui.Section("Pointer speed"));
        _dpiDirect.Children.Add(Ui.Card(row));
        _dpiDirect.Children.Add(new TextBlock
        {
            Text = "Set on the mouse as you move the slider.", FontSize = 12, Opacity = 0.62, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 8, 0, 0),
        });
        _dpiDirect.IsVisible = true;
        _dpiNone.IsVisible = false; // the slider says it all
    }

    private async Task LoadProfilesAsync()
    {
        var device = _device!;
        if (!device.HasOnboardProfiles || device.Onboard is not { } info)
        {
            ShowNoProfiles("This device has no onboard profiles, so there is nothing to set here.");
            return;
        }
        if (info.ProfileFormat is < 1 or > 3 || info.SectorSize < 210)
        {
            ShowNoProfiles($"This device stores its profiles in a layout this app does not know (format {info.ProfileFormat}). Nothing is changed.");
            return;
        }
        var (onboard, active, directory, rates) = await Io(d => (d.ReadOnboardMode(), d.ReadCurrentProfile(), d.ReadSector(0), d.ReadReportRates()));
        if (!onboard)
        {
            ShowNoProfiles("The mouse is set to be driven by software (host mode), so its stored profiles are not in use.");
            return;
        }
        _rates = rates;
        _activeSector = active;
        _entries = ProfileDirectory.Parse(directory);
        if (_entries.Count == 0) _entries.Add(new ProfileEntry(active == 0 ? 1 : active, true));
        ShowNoProfiles("");
        FillProfilePicker();
        int pick = Math.Max(0, _entries.FindIndex(e => e.Sector == active));
        _filling = true;
        _profilePick.SelectedIndex = pick;
        _filling = false;
        await LoadProfileAsync(_entries[pick].Sector);
        _liveIndex = await Io(d => d.ReadDpiIndex());
        ShowQuickSteps();
        FillSteps();
    }

    private void FillProfilePicker()
    {
        _filling = true;
        int keep = _profilePick.SelectedIndex;
        _profilePick.ItemsSource = _entries.Select((e, i) =>
            "Profile " + (i + 1).ToString(Inv) + (e.Sector == _activeSector ? " (active)" : e.Enabled ? "" : " (off)")).ToList();
        _profilePick.SelectedIndex = keep;
        _filling = false;
        int position = _entries.FindIndex(e => e.Sector == _activeSector);
        _tileProfile.Text = position >= 0 ? (position + 1).ToString(Inv) + " of " + _entries.Count.ToString(Inv) : "–";
    }

    private async Task LoadProfileAsync(int sector)
    {
        try
        {
            var info = _device!.Onboard!;
            var (data, factory) = await Io(d => (d.ReadSector(sector), sector <= info.RomProfileCount ? d.ReadSector(0x0100 | sector) : null));
            _sector = sector;
            _original = data;
            _profile = new OnboardProfile(data);
            _factoryProfile = factory == null ? null : new OnboardProfile(factory);
            _factory.IsEnabled = _factoryProfile != null;
            _restore.IsEnabled = ProfileStore.Backups(_device.Name, sector).Count > 0;
            _activate.IsVisible = sector != _activeSector;
            FillProfile();
            ShowQuickSteps();
            if (sector == _activeSector) _tileRate.Text = (1000 / Math.Max(1, _profile.ReportRateMs)).ToString(Inv) + " Hz";
            if (!_profile.ChecksumValid) _status.Text = "This profile's checksum is wrong, so the mouse is not using it. Writing it again repairs that.";
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            _status.Text = "Could not read the profile: " + ex.Message;
        }
    }

    // ---- profile editing ----

    private void FillProfile()
    {
        if (_profile is not { } p) return;
        FillSteps();
        _rate.SetItems(_rates.Select(ms => (1000 / ms).ToString(Inv) + " Hz").ToList(), _rates.IndexOf(p.ReportRateMs));
        FillButtons();
        MarkDirty();
    }

    private int StepCount()
    {
        int count = 0;
        while (_profile != null && count < OnboardProfile.DpiSlots && _profile.GetDpi(count) is not (0 or 0xFFFF)) count++;
        return count;
    }

    /// <summary>One row per DPI step: a slider for the feel, a box for the exact number, and what the step is used for.</summary>
    private void FillSteps()
    {
        if (_profile is not { } p) return;
        var range = _device?.DpiRange ?? new DpiRange(100, 25600, 50);
        int count = StepCount();
        var rows = new List<Control>();
        for (int i = 0; i < count; i++)
        {
            int index = i;
            bool live = _sector == _activeSector && i == _liveIndex;

            // The exact value: wide enough for five digits, no arrow buttons (the arrow keys and the wheel still step it).
            var number = new NumericUpDown
            {
                Minimum = range.Min, Maximum = range.Max, Increment = range.Step, FormatString = "0", Value = p.GetDpi(i),
                ShowButtonSpinner = false, Width = 104, MinHeight = 40, FontSize = 17, FontWeight = FontWeight.SemiBold,
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center,
            };
            var unit = new TextBlock { Text = "DPI", FontSize = 12, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 18, 0) };
            // The slider is logarithmic: half of it covers the low values, where a small change is felt most.
            var slider = new Slider { Minimum = 0, Maximum = 1000, Value = ToSlider(p.GetDpi(i), range), VerticalAlignment = VerticalAlignment.Center, MinWidth = 120 };
            bool syncing = false;
            slider.ValueChanged += (_, e) =>
            {
                if (syncing) return;
                syncing = true;
                int dpi = FromSlider(e.NewValue, range);
                number.Value = dpi;
                p.SetDpi(index, dpi);
                syncing = false;
                MarkDirty();
            };
            number.ValueChanged += (_, e) =>
            {
                if (syncing || e.NewValue is not { } value) return;
                syncing = true;
                int dpi = range.Snap((int)value);
                slider.Value = ToSlider(dpi, range);
                p.SetDpi(index, dpi);
                syncing = false;
                MarkDirty();
            };

            var onLoad = Chip("Start", p.DefaultDpiIndex == i, "The step the mouse starts on when this profile loads.");
            var onShift = Chip("Shift", p.ShiftDpiIndex == i, "The step used while a button set to DPI shift is held.");
            onLoad.Click += (_, _) =>
            {
                p.DefaultDpiIndex = index;
                FillSteps();
                MarkDirty();
            };
            onShift.Click += (_, _) =>
            {
                p.ShiftDpiIndex = index;
                FillSteps();
                MarkDirty();
            };
            var remove = new Button
            {
                Content = "✕", IsVisible = count > 1, Opacity = i == count - 1 ? 1 : 0, IsHitTestVisible = i == count - 1,
                Padding = new Thickness(9, 5), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(remove, "Remove this step");
            remove.Click += (_, _) => RemoveLastStep();

            var badge = Ui.Badge((i + 1).ToString(Inv), live);
            badge.Margin = new Thickness(0, 0, 14, 0);
            if (live) ToolTip.SetTip(badge, "The mouse is on this step now");
            var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(18, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            chips.Children.AddRange(new Control[] { onLoad, onShift });

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto,Auto"), Margin = new Thickness(16, 12) };
            Control[] cells = { badge, number, unit, slider, chips, remove };
            for (int c = 0; c < cells.Length; c++)
            {
                Grid.SetColumn(cells[c], c);
                row.Children.Add(cells[c]);
            }
            rows.Add(row);
        }
        Ui.FillCard(_stepRows, rows);
        _addStep.IsVisible = count < OnboardProfile.DpiSlots;
    }

    /// <summary>A small rounded on/off tag. Exactly one "Start" and one "Shift" is on across the steps.</summary>
    private static ToggleButton Chip(string text, bool on, string tip)
    {
        var chip = new ToggleButton
        {
            Content = text, IsChecked = on, FontSize = 12, Padding = new Thickness(13, 5), CornerRadius = new CornerRadius(14),
            MinWidth = 58, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(chip, tip);
        return chip;
    }

    private static double ToSlider(int dpi, DpiRange range) =>
        1000 * Math.Log((double)Math.Clamp(dpi, range.Min, range.Max) / range.Min) / Math.Log((double)range.Max / range.Min);

    private static int FromSlider(double position, DpiRange range) =>
        range.Snap((int)Math.Round(range.Min * Math.Pow((double)range.Max / range.Min, position / 1000)));

    private void AddStep()
    {
        if (_profile is not { } p) return;
        int count = StepCount();
        if (count >= OnboardProfile.DpiSlots) return;
        var range = _device?.DpiRange ?? new DpiRange(100, 25600, 50);
        p.SetDpi(count, range.Snap(count == 0 ? 1600 : p.GetDpi(count - 1) + 800));
        FillSteps();
        MarkDirty();
    }

    private void RemoveLastStep()
    {
        if (_profile is not { } p) return;
        int count = StepCount();
        if (count <= 1) return;
        p.SetDpi(count - 1, 0);
        if (p.DefaultDpiIndex >= count - 1) p.DefaultDpiIndex = count - 2;
        if (p.ShiftDpiIndex >= count - 1) p.ShiftDpiIndex = 0;
        FillSteps();
        MarkDirty();
    }

    private void FillButtons()
    {
        if (_profile is not { } p || _device?.Onboard is not { } info) return;
        bool shifted = _layer.SelectedIndex == 1;
        var rows = new List<Control>();
        for (int i = 0; i < info.ButtonCount; i++)
        {
            int index = i;
            var factory = _factoryProfile?.GetButton(i, shifted);
            // The factory setting of the normal layer says which physical button this is: "Back" is the rear thumb button, and so on.
            string? was = _factoryProfile?.GetButton(i) is { } f && f.Kind != BindingKind.Disabled ? f.Describe() : null;
            string title = "Button " + (i + 1).ToString(Inv);
            var binding = p.GetButton(i, shifted);
            var change = new Button
            {
                Content = binding.Describe(), MinWidth = 210, CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 7),
                HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            if (factory is { } original && original != binding && binding.Kind != BindingKind.Disabled) change.FontWeight = FontWeight.SemiBold;
            change.Click += async (_, _) =>
            {
                var dialog = new BindingDialog(title, was, p.GetButton(index, shifted), factory);
                var chosen = await dialog.ShowDialog<ButtonBinding?>(this);
                if (chosen is not { } picked) return;
                p.SetButton(index, picked, shifted);
                FillButtons();
                MarkDirty();
            };
            rows.Add(Ui.Row(title, was == null ? null : "Out of the box: " + was, change, Ui.Badge((i + 1).ToString(Inv))));
        }
        Ui.FillCard(_buttonRows, rows);
    }

    private void MarkDirty()
    {
        bool dirty = _profile != null && _original != null && !_profile.ToBytes().AsSpan(0, _original.Length - 2).SequenceEqual(_original.AsSpan(0, _original.Length - 2));
        bool repair = _profile != null && !_profile.ChecksumValid && _sector < 0x100;
        _changeBar.IsVisible = dirty || repair;
        if (dirty && _status.Text?.StartsWith("Written", StringComparison.Ordinal) == true) _status.Text = "";
    }

    private void Revert()
    {
        if (_original == null) return;
        _profile = new OnboardProfile(_original);
        FillProfile();
        _status.Text = "";
    }

    private void UseFactory()
    {
        if (_factoryProfile == null) return;
        _profile = new OnboardProfile(_factoryProfile.ToBytes());
        FillProfile();
        _status.Text = "Factory profile loaded into this window.";
    }

    private void UseBackup()
    {
        if (_device == null || _original == null) return;
        try
        {
            string? file = ProfileStore.Backups(_device.Name, _sector).FirstOrDefault();
            if (file == null) return;
            byte[] data = File.ReadAllBytes(file);
            if (data.Length != _original.Length)
            {
                _status.Text = "That backup does not fit this mouse.";
                return;
            }
            _profile = new OnboardProfile(data);
            FillProfile();
            _status.Text = "Loaded " + Path.GetFileName(file) + " into this window.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.Text = "Could not read the backup: " + ex.Message;
        }
    }

    private async Task WriteAsync()
    {
        if (_busy || _profile is not { } p || _device is not { } device || device.Onboard is not { } info) return;
        if (ProfileStore.Problem(p, info.ButtonCount, device.DpiRange) is { } problem)
        {
            _status.Text = problem;
            return;
        }
        _busy = true;
        _write.IsEnabled = false;
        _status.Text = "Writing…";
        try
        {
            byte[] data = p.ToBytes();
            int sector = _sector;
            bool reload = sector == _activeSector;
            var (ok, backup) = await Io(d =>
            {
                // What is on the mouse this very moment is what gets kept, not what this window read earlier.
                string file = ProfileStore.Backup(d.Name, sector, d.ReadSector(sector), DateTime.Now);
                bool written = d.WriteSector(sector, data);
                if (written && reload) d.SetCurrentProfile(sector);
                return (written, file);
            });
            if (ok)
            {
                _original = data;
                _profile = new OnboardProfile(data);
                _restore.IsEnabled = true;
                if (reload) _tileRate.Text = (1000 / Math.Max(1, _profile.ReportRateMs)).ToString(Inv) + " Hz";
                await RefreshLiveCoreAsync();
                FillProfile();
                ShowQuickSteps();
                _status.Text = "Written and checked. The old profile is in " + backup;
                try
                {
                    _settings.Save(); // the tray app watches this file and reads the mouse again
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            else
            {
                _status.Text = "The mouse did not take the profile as sent. The old one is in " + backup;
            }
        }
        catch (Exception ex) when (IsDeviceError(ex) || ex is UnauthorizedAccessException)
        {
            _status.Text = "Writing failed: " + ex.Message;
        }
        finally
        {
            _write.IsEnabled = true;
            _busy = false;
        }
    }

    private async Task ActivateAsync()
    {
        if (_busy || _device == null) return;
        _busy = true;
        try
        {
            int sector = _sector;
            await Io(d =>
            {
                d.SetCurrentProfile(sector);
                return true;
            });
            _activeSector = sector;
            _activate.IsVisible = false;
            FillProfilePicker();
            if (_profile != null) _tileRate.Text = (1000 / Math.Max(1, _profile.ReportRateMs)).ToString(Inv) + " Hz";
            _liveIndex = -2; // forces the step display to be redone
            await RefreshLiveCoreAsync();
            _status.Text = "Profile switched.";
            try
            {
                _settings.Save();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            _status.Text = "Could not switch the profile: " + ex.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    // ---- layout check ----

    private async Task TakeScreenshotsAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        string[] names = { "overview", "dpi", "buttons", "settings" };
        for (int i = 0; i < names.Length; i++)
        {
            ShowPage(i);
            await Task.Delay(400);
            Save(this, Path.Combine(folder, names[i] + ".png"));
        }
        if (_profile is { } p)
        {
            // What the window looks like with a change waiting; nothing is written.
            ShowPage(1);
            p.SetDpi(0, p.GetDpi(0) + 50);
            FillSteps();
            MarkDirty();
            await Task.Delay(400);
            Save(this, Path.Combine(folder, "dpi-changed.png"));
            Revert();

            var dialog = new BindingDialog("Button 5", "DPI shift (while held)", ButtonBinding.Key(ButtonBinding.ModCtrl | ButtonBinding.ModShift, Names.KeyUsage("T")), p.GetButton(4));
            dialog.Show(this);
            await Task.Delay(500);
            Save(dialog, Path.Combine(folder, "binding.png"));
            dialog.Close();
        }
        var pill = new ToastWindow("1600|2|600,800,1600,2400,3200|82|0");
        pill.Show();
        await Task.Delay(500);
        Save(pill, Path.Combine(folder, "pill.png"));
        pill.Close();
        Close();
    }

    private static void Save(Window window, string file)
    {
        var size = new PixelSize((int)Math.Ceiling(window.Bounds.Width), (int)Math.Ceiling(window.Bounds.Height));
        if (size.Width <= 0 || size.Height <= 0) return;
        using var bitmap = new RenderTargetBitmap(size);
        bitmap.Render(window);
        bitmap.Save(file);
    }
}
