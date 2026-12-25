using ClearDrive.App.Dialogs;

namespace ClearDrive.App.Views;

/// <summary>
/// Tools that go through supported Windows / Docker / WSL tools. Nothing here deletes
/// files directly: every action is explained, confirmed, and handled by the owning tool.
/// </summary>
public partial class ToolsView : UserControl, INavigable
{
    private bool _firstLoad;

    // Restore points
    private TextBlock _restoreLatest = null!;
    private TextBlock _restoreStatus = null!;
    private Button _restoreCreate = null!;
    private Button _restoreRefresh = null!;
    private bool _restoreBusy;

    // WSL
    private StackPanel _wslList = null!;
    private TextBlock _wslStatus = null!;
    private Button _wslRefresh = null!;
    private bool _wslBusy;

    // Docker
    private StackPanel _dockerBody = null!;
    private TextBlock _dockerStatus = null!;
    private Button _dockerRefresh = null!;
    private bool _dockerBusy;

    // Windows Installer cache
    private TextBlock _msiSummary = null!;
    private TextBlock _msiBreakdown = null!;
    private StackPanel _msiList = null!;
    private StackPanel _msiBackups = null!;
    private Button _msiScan = null!;
    private Button _msiMove = null!;
    private Button _msiOpenBackup = null!;
    private Button _msiShowInUse = null!;
    private TextBlock _msiStatus = null!;
    private readonly List<(InstallerPackage Package, CheckBox Box)> _msiPicked = new();
    private bool _msiBusy;
    private bool _msiInUseShown;

    // Minecraft / Prism
    private StackPanel _mcList = null!;
    private Button _mcScan = null!;
    private bool _mcBusy;

    // Automation
    private TextBlock _weeklyStatus = null!;
    private Button _weeklyButton = null!;
    private TextBlock _watcherStatus = null!;
    private Button _watcherButton = null!;
    private TextBlock _autoNote = null!;
    private bool _autoBusy;

    public ToolsView()
    {
        InitializeComponent();
        BuildCards();
        Loaded += async (_, _) =>
        {
            if (_firstLoad) return;
            _firstLoad = true;
            await RefreshRestoreAsync(userAsked: false);
            _ = LoadWslAsync();
            _ = LoadDockerAsync();
            _ = LoadMinecraftAsync();
            _ = RefreshAutomationAsync();
        };
    }

    public void OnNavigated(object? arg) { }

    // ───────────────────────── shared helpers ─────────────────────────

    private static Style R(string key) => (Style)Application.Current.FindResource(key);

    private static TextBlock Caption(string text = "") => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = Ui.Res("TextMuted"),
        TextWrapping = TextWrapping.Wrap,
        LineHeight = 17,
    };

    private static Border Pill(string text, Brush fg, Brush bg) => new()
    {
        CornerRadius = new CornerRadius(5),
        Padding = new Thickness(6, 1, 6, 1),
        Background = bg,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = fg },
    };

    private static string CleanMessage(string? msg)
    {
        msg = (msg ?? "").Trim();
        if (msg.StartsWith("ERR:", StringComparison.OrdinalIgnoreCase)) msg = msg[4..].Trim();
        return msg.Length == 0 ? "No details came back from Windows." : msg;
    }

    private static string Short(string text, int max)
    {
        text = (text ?? "").Trim();
        return text.Length <= max ? text : text[..max].TrimEnd() + "…";
    }

    /// <summary>Adds a titled card to a column and returns the panel where its body goes.</summary>
    private StackPanel AddCard(StackPanel host, string glyph, string overline, string title, string desc)
    {
        var card = new Border
        {
            Style = R("Card"),
            Padding = new Thickness(20, 18, 20, 18),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var stack = new StackPanel();

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        head.Children.Add(new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(9),
            Background = Ui.Res("Surface2"),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 0, 12, 0),
            Child = new TextBlock { Text = glyph, Style = R("Glyph"), FontSize = 15, Foreground = Ui.Res("Accent") },
        });

        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = overline, Style = R("Overline") });
        titles.Children.Add(new TextBlock { Text = title, Style = R("CardTitle"), Margin = new Thickness(0, 2, 0, 0) });
        titles.Children.Add(new TextBlock { Text = desc, Style = R("BodyMuted"), Margin = new Thickness(0, 4, 0, 0) });
        Grid.SetColumn(titles, 1);
        head.Children.Add(titles);

        stack.Children.Add(head);
        card.Child = stack;
        host.Children.Add(card);

        var body = new StackPanel { Margin = new Thickness(46, 12, 0, 0) };
        stack.Children.Add(body);
        return body;
    }

    private void BuildCards()
    {
        BuildRestoreCard();
        BuildWslCard();
        BuildDockerCard();
        BuildMsiCard();
        BuildMinecraftCard();
        BuildAutomationCard();
    }

    // ───────────────────────── Restore points ─────────────────────────

    private void BuildRestoreCard()
    {
        var body = AddCard(LeftCol, "\uE777", "PROTECTION", "Create a restore point",
            "A System Restore snapshot lets you roll back system files and settings if something breaks after an Extreme cleanup. " +
            "ClearDrive offers one automatically whenever Extreme items are selected; you can also take one here at any time.");

        _restoreLatest = Caption("Latest restore point: not checked yet.");
        body.Children.Add(_restoreLatest);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        _restoreCreate = new Button { Style = R("AccentSubtleButton"), Content = "Create restore point" };
        _restoreCreate.Click += async (_, _) => await CreateRestoreAsync();
        row.Children.Add(_restoreCreate);
        _restoreRefresh = new Button { Style = R("SmallButton"), Content = "Check latest", Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _restoreRefresh.Click += async (_, _) => await RefreshRestoreAsync(userAsked: true);
        row.Children.Add(_restoreRefresh);
        body.Children.Add(row);

        _restoreStatus = Caption();
        _restoreStatus.Margin = new Thickness(0, 10, 0, 0);
        _restoreStatus.Visibility = Visibility.Collapsed;
        body.Children.Add(_restoreStatus);
    }

    private async Task RefreshRestoreAsync(bool userAsked)
    {
        if (!userAsked && !Env.IsAdmin)
        {
            // Reading the restore point list can need administrator rights; never trigger a UAC prompt on page load.
            _restoreLatest.Text = "Latest restore point: press Check latest to look it up (Windows may ask for administrator permission).";
            return;
        }
        _restoreRefresh.IsEnabled = false;
        _restoreLatest.Text = "Latest restore point: checking…";
        try
        {
            string? latest = await Task.Run(() => RestorePointTool.Latest());
            _restoreLatest.Text = latest == null
                ? "Latest restore point: none found (System Protection may be turned off for this drive)."
                : $"Latest restore point: {latest}";
        }
        catch
        {
            _restoreLatest.Text = "Latest restore point: could not be read on this system.";
        }
        finally
        {
            _restoreRefresh.IsEnabled = true;
        }
    }

    private async Task CreateRestoreAsync()
    {
        if (_restoreBusy) return;
        var owner = Window.GetWindow(this);
        bool go = MessageDialog.Confirm(owner, "Create a restore point now?",
            "Windows will create a System Restore snapshot of system files and settings on " + Env.SystemDriveRoot + ". " +
            "This can take a minute, needs administrator permission, and Windows may refuse if a restore point was already made in the last 24 hours.\n\n" +
            "Restore points cover system files and settings, not your personal documents.",
            "Create it", "Cancel");
        if (!go) return;

        _restoreBusy = true;
        _restoreCreate.IsEnabled = false;
        _restoreRefresh.IsEnabled = false;
        _restoreStatus.Visibility = Visibility.Visible;
        _restoreStatus.Foreground = Ui.Res("TextMuted");
        _restoreStatus.Text = "Creating the restore point… Windows may be asking for administrator permission.";
        try
        {
            var (created, message) = await Task.Run(() => RestorePointTool.Create("ClearDrive: manual restore point"));
            message = CleanMessage(message);
            _restoreStatus.Foreground = Ui.Res(created ? "Success" : "Warn");
            _restoreStatus.Text = created ? "Restore point created. " + message : "Not created: " + message;
        }
        catch (Exception ex)
        {
            _restoreStatus.Foreground = Ui.Res("Danger");
            _restoreStatus.Text = "Not created: " + ex.Message;
        }
        finally
        {
            _restoreBusy = false;
            _restoreCreate.IsEnabled = true;
            _restoreRefresh.IsEnabled = true;
        }
        await RefreshRestoreAsync(userAsked: true);
    }

    // ───────────────────────── WSL ─────────────────────────

    private void BuildWslCard()
    {
        var body = AddCard(LeftCol, "\uE756", "WSL", "Compact WSL virtual disks",
            "WSL keeps each Linux distribution in an ext4.vhdx file that only grows. Compacting gives back space that Linux has already deleted. " +
            "ClearDrive shuts WSL down, attaches the disk read-only and asks diskpart to compact it — it never deletes anything inside your Linux files.");

        _wslList = new StackPanel();
        body.Children.Add(_wslList);

        _wslRefresh = new Button { Style = R("SmallButton"), Content = "Refresh list", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        _wslRefresh.Click += async (_, _) => await LoadWslAsync();
        body.Children.Add(_wslRefresh);

        _wslStatus = Caption();
        _wslStatus.Margin = new Thickness(0, 10, 0, 0);
        _wslStatus.Visibility = Visibility.Collapsed;
        body.Children.Add(_wslStatus);
    }

    private async Task LoadWslAsync()
    {
        if (_wslBusy) return;
        _wslBusy = true;
        _wslRefresh.IsEnabled = false;
        _wslList.Children.Clear();
        _wslList.Children.Add(Caption("Looking for WSL distributions…"));
        try
        {
            var list = await Task.Run(() => WslTool.List());
            _wslList.Children.Clear();
            if (list.Count == 0)
            {
                _wslList.Children.Add(Caption("No WSL distributions found on this PC. If you use WSL, install a distribution and press Refresh list."));
                return;
            }
            foreach (var d in list) _wslList.Children.Add(WslRow(d));
        }
        catch (Exception ex)
        {
            _wslList.Children.Clear();
            _wslList.Children.Add(Caption("Could not list WSL distributions: " + ex.Message));
        }
        finally
        {
            _wslBusy = false;
            _wslRefresh.IsEnabled = true;
        }
    }

    private Border WslRow(WslDistro d)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
        nameRow.Children.Add(new TextBlock { Text = d.Name, FontWeight = FontWeights.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        if (d.IsDefault)
        {
            var tag = Pill("default", Ui.Res("Accent"), Ui.Res("AccentSoft"));
            tag.Margin = new Thickness(7, 0, 0, 0);
            nameRow.Children.Add(tag);
        }
        left.Children.Add(nameRow);

        string state = d.State.Length > 0 ? d.State : (d.HasVhdx ? "state unknown" : "no disk file found");
        left.Children.Add(new TextBlock
        {
            Text = d.HasVhdx ? $"{state} · ext4.vhdx" : state,
            FontSize = 11.5,
            Foreground = Ui.Res("TextFaint"),
            Margin = new Thickness(0, 1, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        g.Children.Add(left);

        var size = new TextBlock
        {
            Text = d.SizeText,
            FontWeight = FontWeights.SemiBold,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        Grid.SetColumn(size, 1);
        g.Children.Add(size);

        var compact = new Button
        {
            Style = R("SmallButton"),
            Content = "Compact",
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = d.HasVhdx,
        };
        if (!d.HasVhdx) compact.ToolTip = "No ext4.vhdx disk file was found for this distribution.";
        else compact.ToolTip = "Reclaim space Linux has already deleted inside this distribution";
        compact.Click += async (_, _) => await CompactWslAsync(d);
        Grid.SetColumn(compact, 2);
        g.Children.Add(compact);

        return new Border
        {
            Background = Ui.Res("Surface2"),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 6),
            Child = g,
        };
    }

    private async Task CompactWslAsync(WslDistro d)
    {
        if (_wslBusy) return;
        var owner = Window.GetWindow(this);
        long size = 0;
        try { if (d.HasVhdx) size = new FileInfo(d.VhdxPath).Length; } catch { }

        bool go = MessageDialog.Confirm(owner, $"Compact \"{d.Name}\"?",
            "WSL will be shut down first, so every running Linux app in every distribution stops.\n\n" +
            $"diskpart then attaches {d.VhdxPath} read-only and compacts it. The disk file is about {Format.Bytes(size)} now; how much is freed depends on how much Linux has already deleted. " +
            "This can take several minutes.\n\n" +
            "No files inside Linux are deleted. Administrator permission is required.",
            "Compact disk", "Cancel");
        if (!go) return;

        _wslBusy = true;
        _wslRefresh.IsEnabled = false;
        _wslStatus.Visibility = Visibility.Visible;
        _wslStatus.Foreground = Ui.Res("TextMuted");
        _wslStatus.Text = $"Compacting {d.Name}… WSL is shut down and diskpart is running. This can take several minutes.";
        try
        {
            var (ok, output) = await Task.Run(() => WslTool.Compact(d));
            output = CleanMessage(output);
            if (ok)
            {
                _wslStatus.Foreground = Ui.Res("Success");
                _wslStatus.Text = $"Finished compacting {d.Name}. Free space on the drive has been refreshed.";
                AppState.RaiseDriveChanged();
            }
            else
            {
                _wslStatus.Foreground = Ui.Res("Warn");
                _wslStatus.Text = "Compacting did not finish: " + Short(output, 240);
                MessageDialog.Info(owner, "Compacting did not finish", "diskpart reported:\n\n" + Short(output, 1400));
            }
        }
        catch (Exception ex)
        {
            _wslStatus.Foreground = Ui.Res("Danger");
            _wslStatus.Text = "Compacting did not finish: " + ex.Message;
        }
        finally
        {
            _wslBusy = false;
            _wslRefresh.IsEnabled = true;
        }
        await LoadWslAsync();
    }

    // ───────────────────────── Docker ─────────────────────────

    private void BuildDockerCard()
    {
        var body = AddCard(LeftCol, "\uE7B8", "DOCKER", "Review Docker disk usage",
            "Shows what Docker Desktop is storing on this PC, using docker system df. Pruning is done through Docker's own commands — " +
            "ClearDrive never touches Docker's files directly.");

        _dockerBody = new StackPanel();
        body.Children.Add(_dockerBody);

        _dockerRefresh = new Button { Style = R("SmallButton"), Content = "Refresh", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        _dockerRefresh.Click += async (_, _) => await LoadDockerAsync();
        body.Children.Add(_dockerRefresh);

        _dockerStatus = Caption();
        _dockerStatus.Margin = new Thickness(0, 10, 0, 0);
        _dockerStatus.Visibility = Visibility.Collapsed;
        body.Children.Add(_dockerStatus);
    }

    private async Task LoadDockerAsync()
    {
        if (_dockerBusy) return;
        _dockerBusy = true;
        _dockerRefresh.IsEnabled = false;
        _dockerBody.Children.Clear();
        _dockerBody.Children.Add(Caption("Asking Docker for its disk usage…"));
        try
        {
            var usage = await Task.Run(() => DockerTool.GetUsage());
            _dockerBody.Children.Clear();
            if (!usage.Available)
            {
                _dockerBody.Children.Add(Caption(Short(usage.Message, 240)));
                return;
            }
            _dockerBody.Children.Add(DockerTable(usage));

            var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            buttons.Children.Add(PruneButton("Clear build cache", "builder",
                "Remove the Docker build cache? Cached build layers are deleted. Images and containers are kept, but the next builds will be slower."));
            buttons.Children.Add(PruneButton("Remove unused images", "images",
                "Remove unused Docker images? Every image that no existing container uses is removed — including images you tagged yourself, not just dangling ones. You will have to pull or rebuild them before using them again."));
            buttons.Children.Add(PruneButton("Prune unused", "system",
                "Prune unused Docker data? Docker removes stopped containers, unused networks, dangling images and the build cache. Running containers and tagged images not covered by this command are kept."));
            buttons.Children.Add(PruneButton("Remove unused volumes", "volumes",
                "Remove unused Docker volumes? Every volume that no container uses is deleted permanently, together with the data stored in it (for example database files). This cannot be undone."));
            _dockerBody.Children.Add(buttons);
        }
        catch (Exception ex)
        {
            _dockerBody.Children.Clear();
            _dockerBody.Children.Add(Caption("Could not ask Docker: " + ex.Message));
        }
        finally
        {
            _dockerBusy = false;
            _dockerRefresh.IsEnabled = true;
        }
    }

    private static Border DockerTable(DockerUsage usage)
    {
        var stack = new StackPanel();
        stack.Children.Add(DockerLine("TYPE", "TOTAL", "ACTIVE", "SIZE", "RECLAIMABLE", header: true));
        foreach (var r in usage.Rows) stack.Children.Add(DockerLine(r.Type, r.TotalCount, r.Active, r.Size, StripPct(r.Reclaimable), header: false));
        return new Border
        {
            Background = Ui.Res("Surface2"),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 6, 12, 8),
            Child = stack,
        };
    }

    private static string StripPct(string s)
    {
        s = (s ?? "").Trim();
        int i = s.IndexOf(" (", StringComparison.Ordinal);
        return i > 0 ? s[..i] : s;
    }

    private static Grid DockerLine(string type, string total, string active, string size, string reclaim, bool header)
    {
        var g = new Grid { Margin = new Thickness(0, header ? 3 : 4, 0, header ? 3 : 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });

        void Add(string text, int col, bool right)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = header ? 10.5 : 12,
                FontWeight = header ? FontWeights.SemiBold : (col == 4 ? FontWeights.SemiBold : FontWeights.Normal),
                Foreground = Ui.Res(header ? "TextFaint" : (col == 4 ? "Text" : "TextMuted")),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = right ? TextAlignment.Right : TextAlignment.Left,
                ToolTip = header ? null : text,
            };
            Grid.SetColumn(tb, col);
            g.Children.Add(tb);
        }

        Add(type, 0, false);
        Add(total, 1, true);
        Add(active, 2, true);
        Add(size, 3, true);
        Add(reclaim, 4, true);
        return g;
    }

    private Button PruneButton(string label, string kind, string confirmBody)
    {
        var b = new Button { Style = R("SmallButton"), Content = label, Margin = new Thickness(0, 0, 6, 6) };
        b.Click += async (_, _) => await PruneAsync(kind, label, confirmBody);
        return b;
    }

    private async Task PruneAsync(string kind, string label, string confirmBody)
    {
        if (_dockerBusy) return;
        var owner = Window.GetWindow(this);
        bool go = MessageDialog.Confirm(owner, label + "?", confirmBody + "\n\nDocker performs the cleanup itself; ClearDrive only runs the Docker command.", "Run it", "Cancel");
        if (!go) return;

        _dockerBusy = true;
        _dockerRefresh.IsEnabled = false;
        _dockerStatus.Visibility = Visibility.Visible;
        _dockerStatus.Foreground = Ui.Res("TextMuted");
        _dockerStatus.Text = "Docker is working… large cleanups can take a few minutes.";
        try
        {
            var (ok, output) = await Task.Run(() => DockerTool.RunPrune(kind));
            output = CleanMessage(output);
            if (ok)
            {
                _dockerStatus.Foreground = Ui.Res("Success");
                _dockerStatus.Text = "Done. " + Short(output.Replace("\r", "").Replace("\n", " · "), 200);
                AppState.RaiseDriveChanged();
            }
            else
            {
                _dockerStatus.Foreground = Ui.Res("Warn");
                _dockerStatus.Text = "Docker did not finish: " + Short(output, 240);
            }
        }
        catch (Exception ex)
        {
            _dockerStatus.Foreground = Ui.Res("Danger");
            _dockerStatus.Text = "Docker did not finish: " + ex.Message;
        }
        finally
        {
            _dockerBusy = false;
            _dockerRefresh.IsEnabled = true;
        }
        // LoadDockerAsync leaves the status line alone, so the result stays visible above the refreshed table.
        await LoadDockerAsync();
    }

    // ───────────────────────── Windows Installer cache ─────────────────────────

    private void BuildMsiCard()
    {
        var body = AddCard(RightCol, "\uE7C3", "WINDOWS INSTALLER", "Installer cache packages",
            "C:\\Windows\\Installer caches the .msi and .msp files Windows needs to repair, update and uninstall programs, so ClearDrive never deletes anything there. " +
            "It reads each package's own product name and only marks a plain .msi as a candidate when that product is not installed, no registry key points at the package, it is older than 7 days and it is not open. " +
            "Ticked candidates are moved (never deleted) to a dated backup folder and can be restored from here at any time.");

        _msiSummary = Caption("Press Scan to read the installer cache and match every package to its product.");
        body.Children.Add(_msiSummary);

        _msiBreakdown = Caption();
        _msiBreakdown.Margin = new Thickness(0, 4, 0, 0);
        _msiBreakdown.Visibility = Visibility.Collapsed;
        body.Children.Add(_msiBreakdown);

        _msiList = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        body.Children.Add(_msiList);

        var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        _msiScan = new Button { Style = R("AccentSubtleButton"), Content = "Scan installer cache", Margin = new Thickness(0, 0, 6, 6) };
        _msiScan.Click += async (_, _) => await ScanInstallerAsync();
        row.Children.Add(_msiScan);

        _msiMove = new Button { Style = R("PrimaryButton"), Content = "Move ticked to backup", Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 6, 6) };
        _msiMove.Click += async (_, _) => await MovePickedAsync();
        row.Children.Add(_msiMove);

        _msiOpenBackup = new Button { Style = R("GhostButton"), Content = "Open backup folder", Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 6, 6) };
        _msiOpenBackup.Click += (_, _) =>
        {
            string dir = InstallerCacheTool.BackupRoot;
            if (Directory.Exists(dir)) Env.OpenFolder(dir);
            else SetStatus("There are no backups yet — nothing has been moved.", "TextMuted");
        };
        row.Children.Add(_msiOpenBackup);
        body.Children.Add(row);

        _msiStatus = Caption();
        _msiStatus.Margin = new Thickness(0, 6, 0, 0);
        _msiStatus.Visibility = Visibility.Collapsed;
        body.Children.Add(_msiStatus);

        _msiBackups = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        body.Children.Add(_msiBackups);
        RefreshBackups();
    }

    private void SetStatus(string text, string brushKey)
    {
        _msiStatus.Visibility = Visibility.Visible;
        _msiStatus.Foreground = Ui.Res(brushKey);
        _msiStatus.Text = text;
    }

    private async Task ScanInstallerAsync()
    {
        if (_msiBusy) return;
        _msiBusy = true;
        _msiScan.IsEnabled = false;
        _msiMove.Visibility = Visibility.Collapsed;
        _msiList.Children.Clear();
        _msiBreakdown.Visibility = Visibility.Collapsed;
        _msiPicked.Clear();
        _msiSummary.Text = "Reading package names and checking installed products…";
        try
        {
            var scan = await Task.Run(() => InstallerCacheTool.Scan());
            ApplyInstallerScan(scan);
        }
        catch (Exception ex)
        {
            _msiSummary.Text = "Could not read the installer cache: " + ex.Message;
        }
        finally
        {
            _msiBusy = false;
            _msiScan.IsEnabled = true;
            UpdateMsiTally();
        }
    }

    private void ApplyInstallerScan(InstallerScan scan)
    {
        _msiPicked.Clear();
        _msiInUseShown = false;
        _msiList.Children.Clear();
        _msiShowInUse = null!;

        if (scan.TotalFiles == 0)
        {
            _msiSummary.Text = $"No .msi or .msp packages were found in {InstallerCacheTool.InstallerDir}.";
            _msiBreakdown.Visibility = Visibility.Collapsed;
            return;
        }

        int candidates = scan.Candidates.Count;
        _msiSummary.Text = candidates == 0
            ? $"{scan.TotalFiles} packages ({Format.Bytes(scan.TotalBytes)}) checked — every one is in use, part of Office, too recent or unreadable. Nothing looks unreferenced, so there is nothing to move."
            : $"{scan.TotalFiles} packages ({Format.Bytes(scan.TotalBytes)}) checked — {candidates} package{(candidates == 1 ? " has" : "s have")} no installed product and no reference in Windows ({Format.Bytes(scan.CandidateBytes)}). " +
              "Nothing is ticked until you tick it.";

        // What is kept, in plain counts with sizes.
        var parts = new List<string>();
        void Add(InstallerStatus s, string label, string when)
        {
            int n = scan.Count(s);
            if (n > 0) parts.Add($"{n} {label} ({Format.Bytes(scan.Bytes(s))}" + (when.Length > 0 ? $" — {when}" : "") + ")");
        }
        Add(InstallerStatus.InUse, scan.Count(InstallerStatus.InUse) == 1 ? "in use" : "in use", "installed, registered or pointed to by Windows");
        Add(InstallerStatus.OfficeCache, "Office cache", "Office repairs itself from these");
        Add(InstallerStatus.Orphan, "unreferenced", "candidates below");
        Add(InstallerStatus.Recent, "changed in the last 7 days", "an install may still be using them");
        Add(InstallerStatus.Locked, "open right now", "Windows is using them");
        Add(InstallerStatus.Unknown, "could not be identified", "patches or unreadable packages, left alone");
        _msiBreakdown.Text = string.Join(" · ", parts);
        _msiBreakdown.Visibility = Visibility.Visible;

        // Candidate rows (with check boxes, all unticked).
        foreach (var p in scan.Candidates)
        {
            var box = new CheckBox { Style = R("Check"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            box.Checked += (_, _) => UpdateMsiTally();
            box.Unchecked += (_, _) => UpdateMsiTally();
            _msiPicked.Add((p, box));
            _msiList.Children.Add(InstallerRow(p, box, showReason: true));
        }

        // Everything in use, with real product names, behind a toggle so the card stays readable.
        var inUse = scan.All.Where(p => p.Status == InstallerStatus.InUse)
                            .OrderByDescending(p => p.Size).ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        if (inUse.Count > 0)
        {
            _msiShowInUse = new Button
            {
                Style = R("SmallButton"),
                Content = $"Show {inUse.Count} packages in use (kept)",
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 4, 0, 0),
            };
            var inUsePanel = new StackPanel { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
            foreach (var p in inUse) inUsePanel.Children.Add(InstallerRow(p, null, showReason: false));
            _msiShowInUse.Click += (_, _) =>
            {
                _msiInUseShown = !_msiInUseShown;
                inUsePanel.Visibility = _msiInUseShown ? Visibility.Visible : Visibility.Collapsed;
                _msiShowInUse.Content = _msiInUseShown
                    ? $"Hide {inUse.Count} packages in use"
                    : $"Show {inUse.Count} packages in use (kept)";
            };
            _msiList.Children.Add(_msiShowInUse);
            _msiList.Children.Add(inUsePanel);
        }

        RefreshBackups();
    }

    private Border InstallerRow(InstallerPackage p, CheckBox? box, bool showReason)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (box != null) g.Children.Add(box);

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var nameRow = new WrapPanel { Orientation = Orientation.Horizontal };
        nameRow.Children.Add(new TextBlock
        {
            Text = p.DisplayName,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Ui.Res("Text"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var (fg, bg) = p.Status switch
        {
            InstallerStatus.Orphan => ("Warn", "WarnSoft"),
            InstallerStatus.InUse => ("Success", "SuccessSoft"),
            InstallerStatus.OfficeCache => ("TextMuted", "Surface3"),
            _ => ("TextMuted", "Surface3"),
        };
        var pill = Pill(p.StatusText, Ui.Res(fg), Ui.Res(bg));
        pill.Margin = new Thickness(7, 0, 0, 0);
        nameRow.Children.Add(pill);
        left.Children.Add(nameRow);

        left.Children.Add(new TextBlock
        {
            Text = p.SubTitle,
            FontSize = 11.5,
            Foreground = Ui.Res("TextFaint"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 1, 0, 0),
            ToolTip = p.Path,
        });
        if (showReason && p.Reason.Length > 0)
            left.Children.Add(new TextBlock
            {
                Text = p.Reason,
                FontSize = 11.5,
                Foreground = Ui.Res("TextMuted"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 1, 0, 0),
            });
        Grid.SetColumn(left, 1);
        g.Children.Add(left);

        var size = new TextBlock { Text = p.SizeText, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 60, TextAlignment = TextAlignment.Right };
        Grid.SetColumn(size, 2);
        g.Children.Add(size);

        return new Border
        {
            Background = Ui.Res("Surface2"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 4),
            ToolTip = p.Path,
            Child = g,
        };
    }

    private void UpdateMsiTally()
    {
        int count = 0;
        long bytes = 0;
        foreach (var (p, box) in _msiPicked)
            if (box.IsChecked == true) { count++; bytes += p.Size; }
        _msiMove.Content = count == 0 ? "Move ticked to backup" : $"Move {count} ticked to backup · {Format.Bytes(bytes)}";
        _msiMove.Visibility = _msiPicked.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _msiMove.IsEnabled = count > 0 && !_msiBusy;
    }

    private async Task MovePickedAsync()
    {
        if (_msiBusy) return;
        var files = _msiPicked.Where(x => x.Box.IsChecked == true).Select(x => x.Package).ToList();
        if (files.Count == 0) return;
        var owner = Window.GetWindow(this);
        long bytes = files.Sum(f => f.Size);
        string names = files.Count <= 5
            ? string.Join("\n", files.Select(f => "  • " + f.DisplayName + (f.DisplayName != f.FileName ? $" ({f.FileName})" : "")))
            : string.Join("\n", files.Take(5).Select(f => "  • " + f.DisplayName)) + $"\n  …and {files.Count - 5} more";

        bool go = MessageDialog.Confirm(owner, $"Move {files.Count} package{(files.Count == 1 ? "" : "s")} to the backup folder?",
            $"ClearDrive will move {files.Count} file{(files.Count == 1 ? "" : "s")} ({Format.Bytes(bytes)}) out of {InstallerCacheTool.InstallerDir} into a dated folder inside ClearDrive's own data folder:\n\n{names}\n\n" +
            "Nothing is deleted — every file can be moved back with Restore in this card.\n\n" +
            "Windows will ask for administrator permission. Do not do this while installing, updating or uninstalling software. " +
            "If a program's repair or uninstall later asks for one of these files, restore it from here first.",
            "Move to backup", "Cancel");
        if (!go) return;

        _msiBusy = true;
        _msiScan.IsEnabled = false;
        _msiMove.IsEnabled = false;
        SetStatus("Moving files… Windows may be asking for administrator permission.", "TextMuted");
        try
        {
            var (moved, movedBytes, dir, message) = await Task.Run(() => InstallerCacheTool.MoveToBackup(files));
            if (moved > 0)
            {
                SetStatus($"Moved {moved} of {files.Count} package{(files.Count == 1 ? "" : "s")} ({Format.Bytes(movedBytes)}) to {dir}. Restore them from the list below whenever you need them.", "Success");
                AppState.RaiseDriveChanged();
            }
            else if (message.Contains("cancelled", StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("Administrator permission was cancelled. Nothing was moved.", "Warn");
            }
            else
            {
                SetStatus("No files were moved: " + CleanMessage(message), "Warn");
            }
            var scan = await Task.Run(() => InstallerCacheTool.Scan());
            ApplyInstallerScan(scan);
        }
        catch (Exception ex)
        {
            SetStatus("No files were moved: " + ex.Message, "Danger");
        }
        finally
        {
            _msiBusy = false;
            _msiScan.IsEnabled = true;
            UpdateMsiTally();
        }
    }

    // ───────────────────────── installer backup sessions ─────────────────────────

    private void RefreshBackups()
    {
        _msiBackups.Children.Clear();
        List<InstallerBackupSession> sessions;
        try { sessions = InstallerCacheTool.ListBackups(); }
        catch { sessions = new List<InstallerBackupSession>(); }

        _msiOpenBackup.Visibility = sessions.Count > 0 || Directory.Exists(InstallerCacheTool.BackupRoot) ? Visibility.Visible : Visibility.Collapsed;
        if (sessions.Count == 0) return;

        var overline = new TextBlock
        {
            Text = "BACKUPS — RESTORE AT ANY TIME",
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Ui.Res("TextFaint"),
            Margin = new Thickness(0, 4, 0, 6),
        };
        _msiBackups.Children.Add(overline);

        foreach (var s in sessions) _msiBackups.Children.Add(BackupRow(s));
    }

    private Border BackupRow(InstallerBackupSession s)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        left.Children.Add(new TextBlock { Text = s.Title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = s.Dir });
        string sub = $"{s.Count} package{(s.Count == 1 ? "" : "s")} · {s.SizeText} · moved {s.WhenText}";
        left.Children.Add(new TextBlock { Text = sub, FontSize = 11.5, Foreground = Ui.Res("TextFaint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
        var names = string.Join(", ", s.Files.Take(4).Select(f => string.IsNullOrWhiteSpace(f.ProductName) ? f.FileName : f.ProductName));
        if (s.Files.Count > 4) names += $", +{s.Files.Count - 4} more";
        left.Children.Add(new TextBlock { Text = names, FontSize = 11.5, Foreground = Ui.Res("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
        g.Children.Add(left);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var restore = new Button { Style = R("SmallButton"), Content = "Restore", Margin = new Thickness(0, 0, 6, 0), ToolTip = "Move these packages back to C:\\Windows\\Installer (asks for administrator permission)" };
        restore.Click += async (_, _) => await RestoreBackupAsync(s);
        buttons.Children.Add(restore);
        var open = new Button { Style = R("SmallButton"), Content = "\uE838", FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), ToolTip = "Open this backup folder in Explorer" };
        open.Click += (_, _) => { if (Directory.Exists(s.Dir)) Env.OpenFolder(s.Dir); };
        buttons.Children.Add(open);
        Grid.SetColumn(buttons, 1);
        g.Children.Add(buttons);

        return new Border
        {
            Background = Ui.Res("Surface2"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 4),
            Child = g,
        };
    }

    private async Task RestoreBackupAsync(InstallerBackupSession session)
    {
        if (_msiBusy) return;
        var owner = Window.GetWindow(this);
        bool go = MessageDialog.Confirm(owner, $"Move {session.Count} package{(session.Count == 1 ? "" : "s")} back to {InstallerCacheTool.InstallerDir}?",
            $"This moves {session.Count} file{(session.Count == 1 ? "" : "s")} ({session.SizeText}) from the backup folder back into {InstallerCacheTool.InstallerDir}. " +
            "Packages are moved, never deleted. Windows will ask for administrator permission.",
            "Restore", "Cancel");
        if (!go) return;

        _msiBusy = true;
        _msiScan.IsEnabled = false;
        _msiMove.IsEnabled = false;
        SetStatus("Restoring files… Windows may be asking for administrator permission.", "TextMuted");
        try
        {
            var (restored, message) = await Task.Run(() => InstallerCacheTool.RestoreBackup(session));
            if (message.Contains("cancelled", StringComparison.OrdinalIgnoreCase))
                SetStatus("Administrator permission was cancelled. Nothing was restored.", "Warn");
            else if (restored > 0)
            {
                SetStatus($"Restored {restored} file{(restored == 1 ? "" : "s")} to {InstallerCacheTool.InstallerDir}.", "Success");
                AppState.RaiseDriveChanged();
            }
            else
                SetStatus(message, "TextMuted");
            var scan = await Task.Run(() => InstallerCacheTool.Scan());
            ApplyInstallerScan(scan);
        }
        catch (Exception ex)
        {
            SetStatus("Nothing was restored: " + ex.Message, "Danger");
        }
        finally
        {
            _msiBusy = false;
            _msiScan.IsEnabled = true;
            UpdateMsiTally();
        }
    }

    // ───────────────────────── Minecraft / Prism ─────────────────────────

    private void BuildMinecraftCard()
    {
        var body = AddCard(RightCol, "\uE7FC", "GAME INSTANCES", "Minecraft / Prism instances",
            "Lists Prism Launcher, MultiMC and PolyMC instances with their real size on disk, how many worlds (saves) each one has and when it was last played. " +
            "ClearDrive does not delete instances — open the folder and manage them in your launcher.");

        _mcList = new StackPanel();
        body.Children.Add(_mcList);

        _mcScan = new Button { Style = R("SmallButton"), Content = "Scan instances", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        _mcScan.Click += async (_, _) => await LoadMinecraftAsync();
        body.Children.Add(_mcScan);
    }

    private async Task LoadMinecraftAsync()
    {
        if (_mcBusy) return;
        _mcBusy = true;
        _mcScan.IsEnabled = false;
        _mcList.Children.Clear();
        _mcList.Children.Add(Caption("Measuring instances…"));
        try
        {
            var list = await Task.Run(() => MinecraftTool.List());
            _mcList.Children.Clear();
            if (list.Count == 0)
            {
                _mcList.Children.Add(Caption("No Prism Launcher, MultiMC or PolyMC instances found in %APPDATA%."));
                return;
            }
            foreach (var i in list) _mcList.Children.Add(McRow(i));
        }
        catch (Exception ex)
        {
            _mcList.Children.Clear();
            _mcList.Children.Add(Caption("Could not read instances: " + ex.Message));
        }
        finally
        {
            _mcBusy = false;
            _mcScan.IsEnabled = true;
        }
    }

    private Border McRow(GameInstance i)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
        nameRow.Children.Add(new TextBlock { Text = i.Name, FontWeight = FontWeights.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        if (i.IsNewest)
        {
            var tag = Pill("most recent", Ui.Res("Success"), Ui.Res("SuccessSoft"));
            tag.Margin = new Thickness(7, 0, 0, 0);
            nameRow.Children.Add(tag);
        }
        left.Children.Add(nameRow);

        left.Children.Add(new TextBlock
        {
            Text = $"{i.Launcher} · last played {i.LastPlayedText}",
            FontSize = 11.5,
            Foreground = Ui.Res("TextFaint"),
            Margin = new Thickness(0, 1, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        });
        left.Children.Add(new TextBlock
        {
            Text = $"{i.WorldsText} · {i.Mods} mod{(i.Mods == 1 ? "" : "s")}",
            FontSize = 11.5,
            FontWeight = i.HasSaves ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = Ui.Res(i.HasSaves ? "Warn" : "TextFaint"),
            Margin = new Thickness(0, 2, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            ToolTip = i.HasSaves ? "Worlds are your saved games — they are never deleted by ClearDrive" : null,
            Opacity = i.HasSaves ? 0.95 : 1,
        });
        g.Children.Add(left);

        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(new TextBlock { Text = i.SizeText, FontWeight = FontWeights.SemiBold, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Right });
        var open = new Button { Style = R("SmallButton"), Content = "Open folder", Margin = new Thickness(0, 5, 0, 0), ToolTip = i.Path };
        open.Click += (_, _) => { if (Directory.Exists(i.Path)) Env.OpenFolder(i.Path); };
        right.Children.Add(open);
        Grid.SetColumn(right, 1);
        g.Children.Add(right);

        return new Border
        {
            Background = Ui.Res("Surface2"),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 6),
            Child = g,
        };
    }

    // ───────────────────────── Automation ─────────────────────────

    private void BuildAutomationCard()
    {
        var body = AddCard(RightCol, "\uE823", "AUTOMATION", "Scheduled tasks & low-space watcher",
            "Optional, off unless you install it, and removable here at any time. The weekly task runs Safe-tier cleanup only " +
            "(the same as ClearDrive --clean --tier 1 --yes). The watcher sits in the notification area from sign-in and warns once a day " +
            "when free space drops below the threshold set in Settings. Nothing runs unless you install it.");

        body.Children.Add(AutoRow("Weekly Safe cleanup", "Sundays at 03:00 · Safe tier only, never Deep or Extreme", out _weeklyStatus, out _weeklyButton));
        body.Children.Add(AutoRow("Low-space watcher", "Starts at sign-in · one reminder per day below your threshold", out _watcherStatus, out _watcherButton));
        _weeklyButton.Click += async (_, _) => await ToggleTaskAsync(weekly: true);
        _watcherButton.Click += async (_, _) => await ToggleTaskAsync(weekly: false);

        _autoNote = Caption("Status refreshes when Windows finishes registering a task. Tasks are created with schtasks and may ask for administrator permission.");
        _autoNote.Margin = new Thickness(0, 4, 0, 0);
        body.Children.Add(_autoNote);

        var refresh = new Button { Style = R("SmallButton"), Content = "Refresh status", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        refresh.Click += async (_, _) => await RefreshAutomationAsync();
        body.Children.Add(refresh);
    }

    private Border AutoRow(string title, string subtitle, out TextBlock status, out Button button)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        left.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13 });
        left.Children.Add(new TextBlock { Text = subtitle, FontSize = 11.5, Foreground = Ui.Res("TextFaint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
        status = new TextBlock { Text = "Checking…", FontSize = 12, Foreground = Ui.Res("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        left.Children.Add(status);
        g.Children.Add(left);

        button = new Button { Style = R("SmallButton"), Content = "…", VerticalAlignment = VerticalAlignment.Center, MinWidth = 70, IsEnabled = false };
        Grid.SetColumn(button, 1);
        g.Children.Add(button);

        return new Border
        {
            Background = Ui.Res("Surface2"),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 6),
            Child = g,
        };
    }

    private async Task RefreshAutomationAsync()
    {
        if (_autoBusy) return;
        _autoBusy = true;
        _weeklyButton.IsEnabled = false;
        _watcherButton.IsEnabled = false;
        _weeklyStatus.Text = "Checking…";
        _watcherStatus.Text = "Checking…";
        try
        {
            var (weekly, weeklyInfo) = await Task.Run(() => Automation.QueryTask(Automation.WeeklyTaskName));
            var (watcher, _) = await Task.Run(() => Automation.QueryTask(Automation.WatcherTaskName));

            _weeklyStatus.Foreground = Ui.Res(weekly ? "Success" : "TextMuted");
            _weeklyStatus.Text = weekly ? "Installed · " + FormatTaskInfo(weeklyInfo) : "Not installed";
            _weeklyButton.Content = weekly ? "Remove" : "Install";

            _watcherStatus.Foreground = Ui.Res(watcher ? "Success" : "TextMuted");
            _watcherStatus.Text = watcher ? "Installed · starts when you sign in" : "Not installed";
            _watcherButton.Content = watcher ? "Remove" : "Install";
        }
        catch (Exception ex)
        {
            _weeklyStatus.Text = "Could not read task status: " + ex.Message;
        }
        finally
        {
            _autoBusy = false;
            _weeklyButton.IsEnabled = true;
            _watcherButton.IsEnabled = true;
        }
    }

    private static string FormatTaskInfo(string info)
    {
        info = (info ?? "").Trim();
        if (info.Length == 0) return "next run time unknown";
        return info.Replace("Next Run Time:", "next run").Replace("  ", " ");
    }

    private async Task ToggleTaskAsync(bool weekly)
    {
        if (_autoBusy) return;
        var owner = Window.GetWindow(this);
        string taskName = weekly ? Automation.WeeklyTaskName : Automation.WatcherTaskName;
        var (exists, _) = await Task.Run(() => Automation.QueryTask(taskName));

        if (!exists)
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            {
                MessageDialog.Info(owner, "Cannot install the task", "ClearDrive could not determine its own executable path, so it cannot register the scheduled task.");
                return;
            }

            string body = weekly
                ? $"This registers a Windows scheduled task named \"{taskName}\" that runs:\n\n\"{exe}\" --clean --tier 1 --yes\n\nEvery Sunday at 03:00. " +
                  "It only touches Safe-tier items (temp files, caches, the Recycle Bin) — the same as a Safe clean. It never scans or cleans Deep or Extreme items. " +
                  "You can remove it here at any time. Windows may ask for administrator permission."
                : $"This registers a Windows scheduled task named \"{taskName}\" that starts ClearDrive in watcher mode when you sign in:\n\n\"{exe}\" --tray\n\n" +
                  "The watcher puts an icon in the notification area, checks free space every 15 minutes and shows one reminder per day when the drive falls below the threshold from Settings " +
                  $"({AppState.Settings.TrayThresholdPercent}% free). It never deletes anything. You can remove it here at any time. Windows may ask for administrator permission.";

            if (!MessageDialog.Confirm(owner, weekly ? "Install the weekly Safe cleanup?" : "Install the low-space watcher?", body, "Install task", "Cancel")) return;

            _autoBusy = true;
            _weeklyButton.IsEnabled = false;
            _watcherButton.IsEnabled = false;
            bool started = await Task.Run(() => weekly ? Automation.InstallWeekly(exe) : Automation.InstallWatcher(exe));
            await Task.Delay(1200);
            _autoBusy = false;
            if (!started)
                MessageDialog.Info(owner, "Task not installed", "Windows did not accept the scheduled task. It may have been cancelled at the administrator prompt.");
            else
                _autoNote.Text = "If Windows asked for permission, approve it, then press Refresh status once the prompt closes.";
        }
        else
        {
            string body = weekly
                ? "The scheduled task \"ClearDrive Weekly\" will be deleted. ClearDrive will no longer clean Safe-tier items on a schedule. Nothing else is touched."
                : "The scheduled task \"ClearDrive Watcher\" will be deleted. ClearDrive will no longer start in the notification area at sign-in. Nothing else is touched.";
            if (!MessageDialog.Confirm(owner, $"Remove \"{taskName}\"?", body, "Remove task", "Cancel")) return;

            _autoBusy = true;
            _weeklyButton.IsEnabled = false;
            _watcherButton.IsEnabled = false;
            bool removed = await Task.Run(() => Automation.RemoveTask(taskName));
            await Task.Delay(1000);
            _autoBusy = false;
            if (!removed)
                MessageDialog.Info(owner, "Task not removed", "Windows did not remove the task. It may have been cancelled at the administrator prompt.");
            else
                _autoNote.Text = "If Windows asked for permission, approve it, then press Refresh status once the prompt closes.";
        }

        await RefreshAutomationAsync();
        AppState.RaiseDriveChanged();
    }
}
