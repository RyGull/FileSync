using Mirrorline.Core;

namespace Mirrorline.App;

/// <summary>Owns the tray icon, settings, sync manager and main window for the life of the app.</summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly FileLog _log;
    private readonly SyncManager _manager;
    private readonly AppSettings _settings;
    private readonly NotifyIcon _tray;
    private readonly MainForm _form;
    private readonly System.Windows.Forms.Timer _refreshTimer;
    private readonly ToolStripMenuItem _pauseAllItem;
    private readonly Dictionary<Guid, PairState> _lastStates = [];
    private readonly RegisteredWaitHandle _showWindowWait;
    private static readonly TimeSpan BusyHold = TimeSpan.FromSeconds(3);

    private volatile bool _statusDirty = true;
    private bool _showedBusy;
    private bool _pulse;
    private bool _hideHintShown;

    private readonly RegisteredWaitHandle _exitWait;

    public TrayContext(bool startMinimized, EventWaitHandle showWindowSignal, EventWaitHandle exitSignal)
    {
        _log = new FileLog(Installer.LogDirectory);
        _log.Info("", $"Mirrorline {AppInfo.Version} starting");
        ReplaceFileSync();
        _settings = LoadSettings();
        _manager = new SyncManager(_log);
        _manager.StatusChanged += _ => _statusDirty = true;
        _manager.JobCompleted += OnJobCompleted;
        _manager.BackupMarked += OnBackupMarked;

        _form = new MainForm(_manager, _settings, _log, SaveAndApply);
        _form.HiddenToTray += OnFormHidden;
        _form.RestartRequested += Restart;
        _ = _form.Handle; // create the window handle so it can receive Invoke calls while hidden

        _pauseAllItem = new ToolStripMenuItem("Pause all", null, (_, _) => TogglePauseAll());
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("Open Mirrorline", null, (_, _) => ShowWindow()) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(new ToolStripMenuItem("Sync all now", null, (_, _) => { foreach (var s in _manager.Syncers) s.SyncNow(); }));
        menu.Items.Add(_pauseAllItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => ExitApp()));
        menu.Opening += (_, _) => _pauseAllItem.Text = _manager.Syncers.Any(s => s.IsPaused) ? "Resume all" : "Pause all";

        _tray = new NotifyIcon
        {
            Icon = TrayIcons.Paused,
            Text = $"Mirrorline {AppInfo.Version}",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };

        _refreshTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _refreshTimer.Tick += (_, _) => RefreshStatus();
        _refreshTimer.Start();

        // A second launch of the exe signals this event instead of starting another copy.
        _showWindowWait = ThreadPool.RegisterWaitForSingleObject(showWindowSignal,
            (_, _) => _form.BeginInvoke((MethodInvoker)ShowWindow), null, Timeout.Infinite, executeOnlyOnce: false);
        // An installer upgrade or uninstall signals this to shut the running copy down cleanly.
        _exitWait = ThreadPool.RegisterWaitForSingleObject(exitSignal,
            (_, _) => _form.BeginInvoke((MethodInvoker)(() =>
            {
                // Any program running as this user in this session can signal it, so leave a trace of why syncing stopped.
                _log.Warn("", "Exit requested by another program (normally a Mirrorline upgrade or uninstall)");
                ExitApp();
            })), null, Timeout.Infinite, executeOnlyOnce: true);

        TryApplyStartup();
        _manager.Apply(_settings);

        if (!startMinimized || _settings.Pairs.Count == 0) ShowWindow();
    }

    /// <summary>
    /// Mirrorline was called FileSync before 2.0.0. A running FileSync is stopped (it would sync the same pairs and its settings
    /// are about to move), and the installed copy removes the rest of the old install.
    /// </summary>
    private void ReplaceFileSync()
    {
        if (LegacyFileSync.IsRunning)
        {
            try
            {
                LegacyFileSync.Stop();
                _log.Info("", "Stopped FileSync (the previous name of Mirrorline)");
            }
            catch (TimeoutException ex)
            {
                _log.Warn("", ex.Message);
                MessageBox.Show($"{ex.Message}\n\nUntil it exits, both would sync the same pairs.", "Mirrorline",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        if (!Installer.IsRunningInstalledCopy) return; // a portable copy leaves the old install alone
        try
        {
            var removed = LegacyFileSync.Retire();
            if (removed.Count > 0) _log.Info("", $"Removed the old FileSync install: {string.Join(", ", removed)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _log.Warn("", $"Could not fully remove the old FileSync install (will retry next start): {ex.Message}");
        }
    }

    private AppSettings LoadSettings()
    {
        var path = SettingsStore.DefaultPath;
        try
        {
            if (SettingsStore.MigrateLegacy(SettingsStore.LegacyPaths, path) is { } movedFrom)
                _log.Info("", $"Moved settings from {movedFrom} to {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Read the old file this time; the next save writes the new location.
            _log.Warn("", $"Could not move settings to {path}: {ex.Message}");
            path = SettingsStore.ExistingPath(path, SettingsStore.LegacyPaths);
        }

        try
        {
            return SettingsStore.Load(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            var backup = path + $".broken-{DateTime.Now:yyyyMMdd-HHmmss}";
            try { File.Copy(path, backup, overwrite: true); } catch (IOException) { }
            MessageBox.Show($"Could not read settings ({ex.Message}).\n\nA copy was saved to:\n{backup}\n\nStarting with no sync pairs.",
                "Mirrorline", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return new AppSettings();
        }
    }

    private void SaveAndApply()
    {
        try
        {
            SettingsStore.Save(SettingsStore.DefaultPath, _settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Could not save settings: {ex.Message}", "Mirrorline", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        TryApplyStartup();
        _manager.Apply(_settings);
        _statusDirty = true;
    }

    private void TryApplyStartup()
    {
        try
        {
            StartupRegistration.Apply(_settings.StartWithWindows);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            _log.Warn("", $"Could not update the Windows startup entry: {ex.Message}");
        }
    }

    private void RefreshStatus()
    {
        var syncers = _manager.Syncers;
        var now = DateTime.UtcNow;
        var working = syncers.Where(s => s.State == PairState.Syncing).ToList();
        var recentlyActive = syncers.Any(s => now - s.LastActivityUtc < BusyHold);
        var busy = working.Count > 0 || recentlyActive;

        // Progress changes without state changes, so keep refreshing while work runs and until the busy hold ends.
        if (!_statusDirty && working.Count == 0 && busy == _showedBusy) return;
        _statusDirty = false;
        _showedBusy = busy;
        _pulse = working.Count > 0 && !_pulse;

        _form.RefreshPairs();
        _tray.Icon = TrayIcons.For(syncers, busy, _pulse);

        var problems = syncers.Count(s => s.State is PairState.SafetyStop or PairState.Error or PairState.Unavailable or PairState.ReviewPending);
        var text = problems > 0 ? $"Mirrorline - {problems} pair(s) need attention"
            : working.Count > 1 ? $"Mirrorline - {working.Count} pairs syncing"
            : working.Count == 1 ? "Mirrorline - " + (Format.ProgressShort(working[0].Progress.Snapshot()) is { Length: > 0 } p ? p : "syncing")
            : $"Mirrorline - {syncers.Count(s => s.State == PairState.Idle)} pair(s) in sync";
        _tray.Text = text.Length > 63 ? text[..63] : text;

        foreach (var syncer in syncers)
        {
            _lastStates.TryGetValue(syncer.Pair.Id, out var previous);
            _lastStates[syncer.Pair.Id] = syncer.State;
            if (previous == syncer.State) continue;

            switch (syncer.State)
            {
                case PairState.ReviewPending:
                    _tray.ShowBalloonTip(10000, $"{syncer.Pair}: review before first sync",
                        "Open Mirrorline and click 'Review changes' to see what will be copied and moved to trash.", ToolTipIcon.Info);
                    break;
                case PairState.SafetyStop:
                    _tray.ShowBalloonTip(10000, $"{syncer.Pair}: safety stop", syncer.StatusText, ToolTipIcon.Warning);
                    break;
                case PairState.Unavailable:
                case PairState.Error:
                    _tray.ShowBalloonTip(10000, $"{syncer.Pair}: not syncing", syncer.StatusText, ToolTipIcon.Error);
                    break;
            }
        }
    }

    /// <summary>Saves that a pair's backup now carries its marker, so a drive without it is never synced to.</summary>
    private void OnBackupMarked(PairSyncer syncer)
    {
        var id = syncer.Pair.Id;
        _form.BeginInvoke((MethodInvoker)(() =>
        {
            var pair = _settings.Pairs.FirstOrDefault(p => p.Id == id);
            if (pair == null || pair.BackupMarked) return;
            pair.BackupMarked = true;
            try
            {
                SettingsStore.Save(SettingsStore.DefaultPath, _settings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Warn(pair.ToString(), $"Could not save settings: {ex.Message}");
            }
        }));
    }

    private void OnJobCompleted(PairSyncer syncer, SyncSummary summary)
    {
        if (!summary.IsLarge) return;
        var (title, body) = Format.Summary(syncer.Pair.ToString(), summary);
        _form.BeginInvoke((MethodInvoker)(() =>
        {
            if (_tray.Visible)
                _tray.ShowBalloonTip(10000, title, body, summary.Result.Failures.Count > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }));
    }

    private void TogglePauseAll()
    {
        var resume = _manager.Syncers.Any(s => s.IsPaused);
        foreach (var syncer in _manager.Syncers.Where(s => s.Pair.Enabled))
        {
            if (resume) syncer.Resume();
            else syncer.Pause();
        }
    }

    private void OnFormHidden()
    {
        if (_hideHintShown) return;
        _hideHintShown = true;
        _tray.ShowBalloonTip(5000, "Mirrorline is still running", "Syncing continues in the background. Right-click the tray icon to exit.", ToolTipIcon.Info);
    }

    private void ShowWindow()
    {
        _form.Show();
        if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
        _form.Activate();
        _form.BringToFront();
    }

    private void Restart()
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--restart") { UseShellExecute = false });
        ExitApp();
    }

    private void ExitApp()
    {
        if (!_tray.Visible) return; // already exiting
        _log.Info("", "Mirrorline exiting");
        _refreshTimer.Stop();
        _showWindowWait.Unregister(null);
        _exitWait.Unregister(null);
        _tray.Visible = false;
        _manager.Dispose();
        _form.ExitRequested = true;
        _form.Close();
        _tray.Dispose();
        ExitThread();
    }
}
