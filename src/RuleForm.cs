namespace FolderMover;

/// <summary>Add / edit dialog for one rule.</summary>
sealed class RuleForm : Form
{
    static readonly (string Label, string Extensions)[] Presets =
    {
        ("Images", "jpg, jpeg, png, gif, webp, heic, bmp, tif, tiff, svg"),
        ("Documents", "pdf, doc, docx, xls, xlsx, ppt, pptx, txt, rtf, odt, ods, csv"),
        ("Videos", "mp4, mkv, mov, avi, wmv, webm, m4v"),
        ("Audio", "mp3, wav, flac, m4a, aac, ogg, wma"),
        ("Archives", "zip, rar, 7z, tar, gz, tar.gz"),
        ("Installers", "exe, msi, msix"),
        ("E-books", "epub, mobi, azw3"),
        ("Torrents", "torrent"),
    };

    readonly TextBox _name = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right };
    readonly TextBox _watch = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right };
    readonly TextBox _extensions = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right };
    readonly TextBox _destination = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right };
    readonly CheckBox _subfolders = new() { Text = "Also look inside subfolders", AutoSize = true };
    readonly CheckBox _enabled = new() { Text = "Rule is turned on", AutoSize = true };
    readonly ComboBox _ifExists = new() { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };

    public Rule Result { get; private set; }

    public RuleForm(Rule rule, string title)
    {
        Result = rule.Clone();

        Text = title;
        Font = SystemFonts.MessageBoxFont ?? Font;
        AutoScaleMode = AutoScaleMode.Font;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        _ifExists.Items.AddRange(new object[]
        {
            "Keep both (add a number to the new file's name)",
            "Replace the file that's already there",
            "Don't move it (leave the file where it is)",
        });

        var grid = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 380));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        AddRow(grid, "Name (optional):", _name, null);
        AddRow(grid, "Watch this folder:", _watch, MakeButton("Browse…", (_, _) => BrowseInto(_watch, "Choose the folder to watch")));
        AddRow(grid, "", _subfolders, null);

        var presetsMenu = new ContextMenuStrip();
        foreach (var (label, extensions) in Presets)
            presetsMenu.Items.Add($"{label}  ({extensions})", null, (_, _) => AppendExtensions(extensions));
        var presetsButton = MakeButton("Add type ▾", null);
        presetsButton.Click += (_, _) => presetsMenu.Show(presetsButton, new Point(0, presetsButton.Height));
        AddRow(grid, "File types:", _extensions, presetsButton);
        AddRow(grid, "", new Label { Text = "Separate with commas, for example: pdf, docx, jpg", AutoSize = true, ForeColor = SystemColors.GrayText }, null);

        AddRow(grid, "Move them to:", _destination, MakeButton("Browse…", (_, _) => BrowseInto(_destination, "Choose where matching files should go")));
        AddRow(grid, "If the name is taken:", _ifExists, null);
        AddRow(grid, "", _enabled, null);

        var ok = MakeButton("Save", OnSave);
        var cancel = MakeButton("Cancel", null);
        cancel.DialogResult = DialogResult.Cancel;
        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Padding = new Padding(0, 10, 0, 0),
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        grid.Controls.Add(buttons, 0, grid.RowCount);
        grid.SetColumnSpan(buttons, 3);
        grid.RowCount++;

        Controls.Add(grid);
        AcceptButton = ok;
        CancelButton = cancel;

        _name.Text = rule.Name;
        _watch.Text = rule.WatchFolder;
        _extensions.Text = string.Join(", ", rule.Extensions);
        _destination.Text = rule.Destination;
        _subfolders.Checked = rule.IncludeSubfolders;
        _enabled.Checked = rule.Enabled;
        _ifExists.SelectedIndex = (int)rule.IfExists;
    }

    static void AddRow(TableLayoutPanel grid, string label, Control field, Control? button)
    {
        int row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        if (label.Length > 0)
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) }, 0, row);
        grid.Controls.Add(field, 1, row);
        if (button is not null)
            grid.Controls.Add(button, 2, row);
    }

    internal static Button MakeButton(string text, EventHandler? onClick)
    {
        var button = new Button { Text = text, AutoSize = true, MinimumSize = new Size(88, 0), Padding = new Padding(6, 0, 6, 0) };
        if (onClick is not null)
            button.Click += onClick;
        return button;
    }

    void BrowseInto(TextBox target, string description)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = description,
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };
        if (Directory.Exists(target.Text))
            dialog.InitialDirectory = target.Text;
        if (dialog.ShowDialog(this) == DialogResult.OK)
            target.Text = dialog.SelectedPath;
    }

    void AppendExtensions(string extensions)
    {
        var merged = Rule.ParseExtensions(_extensions.Text).Concat(Rule.ParseExtensions(extensions)).Distinct();
        _extensions.Text = string.Join(", ", merged);
    }

    void OnSave(object? sender, EventArgs e)
    {
        string watch = _watch.Text.Trim().Trim('"');
        string destination = _destination.Text.Trim().Trim('"');
        var extensions = Rule.ParseExtensions(_extensions.Text);

        string? problem = null;
        Control focus = _watch;
        if (watch.Length == 0)
            problem = "Choose the folder to watch.";
        else if (!Path.IsPathFullyQualified(watch) || !Directory.Exists(watch))
            problem = "The folder to watch doesn't exist:\n" + watch;
        else if (extensions.Count == 0)
            (problem, focus) = ("Enter at least one file type, for example: pdf", _extensions);
        else if (destination.Length == 0)
            (problem, focus) = ("Choose where matching files should go.", _destination);
        else if (!Path.IsPathFullyQualified(destination))
            (problem, focus) = ("\"Move them to\" must be a full folder path, like C:\\Users\\You\\Documents\\PDFs", _destination);
        else if (SamePath(watch, destination))
            (problem, focus) = ("The destination must be a different folder from the one being watched.", _destination);

        if (problem is not null)
        {
            MessageBox.Show(this, problem, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            focus.Focus();
            return;
        }

        if (!Directory.Exists(destination))
        {
            var answer = MessageBox.Show(this, "This folder doesn't exist yet:\n" + destination + "\n\nCreate it?", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
                return;
            try
            {
                Directory.CreateDirectory(destination);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                MessageBox.Show(this, "Couldn't create the folder:\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }

        Result = new Rule
        {
            Name = _name.Text.Trim(),
            WatchFolder = watch,
            Extensions = extensions,
            Destination = destination,
            IncludeSubfolders = _subfolders.Checked,
            IfExists = (ConflictAction)_ifExists.SelectedIndex,
            Enabled = _enabled.Checked,
        };
        DialogResult = DialogResult.OK;
    }

    static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
