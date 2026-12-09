namespace Mirrorline.Core;

public enum ProgressPhase { Idle, Scanning, Copying }

/// <summary>Point-in-time copy of a pair's progress, safe to read from the UI thread.</summary>
public readonly record struct ProgressSnapshot(
    ProgressPhase Phase,
    long FilesScanned,
    long FilesDone,
    long FilesTotal,
    long BytesDone,
    long BytesTotal,
    string? CurrentFile,
    long CurrentFileDone,
    long CurrentFileSize,
    TimeSpan Elapsed)
{
    public bool Active => Phase != ProgressPhase.Idle;
    public bool HasTotals => FilesTotal > 0;

    public double BytesPerSecond => Phase == ProgressPhase.Copying && Elapsed.TotalSeconds >= 1 ? BytesDone / Elapsed.TotalSeconds : 0;

    public double? Percent => BytesTotal > 0 ? Math.Min(100, BytesDone * 100.0 / BytesTotal)
        : FilesTotal > 0 ? Math.Min(100, FilesDone * 100.0 / FilesTotal)
        : null;

    /// <summary>Estimated time left, once enough has been copied to measure the speed.</summary>
    public TimeSpan? Remaining
    {
        get
        {
            var rate = BytesPerSecond;
            if (BytesTotal <= 0 || rate <= 0 || Elapsed < TimeSpan.FromSeconds(5)) return null;
            return TimeSpan.FromSeconds(Math.Max(0, BytesTotal - BytesDone) / rate);
        }
    }
}

/// <summary>Live progress, written by the sync worker and read by the UI. All members are thread-safe.</summary>
public sealed class SyncProgress
{
    private readonly object _lock = new();
    private ProgressPhase _phase;
    private long _scanned, _filesDone, _filesTotal, _bytesDone, _bytesTotal, _currentDone, _currentSize;
    private string? _currentFile;
    private DateTime _phaseStartedUtc;

    public ProgressSnapshot Snapshot()
    {
        lock (_lock)
        {
            return new ProgressSnapshot(_phase, _scanned, _filesDone, _filesTotal, _bytesDone + _currentDone, _bytesTotal,
                _currentFile, _currentDone, _currentSize, _phase == ProgressPhase.Idle ? TimeSpan.Zero : DateTime.UtcNow - _phaseStartedUtc);
        }
    }

    internal void BeginScan()
    {
        lock (_lock)
        {
            Reset(ProgressPhase.Scanning);
        }
    }

    /// <param name="files">Files to copy (0 if unknown, e.g. a batch of live changes).</param>
    internal void BeginCopy(long files, long bytes)
    {
        lock (_lock)
        {
            var scanned = _scanned;
            Reset(ProgressPhase.Copying);
            _scanned = scanned;
            _filesTotal = files;
            _bytesTotal = bytes;
        }
    }

    internal void FileScanned()
    {
        lock (_lock) if (_phase == ProgressPhase.Scanning) _scanned++;
    }

    internal void StartFile(string rel, long size)
    {
        lock (_lock)
        {
            _currentFile = rel;
            _currentSize = size;
            _currentDone = 0;
        }
    }

    internal void FileBytes(long done)
    {
        lock (_lock) _currentDone = done;
    }

    internal void FinishFile(bool success)
    {
        lock (_lock)
        {
            if (success)
            {
                _filesDone++;
                _bytesDone += _currentSize;
            }
            _currentFile = null;
            _currentDone = _currentSize = 0;
        }
    }

    internal void End()
    {
        lock (_lock) Reset(ProgressPhase.Idle);
    }

    private void Reset(ProgressPhase phase)
    {
        _phase = phase;
        _scanned = _filesDone = _filesTotal = _bytesDone = _bytesTotal = _currentDone = _currentSize = 0;
        _currentFile = null;
        _phaseStartedUtc = DateTime.UtcNow;
    }
}
