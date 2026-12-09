namespace FileSync.Core;

/// <summary>A finished sync job, for "sync finished" notifications.</summary>
/// <param name="Initial">The first full sync after the user approved a preview.</param>
public sealed record SyncSummary(bool FullScan, bool Initial, SyncResult Result, TimeSpan Duration)
{
    /// <summary>Worth telling the user about: large or slow jobs only, so live edits stay silent.</summary>
    public bool IsLarge => Initial || (Result.HasChanges &&
        (Result.BytesCopied >= 1L << 30 || Result.Copied + Result.Updated + Result.Removed >= 1000 || Duration >= TimeSpan.FromMinutes(1)));
}

public enum PairState { Stopped, Disabled, Idle, Syncing, Paused, Unavailable, SafetyStop, Error, ReviewPending }

/// <summary>
/// Keeps one SyncPair mirrored: a FileSystemWatcher feeds change events into a debounced queue, and a periodic full
/// scan catches anything the watcher missed (buffer overflow, changes made while the app wasn't running).
/// All disk work happens on a single background worker.
/// </summary>
public sealed class PairSyncer : IDisposable
{
    private const int MaxPendingEvents = 50_000;

    private readonly ILog _log;
    private readonly MirrorEngine _engine;
    private readonly string _name;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _signal = new(0);

    private List<ChangeEvent> _pending = [];
    private DateTime _firstPendingUtc;
    private DateTime _lastEventUtc;
    private readonly Dictionary<string, DateTime> _retryDue = new(PathUtil.Comparer);
    private bool _fullSyncRequested;
    private bool _allowMassDeleteOnce;
    private bool _adoptBackupOnce;
    private bool _paused;
    private bool _awaitingReview;
    private bool _previewRequested;
    private SyncPlan? _plan;
    private bool _initialSyncPending;
    private long _lastActivityTicks;
    private DateTime _nextFullSyncUtc;

    private FileSystemWatcher? _watcher;
    private FileSystemWatcher? _backupWatcher;

    private bool _watcherFaulted;
    private CancellationTokenSource? _cts;
    /// <summary>Cancels just the job in progress (pause), as opposed to _cts which stops the worker.</summary>
    private CancellationTokenSource? _jobCts;
    private Task? _worker;

    /// <summary>Wait this long after the last change before syncing (lets files finish writing).</summary>
    public TimeSpan QuietPeriod { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>Sync at least this often during continuous activity.</summary>
    public TimeSpan MaxBatchDelay { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan UnavailableRetryDelay { get; init; } = TimeSpan.FromSeconds(60);

    public SyncPair Pair { get; }
    public PairState State { get; private set; } = PairState.Stopped;
    public string StatusText { get; private set; } = "";
    public DateTime? LastFullSync { get; private set; }

    /// <summary>
    /// Unavailable because the backup folder isn't this pair's (marker missing or another pair's, or the folder is gone
    /// from a drive that is present). The user can confirm it with <see cref="ApproveBackup"/>.
    /// </summary>
    public bool BackupNotRecognised { get; private set; }
    public string TrashRoot => _engine.TrashRoot;

    /// <summary>The dry-run waiting for approval (State == ReviewPending), otherwise null.</summary>
    public SyncPlan? PendingPlan { get { lock (_lock) return _plan; } }

    public event Action<PairSyncer>? StatusChanged;
    public event Action<PairSyncer, SyncSummary>? JobCompleted;

    /// <summary>Raised on the worker when the backup was marked as this pair's, so the app can save <see cref="SyncPair.BackupMarked"/>.</summary>
    public event Action<PairSyncer>? BackupMarked;

    public SyncProgress Progress => _engine.Progress;

    /// <summary>When the pair last did any work (UTC), so the UI can show activity that finished between refreshes.</summary>
    public DateTime LastActivityUtc => new(Interlocked.Read(ref _lastActivityTicks), DateTimeKind.Utc);

    public PairSyncer(SyncPair pair, ILog log)
    {
        Pair = pair;
        _log = log;
        _name = pair.ToString();
        _engine = new MirrorEngine(pair, log);
        _engine.BackupMarked += () => BackupMarked?.Invoke(this);
        _awaitingReview = pair.RequiresPreview;
        if (!pair.Enabled) SetState(PairState.Disabled, "Disabled");
    }

    public void Start()
    {
        if (!Pair.Enabled || _worker != null) return;
        _cts = new CancellationTokenSource();
        lock (_lock)
        {
            if (_awaitingReview) _previewRequested = true;
            else _fullSyncRequested = true;
        }
        SetState(PairState.Idle, "Starting...");
        _log.Info(_name, $"Started: {_engine.SourceRoot} -> {_engine.DestinationRoot}");
        _worker = Task.Factory.StartNew(() => RunAsync(_cts.Token), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
    }

    /// <summary>Stops watching. Waits briefly for an in-progress file copy; an interrupted copy only leaves a temp file that the next scan removes.</summary>
    public void Stop(TimeSpan? wait = null)
    {
        if (_worker == null) return;
        _cts!.Cancel();
        DisposeWatcher();
        try { _worker.Wait(wait ?? TimeSpan.FromSeconds(5)); }
        catch (AggregateException) { }
        _worker = null;
        _cts.Dispose();
        _cts = null;
        SetState(Pair.Enabled ? PairState.Stopped : PairState.Disabled, Pair.Enabled ? "Stopped" : "Disabled");
    }

    /// <summary>Runs a full scan now, or re-scans the preview if the pair is waiting for review.</summary>
    public void SyncNow()
    {
        lock (_lock)
        {
            if (_awaitingReview) _previewRequested = true;
            else _fullSyncRequested = true;
        }
        Wake();
    }

    /// <summary>
    /// Starts real syncing after the user reviewed the preview. The mass-delete safety stop is skipped for this one
    /// sync because the user has just seen exactly what will be removed.
    /// </summary>
    public void ApprovePlan()
    {
        lock (_lock)
        {
            if (!_awaitingReview) return;
            _awaitingReview = false;
            _plan = null;
            _allowMassDeleteOnce = true;
            _adoptBackupOnce = true; // the user reviewed what is in this backup folder
            _fullSyncRequested = true;
            _initialSyncPending = true;
        }
        _log.Info(_name, "Preview approved by user - starting sync");
        Wake();
    }

    /// <summary>
    /// The user confirmed that the backup folder is the right one although it isn't marked as this pair's: mark it and sync.
    /// The mass-delete safety stop still applies.
    /// </summary>
    public void ApproveBackup()
    {
        lock (_lock)
        {
            _adoptBackupOnce = true;
            _fullSyncRequested = true;
        }
        _log.Warn(_name, $"Backup folder {_engine.DestinationRoot} confirmed by user");
        Wake();
    }

    public void ApproveDeletions()
    {
        lock (_lock)
        {
            _allowMassDeleteOnce = true;
            _fullSyncRequested = true;
        }
        _log.Warn(_name, "Deletions approved by user");
        Wake();
    }

    /// <summary>Stops watching and cancels any copy in progress (a half-copied file is discarded). Resume re-scans.</summary>
    public void Pause()
    {
        lock (_lock)
        {
            _paused = true;
            _jobCts?.Cancel();
        }
        DisposeWatcher();
        SetState(PairState.Paused, "Paused");
        _log.Info(_name, "Paused");
    }

    public void Resume()
    {
        lock (_lock)
        {
            _paused = false;
            // Changes made while paused weren't watched.
            if (_awaitingReview) _previewRequested = true;
            else _fullSyncRequested = true;
        }
        _log.Info(_name, "Resumed");
        Wake();
    }

    public bool IsPaused { get { lock (_lock) return _paused; } }

    public void Dispose()
    {
        Stop();
        _signal.Dispose();
    }

    // ---- worker ----------------------------------------------------------------------------

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _signal.WaitAsync(NextWakeDelay(), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var job = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lock (_lock) _jobCts = job;
            try
            {
                DoWork(job.Token);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                _log.Info(_name, "Sync interrupted by pause - it will continue with a fresh scan on resume");
            }
            catch (Exception ex)
            {
                _log.Error(_name, $"Unexpected error: {ex}");
                SetState(PairState.Error, ex.Message);
                lock (_lock) _nextFullSyncUtc = DateTime.UtcNow + UnavailableRetryDelay;
            }
            finally
            {
                lock (_lock) _jobCts = null;
                job.Dispose();
            }

            // A job that was finishing as the user paused may have set another state.
            if (IsPaused && State != PairState.Paused) SetState(PairState.Paused, "Paused");
        }
    }

    private void DoWork(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        bool fullSync;
        bool allowMassDelete;
        var adoptBackup = false;
        List<ChangeEvent>? batch = null;

        if (DoPreviewWork(now, ct)) return;

        lock (_lock)
        {
            if (_paused) return;
            // After a safety stop nothing runs until the user approves or asks for a re-check.
            if (State == PairState.SafetyStop && !_fullSyncRequested) return;

            fullSync = _fullSyncRequested || now >= _nextFullSyncUtc;
            allowMassDelete = _allowMassDeleteOnce;

            if (fullSync)
            {
                // The full scan covers everything queued so far.
                adoptBackup = _adoptBackupOnce;
                _fullSyncRequested = false;
                _allowMassDeleteOnce = false;
                _adoptBackupOnce = false;
                _pending = [];
                _retryDue.Clear();
            }
            else
            {
                var batchReady = _pending.Count > 0 && (now - _lastEventUtc >= QuietPeriod || now - _firstPendingUtc >= MaxBatchDelay);
                var dueRetries = _retryDue.Where(r => r.Value <= now).Select(r => r.Key).ToList();
                if (batchReady || dueRetries.Count > 0)
                {
                    batch = batchReady ? _pending : [];
                    if (batchReady) _pending = [];
                    foreach (var path in dueRetries)
                    {
                        _retryDue.Remove(path);
                        batch.Add(new ChangeEvent(ChangeKind.Created, path));
                    }
                }
            }
        }

        if (fullSync) RunFullSync(allowMassDelete, adoptBackup, ct);
        else if (batch != null) RunBatch(batch, ct);
    }

    /// <summary>While a pair awaits review, the only work is (re)building the preview. Returns true if the pair is awaiting review.</summary>
    private bool DoPreviewWork(DateTime now, CancellationToken ct)
    {
        lock (_lock)
        {
            if (!_awaitingReview) return false;
            if (_paused) return true;
            var retryDue = _plan == null && State is PairState.Unavailable or PairState.Error && now >= _nextFullSyncUtc;
            if (!_previewRequested && !retryDue) return true;
            _previewRequested = false;
        }

        Guarded(ct, () =>
        {
            SetState(PairState.Syncing, "Scanning to preview the first sync (nothing is changed)...");
            var plan = _engine.Preview(ct);
            lock (_lock)
            {
                if (!_awaitingReview) return; // approved meanwhile
                _plan = plan;
            }
            _log.Info(_name, $"Preview ready: {plan.CopyCount:N0} to copy, {plan.UpdateCount:N0} to update, {plan.RemoveFiles:N0} to move to trash");
            SetState(PairState.ReviewPending, plan.HasChanges
                ? $"Review needed: {plan.CopyCount:N0} to copy, {plan.UpdateCount:N0} to update, {plan.RemoveFiles:N0} to remove. Click 'Review changes'."
                : "Review needed: backup already matches the source. Click 'Review changes' to start syncing.");
        });
        return true;
    }

    private void RunFullSync(bool allowMassDelete, bool adoptBackup, CancellationToken ct)
    {
        Guarded(ct, () =>
        {
            _engine.EnsureRootsAvailable(adoptBackup);
            EnsureWatcher();
            SetState(PairState.Syncing, "Full scan in progress...");
            var started = DateTime.Now;
            var result = _engine.FullSync(allowMassDelete, ct);
            LastFullSync = DateTime.Now;
            QueueRetries(result);
            bool initial;
            lock (_lock)
            {
                initial = _initialSyncPending;
                _initialSyncPending = false;
            }
            Completed(new SyncSummary(FullScan: true, initial, result, DateTime.Now - started));
            _log.Info(_name, $"Full scan finished in {(DateTime.Now - started).TotalSeconds:0.0}s: {result} ({result.FilesScanned:N0} files checked)");
            var next = Pair.NextFullScanUtc(DateTime.UtcNow);
            lock (_lock) _nextFullSyncUtc = next;
            var nextText = next.ToLocalTime().Date == DateTime.Today ? $"{next.ToLocalTime():HH:mm}" : $"{next.ToLocalTime():ddd HH:mm}";
            SetState(PairState.Idle, result.Failures.Count > 0
                ? $"Watching - {result.Failures.Count} file(s) failed, retrying"
                : $"Watching - in sync (next full scan {nextText})");
        });
    }

    private void RunBatch(List<ChangeEvent> batch, CancellationToken ct)
    {
        Guarded(ct, () =>
        {
            SetState(PairState.Syncing, $"Syncing {batch.Count} change(s)...");
            var started = DateTime.Now;
            var result = _engine.ApplyChanges(batch, allowMassDelete: false, ct);
            QueueRetries(result);
            if (result.HasChanges) Completed(new SyncSummary(FullScan: false, Initial: false, result, DateTime.Now - started));
            if (result.HasChanges || result.Failures.Count > 0)
                _log.Info(_name, $"Changes applied: {result}");
            SetState(PairState.Idle, result.Failures.Count > 0
                ? $"Watching - {result.Failures.Count} file(s) failed, retrying"
                : $"Watching - in sync (last change {DateTime.Now:HH:mm:ss})");
        });
    }

    private void Guarded(CancellationToken ct, Action action)
    {
        try
        {
            action();
            BackupNotRecognised = false;
        }
        catch (SyncUnavailableException ex)
        {
            BackupNotRecognised = ex is BackupNotRecognisedException;
            DisposeWatcher();
            _log.Warn(_name, ex.Message + " - will retry");
            SetState(PairState.Unavailable, ex.Message);
            lock (_lock)
            {
                _fullSyncRequested = false;
                _nextFullSyncUtc = DateTime.UtcNow + UnavailableRetryDelay;
            }
        }
        catch (SafetyStopException ex)
        {
            BackupNotRecognised = false;
            _log.Warn(_name, ex.Message);
            SetState(PairState.SafetyStop, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !ct.IsCancellationRequested)
        {
            _log.Error(_name, ex.Message);
            SetState(PairState.Error, ex.Message);
            lock (_lock) _nextFullSyncUtc = DateTime.UtcNow + UnavailableRetryDelay;
        }
    }

    private void QueueRetries(SyncResult result)
    {
        if (result.Failures.Count == 0) return;
        var due = DateTime.UtcNow + RetryDelay;
        lock (_lock)
            foreach (var (path, _) in result.Failures)
                if (path.Length > 0) _retryDue[path] = due;
    }

    private TimeSpan NextWakeDelay()
    {
        var now = DateTime.UtcNow;
        var next = now + TimeSpan.FromMinutes(1);
        lock (_lock)
        {
            if (_fullSyncRequested || _previewRequested) return TimeSpan.Zero;
            if (_nextFullSyncUtc < next) next = _nextFullSyncUtc;
            if (_pending.Count > 0)
            {
                var batchAt = _lastEventUtc + QuietPeriod;
                var maxAt = _firstPendingUtc + MaxBatchDelay;
                var at = batchAt < maxAt ? batchAt : maxAt;
                if (at < next) next = at;
            }
            foreach (var due in _retryDue.Values)
                if (due < next) next = due;
        }
        var delay = next - now;
        return delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
    }

    // ---- watcher ---------------------------------------------------------------------------

    private void EnsureWatcher()
    {
        lock (_lock)
        {
            if (_watcher != null && !_watcherFaulted) return;
        }
        DisposeWatcher();

        var watcher = new FileSystemWatcher(_engine.SourceRoot)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        watcher.Created += (_, e) => Enqueue(ChangeKind.Created, e.FullPath, null);
        watcher.Changed += (_, e) => Enqueue(ChangeKind.Changed, e.FullPath, null);
        watcher.Deleted += (_, e) => Enqueue(ChangeKind.Deleted, e.FullPath, null);
        watcher.Renamed += (_, e) => Enqueue(ChangeKind.Renamed, e.FullPath, e.OldFullPath);
        watcher.Error += (_, e) => OnWatcherError(e.GetException());
        watcher.EnableRaisingEvents = true;

        // The backup is watched too, so a file deleted, edited or added there by hand is put right straight away
        // instead of at the next full scan.
        var backupWatcher = new FileSystemWatcher(_engine.DestinationRoot)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        backupWatcher.Created += (_, e) => OnBackupChanged(e.FullPath, isChangedEvent: false);
        backupWatcher.Changed += (_, e) => OnBackupChanged(e.FullPath, isChangedEvent: true);
        backupWatcher.Deleted += (_, e) => OnBackupChanged(e.FullPath, isChangedEvent: false);
        backupWatcher.Renamed += (_, e) =>
        {
            OnBackupChanged(e.OldFullPath, isChangedEvent: false);
            OnBackupChanged(e.FullPath, isChangedEvent: false);
        };
        backupWatcher.Error += (_, e) => OnWatcherError(e.GetException());
        backupWatcher.EnableRaisingEvents = true;

        lock (_lock)
        {
            _watcher = watcher;
            _backupWatcher = backupWatcher;
            _watcherFaulted = false;
        }
    }

    private void OnBackupChanged(string fullPath, bool isChangedEvent)
    {
        var rel = Path.GetRelativePath(_engine.DestinationRoot, fullPath);
        if (rel == "." || rel.StartsWith("..", StringComparison.Ordinal)) return;
        // A folder's timestamp changes whenever something inside it changes; the child's own event covers that.
        if (isChangedEvent && Directory.Exists(fullPath)) return;
        // FileSync's own writes leave the path matching the source, so they stop here; only outside changes get through.
        if (_engine.IsInSync(rel)) return;

        // Re-checking the path against the source repairs it: restore if missing or edited, trash if it shouldn't exist.
        AddPending(new ChangeEvent(ChangeKind.Created, rel));
    }

    private void DisposeWatcher()
    {
        FileSystemWatcher? watcher, backupWatcher;
        lock (_lock)
        {
            watcher = _watcher;
            backupWatcher = _backupWatcher;
            _watcher = null;
            _backupWatcher = null;
        }
        foreach (var w in new[] { watcher, backupWatcher })
        {
            if (w == null) continue;
            w.EnableRaisingEvents = false;
            w.Dispose();
        }
    }

    private void OnWatcherError(Exception ex)
    {
        _log.Warn(_name, $"Watcher error ({ex.Message}) - running a full scan to catch up");
        lock (_lock)
        {
            _watcherFaulted = true;
            _fullSyncRequested = true;
        }
        Wake();
    }

    private void Enqueue(ChangeKind kind, string fullPath, string? oldFullPath)
    {
        var rel = Path.GetRelativePath(_engine.SourceRoot, fullPath);
        if (rel == "." || rel.StartsWith("..", StringComparison.Ordinal)) return;
        var oldRel = oldFullPath == null ? null : Path.GetRelativePath(_engine.SourceRoot, oldFullPath);

        if (kind != ChangeKind.Renamed && _engine.Filter.IsExcluded(rel)) return;
        AddPending(new ChangeEvent(kind, rel, oldRel));
    }

    private void AddPending(ChangeEvent change)
    {
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            if (_pending.Count >= MaxPendingEvents)
            {
                // Too much at once (e.g. huge paste); a full scan is cheaper than replaying every event.
                _pending = [];
                _fullSyncRequested = true;
            }
            else
            {
                if (_pending.Count == 0) _firstPendingUtc = now;
                _pending.Add(change);
            }
            _lastEventUtc = now;
        }
        Wake();
    }

    private void Wake()
    {
        try
        {
            if (_signal.CurrentCount == 0) _signal.Release();
        }
        catch (ObjectDisposedException) { }
    }

    private void Completed(SyncSummary summary)
    {
        if (summary.Result.HasChanges) MarkActivity();
        JobCompleted?.Invoke(this, summary);
    }

    private void MarkActivity() => Interlocked.Exchange(ref _lastActivityTicks, DateTime.UtcNow.Ticks);

    private void SetState(PairState state, string text)
    {
        if (state == PairState.Syncing) MarkActivity();
        State = state;
        StatusText = text;
        StatusChanged?.Invoke(this);
    }
}
