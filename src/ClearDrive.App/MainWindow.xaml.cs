using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using ClearDrive.App.Views;

namespace ClearDrive.App;

public partial class MainWindow : Window
{
    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);

    public static MainWindow? Current { get; private set; }

    private readonly Dictionary<RadioButton, string> _keys = new();
    private readonly Dictionary<string, RadioButton> _nav = new();
    private readonly Dictionary<string, Func<UserControl>> _factories = new();
    private readonly Dictionary<string, UserControl> _pages = new();
    private readonly Dictionary<string, string> _titles = new()
    {
        ["overview"] = "Overview",
        ["clean"] = "Clean up",
        ["map"] = "Space map",
        ["large"] = "Large files",
        ["duplicates"] = "Duplicates",
        ["tools"] = "Tools",
        ["activity"] = "Activity",
        ["settings"] = "Settings",
    };

    private string _current = "";
    private bool _syncing;

    public MainWindow()
    {
        InitializeComponent();
        Current = this;

        _keys[NavOverview] = "overview";
        _keys[NavClean] = "clean";
        _keys[NavMap] = "map";
        _keys[NavLarge] = "large";
        _keys[NavDuplicates] = "duplicates";
        _keys[NavTools] = "tools";
        _keys[NavActivity] = "activity";
        _keys[NavSettings] = "settings";
        foreach (var (rb, key) in _keys) _nav[key] = rb;

        _factories["overview"] = () => new OverviewView();
        _factories["clean"] = () => new CleanView();
        _factories["map"] = () => new SpaceMapView();
        _factories["large"] = () => new LargeFilesView();
        _factories["duplicates"] = () => new DuplicatesView();
        _factories["tools"] = () => new ToolsView();
        _factories["activity"] = () => new ActivityView();
        _factories["settings"] = () => new SettingsView();

        AppState.DriveChanged += OnDriveChanged;
        AppState.SettingsChanged += OnSettingsChanged;
        StateChanged += (_, _) => { UpdateWindowState(); CompensateMaximizedBounds(); };
        SizeChanged += (_, _) => { if (WindowState == WindowState.Maximized) CompensateMaximizedBounds(); };
        Closed += OnClosed;

        RefreshDrive();
        Navigate("overview");
    }

    /// <summary>Shows a page by key and hands it optional context (e.g. "scan" for the Clean page).</summary>
    public void Navigate(string key, object? arg = null)
    {
        if (!_factories.ContainsKey(key)) key = "overview";
        if (!_pages.TryGetValue(key, out var page))
        {
            page = _factories[key]();
            _pages[key] = page;
        }

        _current = key;
        if (!ReferenceEquals(PageHost.Content, page)) PageHost.Content = page;

        _syncing = true;
        foreach (var (k, rb) in _nav)
            rb.IsChecked = k == key;
        _syncing = false;

        CrumbText.Text = _titles[key];
        if (page is INavigable nav) nav.OnNavigated(arg);
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing || _keys.Count == 0) return;
        if (sender is RadioButton rb && _keys.TryGetValue(rb, out var key) && key != _current)
            Navigate(key);
    }

    // ── window chrome ───────────────────────────────────────────────────
    private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        if (WindowState == WindowState.Normal)
        {
            try { DragMove(); } catch { /* released before the drag started */ }
        }
    }

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void UpdateWindowState()
    {
        bool max = WindowState == WindowState.Maximized;
        MaxGlyph.Text = max ? "\uE923" : "\uE922";
    }

    /// <summary>
    /// WindowChrome maximises a frameless window to the whole monitor, shifted by the
    /// resize-border overhang (get the window rect: -7,-7 to +7 past the far edge), so
    /// content ends up off-screen and behind the taskbar. While maximised, pull the
    /// content back inside the monitor's work area; reset the margin when restored.
    /// </summary>
    private void CompensateMaximizedBounds()
    {
        if (WindowState != WindowState.Maximized)
        {
            if (RootGrid.Margin != default) RootGrid.Margin = default;
            return;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var win)) return;
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfoW(monitor, ref info)) return;

        // GetWindowRect/MONITORINFO work in physical pixels; WPF lays out in DIPs.
        var dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice;
        double sx = dpi?.M11 ?? 1.0, sy = dpi?.M22 ?? 1.0;

        RootGrid.Margin = new Thickness(
            Math.Max(0, (info.Work.Left - win.Left) * sx),
            Math.Max(0, (info.Work.Top - win.Top) * sy),
            Math.Max(0, (win.Right - info.Work.Right) * sx),
            Math.Max(0, (win.Bottom - info.Work.Bottom) * sy));
    }

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        AppState.ToggleTheme();
        AppState.SaveSettings();
    }

    // ── sidebar drive card ──────────────────────────────────────────────
    private void OnDriveChanged()
    {
        if (Dispatcher.CheckAccess()) RefreshDrive();
        else Dispatcher.Invoke(RefreshDrive);
    }

    private void OnSettingsChanged() { /* theme brushes update themselves; nothing to redraw here */ }

    private void RefreshDrive()
    {
        try
        {
            var (total, free) = AppState.Space();
            if (total <= 0)
            {
                MiniFreeText.Text = "—";
                MiniSubText.Text = "Drive not ready";
                MiniBar.Value = 0;
                return;
            }
            double freePct = free * 100.0 / total;
            MiniFreeText.Text = $"{Format.Bytes(free)} free";
            MiniSubText.Text = $"of {Format.Bytes(total)} · {freePct:0}% free";
            MiniBar.Value = Math.Clamp(100 - freePct, 0, 100);
            MiniBar.Foreground = Ui.Res(freePct < 5 ? "Danger" : freePct < 10 ? "Warn" : "Accent");
        }
        catch
        {
            MiniFreeText.Text = "—";
            MiniSubText.Text = "";
        }
    }

    // ── tray / closing ──────────────────────────────────────────────────
    protected override void OnClosing(CancelEventArgs e)
    {
        // In tray mode the window hides to the notification area; "Exit watcher" sets App.Exiting.
        if (App.TrayMode && !App.Exiting)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        AppState.DriveChanged -= OnDriveChanged;
        AppState.SettingsChanged -= OnSettingsChanged;
        if (ReferenceEquals(Current, this)) Current = null;
    }
}
