using System.Diagnostics;

namespace FolderMover;

/// <summary>Main window: rules, options, recent activity. Also owns the tray icon and the engine.</summary>
sealed class MainForm : Form
{
    const int MaxActivityRows = 500;

    readonly AppSettings _settings;
    readonly MoverEngine _engine = new(AppSettings.LogPath);
    readonly NotifyIcon _tray;
    readonly ToolStripMenuItem _trayPause;
    readonly ToolStripMenuItem _trayUpdate;
    Updater.Release? _update;
    const string UpdateTitle = "FolderMover update";
    readonly ListView _rules;
    readonly ListView _activity;
    readonly Button _edit, _remove, _pause;
    readonly CheckBox _startWithWindows, _minimizeToTray, _notify;
    readonly NumericUpDown _interval;
    readonly ToolStripStatusLabel _status;
    readonly RegisteredWaitHandle _showRequests;
    bool _exiting, _populating, _trayHintShown;

    public bool IsFirstRun { get; }

    public MainForm(EventWaitHandle showRequested)
    {
        _settings = AppSettings.Load(out bool firstRun, out string? loadWarning);
        IsFirstRun = firstRun;

        Text = "FolderMover";
        Icon = AppIcon.Load();
        Font = SystemFonts.MessageBoxFont ?? Font;
        AutoScaleMode = AutoScaleMode.Font;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(860, 600);
        MinimumSize = new Size(760, 480);

        // ---- Rules ----
        _rules = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            CheckBoxes = true,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
        };
        _rules.Columns.Add("Rule");
        _rules.Columns.Add("Watch folder");
        _rules.Columns.Add("File types");
        _rules.Columns.Add("Move to");
        _rules.ItemChecked += OnRuleChecked;
        _rules.SelectedIndexChanged += (_, _) => UpdateButtons();
        _rules.DoubleClick += (_, _) => EditSelected();
        _rules.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete) RemoveSelected();
            if (e.KeyCode == Keys.Enter) EditSelected();
        };

        _edit = RuleForm.MakeButton("Edit…", (_, _) => EditSelected());
        _remove = RuleForm.MakeButton("Remove", (_, _) => RemoveSelected());
        _pause = RuleForm.MakeButton("Pause", (_, _) => TogglePause());
        var ruleButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
        ruleButtons.Controls.Add(RuleForm.MakeButton("Add rule…", (_, _) => AddRule()));
        ruleButtons.Controls.Add(_edit);
        ruleButtons.Controls.Add(_remove);
        ruleButtons.Controls.Add(new Label { Width = 24 });
        ruleButtons.Controls.Add(RuleForm.MakeButton("Move files now", (_, _) => Task.Run(_engine.SweepAll)));
        ruleButtons.Controls.Add(_pause);
        ruleButtons.Controls.Add(new Label { Width = 24 });
        var transferMenu = new ContextMenuStrip();
        transferMenu.Items.Add("Export settings to a file…", null, (_, _) => ExportSettings());
        transferMenu.Items.Add("Import settings from a file…", null, (_, _) => ImportSettings());
        var transfer = RuleForm.MakeButton("Export / Import ▾", null);
        transfer.Click += (_, _) => transferMenu.Show(transfer, new Point(0, transfer.Height));
        ruleButtons.Controls.Add(transfer);

        var rulesGroup = MakeGroup("Rules", _rules, ruleButtons);

        // ---- Options ----
        _startWithWindows = new CheckBox { Text = "Start with Windows", AutoSize = true, Margin = new Padding(3, 6, 18, 3) };
        _minimizeToTray = new CheckBox { Text = "Keep running in the tray when closed", AutoSize = true, Margin = new Padding(3, 6, 18, 3) };
        _notify = new CheckBox { Text = "Notify when files are moved", AutoSize = true, Margin = new Padding(3, 6, 18, 3) };
        _interval = new NumericUpDown { Minimum = 2, Maximum = 3600, Width = 64, Margin = new Padding(3, 3, 3, 3) };
        var options = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Padding = new Padding(4, 2, 4, 4) };
        options.Controls.Add(_startWithWindows);
        options.Controls.Add(_minimizeToTray);
        options.Controls.Add(_notify);
        options.Controls.Add(new Label { Text = "Re-check every", AutoSize = true, Margin = new Padding(3, 7, 0, 3) });
        options.Controls.Add(_interval);
        options.Controls.Add(new Label { Text = "seconds", AutoSize = true, Margin = new Padding(0, 7, 3, 3) });
        var optionsGroup = new GroupBox { Text = "Options", Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8) };
        optionsGroup.Controls.Add(options);

        // ---- Activity ----
        _activity = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
        };
        _activity.Columns.Add("Time");
        _activity.Columns.Add("What happened");
        _activity.Columns.Add("File");
        _activity.Columns.Add("Details");
        _activity.DoubleClick += (_, _) => RevealSelectedActivity();
        var activityButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
        activityButtons.Controls.Add(RuleForm.MakeButton("Show in Explorer", (_, _) => RevealSelectedActivity()));
        activityButtons.Controls.Add(RuleForm.MakeButton("Open log file", (_, _) => OpenPath(AppSettings.LogPath)));
        activityButtons.Controls.Add(RuleForm.MakeButton("Clear list", (_, _) => _activity.Items.Clear()));
        var activityGroup = MakeGroup("Recent activity", _activity, activityButtons);

        // ---- Layout ----
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(10, 10, 10, 4) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        root.Controls.Add(rulesGroup, 0, 0);
        root.Controls.Add(optionsGroup, 0, 1);
        root.Controls.Add(activityGroup, 0, 2);

        _status = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        var statusBar = new StatusStrip();
        statusBar.Items.Add(_status);

        Controls.Add(root);
        Controls.Add(statusBar);

        // ---- Tray ----
        _trayPause = new ToolStripMenuItem("Pause watching", null, (_, _) => TogglePause());
        var trayMenu = new ContextMenuStrip();
        var open = new ToolStripMenuItem("Open FolderMover", null, (_, _) => ShowMain()) { Font = new Font(trayMenu.Font, FontStyle.Bold) };
        trayMenu.Items.Add(open);
        trayMenu.Items.Add("Move files now", null, (_, _) => Task.Run(_engine.SweepAll));
        trayMenu.Items.Add(_trayPause);
        _trayUpdate = new ToolStripMenuItem("Check for updates", null, async (_, _) => await UpdateFromMenuAsync());
        trayMenu.Items.Add(_trayUpdate);
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("Exit", null, (_, _) => ExitApp());
        _tray = new NotifyIcon { Icon = Icon, Text = "FolderMover", ContextMenuStrip = trayMenu, Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowMain(); };

        // In-app updates: a little after start, and once a day after that.
        _tray.BalloonTipClicked += async (_, _) => { if (_update != null && _tray.BalloonTipTitle == UpdateTitle) await InstallUpdateAsync(_update); };
        var updateTimer = new System.Windows.Forms.Timer { Interval = 15_000 };
        updateTimer.Tick += async (_, _) => { updateTimer.Interval = 24 * 60 * 60 * 1000; await CheckForUpdateAsync(quiet: true); };
        updateTimer.Start();

        // ---- Wiring ----
        _engine.Logged += entry => OnUiThread(() => AddActivity(entry));
        _engine.FilesMoved += (rule, count, lastName) => OnUiThread(() => NotifyMoved(rule, count, lastName));
        _showRequests = ThreadPool.RegisterWaitForSingleObject(showRequested, (_, _) => OnUiThread(ShowMain), null, Timeout.Infinite, false);

        _populating = true;
        try { _startWithWindows.Checked = StartupRegistration.IsEnabled; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        _minimizeToTray.Checked = _settings.MinimizeToTray;
        _notify.Checked = _settings.ShowNotifications;
        _interval.Value = Math.Clamp(_settings.SweepIntervalSeconds, 2, 3600);
        _populating = false;

        _startWithWindows.CheckedChanged += (_, _) => OnStartWithWindowsChanged();
        _minimizeToTray.CheckedChanged += (_, _) => { _settings.MinimizeToTray = _minimizeToTray.Checked; Save(); };
        _notify.CheckedChanged += (_, _) => { _settings.ShowNotifications = _notify.Checked; Save(); };
        _interval.ValueChanged += (_, _) => { _settings.SweepIntervalSeconds = (int)_interval.Value; SaveAndApply(); };

        Resize += (_, _) => FitColumns();
        Shown += (_, _) =>
        {
            FitColumns();
            if (loadWarning is not null)
                MessageBox.Show(this, loadWarning, "FolderMover", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            if (IsFirstRun && _settings.Rules.Count == 0)
                AddRule();
        };

        try { StartupRegistration.RefreshPath(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }

        // Create the window handle now so engine events can be marshalled even while it's hidden in the tray.
        _ = Handle;
        RefreshRules();
        ApplyEngine();
    }

    static GroupBox MakeGroup(string title, Control body, Control buttons)
    {
        var inner = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        inner.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        inner.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        inner.Controls.Add(body, 0, 0);
        inner.Controls.Add(buttons, 0, 1);
        var group = new GroupBox { Text = title, Dock = DockStyle.Fill, Padding = new Padding(8) };
        group.Controls.Add(inner);
        return group;
    }

    // ---------- Rules ----------

    void RefreshRules()
    {
        int selected = SelectedRuleIndex;
        _populating = true;
        _rules.BeginUpdate();
        _rules.Items.Clear();
        foreach (var rule in _settings.Rules)
        {
            var item = new ListViewItem(rule.DisplayName) { Checked = rule.Enabled };
            item.SubItems.Add(rule.WatchFolder + (rule.IncludeSubfolders ? "  (+ subfolders)" : ""));
            item.SubItems.Add(rule.ExtensionsText);
            item.SubItems.Add(rule.Destination);
            StyleRuleItem(item, rule);
            _rules.Items.Add(item);
        }
        if (selected >= 0 && _rules.Items.Count > 0)
        {
            int index = Math.Min(selected, _rules.Items.Count - 1);
            _rules.Items[index].Selected = true;
        }
        _rules.EndUpdate();
        _populating = false;
        UpdateButtons();
    }

    static void StyleRuleItem(ListViewItem item, Rule rule) =>
        item.ForeColor = rule.Enabled ? SystemColors.WindowText : SystemColors.GrayText;

    int SelectedRuleIndex =>
        _rules.SelectedIndices.Count > 0 && _rules.SelectedIndices[0] < _settings.Rules.Count ? _rules.SelectedIndices[0] : -1;

    void OnRuleChecked(object? sender, ItemCheckedEventArgs e)
    {
        if (_populating)
            return;
        var rule = _settings.Rules[e.Item.Index];
        // The ListView also raises this when it first creates its items; only react to real changes.
        if (rule.Enabled == e.Item.Checked)
            return;
        rule.Enabled = e.Item.Checked;
        StyleRuleItem(e.Item, rule);
        SaveAndApply();
    }

    void AddRule()
    {
        var draft = new Rule
        {
            WatchFolder = KnownFolders.Downloads,
            Destination = "",
        };
        using var dialog = new RuleForm(draft, "Add rule");
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        _settings.Rules.Add(dialog.Result);
        SaveAndApply();
        RefreshRules();
        _rules.Items[_settings.Rules.Count - 1].Selected = true;
    }

    void EditSelected()
    {
        int index = SelectedRuleIndex;
        if (index < 0)
            return;
        using var dialog = new RuleForm(_settings.Rules[index], "Edit rule");
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        _settings.Rules[index] = dialog.Result;
        SaveAndApply();
        RefreshRules();
    }

    void RemoveSelected()
    {
        int index = SelectedRuleIndex;
        if (index < 0)
            return;
        var answer = MessageBox.Show(this, $"Remove the rule \"{_settings.Rules[index].DisplayName}\"?\n\nNo files are deleted.",
            "Remove rule", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes)
            return;
        _settings.Rules.RemoveAt(index);
        SaveAndApply();
        RefreshRules();
    }

    void UpdateButtons()
    {
        bool hasSelection = SelectedRuleIndex >= 0;
        _edit.Enabled = hasSelection;
        _remove.Enabled = hasSelection;
    }

    // ---------- Engine / settings ----------

    void TogglePause()
    {
        _settings.Paused = !_settings.Paused;
        SaveAndApply();
    }

    void SaveAndApply()
    {
        Save();
        ApplyEngine();
    }

    void Save()
    {
        if (_populating)
            return;
        try
        {
            _settings.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Couldn't save settings:\n" + ex.Message, "FolderMover", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    void ApplyEngine()
    {
        if (_populating)
            return;
        var active = _settings.Rules.Where(r => r.Enabled).ToList();
        if (_settings.Paused || active.Count == 0)
            _engine.Stop();
        else
            _engine.Start(active, TimeSpan.FromSeconds(_settings.SweepIntervalSeconds));

        string status = _settings.Paused ? "Paused. Files are not being moved."
            : _settings.Rules.Count == 0 ? "No rules yet. Click \"Add rule…\" to create one."
            : active.Count == 0 ? "Not watching anything. Tick a rule to turn it on."
            : $"Watching {active.Count} rule{(active.Count == 1 ? "" : "s")}.";
        _status.Text = status;
        _tray.Text = "FolderMover: " + (status.Length > 50 ? status[..50] : status);
        _pause.Text = _settings.Paused ? "Resume" : "Pause";
        _trayPause.Text = _settings.Paused ? "Resume watching" : "Pause watching";
    }

    // ---------- Export / import ----------

    static string UserProfile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    void ExportSettings()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Export FolderMover settings",
            Filter = "FolderMover settings (*.json)|*.json",
            FileName = "FolderMover settings.json",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        bool? startWithWindows = null;
        try { startWithWindows = StartupRegistration.IsEnabled; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        try
        {
            File.WriteAllText(dialog.FileName, SettingsExport.From(_settings, startWithWindows, UserProfile).ToJson());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Couldn't save the file:\n" + ex.Message, "Export settings", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        int count = _settings.Rules.Count;
        MessageBox.Show(this,
            $"Saved {count} rule{(count == 1 ? "" : "s")} and your options to:\n{dialog.FileName}\n\n" +
            "On the other PC, open FolderMover and choose Export / Import ▾ → Import settings from a file.",
            "Export settings", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    void ImportSettings()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Import FolderMover settings",
            Filter = "FolderMover settings (*.json)|*.json|All files (*.*)|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        SettingsExport import;
        try
        {
            import = SettingsExport.Parse(File.ReadAllText(dialog.FileName));
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Couldn't import that file:\n" + ex.Message, "Import settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        int count = import.Rules.Count;
        string rules = $"{count} rule{(count == 1 ? "" : "s")}";
        bool replace = true;
        if (_settings.Rules.Count > 0)
        {
            var replaceButton = new TaskDialogCommandLinkButton("Replace my rules and options",
                $"Your current {_settings.Rules.Count} rule{(_settings.Rules.Count == 1 ? "" : "s")} are swapped for the {rules} in the file, and the options are copied too.");
            var addButton = new TaskDialogCommandLinkButton("Add to my rules",
                "Keeps your rules and options and adds the ones from the file that you don't already have.");
            var page = new TaskDialogPage
            {
                Caption = "Import settings",
                Heading = $"Import {rules} from \"{Path.GetFileName(dialog.FileName)}\"?",
                Buttons = { replaceButton, addButton, TaskDialogButton.Cancel },
                DefaultButton = addButton,
                Icon = TaskDialogIcon.Information,
            };
            var answer = TaskDialog.ShowDialog(this, page);
            if (answer != replaceButton && answer != addButton)
                return;
            replace = answer == replaceButton;
        }

        // Keep the current settings next to the new ones, in case the import wasn't what you wanted.
        string backup = Path.Combine(AppSettings.DataFolder, "settings.before-import.json");
        try
        {
            if (File.Exists(AppSettings.SettingsPath))
                File.Copy(AppSettings.SettingsPath, backup, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            backup = "";
        }

        var result = import.ApplyTo(_settings, UserProfile, replace);
        SaveAndApply();
        RefreshRules();
        _populating = true;
        _minimizeToTray.Checked = _settings.MinimizeToTray;
        _notify.Checked = _settings.ShowNotifications;
        _interval.Value = Math.Clamp(_settings.SweepIntervalSeconds, 2, 3600);
        _populating = false;
        if (replace && import.StartWithWindows is bool start && start != _startWithWindows.Checked)
            _startWithWindows.Checked = start; // its handler updates Windows' startup list

        string summary = result.Added == 0 ? "No new rules were added." : $"Imported {result.Added} rule{(result.Added == 1 ? "" : "s")}.";
        if (result.SkippedDuplicates > 0)
            summary += $" {result.SkippedDuplicates} you already had {(result.SkippedDuplicates == 1 ? "was" : "were")} skipped.";
        if (replace)
            summary += " Options were copied too.";
        if (result.MissingWatchFolders.Count > 0)
            summary += "\n\nThese watched folders don't exist on this PC, so those rules won't do anything until you edit them:\n  "
                + string.Join("\n  ", result.MissingWatchFolders);
        if (backup.Length > 0)
            summary += "\n\nYour previous settings were saved to:\n" + backup;
        MessageBox.Show(this, summary, "Import settings", MessageBoxButtons.OK,
            result.MissingWatchFolders.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
    }

    void OnStartWithWindowsChanged()
    {
        if (_populating)
            return;
        try
        {
            StartupRegistration.Set(_startWithWindows.Checked);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            MessageBox.Show(this, "Couldn't change the startup setting:\n" + ex.Message, "FolderMover", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _populating = true;
            _startWithWindows.Checked = !_startWithWindows.Checked;
            _populating = false;
        }
    }

    // ---------- Activity ----------

    void AddActivity(LogEntry entry)
    {
        string what = entry.Kind switch
        {
            LogKind.Moved => "Moved",
            LogKind.Skipped => "Skipped",
            LogKind.Error => "Problem",
            _ => "Info",
        };
        string details = entry.Kind == LogKind.Moved ? "→ " + entry.Details : entry.Details;
        var item = new ListViewItem(entry.Time.ToString("g")) { Tag = entry };
        item.SubItems.Add(what);
        item.SubItems.Add(entry.Kind == LogKind.Info ? entry.File : Path.GetFileName(entry.File));
        item.SubItems.Add(details);
        item.ToolTipText = entry.File + "\n" + entry.Details;
        if (entry.Kind == LogKind.Error)
            item.ForeColor = Color.Firebrick;
        else if (entry.Kind == LogKind.Info)
            item.ForeColor = SystemColors.GrayText;

        _activity.BeginUpdate();
        _activity.Items.Insert(0, item);
        while (_activity.Items.Count > MaxActivityRows)
            _activity.Items.RemoveAt(_activity.Items.Count - 1);
        _activity.EndUpdate();
    }

    void NotifyMoved(Rule rule, int count, string lastName)
    {
        if (!_settings.ShowNotifications)
            return;
        string where = Path.GetFileName(rule.Destination.TrimEnd('\\', '/'));
        if (where.Length == 0)
            where = rule.Destination;
        string message = count == 1 ? $"Moved {lastName} to {where}" : $"Moved {count} files to {where}";
        _tray.ShowBalloonTip(3000, "FolderMover", message, ToolTipIcon.None);
    }

    void RevealSelectedActivity()
    {
        if (_activity.SelectedItems.Count == 0 || _activity.SelectedItems[0].Tag is not LogEntry entry)
            return;
        string path = entry.Kind == LogKind.Moved ? entry.Details : entry.File;
        if (File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else if (Directory.Exists(path))
            OpenPath(path);
        else if (Directory.Exists(Path.GetDirectoryName(path)))
            OpenPath(Path.GetDirectoryName(path)!);
    }

    void OpenPath(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                MessageBox.Show(this, "Nothing there yet:\n" + path, "FolderMover", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, ex.Message, "FolderMover", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ---------- Window / tray ----------

    void FitColumns()
    {
        Fit(_rules, 0.18, 0.32, 0.18, 0.32);
        Fit(_activity, 0.16, 0.10, 0.24, 0.50);

        static void Fit(ListView list, params double[] weights)
        {
            int width = list.ClientSize.Width - 4;
            if (width <= 0)
                return;
            for (int i = 0; i < weights.Length && i < list.Columns.Count; i++)
                list.Columns[i].Width = (int)(width * weights[i]);
        }
    }

    void OnUiThread(Action action)
    {
        if (_exiting || IsDisposed || !IsHandleCreated)
            return;
        try
        {
            BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
            // Window is being torn down.
        }
    }

    void ShowMain()
    {
        Show();
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }

    /// <summary>Looks for a newer release; tells you with a note by the clock (click it to update).</summary>
    async Task CheckForUpdateAsync(bool quiet)
    {
        try { _update = await Updater.CheckAsync(); }
        catch (Exception)
        {
            if (!quiet) MessageBox.Show("Couldn't reach GitHub to check for updates.", "FolderMover");
            return;
        }
        if (_update != null)
        {
            _trayUpdate.Text = $"Update to {_update.Version.ToString(3)}";
            _tray.ShowBalloonTip(10_000, UpdateTitle, $"Version {_update.Version.ToString(3)} is ready. Click here to update.", ToolTipIcon.Info);
        }
        else if (!quiet)
        {
            MessageBox.Show($"FolderMover {Updater.Current.ToString(3)} is the newest version.", "FolderMover");
        }
    }

    async Task UpdateFromMenuAsync()
    {
        if (_update == null) await CheckForUpdateAsync(quiet: false);
        else await InstallUpdateAsync(_update);
    }

    async Task InstallUpdateAsync(Updater.Release release)
    {
        _trayUpdate.Text = "Updating…";
        _trayUpdate.Enabled = false;
        try
        {
            await Updater.InstallAsync(release);
            ExitApp(); // the new copy is starting
        }
        catch (Exception ex)
        {
            _trayUpdate.Text = $"Update to {release.Version.ToString(3)}";
            _trayUpdate.Enabled = true;
            MessageBox.Show($"The update didn't work: {ex.Message}", "FolderMover");
        }
    }

    void ExitApp()
    {
        _exiting = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing && _settings.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                _tray.ShowBalloonTip(3000, "FolderMover is still running",
                    "It keeps moving files in the background. Right-click the tray icon to exit.", ToolTipIcon.None);
            }
            return;
        }
        _exiting = true;
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _showRequests.Unregister(null);
        _engine.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        base.OnFormClosed(e);
        Application.ExitThread();
    }
}

static class AppIcon
{
    public static Icon Load()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("FolderMover.app.ico");
        return stream is null ? SystemIcons.Application : new Icon(stream);
    }
}

static class KnownFolders
{
    public static string Downloads
    {
        get
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(profile, "Downloads");
        }
    }
}
