using System.ComponentModel;
using System.Text;

namespace Sluice;

internal sealed class MainForm : Form
{
    private const int ColumnCap = 0;
    private const int ColumnBlock = 1;
    private const int ColumnApp = 2;
    private const int ColumnDown = 3;
    private const int ColumnUp = 4;
    private const int ColumnDownLimit = 5;
    private const int ColumnUpLimit = 6;
    private const int ColumnConnections = 7;

    private static readonly (string Name, long Bytes)[] Units = { ("KB/s", 1024), ("MB/s", 1024 * 1024), ("Mbit/s", 125_000) };
    private static readonly (string Name, int Days)[] Periods = { ("Today", 1), ("Last 7 days", 7), ("Last 30 days", 30), ("All time", 0) };

    private readonly string settingsFile;
    private readonly Settings settings;
    private readonly UsageStore usage;
    private readonly Engine? engine;
    private readonly string? engineProblem;

    private readonly Button masterButton = new();
    private readonly CheckBox startupBox = new();
    private readonly Label statusLabel = new();
    private readonly TabControl tabs = new();
    private readonly DataGridView appGrid = NewGrid();
    private readonly DataGridView reportGrid = NewGrid();
    private readonly Label selectedLabel = new();
    private readonly NumericUpDown downBox = NewLimitBox();
    private readonly NumericUpDown upBox = NewLimitBox();
    private readonly ComboBox unitBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
    private readonly ComboBox periodBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    private readonly ListBox peerList = new() { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
    private readonly NotifyIcon tray = new();
    private readonly System.Windows.Forms.Timer refreshTimer = new() { Interval = 1000 };

    private readonly Dictionary<string, DataGridViewRow> rows = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> added = new(StringComparer.OrdinalIgnoreCase);
    private string? selectedPath;
    private bool filling;
    private bool exiting;
    private int seconds;

    public MainForm(string dataFolder)
    {
        settingsFile = Path.Combine(dataFolder, "settings.json");
        settings = Settings.Load(settingsFile);
        usage = new UsageStore(Path.Combine(dataFolder, "usage.json"));

        try
        {
            engine = new Engine(usage);
        }
        catch (Win32Exception error)
        {
            engineProblem = error.Message;
        }

        BuildWindow();

        if (engine != null)
        {
            engine.SetRules(settings.Rules, settings.CapsOn);
            engine.Start();
        }

        refreshTimer.Tick += (_, _) => RefreshView();
        refreshTimer.Start();
        RefreshView();

        if (settings.StartWithWindows)
        {
            ApplyStartup(); // keeps the entry pointing here if the folder was moved
        }
    }

    /// <summary>Open straight into the icon by the clock.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool StartHidden { get; set; }

    protected override void OnShown(EventArgs args)
    {
        base.OnShown(args);
        if (StartHidden)
        {
            WindowState = FormWindowState.Minimized;
            Opacity = 1;
        }
    }

    /// <summary>Called when Sluice is started again while already running.</summary>
    public void Restore()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
        tray.Visible = false;
        RefreshView();
    }

    private void ApplyStartup()
    {
        try
        {
            Autostart.Apply(settings.StartWithWindows);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            MessageBox.Show(this, "Could not change the Start with Windows setting: " + error.Message, Text);
        }
    }

    // ---------------------------------------------------------------- layout

    private static DataGridView NewGrid() => new()
    {
        Dock = DockStyle.Fill,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor = SystemColors.Window,
        BorderStyle = BorderStyle.None,
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
    };

    private static NumericUpDown NewLimitBox() => new()
    {
        DecimalPlaces = 2,
        Maximum = 1_000_000,
        Minimum = 0,
        Width = 100,
        ThousandsSeparator = true,
    };

    private static DataGridViewTextBoxColumn TextColumn(string title, int width, bool number)
    {
        var column = new DataGridViewTextBoxColumn { HeaderText = title, Width = width, ReadOnly = true };
        if (number)
        {
            column.ValueType = typeof(long);
            column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        }
        return column;
    }

    private void BuildWindow()
    {
        SuspendLayout();
        Text = "Guyanonymous' Sluice";
        Font = new Font("Segoe UI", 9f);
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1060, 640);
        MinimumSize = new Size(900, 520);
        StartPosition = FormStartPosition.CenterScreen;
        Icon = LoadIcon(SystemInformation.IconSize);

        var header = new Panel { Dock = DockStyle.Top, Height = 58, Padding = new Padding(12, 10, 12, 10) };
        masterButton.Dock = DockStyle.Left;
        masterButton.Width = 160;
        masterButton.FlatStyle = FlatStyle.Flat;
        masterButton.Font = new Font("Segoe UI Semibold", 11f);
        masterButton.Click += (_, _) => ToggleMaster();
        statusLabel.Dock = DockStyle.Fill;
        statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        statusLabel.Padding = new Padding(14, 0, 0, 0);
        startupBox.Dock = DockStyle.Right;
        startupBox.AutoSize = true;
        startupBox.Text = "Start with Windows";
        startupBox.Checked = settings.StartWithWindows;
        startupBox.CheckedChanged += (_, _) =>
        {
            settings.StartWithWindows = startupBox.Checked;
            SaveSettings();
            ApplyStartup();
        };
        header.Controls.Add(statusLabel);
        header.Controls.Add(masterButton);
        header.Controls.Add(startupBox);

        tabs.Dock = DockStyle.Fill;
        tabs.TabPages.Add(BuildAppsPage());
        tabs.TabPages.Add(BuildReportPage());
        tabs.SelectedIndexChanged += (_, _) => RefreshReport();

        Controls.Add(tabs);
        Controls.Add(header);

        tray.Icon = LoadIcon(SystemInformation.SmallIconSize);
        tray.Text = "Sluice";
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Sluice", null, (_, _) => Restore());
        menu.Items.Add("All rules on / off", null, (_, _) => ToggleMaster());
        menu.Items.Add("Exit (lifts every limit and block)", null, (_, _) => Exit());
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => Restore();
        ResumeLayout(true);
    }

    private TabPage BuildAppsPage()
    {
        var page = new TabPage("Apps");
        // Read only: the click handler changes the rule, and the refresh shows the result.
        appGrid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Cap", Width = 44, ReadOnly = true });
        appGrid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Block", Width = 52, ReadOnly = true });
        appGrid.Columns.Add(TextColumn("App", 260, false));
        appGrid.Columns.Add(TextColumn("Down now", 110, true));
        appGrid.Columns.Add(TextColumn("Up now", 170, true));
        appGrid.Columns.Add(TextColumn("Download limit", 120, true));
        appGrid.Columns.Add(TextColumn("Upload limit", 120, true));
        appGrid.Columns.Add(TextColumn("Connections", 90, true));
        appGrid.Columns[ColumnApp].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        appGrid.CellFormatting += FormatAppCell;
        // Mouse only: the first tick box has the keyboard when the window opens, and a stray space must not lift a cap.
        appGrid.CellMouseClick += CapClicked;
        appGrid.SelectionChanged += (_, _) => SelectionMoved();

        var editor = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(8) };
        selectedLabel.AutoSize = true;
        selectedLabel.MaximumSize = new Size(650, 0);
        selectedLabel.Margin = new Padding(3, 0, 3, 8);
        selectedLabel.Text = "Select an app to set a limit.";

        var limits = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        limits.Controls.Add(Caption("Download limit"));
        limits.Controls.Add(downBox);
        limits.Controls.Add(Caption("Upload limit"));
        limits.Controls.Add(upBox);
        unitBox.Items.AddRange(Units.Select(unit => (object)unit.Name).ToArray());
        unitBox.SelectedIndex = Math.Max(0, Array.FindIndex(Units, unit => unit.Name == settings.Unit));
        unitBox.SelectedIndexChanged += (_, _) => UnitChanged();
        limits.Controls.Add(unitBox);

        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        buttons.Controls.Add(NewButton("Save limit", SaveLimit));
        buttons.Controls.Add(NewButton("Remove limit", RemoveLimit));
        buttons.Controls.Add(NewButton("Add an app...", AddApp));

        var hint = new Label { AutoSize = true, ForeColor = SystemColors.GrayText, Text = "0 means no limit. Tick Block to cut an app off completely. Both last while Sluice is running." };
        editor.Controls.Add(selectedLabel);
        editor.Controls.Add(limits);
        editor.Controls.Add(buttons);
        editor.Controls.Add(hint);

        var peers = new GroupBox { Dock = DockStyle.Right, Width = 330, Text = "Talking or trying to (last 30 seconds)", Padding = new Padding(8) };
        peers.Controls.Add(peerList);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 170 };
        bottom.Controls.Add(editor);
        bottom.Controls.Add(peers);

        page.Controls.Add(appGrid);
        page.Controls.Add(bottom);
        return page;
    }

    private TabPage BuildReportPage()
    {
        var page = new TabPage("Usage report");
        reportGrid.ReadOnly = true;
        reportGrid.Columns.Add(TextColumn("App", 260, false));
        reportGrid.Columns.Add(TextColumn("Downloaded", 120, true));
        reportGrid.Columns.Add(TextColumn("Uploaded", 120, true));
        reportGrid.Columns.Add(TextColumn("Total", 120, true));
        reportGrid.Columns.Add(TextColumn("Last active", 140, false));
        reportGrid.Columns.Add(TextColumn("Program file", 300, false));
        reportGrid.Columns[5].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        reportGrid.CellFormatting += (_, cell) =>
        {
            if (cell.Value is long bytes)
            {
                cell.Value = Amount(bytes);
                cell.FormattingApplied = true;
            }
        };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(6), WrapContents = false };
        periodBox.Items.AddRange(Periods.Select(period => (object)period.Name).ToArray());
        periodBox.SelectedIndex = 0;
        periodBox.SelectedIndexChanged += (_, _) => RefreshReport();
        bar.Controls.Add(periodBox);
        bar.Controls.Add(NewButton("Export CSV...", ExportReport));
        bar.Controls.Add(Caption("Counted only while Sluice is running."));

        page.Controls.Add(reportGrid);
        page.Controls.Add(bar);
        return page;
    }

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(8, 7, 2, 0) };

    private static Button NewButton(string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true, Padding = new Padding(6, 2, 6, 2) };
        button.Click += (_, _) => action();
        return button;
    }

    private static Icon LoadIcon(Size size)
    {
        using Stream file = typeof(MainForm).Assembly.GetManifestResourceStream("sluice.ico")!;
        return new Icon(file, size);
    }

    // Table columns do not follow the screen's scaling by themselves.
    protected override void OnLoad(EventArgs args)
    {
        base.OnLoad(args);
        if (StartHidden)
        {
            Opacity = 0; // no flash of the window before it goes to the corner
        }
        foreach (DataGridViewColumn column in appGrid.Columns.Cast<DataGridViewColumn>().Concat(reportGrid.Columns.Cast<DataGridViewColumn>()))
        {
            if (column.AutoSizeMode != DataGridViewAutoSizeColumnMode.Fill)
            {
                column.Width = LogicalToDeviceUnits(column.Width);
            }
        }
    }

    // ---------------------------------------------------------------- formatting

    private (string Name, long Bytes) Unit => Units[Math.Max(0, unitBox.SelectedIndex)];

    private static string Amount(long bytes)
    {
        if (bytes >= 1L << 30) return $"{bytes / (double)(1L << 30):0.00} GB";
        if (bytes >= 1L << 20) return $"{bytes / (double)(1L << 20):0.0} MB";
        if (bytes >= 1L << 10) return $"{bytes / 1024.0:0} KB";
        return $"{bytes} B";
    }

    private string Speed(long bytesPerSecond)
    {
        if (bytesPerSecond <= 0)
        {
            return "-";
        }
        if (Unit.Name == "Mbit/s")
        {
            return $"{bytesPerSecond * 8 / 1_000_000.0:0.00} Mbit/s";
        }
        return Amount(bytesPerSecond) + "/s";
    }

    private void FormatAppCell(object? sender, DataGridViewCellFormattingEventArgs cell)
    {
        if (cell.Value is not long value || cell.ColumnIndex == ColumnConnections)
        {
            return;
        }
        cell.Value = Speed(value);
        if (cell.ColumnIndex is ColumnDown or ColumnUp && settings.CapsOn && appGrid.Rows[cell.RowIndex].Cells[ColumnBlock].Value is true)
        {
            cell.Value = "blocked";
        }
        // With an upload cap on, show the capped data and the acknowledgements for downloads apart.
        if (cell.ColumnIndex == ColumnUp && appGrid.Rows[cell.RowIndex].Cells[ColumnUp].Tag is long free && free >= 1024)
        {
            cell.Value = $"{Speed(Math.Max(0, value - free))}  (+{Speed(free)} acks)";
        }
        cell.FormattingApplied = true;
    }

    // ---------------------------------------------------------------- live view

    private void RefreshView()
    {
        seconds++;
        UpdateHeader();
        if (seconds % 30 == 0)
        {
            SaveUsage();
        }
        if (WindowState == FormWindowState.Minimized || !Visible && IsHandleCreated)
        {
            return;
        }

        List<AppView> views = engine?.Snapshot() ?? new List<AppView>();
        var known = new HashSet<string>(views.Select(view => view.Path), StringComparer.OrdinalIgnoreCase);
        var matched = new HashSet<AppRule>(views.Select(view => AppRule.Find(settings.Rules, view.Path)).OfType<AppRule>());

        // Saved rules and hand-added apps stay listed even when they are not running.
        foreach (string path in settings.Rules.Where(rule => !matched.Contains(rule)).Select(rule => rule.Path).Concat(added))
        {
            if (known.Add(path))
            {
                views.Add(new AppView(path, AppNames.For(path) + "  - not running", 0, 0, 0, 0, 0, DateTime.MinValue, false));
            }
        }

        filling = true;
        foreach (string gone in rows.Keys.Where(path => !known.Contains(path)).ToList())
        {
            appGrid.Rows.Remove(rows[gone]);
            rows.Remove(gone);
        }
        bool first = rows.Count == 0;
        foreach (AppView view in views.OrderByDescending(view => AppRule.Find(settings.Rules, view.Path) != null)
                     .ThenByDescending(view => view.DownRate + view.UpRate).ThenBy(view => view.Name))
        {
            if (!rows.TryGetValue(view.Path, out DataGridViewRow? row))
            {
                row = appGrid.Rows[appGrid.Rows.Add()];
                row.Tag = view.Path;
                rows[view.Path] = row;
            }
            AppRule? rule = AppRule.Find(settings.Rules, view.Path);
            bool limited = rule is { Enabled: true } && rule.HasLimit();
            bool blocked = rule is { Blocked: true };
            if (!Equals(row.Cells[ColumnBlock].Value, blocked))
            {
                row.Cells[ColumnBlock].Value = blocked;
                appGrid.InvalidateRow(row.Index); // the speed cells read this one
            }
            Put(row, ColumnCap, limited);
            Put(row, ColumnApp, view.Name);
            Put(row, ColumnDown, view.DownRate);
            row.Cells[ColumnUp].Tag = view.FreeUpRate;
            Put(row, ColumnUp, view.UpRate);
            Put(row, ColumnDownLimit, rule?.DownLimit ?? 0L);
            Put(row, ColumnUpLimit, rule?.UpLimit ?? 0L);
            Put(row, ColumnConnections, (long)view.Connections);
            row.DefaultCellStyle.BackColor = !settings.CapsOn ? SystemColors.Window
                : blocked ? Color.FromArgb(254, 226, 226)
                : limited ? Color.FromArgb(224, 242, 254)
                : SystemColors.Window;
        }
        if (appGrid.SortedColumn != null)
        {
            appGrid.Sort(appGrid.SortedColumn, appGrid.SortOrder == SortOrder.Descending ? ListSortDirection.Descending : ListSortDirection.Ascending);
        }
        if (first && selectedPath == null)
        {
            appGrid.ClearSelection();
        }
        filling = false;

        UpdatePeers();
        if (seconds % 5 == 0)
        {
            RefreshReport();
        }
    }

    private static void Put(DataGridViewRow row, int column, object value)
    {
        if (!Equals(row.Cells[column].Value, value))
        {
            row.Cells[column].Value = value;
        }
    }

    private void UpdateHeader()
    {
        bool working = engine != null && engine.Fault == null;
        bool on = settings.CapsOn && working;
        masterButton.Text = !working ? "Rules unavailable" : on ? "Rules are ON" : "Rules are OFF";
        masterButton.BackColor = on ? Color.FromArgb(22, 101, 52) : Color.FromArgb(226, 232, 240);
        masterButton.ForeColor = on ? Color.White : Color.Black;
        masterButton.Enabled = working;

        int limits = settings.Rules.Count(rule => !rule.Blocked && rule.Enabled && rule.HasLimit());
        int blocks = settings.Rules.Count(rule => rule.Blocked);
        statusLabel.ForeColor = SystemColors.ControlText;
        if (engine == null || engine.Fault != null)
        {
            statusLabel.ForeColor = Color.Firebrick;
            statusLabel.Text = engine == null
                ? engineProblem + " See docs\\GUIDE.md, \"Installing the driver\"."
                : "Stopped: " + engine.Fault + " All limits and blocks are off. Restart Sluice.";
        }
        else if (!settings.CapsOn)
        {
            statusLabel.Text = "Every limit and block is switched off. Watching traffic only.";
        }
        else if (limits + blocks > 0)
        {
            string limited = limits == 0 ? "" : limits == 1 ? "1 app limited. " : $"{limits} apps limited. ";
            string blocked = blocks == 0 ? "" : blocks == 1 ? "1 app blocked." : $"{blocks} apps blocked.";
            statusLabel.Text = (limited + blocked).Trim();
        }
        else
        {
            statusLabel.Text = "Watching traffic. Nothing is limited or blocked.";
        }

        // The icon by the clock says whether anything is being held.
        string hint = "Sluice - " + statusLabel.Text;
        tray.Text = hint.Length > 127 ? hint[..127] : hint;
    }

    private void UpdatePeers()
    {
        List<string> peers = engine != null && selectedPath != null ? engine.Peers(selectedPath) : new List<string>();
        if (!peerList.Items.Cast<string>().SequenceEqual(peers))
        {
            peerList.BeginUpdate();
            peerList.Items.Clear();
            peerList.Items.AddRange(peers.Cast<object>().ToArray());
            peerList.EndUpdate();
        }
    }

    // ---------------------------------------------------------------- actions

    private void SelectionMoved()
    {
        if (filling || appGrid.SelectedRows.Count == 0)
        {
            return;
        }
        string? path = appGrid.SelectedRows[0].Tag as string;
        if (path == null || path == selectedPath)
        {
            return;
        }
        selectedPath = path;
        LoadEditor();
        UpdatePeers();
    }

    private void LoadEditor()
    {
        if (selectedPath == null)
        {
            return;
        }
        if (selectedPath.Length == 0)
        {
            selectedLabel.Text = "Traffic Sluice could not match to a program. It cannot be limited or blocked.";
        }
        else
        {
            selectedLabel.Text = $"{AppNames.For(selectedPath)}\n{selectedPath}";
        }
        AppRule? rule = AppRule.Find(settings.Rules, selectedPath);
        if (rule is { Blocked: true })
        {
            selectedLabel.Text += "\nAll network access is blocked.";
        }
        downBox.Value = ToUnit(rule?.DownLimit ?? 0);
        upBox.Value = ToUnit(rule?.UpLimit ?? 0);
    }

    private decimal ToUnit(long bytes) => Math.Min(downBox.Maximum, Math.Round(bytes / (decimal)Unit.Bytes, 2));

    private void UnitChanged()
    {
        settings.Unit = Unit.Name;
        SaveSettings();
        LoadEditor();
        appGrid.Invalidate();
    }

    private void SaveLimit()
    {
        if (string.IsNullOrEmpty(selectedPath))
        {
            MessageBox.Show(this, "Pick an app in the list first.", Text);
            return;
        }
        long down = (long)(downBox.Value * Unit.Bytes);
        long up = (long)(upBox.Value * Unit.Bytes);
        if (down == 0 && up == 0)
        {
            RemoveLimit();
            return;
        }
        if ((down > 0 && down < 1024) || (up > 0 && up < 1024))
        {
            MessageBox.Show(this, "The smallest limit is 1 KB/s.", Text);
            return;
        }
        AppRule? rule = AppRule.Find(settings.Rules, selectedPath);
        if (rule == null)
        {
            rule = new AppRule();
            settings.Rules.Add(rule);
        }
        rule.Path = selectedPath;
        rule.DownLimit = down;
        rule.UpLimit = up;
        rule.Enabled = true;
        added.Remove(selectedPath);
        RulesChanged();
    }

    private void RemoveLimit()
    {
        if (selectedPath == null)
        {
            return;
        }
        AppRule? rule = AppRule.Find(settings.Rules, selectedPath);
        if (rule is { Blocked: true })
        {
            rule.DownLimit = 0; // the block is separate, and stays
            rule.UpLimit = 0;
        }
        else if (rule != null)
        {
            settings.Rules.Remove(rule);
        }
        added.Remove(selectedPath);
        downBox.Value = 0;
        upBox.Value = 0;
        RulesChanged();
    }

    private void CapClicked(object? sender, DataGridViewCellMouseEventArgs click)
    {
        if (click.Button != MouseButtons.Left || click.RowIndex < 0 || click.ColumnIndex is not (ColumnCap or ColumnBlock)
            || appGrid.Rows[click.RowIndex].Tag is not string path || path.Length == 0)
        {
            return;
        }
        if (click.ColumnIndex == ColumnBlock)
        {
            ToggleBlock(path);
            return;
        }
        AppRule? rule = AppRule.Find(settings.Rules, path);
        if (rule == null || !rule.HasLimit())
        {
            appGrid.Rows[click.RowIndex].Selected = true;
            selectedPath = path;
            LoadEditor();
            MessageBox.Show(this,
                $"There is no limit saved for {AppNames.For(path)} yet.\n\nType a download or upload limit in the boxes below (0 means no limit), then press Save limit. That ticks Cap for you.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            downBox.Focus();
            downBox.Select(0, downBox.Text.Length);
            return;
        }
        rule.Enabled = !rule.Enabled;
        RulesChanged();
    }

    private void ToggleBlock(string path)
    {
        AppRule? rule = AppRule.Find(settings.Rules, path);
        if (rule is { Blocked: true })
        {
            rule.Blocked = false;
            if (!rule.HasLimit())
            {
                settings.Rules.Remove(rule);
                added.Add(path); // stays listed, so it can be blocked again
            }
        }
        else
        {
            if (!ConfirmBlock(path))
            {
                return;
            }
            if (rule == null)
            {
                rule = new AppRule();
                settings.Rules.Add(rule);
            }
            rule.Path = path;
            rule.Blocked = true;
            added.Remove(path);
        }
        RulesChanged();
        if (path == selectedPath)
        {
            LoadEditor();
        }
    }

    // Blocking Windows' own networking would cut off far more than one app.
    private bool ConfirmBlock(string path)
    {
        if (path != "System" && !Path.GetFileName(path).Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return MessageBox.Show(this,
            "This is part of Windows itself. Blocking it can stop name lookups, so that no app can reach the internet by name, and it stops updates.\n\nBlock it anyway?",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    private void AddApp()
    {
        using var picker = new OpenFileDialog { Title = "Sluice: pick the program to limit", Filter = "Programs (*.exe)|*.exe" };
        if (picker.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }
        added.Add(picker.FileName);
        selectedPath = picker.FileName;
        LoadEditor();
        RefreshView();
        if (rows.TryGetValue(picker.FileName, out DataGridViewRow? row))
        {
            filling = true;
            row.Selected = true;
            appGrid.FirstDisplayedScrollingRowIndex = row.Index;
            filling = false;
        }
        downBox.Focus();
    }

    private void ToggleMaster()
    {
        settings.CapsOn = !settings.CapsOn;
        RulesChanged();
    }

    private void RulesChanged()
    {
        SaveSettings();
        engine?.SetRules(settings.Rules, settings.CapsOn);
        UpdateHeader();
        RefreshView();
    }

    private void SaveSettings()
    {
        try
        {
            settings.Save(settingsFile);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not save your settings: " + error.Message, Text);
        }
    }

    private void SaveUsage()
    {
        try
        {
            usage.Save();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // tried again at the next save
        }
    }

    // ---------------------------------------------------------------- report

    private void RefreshReport()
    {
        if (tabs.SelectedIndex != 1)
        {
            return;
        }
        List<UsageRow> report = usage.Report(Periods[Math.Max(0, periodBox.SelectedIndex)].Days);
        int top = Math.Max(0, reportGrid.FirstDisplayedScrollingRowIndex);
        DataGridViewColumn? sorted = reportGrid.SortedColumn;
        SortOrder order = reportGrid.SortOrder;
        reportGrid.Rows.Clear();
        foreach (UsageRow line in report)
        {
            reportGrid.Rows.Add(line.Name, line.Down, line.Up, line.Down + line.Up, line.LastActive.ToString("yyyy-MM-dd HH:mm"), line.Path);
        }
        if (sorted != null)
        {
            reportGrid.Sort(sorted, order == SortOrder.Descending ? ListSortDirection.Descending : ListSortDirection.Ascending);
        }
        if (top < reportGrid.Rows.Count)
        {
            reportGrid.FirstDisplayedScrollingRowIndex = top;
        }
        reportGrid.ClearSelection();
    }

    private static string Csv(string value)
    {
        // A leading =, +, - or @ would be run as a formula by a spreadsheet.
        if (value.Length > 0 && "=+-@".Contains(value[0]))
        {
            value = "'" + value;
        }
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private void ExportReport()
    {
        using var picker = new SaveFileDialog
        {
            Title = "Sluice: save the usage report",
            Filter = "CSV files (*.csv)|*.csv",
            FileName = $"sluice-usage-{DateTime.Now:yyyy-MM-dd}.csv",
        };
        if (picker.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }
        var text = new StringBuilder("App,Program file,Downloaded bytes,Uploaded bytes,Last active\r\n");
        foreach (UsageRow line in usage.Report(Periods[Math.Max(0, periodBox.SelectedIndex)].Days))
        {
            text.Append($"{Csv(line.Name)},{Csv(line.Path)},{line.Down},{line.Up},{line.LastActive:yyyy-MM-dd HH:mm}\r\n");
        }
        try
        {
            File.WriteAllText(picker.FileName, text.ToString(), new UTF8Encoding(true));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not save the report: " + error.Message, Text);
        }
    }

    // ---------------------------------------------------------------- window

    protected override void OnResize(EventArgs args)
    {
        base.OnResize(args);
        if (WindowState == FormWindowState.Minimized && tray.Icon != null)
        {
            HideByClock();
        }
    }

    private void HideByClock()
    {
        tray.Visible = true;
        Hide();
    }

    // The X button only puts the window away; caps carry on. Exit is on the icon's menu.
    // Windows shutting down, or Task Manager ending the program, still closes it properly.
    protected override void OnFormClosing(FormClosingEventArgs args)
    {
        base.OnFormClosing(args);
        if (exiting || args.CloseReason != CloseReason.UserClosing)
        {
            return;
        }
        args.Cancel = true;
        HideByClock();
        if (!settings.TrayHintShown)
        {
            settings.TrayHintShown = true;
            SaveSettings();
            tray.ShowBalloonTip(8000, "Sluice is still running",
                "Your limits and blocks stay on. Right-click the icon by the clock and choose Exit to quit. If you cannot see it, look under the ^ arrow.", ToolTipIcon.Info);
        }
    }

    /// <summary>Really quits, releasing every cap.</summary>
    public void Exit()
    {
        exiting = true;
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs args)
    {
        refreshTimer.Stop();
        engine?.Dispose(); // releases every cap
        SaveUsage();
        tray.Visible = false;
        tray.Dispose();
        base.OnFormClosed(args);
    }

    /// <summary>For the documentation pictures: saves what the window looks like.</summary>
    public void SavePicture(string file, int page)
    {
        tabs.SelectedIndex = page;
        RefreshReport();
        using var picture = new Bitmap(Width, Height);
        DrawToBitmap(picture, new Rectangle(0, 0, Width, Height));
        picture.Save(file, System.Drawing.Imaging.ImageFormat.Png);
    }

    /// <summary>For the documentation pictures: selects the first app with a limit.</summary>
    public void SelectFirstLimited()
    {
        DataGridViewRow? row = rows.Values.FirstOrDefault(line => line.Tag is string path && AppRule.Find(settings.Rules, path) != null);
        if (row != null)
        {
            row.Selected = true;
        }
    }
}
