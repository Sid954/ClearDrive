using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace ClearDrive.App.Services;

/// <summary>
/// Low-space watcher for the optional logon task (ClearDrive.exe --tray). Lives in the
/// notification area; checks free space on a timer and shows one reminder per day when
/// the drive drops below the threshold chosen in Settings. No network, nothing uploaded.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.Timer _timer;
    private bool _warnedThisSession;

    public TrayService(Action openAction, Action exitAction)
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open ClearDrive", null, (_, _) => openAction());
        menu.Items.Add("Check free space now", null, (_, _) => Check(force: true));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Exit watcher", null, (_, _) => exitAction());

        _icon = new WinForms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "ClearDrive watcher",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _icon.DoubleClick += (_, _) => openAction();

        _timer = new WinForms.Timer { Interval = 15 * 60 * 1000 };
        _timer.Tick += (_, _) => Check(force: false);
        _timer.Start();
        Check(force: true);
    }

    private static Drawing.Icon LoadIcon()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path))
            {
                var icon = Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon != null) return icon;
            }
        }
        catch { }
        return Drawing.SystemIcons.Application;
    }

    private void Check(bool force)
    {
        try
        {
            var (total, free) = AppState.Space();
            if (total <= 0) return;
            double pct = free * 100.0 / total;
            int threshold = Math.Clamp(AppState.Settings.TrayThresholdPercent, 1, 50);
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            _icon.Text = $"ClearDrive · {pct:0}% free";

            if (pct >= threshold || (_warnedThisSession && !force)) return;
            if (!force && AppState.Settings.TrayWarnedDate == today) return;

            _warnedThisSession = true;
            AppState.Settings.TrayWarnedDate = today;
            AppState.SaveSettings();
            _icon.ShowBalloonTip(8000, "Low disk space",
                $"{Env.SystemDriveRoot} has {Format.Bytes(free)} free ({pct:0}% of {Format.Bytes(total)}). Open ClearDrive to see what can be cleaned.",
                WinForms.ToolTipIcon.Warning);
        }
        catch { /* the watcher must never crash the tray process */ }
    }

    public void Dispose()
    {
        try { _timer.Stop(); _timer.Dispose(); _icon.Visible = false; _icon.Dispose(); } catch { }
    }
}
