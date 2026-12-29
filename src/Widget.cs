// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace BluettiWidget;

/// <summary>Starting together with Windows.</summary>
static class Autostart
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "BluettiWidget";
    public static bool On
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(Key); return key?.GetValue(Name) != null; }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            if (value) key.SetValue(Name, $"\"{Environment.ProcessPath}\""); else key.DeleteValue(Name, false);
        }
    }
    /// <summary>The program was moved to another folder: point Windows to the new place.</summary>
    public static void Refresh() { if (On) On = true; }
}

static class Look
{
    public static bool Light => Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is 1;
    public static Brush Text => Light ? Brushes.Black : Brushes.White;
    public static Brush Dim => Of(Light ? "#99000000" : "#B3FFFFFF");
    public static Brush Panel => Of(Light ? "#F9F9F9" : "#2B2B2B");
    public static Brush Line => Of(Light ? "#1F000000" : "#26FFFFFF");
    public static Brush Hover => Of(Light ? "#14000000" : "#1AFFFFFF");
    public static Brush Accent => Of(Light ? "#0067C0" : "#4CC2FF");
    public static Brush Alert => Of(Light ? "#B25E00" : "#FFB84D");
    public static Brush Charge(Status s) =>
        s.Charge is <= 15 ? Of("#E5484D") : s.Charge is <= 30 ? Of("#E8A33D") : Of(Light ? "#2E8B57" : "#5BD68A");

    static Brush Of(string c) { var b = (Brush)new BrushConverter().ConvertFromString(c)!; b.Freeze(); return b; }

    public static string Words(Status s) => s.Link switch
    {
        Link.NoBluetooth => Lang.T("No Bluetooth", "Bluetooth недоступний"),
        Link.Searching => Lang.T("Searching…", "Шукаю станцію…"),
        Link.Choosing => Lang.T("Choose a station", "Обери станцію"),
        Link.Connecting => Lang.T("Connecting…", "Під'єднуюсь…"),
        Link.Paused => Lang.T("Disconnected", "Від'єднано"),
        _ => s.Model ?? ""
    };

    public static string Watts(int? w) => w is { } v ? $"{v} {Lang.T("W", "Вт")}" : Lang.T("no data", "немає даних");
}

/// <summary>The strip on the taskbar, left of the tray and the clock.</summary>
sealed class WidgetWindow : Window
{
    readonly Station _station;
    readonly Flyout _flyout;
    readonly Border _back = new() { CornerRadius = new CornerRadius(4), Margin = new Thickness(2, 4, 2, 4), Padding = new Thickness(8, 0, 8, 0) };
    readonly TextBlock _big = new() { FontSize = 14, FontWeight = FontWeights.SemiBold };
    readonly TextBlock _small = new() { FontSize = 11 };
    readonly Border _shell = new() { Width = 24, Height = 12, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(1) };
    readonly Rectangle _fill = new() { HorizontalAlignment = HorizontalAlignment.Left, RadiusX = 1, RadiusY = 1 };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    readonly Native.WinEventProc _onForeground;
    IntPtr _handle;
    bool _hover, _light = Look.Light;

    public WidgetWindow(Station station)
    {
        _station = station;
        _flyout = new Flyout(station);
        Title = "Bluetti";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        // Nearly invisible instead of transparent: a fully transparent pixel lets the click through.
        Background = new SolidColorBrush(Color.FromArgb(1, 128, 128, 128));
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.Width;
        Height = 48;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        _shell.Child = _fill;
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        text.Children.Add(_big);
        text.Children.Add(_small);
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(_shell);
        row.Children.Add(text);
        _back.Child = row;
        Content = _back;

        MouseEnter += (_, _) => { _hover = true; Draw(); };
        MouseLeave += (_, _) => { _hover = false; Draw(); };
        MouseLeftButtonUp += (_, _) => OpenFlyout();
        _station.Happened += e => Dispatcher.BeginInvoke(() => OnEvent(e));
        MouseRightButtonUp += (_, _) => OpenMenu();
        _station.Changed += _ => Dispatcher.BeginInvoke(Draw);
        _onForeground = (_, _, _, _, _, _, _) => Place();
        _timer.Tick += (_, _) => Place();
        Draw();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _handle = new WindowInteropHelper(this).Handle;
        // A tool window that never takes focus: it stays out of Alt+Tab and does not steal typing.
        Native.SetWindowLongPtr(_handle, -20, Native.GetWindowLongPtr(_handle, -20) | 0x08000000 | 0x80);
        Native.SetWinEventHook(3, 3, IntPtr.Zero, _onForeground, 0, 0, 0);
        SizeChanged += (_, _) => Place();
        Place();
        _timer.Start();
    }

    void Draw()
    {
        var s = _station.Now;
        _back.Background = _hover ? Look.Hover : Brushes.Transparent;
        _big.Foreground = Look.Text;
        _small.Foreground = Look.Dim;
        _shell.BorderBrush = Look.Dim;
        _fill.Fill = Look.Charge(s);
        _fill.Width = 20 * (s.Charge ?? 0) / 100.0;
        if (s.Link == Link.Online)
        {
            _big.Text = s.Charge is { } c ? $"{c}%" : "?";
            _small.Text = s.In == null && s.Out == null ? s.Model : $"↓{s.In ?? 0}  ↑{s.Out ?? 0} {Lang.T("W", "Вт")}";
        }
        else
        {
            _big.Text = s.Charge is { } last ? $"{last}%" : "Bluetti";
            _small.Text = Look.Words(s);
        }
        if (_unread) { _small.Text = "⚠ " + _small.Text; _small.Foreground = Look.Alert; }
        _flyout.Draw();
    }

    bool _unread;

    void OnEvent(StationEvent e)
    {
        if (e.Important && !_flyout.IsVisible) _unread = true;
        if (e.Important) Toast.Show(e.Title, e.Text, () => Dispatcher.BeginInvoke(() => { if (!_flyout.IsVisible) OpenFlyout(); }));
        Draw();
    }

    /// <summary>Follows the taskbar: its place, its size, and whether something runs full screen.</summary>
    void Place()
    {
        if (_light != Look.Light) { _light = Look.Light; Draw(); }
        var bar = Native.FindWindow("Shell_TrayWnd", null);
        if (bar == IntPtr.Zero || !Native.IsWindowVisible(bar) || Native.FullScreen(bar)) { Native.ShowWindow(_handle, 0); return; }
        var tray = Native.FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null);
        Native.GetWindowRect(bar, out var b);
        if (tray == IntPtr.Zero || !Native.GetWindowRect(tray, out var t) || t.Left <= b.Left) t = b with { Left = b.Right - 200 };

        var scale = Native.GetDpiForWindow(_handle) / 96.0;
        var height = (b.Bottom - b.Top) / scale;
        if (Math.Abs(Height - height) > 0.5) Height = height;
        var width = (int)Math.Ceiling(ActualWidth * scale);
        var x = t.Left - width;
        Native.GetWindowRect(_handle, out var me);
        var shown = Native.IsWindowVisible(_handle);
        if (shown && me.Left == x && me.Top == b.Top && !Native.IsAbove(bar, _handle)) return;
        Native.SetWindowPos(_handle, new IntPtr(-1), x, b.Top, 0, 0, 0x0001 | 0x0010 | 0x0040); // no resize, no focus, show
    }

    void OpenMenu()
    {
        var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.Top, PlacementTarget = this };
        MenuItem Add(string text, Action act, bool on = false)
        {
            var item = new MenuItem { Header = text, IsChecked = on };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
            return item;
        }
        Add(_station.Paused ? Lang.T("Connect", "Під'єднатися") : Lang.T("Disconnect", "Від'єднатися"), () => _station.Paused = !_station.Paused);
        Add(Lang.T("Search for a station again", "Шукати станцію заново"), _station.Forget);
        Add(Lang.T("Start with Windows", "Запускати разом з Windows"), () => { Autostart.On = !Autostart.On; _station.AskedAutostart = true; }, Autostart.On);
        Add(Lang.Ukrainian ? "English" : "Українська", () => { _station.SetLanguage(!Lang.Ukrainian); _flyout.Relabel(); Draw(); });
        menu.Items.Add(new Separator());
        Add(Lang.T("Open the log", "Відкрити технічний журнал"), () => { if (System.IO.File.Exists(Log.File)) Process.Start(new ProcessStartInfo(Log.File) { UseShellExecute = true }); });
        Add(Lang.T("Close the widget", "Закрити віджет"), () => Application.Current.Shutdown());
        menu.IsOpen = true;
        Native.SetForegroundWindow(_handle); // otherwise the menu does not close on a click outside
    }

    public void BeginSetup() { _flyout.Setup = true; if (!_flyout.IsVisible) OpenFlyout(); }

    public void OpenFlyout() { _unread = false; Draw(); _flyout.Toggle(this); }
}

/// <summary>The panel with details and switches, opened by a click.</summary>
sealed class Flyout : Window
{
    readonly Station _station;
    readonly TextBlock _title = new() { FontSize = 14, FontWeight = FontWeights.SemiBold };
    readonly TextBlock _charge = new() { FontSize = 34, FontWeight = FontWeights.SemiBold };
    readonly TextBlock _note = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _error = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.IndianRed, Margin = new Thickness(0, 8, 0, 0) };
    readonly Grid _numbers = new() { Margin = new Thickness(0, 10, 0, 0) };
    readonly TextBlock[] _values = new TextBlock[5];
    readonly TextBlock _eventsTitle = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 2) };
    readonly StackPanel _events = new();
    readonly Border _new = new() { CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 4, 8, 6) };
    readonly Button _journal = new() { Template = Plain(), Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-8, 8, 0, -4) };
    readonly TextBlock _more = new() { FontSize = 11 };
    EventsWindow? _window;
    readonly List<(TextBlock Label, string En, string Uk)> _texts = [];
    StationEvent? _newest;
    int _drawnEvents = -1;
    readonly StackPanel _switches = new() { Margin = new Thickness(0, 8, 0, 0) };
    readonly StackPanel _question = new() { Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    readonly TextBlock _ask = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    readonly Border _panel = new() { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(16) };
    readonly Button _ac, _dc, _yes, _no;
    readonly StackPanel _stations = new() { Margin = new Thickness(0, 8, 0, 0) };
    readonly Button _bluetooth = new() { Padding = new Thickness(0, 5, 0, 5), Margin = new Thickness(0, 10, 0, 0) };
    readonly StackPanel _autostart = new() { Margin = new Thickness(0, 12, 0, 0) };
    readonly TextBlock _autostartText = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    readonly Button _autostartYes = new() { Padding = new Thickness(12, 4, 12, 4) };
    readonly Button _autostartNo = new() { Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0) };
    Found[] _shown = [];

    /// <summary>During the first start the panel stays open even when another window is in use.</summary>
    public bool Setup { get; set; }
    readonly Button _link = new() { Padding = new Thickness(0, 5, 0, 5), Margin = new Thickness(0, 12, 0, 0) };
    readonly List<TextBlock> _labels = [];
    DateTime _closed;
    bool _busy, _pendingAc;

    public Flyout(Station station)
    {
        _station = station;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 290;
        SizeToContent = SizeToContent.Height;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        var all = new StackPanel();
        foreach (var e in new UIElement[] { _title, _charge, _note, _stations, _bluetooth, _autostart, _numbers, _switches, _question, _error, _eventsTitle, _new, _journal, _link }) all.Children.Add(e);
        _numbers.ColumnDefinitions.Add(new ColumnDefinition());
        _numbers.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _new.Child = _events;
        _journal.Content = _more;
        _journal.Background = Brushes.Transparent;
        _journal.Click += (_, _) => OpenEvents();
        // An event is shown until the panel closes: then it has been seen and stays only in the log.
        IsVisibleChanged += (_, e) => { if (e.NewValue is false) _station.SeenEvents(); };
        var names = new[] { ("Mains voltage", "Напруга мережі"), ("Mains input", "Вхід від мережі"), ("DC and solar input", "Вхід DC і сонце"), ("AC output", "Вихід AC"), ("DC output", "Вихід DC") };
        for (var i = 0; i < 5; i++)
        {
            _numbers.RowDefinitions.Add(new RowDefinition());
            var label = Label(names[i].Item1, names[i].Item2);
            _values[i] = new TextBlock { FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetRow(label, i); Grid.SetRow(_values[i], i); Grid.SetColumn(_values[i], 1);
            _numbers.Children.Add(label); _numbers.Children.Add(_values[i]);
        }
        _ac = Switch("AC outlets", "Розетки AC", true);
        _dc = Switch("DC ports", "Порти DC", false);

        var yes = _yes = new Button { Content = "", Padding = new Thickness(12, 4, 12, 4) };
        var no = _no = new Button { Content = "", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0) };
        yes.Click += async (_, _) => { _question.Visibility = Visibility.Collapsed; await Send(_pendingAc, false); };
        no.Click += (_, _) => _question.Visibility = Visibility.Collapsed;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(yes); buttons.Children.Add(no);
        _question.Children.Add(_ask); _question.Children.Add(buttons);

        _link.Click += (_, _) => { _question.Visibility = Visibility.Collapsed; _station.Paused = !_station.Paused; Draw(); };
        _bluetooth.Click += (_, _) => Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true });
        void Answer(bool on) { if (on) Autostart.On = true; _station.AskedAutostart = true; Setup = false; Draw(); }
        _autostartYes.Click += (_, _) => Answer(true);
        _autostartNo.Click += (_, _) => Answer(false);
        var answers = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        answers.Children.Add(_autostartYes); answers.Children.Add(_autostartNo);
        _autostart.Children.Add(_autostartText); _autostart.Children.Add(answers);
        Relabel();
        _panel.Child = all;
        Content = _panel;
        Deactivated += (_, _) => { if (Setup) return; _closed = DateTime.UtcNow; Hide(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { Setup = false; Hide(); } };
    }

    public void Relabel()
    {
        foreach (var (label, en, uk) in _texts) label.Text = Lang.T(en, uk);
        _yes.Content = Lang.T("Switch off", "Вимкнути");
        _no.Content = Lang.T("Cancel", "Скасувати");
        _bluetooth.Content = Lang.T("Open Bluetooth settings", "Відкрити параметри Bluetooth");
        _autostartText.Text = Lang.T("Connected. Start the widget together with Windows?", "Під'єднано. Запускати віджет разом з Windows?");
        _autostartYes.Content = Lang.T("Yes", "Так");
        _autostartNo.Content = Lang.T("No", "Ні");
        _eventsTitle.Text = Lang.T("New event", "Нова подія");
        _more.Text = Lang.T("Event log", "Журнал подій");
        System.Windows.Automation.AutomationProperties.SetName(_journal, _more.Text);
        _window?.Relabel();
        _question.Visibility = Visibility.Collapsed;
        _drawnEvents = -1;
    }

    /// <summary>A button without the usual button look: only its background and rounded corners.</summary>
    static ControlTemplate Plain()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        border.SetValue(Border.PaddingProperty, new Thickness(8, 4, 8, 6));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    /// <summary>What a new user needs: the choice of a station, the way to Bluetooth settings, the question about autostart.</summary>
    void DrawSetup(Status s)
    {
        _bluetooth.Visibility = s.Link == Link.NoBluetooth ? Visibility.Visible : Visibility.Collapsed;
        _stations.Visibility = s.Link == Link.Choosing ? Visibility.Visible : Visibility.Collapsed;
        _autostart.Visibility = s.Link == Link.Online && !_station.AskedAutostart && !Autostart.On ? Visibility.Visible : Visibility.Collapsed;
        if (s.Link == Link.Online && _autostart.Visibility != Visibility.Visible) Setup = false;
        _autostartText.Foreground = Look.Text;
        _bluetooth.Foreground = Look.Text; _bluetooth.Background = Look.Hover; _bluetooth.BorderBrush = Look.Line;
        if (ReferenceEquals(_shown, s.Stations)) return;
        _shown = s.Stations;
        _stations.Children.Clear();
        foreach (var f in s.Stations)
        {
            var near = f.Signal > -65 ? Lang.T("strong signal", "сильний сигнал") : f.Signal > -82 ? Lang.T("medium signal", "середній сигнал") : Lang.T("weak signal", "слабкий сигнал");
            var b = new Button { Content = $"{f.Title} ({near})", Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 0, 4),
                Foreground = Look.Text, Background = Look.Hover, BorderBrush = Look.Line };
            b.Click += (_, _) => _station.Choose(f);
            _stations.Children.Add(b);
        }
    }

    void OpenEvents()
    {
        Hide();
        if (_window == null)
        {
            _window = new EventsWindow(_station);
            _window.Closed += (_, _) => _window = null;
            _window.Show();
        }
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    void DrawEvents()
    {
        if (_window is { IsActive: true }) _station.SeenEvents();
        _new.Background = Look.Hover;
        _journal.Visibility = _station.History.Newest(1).Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _more.Foreground = Look.Accent;
        _window?.Draw();
        var newest = _station.NewEvent;
        if (newest == _newest && _drawnEvents == 1) return;
        _drawnEvents = 1; _newest = newest;
        _eventsTitle.Visibility = _new.Visibility = newest == null ? Visibility.Collapsed : Visibility.Visible;
        _events.Children.Clear();
        if (newest != null) AddEvent(_events, newest);
    }

    public static void AddEvent(Panel to, StationEvent e)
    {
        var when = e.At.Date == DateTime.Today ? e.At.ToString("HH:mm:ss") : e.At.ToString("dd.MM.yyyy HH:mm:ss");
        to.Children.Add(new TextBlock { Text = $"{when}  {e.Title}", FontSize = 12, TextWrapping = TextWrapping.Wrap,
            Foreground = e.Important ? Look.Alert : Look.Text });
        if (e.Text != "") to.Children.Add(new TextBlock { Text = e.Text, FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Look.Dim });
    }
    TextBlock Label(string en, string uk) { var t = new TextBlock { Text = Lang.T(en, uk), FontSize = 13, Margin = new Thickness(0, 2, 0, 2) }; _labels.Add(t); _texts.Add((t, en, uk)); return t; }

    Button Switch(string en, string uk, bool ac)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4), LastChildFill = true };
        var button = new Button { Width = 90, Padding = new Thickness(0, 4, 0, 4) };
        DockPanel.SetDock(button, Dock.Right);
        var label = Label(en, uk);
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(button); row.Children.Add(label);
        _switches.Children.Add(row);
        button.Click += async (_, _) =>
        {
            var on = ac ? _station.Now.AcOn : _station.Now.DcOn;
            if (on == null || _busy) return;
            if (on == false) { await Send(ac, true); return; }
            _pendingAc = ac;
            _ask.Text = ac
                ? Lang.T("Switch the AC outlets off? Everything plugged into them loses power at once. If that includes this PC, it goes off without saving.",
                    "Вимкнути розетки AC? Усе, що від них живиться, одразу знеструмиться. Якщо цей ПК теж, він вимкнеться без збереження.")
                : Lang.T("Switch the DC ports off? Everything plugged into them loses power at once.",
                    "Вимкнути порти DC? Усе, що від них живиться, одразу знеструмиться.");
            _question.Visibility = Visibility.Visible;
        };
        return button;
    }

    async Task Send(bool ac, bool on)
    {
        _busy = true; _error.Text = ""; Draw();
        var problem = await _station.SwitchAsync(ac, on);
        _busy = false; _error.Text = problem ?? ""; Draw();
    }

    public void Draw()
    {
        var s = _station.Now;
        _panel.Background = Look.Panel; _panel.BorderBrush = Look.Line;
        _link.Content = _station.Paused ? Lang.T("Connect", "Під'єднатися") : Lang.T("Disconnect", "Від'єднатися");
        _link.Foreground = _station.Paused ? (Look.Light ? Brushes.White : Brushes.Black) : Look.Text;
        _link.Background = _station.Paused ? Look.Accent : Look.Hover;
        _link.BorderBrush = Look.Line;
        foreach (var t in _labels) t.Foreground = Look.Dim;
        foreach (var t in _values) t.Foreground = Look.Text;
        _title.Foreground = _ask.Foreground = Look.Text;
        _note.Foreground = Look.Dim;
        _error.Visibility = _error.Text == "" ? Visibility.Collapsed : Visibility.Visible;

        var online = s.Link == Link.Online;
        _title.Text = online ? $"Bluetti {s.Model}" : "Bluetti";
        _charge.Text = s.Charge is { } c ? $"{c}%" : "";
        _charge.Visibility = s.Charge == null ? Visibility.Collapsed : Visibility.Visible;
        _charge.Foreground = Look.Charge(s);
        _numbers.Visibility = online && (s.In != null || s.Out != null) ? Visibility.Visible : Visibility.Collapsed;
        _switches.Visibility = s.AcOn != null || s.DcOn != null ? Visibility.Visible : Visibility.Collapsed;
        ((UIElement)_ac.Parent).Visibility = s.AcOn != null ? Visibility.Visible : Visibility.Collapsed;
        ((UIElement)_dc.Parent).Visibility = s.DcOn != null ? Visibility.Visible : Visibility.Collapsed;
        if (!online) _question.Visibility = Visibility.Collapsed;
        _note.Text = s.Link switch
        {
            Link.NoBluetooth => Lang.T("Bluetooth on this PC is off or does not work. Check it in Windows settings.", "Bluetooth на цьому ПК вимкнений або не працює. Перевір його в параметрах Windows."),
            Link.Searching when s.Problem != null => Lang.T(
                "No station answers yet, still looking.\n1. Switch the station on, and its Bluetooth if it has a setting for it.\n2. Close the Bluetti app on every phone nearby.\n3. Move the station closer. On a desktop PC check that the antennas are screwed in.",
                "Поки жодна станція не відповідає, шукаю далі.\n1. Увімкни станцію, а також її Bluetooth, якщо він вимикається окремо.\n2. Закрий додаток Bluetti на всіх телефонах поруч.\n3. Постав станцію ближче. На настільному ПК перевір, чи прикручені антени."),
            Link.Searching => Lang.T("Looking for your station by itself, this takes up to half a minute.", "Сам шукаю твою станцію, це займе до пів хвилини."),
            Link.Choosing => Lang.T("Several stations are nearby. Which one is yours?", "Поруч кілька станцій. Котра твоя?"),
            Link.Connecting => Lang.T("Connecting. If this takes long, close the Bluetti app on the phone or move the station closer.", "Під'єднуюсь до станції. Якщо це довго, закрий додаток Bluetti на телефоні або постав станцію ближче."),
            Link.Paused => Lang.T("Disconnected by hand. The widget stays away until you press Connect.", "Від'єднано вручну. Віджет не під'єднається, доки не натиснеш «Під'єднатися»."),
            _ => (s.In ?? 0) > (s.Out ?? 0) ? Lang.T("Charging", "Заряджається") : (s.Out ?? 0) > 0 ? Lang.T("Powering devices", "Живить прилади") : Lang.T("No load", "Без навантаження")
        } + (online && s.Hours is { } h ? Lang.T($", time by the station: {(int)h} h {(int)(h * 60) % 60} min", $", час за даними станції: {(int)h} год {(int)(h * 60) % 60} хв") : "");
        if (online) foreach (var code in s.Alarms) _note.Text += "\n⚠ " + Alarms.Name(code);
        _values[0].Text = s.GridVolts is { } v ? Lang.T($"{v:0} V, {s.GridHz:0.0} Hz", $"{v:0} В, {s.GridHz:0.0} Гц") : Look.Watts(null);
        _values[1].Text = Look.Watts(s.AcIn); _values[2].Text = Look.Watts(s.DcIn);
        _values[3].Text = Look.Watts(s.AcOut); _values[4].Text = Look.Watts(s.DcOut);
        _eventsTitle.Foreground = Look.Text;
        DrawEvents();
        DrawSetup(s);
        foreach (var (b, on) in new[] { (_ac, s.AcOn), (_dc, s.DcOn) })
        {
            b.Content = _busy ? "…" : on == true ? Lang.T("On", "Увімкнено") : Lang.T("Off", "Вимкнено");
            b.IsEnabled = !_busy;
            b.Foreground = on == true ? (Look.Light ? Brushes.White : Brushes.Black) : Look.Text;
            b.Background = on == true ? Look.Accent : Look.Hover;
            b.BorderBrush = Look.Line;
        }
    }

    public void Toggle(Window strip)
    {
        if (IsVisible) { Setup = false; Hide(); return; }
        if ((DateTime.UtcNow - _closed).TotalMilliseconds < 300) return; // this click has just closed it
        _question.Visibility = Visibility.Collapsed;
        _error.Text = "";
        Draw();
        Show();
        UpdateLayout();
        Native.GetWindowRect(new WindowInteropHelper(strip).Handle, out var r);
        var handle = new WindowInteropHelper(this).Handle;
        var scale = Native.GetDpiForWindow(handle) / 96.0;
        void Move()
        {
            int w = (int)(ActualWidth * scale), h = (int)(ActualHeight * scale);
            var above = r.Top - h - 10;
            Native.SetWindowPos(handle, new IntPtr(-1), r.Right - w, above > 0 ? above : r.Bottom + 10, 0, 0, 0x0001);
        }
        Move();
        if (_resize != null) SizeChanged -= _resize;
        _resize = (_, _) => Move();
        SizeChanged += _resize;
        Activate();
    }

    SizeChangedEventHandler? _resize;
}

/// <summary>All events, newest first. Grows by itself while it is open.</summary>
sealed class EventsWindow : Window
{
    readonly Station _station;
    readonly StackPanel _list = new() { Margin = new Thickness(16, 8, 16, 16) };
    StationEvent? _newest;
    bool _drawn;

    public EventsWindow(Station station)
    {
        _station = station;
        Width = 460; Height = 520; MinWidth = 300; MinHeight = 200;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        Content = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        SourceInitialized += (_, _) => Native.DarkTitle(new WindowInteropHelper(this).Handle, !Look.Light);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Relabel();
    }

    public void Relabel() { Title = Lang.T("Bluetti: events", "Bluetti: події"); _drawn = false; Draw(); }

    public void Draw()
    {
        Background = Look.Panel;
        var all = _station.History.Newest(300);
        if (_drawn && all.FirstOrDefault() == _newest) return;
        _drawn = true; _newest = all.FirstOrDefault();
        _list.Children.Clear();
        foreach (var e in all)
        {
            var row = new StackPanel();
            Flyout.AddEvent(row, e);
            _list.Children.Add(new Border { Child = row, BorderBrush = Look.Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 8, 0, 8) });
        }
    }
}

static partial class Native
{
    [StructLayout(LayoutKind.Sequential)] public record struct Rect(int Left, int Top, int Right, int Bottom);
    public delegate void WinEventProc(IntPtr hook, uint e, IntPtr window, int obj, int child, uint thread, uint time);

    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string? cls, string? name);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? name);
    [DllImport("user32")] public static extern bool GetWindowRect(IntPtr w, out Rect r);
    [DllImport("user32")] public static extern bool IsWindowVisible(IntPtr w);
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr w, int what, ref int value, int size);
    public static void DarkTitle(IntPtr w, bool dark) { var v = dark ? 1 : 0; DwmSetWindowAttribute(w, 20, ref v, 4); }
    [DllImport("user32")] public static extern bool ShowWindow(IntPtr w, int how);
    [DllImport("user32")] public static extern bool SetWindowPos(IntPtr w, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32")] public static extern uint GetDpiForWindow(IntPtr w);
    [DllImport("user32")] public static extern IntPtr GetWindowLongPtr(IntPtr w, int i);
    [DllImport("user32")] public static extern IntPtr SetWindowLongPtr(IntPtr w, int i, IntPtr v);
    [DllImport("user32")] public static extern IntPtr GetWindow(IntPtr w, uint cmd);
    [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr w);
    [DllImport("user32")] public static extern IntPtr SetWinEventHook(uint a, uint b, IntPtr m, WinEventProc p, uint pid, uint tid, uint flags);
    [DllImport("user32")] static extern IntPtr MonitorFromWindow(IntPtr w, uint flags);
    [DllImport("user32")] static extern bool GetMonitorInfo(IntPtr m, ref MonitorInfo i);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr w, char[] name, int max);
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

    /// <summary>Is <paramref name="a"/> higher in the stack of windows than <paramref name="b"/>?</summary>
    public static bool IsAbove(IntPtr a, IntPtr b)
    {
        for (var w = GetWindow(b, 3); w != IntPtr.Zero; w = GetWindow(w, 3)) if (w == a) return true;
        return false;
    }

    public static bool FullScreen(IntPtr bar)
    {
        var w = GetForegroundWindow();
        if (w == IntPtr.Zero || w == bar) return false;
        var name = new char[64];
        var cls = new string(name, 0, GetClassName(w, name, 64));
        if (cls is "Progman" or "WorkerW" || cls.StartsWith("Windows.UI.") || cls.StartsWith("XamlExplorer")) return false;
        var monitor = MonitorFromWindow(w, 2);
        if (monitor != MonitorFromWindow(bar, 2)) return false;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(monitor, ref info) && GetWindowRect(w, out var r) &&
            r.Left <= info.Monitor.Left && r.Top <= info.Monitor.Top && r.Right >= info.Monitor.Right && r.Bottom >= info.Monitor.Bottom;
    }
}
