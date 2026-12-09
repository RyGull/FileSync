using Mirrorline.Core;

namespace Mirrorline.App;

internal sealed class PairEditForm : Form
{
    private readonly SyncPair _pair;
    private readonly IReadOnlyList<SyncPair> _allPairs;
    private readonly bool _isNew;

    private readonly TextBox _name = new() { Dock = DockStyle.Fill };
    private readonly TextBox _source = new() { Dock = DockStyle.Fill };
    private readonly TextBox _destination = new() { Dock = DockStyle.Fill };
    private readonly NumericUpDown _retention = new() { Minimum = 0, Maximum = 3650, Width = 80 };
    private readonly NumericUpDown _scanInterval = new() { Minimum = 1, Maximum = 10_080, Width = 80 };
    private readonly CheckBox _useDailyTime = new() { Text = "Instead, run it once a day at", AutoSize = true, Margin = new Padding(3, 5, 3, 3) };
    private readonly DateTimePicker _dailyTime = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 80 };
    private readonly NumericUpDown _safetyPercent = new() { Minimum = 0, Maximum = 100, Width = 80 };
    private readonly NumericUpDown _maxSizeGb = new() { Minimum = 0, Maximum = 100_000, DecimalPlaces = 1, Increment = 0.5m, Width = 80 };
    private readonly TextBox _exclusions = new() { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };
    private readonly CheckBox _enabled = new() { Text = "Enabled", AutoSize = true };

    public SyncPair Result => _pair;

    public PairEditForm(SyncPair pair, IReadOnlyList<SyncPair> allPairs, bool isNew)
    {
        _pair = pair;
        _allPairs = allPairs;
        _isNew = isNew;

        Text = isNew ? "Add sync pair" : $"Edit '{pair}'";
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(720, 560);
        MinimumSize = new Size(560, 480);
        Font = new Font("Segoe UI", 9f);
        Padding = new Padding(10);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = false };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        void Row(string label, Control control, Control? extra = null, bool fill = false, Color? accent = null)
        {
            var row = grid.RowCount++;
            grid.RowStyles.Add(fill ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            var caption = new Label { Text = label, AutoSize = true, Anchor = fill ? AnchorStyles.Left | AnchorStyles.Top : AnchorStyles.Left, Margin = new Padding(3, 7, 8, 3) };
            if (accent is { } color)
            {
                caption.ForeColor = color;
                caption.Font = new Font(Font, FontStyle.Bold);
            }
            grid.Controls.Add(caption, 0, row);
            grid.Controls.Add(control, 1, row);
            if (extra != null) grid.Controls.Add(extra, 2, row);
        }

        Control WithHint(Control input, string hint)
        {
            var flow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            flow.Controls.Add(input);
            flow.Controls.Add(new Label { Text = hint, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(6, 6, 0, 0) });
            return flow;
        }

        Row("Name:", _name);
        Row("Source (primary):", _source, BrowseButton(_source, "Choose the drive or folder to back up"), accent: Theme.Source);
        Row("Backup (destination):", _destination, BrowseButton(_destination, "Choose where the copy is kept"), accent: Theme.Backup);
        Row("Keep deleted files:", WithHint(_retention, "days in the backup's .filesync-trash folder (0 = delete permanently)"));
        Row("Full re-scan every:", WithHint(_scanInterval, "minutes (1440 = daily). Catches anything the live watcher missed."));
        var dailyRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        dailyRow.Controls.Add(_useDailyTime);
        dailyRow.Controls.Add(_dailyTime);
        dailyRow.Controls.Add(new Label { Text = "e.g. when the PC is on but idle", AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(6, 6, 0, 0) });
        Row("", dailyRow);
        _useDailyTime.CheckedChanged += (_, _) =>
        {
            _dailyTime.Enabled = _useDailyTime.Checked;
            _scanInterval.Enabled = !_useDailyTime.Checked;
        };
        Row("Safety stop above:", WithHint(_safetyPercent, "% of the backup removed in one scan (0 = off)"));
        Row("Skip files larger than:", WithHint(_maxSizeGb, "GB - e.g. VeraCrypt containers (0 = no limit)"));
        var choose = new Button { Text = "Choose...", AutoSize = true, Anchor = AnchorStyles.Top | AnchorStyles.Left };
        choose.Click += (_, _) => ChooseExclusions();
        Row("Exclude:", _exclusions, choose, fill: true);
        Row("", new Label
        {
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Text = "Click Choose... to tick/untick files and folders, or type one pattern per line (* and ? wildcards).\n" +
                   "A name (Thumbs.db, *.tmp) matches anywhere; a path (\\Private\\Vault, Projects\\*\\bin) matches from the source root.\n" +
                   "Excluded items are left alone on BOTH drives. Recycle Bin and System Volume Information are always skipped.",
        });
        Row("", _enabled);

        var ok = new Button { Text = "OK", DialogResult = DialogResult.None, Width = 90 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90 };
        ok.Click += (_, _) => Save();
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 40, Padding = new Padding(0, 8, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        AcceptButton = ok;
        CancelButton = cancel;

        Controls.Add(grid);
        Controls.Add(buttons);

        _name.Text = pair.Name;
        _source.Text = pair.SourcePath;
        _destination.Text = pair.DestinationPath;
        _retention.Value = Math.Clamp(pair.TrashRetentionDays, 0, 3650);
        _scanInterval.Value = Math.Clamp(pair.FullScanIntervalMinutes, 1, 10_080);
        _useDailyTime.Checked = pair.DailyScanTime != null;
        _dailyTime.Value = DateTime.Today + (pair.DailyScanTime ?? new TimeOnly(3, 0)).ToTimeSpan();
        _dailyTime.Enabled = _useDailyTime.Checked;
        _scanInterval.Enabled = !_useDailyTime.Checked;
        _safetyPercent.Value = Math.Clamp(pair.MassDeleteSafetyPercent, 0, 100);
        _maxSizeGb.Value = Math.Clamp(Math.Round(pair.MaxFileSizeMB / 1024m, 1), 0, 100_000);
        _exclusions.Text = string.Join(Environment.NewLine, pair.Exclusions);
        _enabled.Checked = pair.Enabled;
    }

    private void ChooseExclusions()
    {
        var source = _source.Text.Trim();
        if (source.Length == 0 || !Directory.Exists(source))
        {
            MessageBox.Show(this, "Choose an existing source folder first.", "Choose what to sync", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var current = _exclusions.Lines.Select(l => l.Trim()).Where(l => l.Length > 0);
        using var picker = new ExclusionPickerForm(PathUtil.Normalize(source), current, (long)Math.Round(_maxSizeGb.Value * 1024m));
        if (picker.ShowDialog(this) == DialogResult.OK)
            _exclusions.Lines = [.. picker.Result];
    }

    private Button BrowseButton(TextBox target, string description)
    {
        var button = new Button { Text = "Browse...", AutoSize = true };
        button.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = description,
                UseDescriptionForTitle = true,
                ShowNewFolderButton = true,
            };
            if (Directory.Exists(target.Text)) dialog.InitialDirectory = target.Text;
            if (dialog.ShowDialog(this) == DialogResult.OK) target.Text = dialog.SelectedPath;
        };
        return button;
    }

    private void Save()
    {
        var candidate = _pair.Clone();
        candidate.Name = _name.Text.Trim();
        candidate.SourcePath = _source.Text.Trim();
        candidate.DestinationPath = _destination.Text.Trim();
        candidate.TrashRetentionDays = (int)_retention.Value;
        candidate.FullScanIntervalMinutes = (int)_scanInterval.Value;
        candidate.DailyScanTime = _useDailyTime.Checked ? new TimeOnly(_dailyTime.Value.Hour, _dailyTime.Value.Minute) : null;
        candidate.MassDeleteSafetyPercent = (int)_safetyPercent.Value;
        candidate.MaxFileSizeMB = (long)Math.Round(_maxSizeGb.Value * 1024m);
        candidate.Exclusions = [.. _exclusions.Lines.Select(l => l.Trim()).Where(l => l.Length > 0)];
        candidate.Enabled = _enabled.Checked;

        var errors = SyncPairValidator.Validate(candidate, _allPairs);
        if (errors.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n\n", errors), "Check settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        candidate.SourcePath = PathUtil.Normalize(candidate.SourcePath);
        candidate.DestinationPath = PathUtil.Normalize(candidate.DestinationPath);
        if (candidate.Name.Length == 0) candidate.Name = $"{candidate.SourcePath} -> {candidate.DestinationPath}";

        if (candidate.TrashRetentionDays == 0)
        {
            var answer = MessageBox.Show(this,
                "Trash is turned off: files deleted or overwritten in the source will be permanently deleted from the backup too.\n\n" +
                "An accidental delete or ransomware on the source will then reach the backup with no way back. Continue?",
                "No trash", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;
        }

        // New or re-pointed pairs start with a read-only preview the user must approve.
        var pathsChanged = _isNew
            || !string.Equals(PathUtil.Normalize(_pair.SourcePath), candidate.SourcePath, PathUtil.Comparison)
            || !string.Equals(PathUtil.Normalize(_pair.DestinationPath), candidate.DestinationPath, PathUtil.Comparison);
        if (pathsChanged) candidate.RequiresPreview = true;
        // A new backup folder gets its own marker on the first sync.
        if (_isNew || !string.Equals(PathUtil.Normalize(_pair.DestinationPath), candidate.DestinationPath, PathUtil.Comparison))
            candidate.BackupMarked = false;

        _pair.Name = candidate.Name;
        _pair.SourcePath = candidate.SourcePath;
        _pair.DestinationPath = candidate.DestinationPath;
        _pair.TrashRetentionDays = candidate.TrashRetentionDays;
        _pair.FullScanIntervalMinutes = candidate.FullScanIntervalMinutes;
        _pair.DailyScanTime = candidate.DailyScanTime;
        _pair.MassDeleteSafetyPercent = candidate.MassDeleteSafetyPercent;
        _pair.MaxFileSizeMB = candidate.MaxFileSizeMB;
        _pair.Exclusions = candidate.Exclusions;
        _pair.Enabled = candidate.Enabled;
        _pair.RequiresPreview = candidate.RequiresPreview;
        _pair.BackupMarked = candidate.BackupMarked;
        DialogResult = DialogResult.OK;
        Close();
    }
}
