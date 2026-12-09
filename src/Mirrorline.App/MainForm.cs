using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using Mirrorline.Core;

namespace Mirrorline.App;

internal sealed class MainForm : Form
{
    private const int MaxLogLines = 2000;

    private readonly SyncManager _manager;
    private readonly AppSettings _settings;
    private readonly Action _saveAndApply;
    private readonly ConcurrentQueue<LogEntry> _pendingLog = new();
    private readonly List<string> _logLines = [];

    private readonly ListView _list;
    private readonly TextBox _logBox;
    private readonly CheckBox _startWithWindows;
    private readonly ToolStripButton _editButton, _removeButton, _syncButton, _pauseButton, _approveButton, _reviewButton;
    private readonly ToolStripDropDownButton _openButton;
    private readonly System.Windows.Forms.Timer _logTimer;
    private readonly ToolStripStatusLabel _activityLabel;
    private readonly ToolStripProgressBar _activityBar;

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ExitRequested { get; set; }
    public event Action? HiddenToTray;
    public event Action? RestartRequested;

    public MainForm(SyncManager manager, AppSettings settings, FileLog log, Action saveAndApply)
    {
        _manager = manager;
        _settings = settings;
        _saveAndApply = saveAndApply;

        Text = $"Mirrorline {AppInfo.Version} - drive mirror";
        Icon = Brand.AppIcon;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1100, 650);
        MinimumSize = new Size(700, 400);
        Font = new Font("Segoe UI", 9f);

        // ---- toolbar ----
        var toolbar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 4, 6, 4), ImageScalingSize = new Size(16, 16) };
        var addButton = new ToolStripButton("Add pair...", null, (_, _) => AddPair());
        _editButton = new ToolStripButton("Edit...", null, (_, _) => EditSelected());
        _removeButton = new ToolStripButton("Remove", null, (_, _) => RemoveSelected());
        _syncButton = new ToolStripButton("Sync now", null, (_, _) => Selected()?.SyncNow()) { ToolTipText = "Run a full comparison now" };
        _pauseButton = new ToolStripButton("Pause", null, (_, _) => TogglePause());
        _approveButton = new ToolStripButton("Approve deletions", null, (_, _) => ApproveSelected())
        {
            ToolTipText = "Continue a sync that was stopped because it would remove a large part of the backup",
            ForeColor = Theme.Warning,
        };
        _reviewButton = new ToolStripButton("Review changes...", null, (_, _) => ReviewSelected())
        {
            ToolTipText = "See exactly what the first sync will copy, update and move to trash, then approve it",
            ForeColor = Theme.Warning,
            Font = new Font(Font, FontStyle.Bold),
        };
        _openButton = new ToolStripDropDownButton("Open");
        _openButton.DropDownItems.Add("Source folder", null, (_, _) => OpenFolder(Selected()?.Pair.SourcePath));
        _openButton.DropDownItems.Add("Backup folder", null, (_, _) => OpenFolder(Selected()?.Pair.DestinationPath));
        _openButton.DropDownItems.Add("Trash (deleted && overwritten files)", null, (_, _) => OpenFolder(Selected()?.TrashRoot));
        var logsButton = new ToolStripButton("Logs", null, (_, _) => OpenFolder(Installer.LogDirectory));
        var helpButton = new ToolStripDropDownButton("Help") { Alignment = ToolStripItemAlignment.Right };
        helpButton.DropDownItems.Add("About Mirrorline", null, (_, _) => ShowAbout());
        helpButton.DropDownItems.Add(new ToolStripSeparator());
        helpButton.DropDownItems.Add("Uninstall Mirrorline...", null, (_, _) => StartUninstall());
        toolbar.Items.AddRange([addButton, _editButton, _removeButton, new ToolStripSeparator(), _syncButton, _pauseButton, _reviewButton, _approveButton, new ToolStripSeparator(), _openButton, logsButton, helpButton]);

        // ---- pair list ----
        _list = new BufferedListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            ShowItemToolTips = true,
        };
        _list.Columns.Add("Name", 160);
        _list.Columns.Add("Source", 200);
        _list.Columns.Add("Backup", 200);
        _list.Columns.Add("State", 100);
        _list.Columns.Add("Status", 300);
        _list.Columns.Add("Last full scan", 130);
        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        _list.DoubleClick += (_, _) => EditSelected();

        // ---- log ----
        _logBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Font = new Font("Consolas", 9f),
            BackColor = SystemColors.Window,
        };
        var logLabel = new Label { Text = "Activity", Dock = DockStyle.Top, Height = 22, Padding = new Padding(2, 4, 0, 0), Font = new Font(Font, FontStyle.Bold) };

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 220 };
        split.Panel1.Controls.Add(_list);
        split.Panel2.Controls.Add(_logBox);
        split.Panel2.Controls.Add(logLabel);

        // ---- footer ----
        _startWithWindows = new CheckBox
        {
            Text = "Start Mirrorline when I sign in to Windows (runs in the system tray)",
            AutoSize = true,
            Checked = _settings.StartWithWindows,
            Location = new Point(8, 8),
        };
        _startWithWindows.CheckedChanged += (_, _) =>
        {
            _settings.StartWithWindows = _startWithWindows.Checked;
            _saveAndApply();
        };
        var themeLabel = new Label { Text = "Theme:", AutoSize = true, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        var theme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        theme.Items.AddRange(["Follow Windows", "Light", "Dark"]);
        theme.SelectedIndex = (int)_settings.Theme;
        theme.SelectedIndexChanged += (_, _) => ChangeTheme((ThemeMode)theme.SelectedIndex);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 36 };
        footer.Controls.Add(_startWithWindows);
        footer.Controls.Add(themeLabel);
        footer.Controls.Add(theme);
        footer.Layout += (_, _) =>
        {
            theme.Location = new Point(footer.ClientSize.Width - theme.Width - 8, 6);
            themeLabel.Location = new Point(theme.Left - themeLabel.Width - 4, 10);
        };

        // ---- activity bar: what is being copied right now ----
        _activityLabel = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        _activityBar = new ToolStripProgressBar { Width = 220, Visible = false, MarqueeAnimationSpeed = 30 };
        var statusStrip = new StatusStrip { SizingGrip = false };
        statusStrip.Items.AddRange([_activityLabel, _activityBar]);

        // Docking runs from the last-added control outwards: brand strip on top, then the toolbar, status strip at the very bottom.
        Controls.Add(split);
        Controls.Add(footer);
        Controls.Add(statusStrip);
        Controls.Add(toolbar);
        Controls.Add(new BrandStrip());

        log.EntryWritten += entry => _pendingLog.Enqueue(entry);
        _logTimer = new System.Windows.Forms.Timer { Interval = 300 };
        _logTimer.Tick += (_, _) => FlushLog();
        _logTimer.Start();

        RefreshPairs();
    }

    /// <summary>Called from the UI thread by TrayContext when any pair's status changes.</summary>
    public void RefreshPairs()
    {
        var selectedId = Selected()?.Pair.Id;
        _list.BeginUpdate();
        try
        {
            while (_list.Items.Count > _manager.Syncers.Count) _list.Items.RemoveAt(_list.Items.Count - 1);
            for (var i = 0; i < _manager.Syncers.Count; i++)
            {
                var syncer = _manager.Syncers[i];
                var progress = syncer.Progress.Snapshot();
                var status = syncer.State == PairState.Syncing && progress.Active ? Format.Progress(progress) : syncer.StatusText;
                string[] values =
                [
                    syncer.Pair.ToString(),
                    syncer.Pair.SourcePath,
                    syncer.Pair.DestinationPath,
                    StateLabel(syncer.State),
                    status,
                    syncer.LastFullSync?.ToString("yyyy-MM-dd HH:mm") ?? "",
                ];

                ListViewItem item;
                if (i < _list.Items.Count)
                {
                    item = _list.Items[i];
                    for (var c = 0; c < values.Length; c++)
                        if (item.SubItems[c].Text != values[c]) item.SubItems[c].Text = values[c];
                }
                else
                {
                    item = new ListViewItem(values) { UseItemStyleForSubItems = false };
                    _list.Items.Add(item);
                }
                item.Tag = syncer.Pair.Id;
                item.ToolTipText = progress.CurrentFile != null ? $"{status}\n{Path.Combine(syncer.Pair.SourcePath, progress.CurrentFile)}" : status;
                var stateColor = StateColor(syncer.State);
                for (var c = 0; c < item.SubItems.Count; c++)
                    item.SubItems[c].ForeColor = c switch { 1 => Theme.Source, 2 => Theme.Backup, _ => stateColor };
                item.Selected = syncer.Pair.Id == selectedId;
            }
            if (selectedId == null && _list.Items.Count > 0) _list.Items[0].Selected = true;
        }
        finally
        {
            _list.EndUpdate();
        }
        UpdateButtons();
        UpdateActivityBar();
    }

    /// <summary>Bottom bar: the selected pair if it's working, otherwise the first one that is.</summary>
    private void UpdateActivityBar()
    {
        var selected = Selected();
        var syncer = selected is { State: PairState.Syncing } ? selected : _manager.Syncers.FirstOrDefault(s => s.State == PairState.Syncing);
        var progress = syncer?.Progress.Snapshot();

        if (syncer == null || progress is not { Active: true } p)
        {
            var idle = _manager.Syncers.Count(s => s.State == PairState.Idle);
            _activityLabel.Text = _manager.Syncers.Count == 0 ? "No sync pairs yet - click 'Add pair...'"
                : $"Idle - {idle} of {_manager.Syncers.Count} pair(s) in sync";
            _activityBar.Visible = false;
            return;
        }

        _activityLabel.Text = p.Phase == ProgressPhase.Scanning
            ? $"{syncer.Pair}: {Format.Progress(p)}"
            : p.CurrentFile != null
                ? $"{syncer.Pair}: copying {p.CurrentFile}" + (p.CurrentFileSize >= 10L << 20 ? $" ({p.CurrentFileDone * 100 / p.CurrentFileSize}% of {Format.Bytes(p.CurrentFileSize)})" : "")
                : $"{syncer.Pair}: {Format.Progress(p)}";

        _activityBar.Visible = true;
        if (p.Percent is { } percent)
        {
            _activityBar.Style = ProgressBarStyle.Continuous;
            _activityBar.Value = (int)Math.Clamp(percent, 0, 100);
        }
        else
        {
            _activityBar.Style = ProgressBarStyle.Marquee;
        }
    }

    /// <summary>Thin blue-to-red band across the top of the window, matching the logo.</summary>
    private sealed class BrandStrip : Control
    {
        public BrandStrip()
        {
            Dock = DockStyle.Top;
            Height = 4;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            using var brush = new System.Drawing.Drawing2D.LinearGradientBrush(ClientRectangle, Theme.BrandBlue, Theme.BrandRed, 0f);
            e.Graphics.FillRectangle(brush, ClientRectangle);
        }
    }

    /// <summary>ListView with double buffering, so twice-a-second progress updates don't flicker.</summary>
    private sealed class BufferedListView : ListView
    {
        public BufferedListView() => DoubleBuffered = true;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!ExitRequested && e.CloseReason == CloseReason.UserClosing)
        {
            // Closing the window keeps syncing in the tray; exit from the tray menu.
            e.Cancel = true;
            Hide();
            HiddenToTray?.Invoke();
            return;
        }
        _logTimer.Stop();
        base.OnFormClosing(e);
    }

    // ---- actions ---------------------------------------------------------------------------

    private void AddPair()
    {
        using var dialog = new PairEditForm(new SyncPair(), _settings.Pairs, isNew: true);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _settings.Pairs.Add(dialog.Result);
        _saveAndApply();
    }

    private void EditSelected()
    {
        var syncer = Selected();
        if (syncer == null) return;
        var index = _settings.Pairs.FindIndex(p => p.Id == syncer.Pair.Id);
        if (index < 0) return;

        using var dialog = new PairEditForm(_settings.Pairs[index].Clone(), _settings.Pairs, isNew: false);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _settings.Pairs[index] = dialog.Result;
        _saveAndApply();
    }

    private void RemoveSelected()
    {
        var syncer = Selected();
        if (syncer == null) return;
        var answer = MessageBox.Show(this,
            $"Stop syncing '{syncer.Pair}'?\n\nNothing is deleted: the files already in the backup stay where they are.",
            "Remove pair", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return;
        _settings.Pairs.RemoveAll(p => p.Id == syncer.Pair.Id);
        _saveAndApply();
    }

    private void TogglePause()
    {
        var syncer = Selected();
        if (syncer == null) return;
        if (syncer.IsPaused) syncer.Resume();
        else syncer.Pause();
        UpdateButtons();
    }

    private void ApproveSelected()
    {
        var syncer = Selected();
        if (syncer == null) return;
        if (syncer.BackupNotRecognised)
        {
            ApproveBackup(syncer);
            return;
        }
        if (syncer.State != PairState.SafetyStop) return;
        var days = syncer.Pair.TrashRetentionDays;
        var answer = MessageBox.Show(this,
            $"{syncer.StatusText}\n\nSource: {syncer.Pair.SourcePath}\nBackup: {syncer.Pair.DestinationPath}\n\n" +
            (days > 0
                ? $"Removed files are moved to the backup's trash folder and kept for {days} day(s)."
                : "Trash is turned off for this pair: removed files are deleted permanently.") +
            "\n\nMake the backup match the source?",
            "Approve deletions", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer == DialogResult.Yes) syncer.ApproveDeletions();
    }

    private void ApproveBackup(PairSyncer syncer)
    {
        var answer = MessageBox.Show(this,
            $"{syncer.StatusText}\n\nBackup: {syncer.Pair.DestinationPath}\n\n" +
            "Only continue if this is the drive you back up to. Mirrorline will mark it as this pair's backup and make it match " +
            "the source, which can copy all your files to it and move files that aren't in the source to its trash folder.\n\n" +
            "Use this backup?",
            "Use this backup", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer == DialogResult.Yes) syncer.ApproveBackup();
        UpdateButtons();
    }

    private void ReviewSelected()
    {
        var syncer = Selected();
        var plan = syncer?.PendingPlan;
        if (syncer == null || plan == null) return;

        using var dialog = new PreviewForm(syncer.Pair, plan);
        switch (dialog.ShowDialog(this))
        {
            case DialogResult.OK:
                syncer.ApprovePlan();
                var settingsPair = _settings.Pairs.FirstOrDefault(p => p.Id == syncer.Pair.Id);
                if (settingsPair != null)
                {
                    settingsPair.RequiresPreview = false;
                    _saveAndApply();
                }
                break;
            case DialogResult.Retry:
                syncer.SyncNow();
                break;
        }
    }

    private void ChangeTheme(ThemeMode mode)
    {
        if (_settings.Theme == mode) return;
        _settings.Theme = mode;
        _saveAndApply();
        var answer = MessageBox.Show(this, "The theme is applied when Mirrorline starts. Restart Mirrorline now?\n\nSyncing resumes automatically.",
            "Theme", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer == DialogResult.Yes) RestartRequested?.Invoke();
    }

    private void ShowAbout()
    {
        var location = Installer.IsRunningInstalledCopy
            ? $"Installed in {Installer.InstallDirectory}"
            : $"Running without installing from {Path.GetDirectoryName(Environment.ProcessPath)}";
        using var about = new AboutForm(location);
        about.ShowDialog(this);
    }

    private void StartUninstall()
    {
        // A separate process runs the uninstall so it can stop this one and remove the exe.
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--uninstall") { UseShellExecute = false });
    }

    private void OpenFolder(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        if (!Directory.Exists(path))
        {
            MessageBox.Show(this, $"Folder does not exist (yet):\n{path}", "Mirrorline", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Process.Start(new ProcessStartInfo(explorer, $"\"{path}\"") { UseShellExecute = false });
    }

    // ---- helpers ---------------------------------------------------------------------------

    private PairSyncer? Selected() =>
        _list.SelectedItems.Count > 0 && _list.SelectedItems[0].Tag is Guid id ? _manager.Find(id) : null;

    private void UpdateButtons()
    {
        var syncer = Selected();
        var has = syncer != null;
        var running = has && syncer!.Pair.Enabled;
        _editButton.Enabled = _removeButton.Enabled = _openButton.Enabled = has;
        _syncButton.Enabled = running && !syncer!.IsPaused;
        _syncButton.Text = has && syncer!.State == PairState.ReviewPending ? "Re-scan" : "Sync now";
        _reviewButton.Visible = has && syncer!.State == PairState.ReviewPending && syncer.PendingPlan != null;
        _pauseButton.Enabled = running;
        _pauseButton.Text = has && syncer!.IsPaused ? "Resume" : "Pause";
        var backupNotRecognised = has && syncer!.State == PairState.Unavailable && syncer.BackupNotRecognised;
        _approveButton.Visible = has && (syncer!.State == PairState.SafetyStop || backupNotRecognised);
        _approveButton.Text = backupNotRecognised ? "Use this backup..." : "Approve deletions";
        _approveButton.ToolTipText = backupNotRecognised
            ? "Confirm that this drive is this pair's backup, although it isn't marked as one"
            : "Continue a sync that was stopped because it would remove a large part of the backup";
    }

    private void FlushLog()
    {
        if (_pendingLog.IsEmpty) return;
        var added = new List<string>();
        while (_pendingLog.TryDequeue(out var entry)) added.Add(entry.ToString());

        _logLines.AddRange(added);
        if (_logLines.Count > MaxLogLines)
        {
            _logLines.RemoveRange(0, _logLines.Count - MaxLogLines);
            _logBox.Text = string.Join(Environment.NewLine, _logLines) + Environment.NewLine;
        }
        else
        {
            _logBox.AppendText(string.Join(Environment.NewLine, added) + Environment.NewLine);
        }
        _logBox.SelectionStart = _logBox.TextLength;
        _logBox.ScrollToCaret();
    }

    private static string StateLabel(PairState state) => state switch
    {
        PairState.Idle => "In sync",
        PairState.Syncing => "Syncing",
        PairState.Paused => "Paused",
        PairState.Unavailable => "Unavailable",
        PairState.SafetyStop => "SAFETY STOP",
        PairState.ReviewPending => "Review needed",
        PairState.Error => "Error",
        PairState.Disabled => "Disabled",
        _ => "Stopped",
    };

    private static Color StateColor(PairState state) => state switch
    {
        PairState.Idle => Theme.Good,
        PairState.Syncing => Theme.Busy,
        PairState.SafetyStop or PairState.Error or PairState.Unavailable or PairState.ReviewPending => Theme.Warning,
        _ => SystemColors.GrayText,
    };
}
