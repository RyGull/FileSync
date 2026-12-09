using System.Globalization;

namespace Mirrorline.Core;

public enum ChangeKind { Created, Changed, Deleted, Renamed }

/// <summary>A change reported by the watcher. Paths are relative to the source root.</summary>
public readonly record struct ChangeEvent(ChangeKind Kind, string Path, string? OldPath = null);

/// <summary>The source or destination is not reachable (drive unplugged, folder missing). Nothing was changed.</summary>
public class SyncUnavailableException(string message) : Exception(message);

/// <summary>
/// The backup folder isn't the one this pair was set up with: its marker file is missing or belongs to another pair, or
/// the folder is gone from a drive that is present (often a different drive that was given the same letter). Nothing was
/// changed; the user can confirm the folder with <see cref="MirrorEngine.EnsureRootsAvailable"/>(adoptBackup: true).
/// </summary>
public sealed class BackupNotRecognisedException(string message) : SyncUnavailableException(message);

/// <summary>A sync was stopped because it would remove an unusually large part of the backup.</summary>
public sealed class SafetyStopException(string message) : Exception(message);

public sealed class SyncResult
{
    public int Copied;
    public int Updated;
    public int Removed;
    public int Moved;
    public int FilesScanned;
    /// <summary>Files left alone because they are over the pair's size limit.</summary>
    public int SkippedTooLarge;
    public long BytesCopied;
    public List<(string Path, string Error)> Failures { get; } = [];

    public bool HasChanges => Copied + Updated + Removed + Moved > 0;

    public override string ToString() =>
        $"{Copied} copied, {Updated} updated, {Moved} moved/renamed, {Removed} removed, {Failures.Count} error(s)" +
        (SkippedTooLarge > 0 ? $", {SkippedTooLarge} over the size limit skipped" : "");
}

/// <summary>
/// One-way mirror of SourceRoot into DestinationRoot. Deleted or overwritten destination files are moved into
/// DestinationRoot\.filesync-trash\yyyy-MM-dd\... and purged after the retention period.
/// Not thread-safe: a single PairSyncer worker drives each engine.
/// </summary>
public sealed class MirrorEngine
{
    private const int MassDeleteMinimumFiles = 100;
    private static readonly TimeSpan FatTimeTolerance = TimeSpan.FromSeconds(2);

    private static readonly EnumerationOptions ListOptions = new()
    {
        RecurseSubdirectories = false,
        AttributesToSkip = 0, // the default skips Hidden and System files
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false,
    };

    private readonly SyncPair _pair;
    private readonly PathFilter _filter;
    private readonly long _maxFileSize;
    private readonly ILog _log;
    private readonly Func<DateTime> _now;
    private readonly string _name;

    /// <summary>Non-null while Preview runs: operations are recorded here instead of touching the disk.</summary>
    private SyncPlan? _plan;

    /// <summary>Token of the operation in progress, for cancelling mid-copy.</summary>
    private CancellationToken _ct;

    /// <summary>Live progress of the current operation, read by the UI.</summary>
    public SyncProgress Progress { get; } = new();

    public string SourceRoot { get; }
    public string DestinationRoot { get; }
    public string TrashRoot { get; }

    public MirrorEngine(SyncPair pair, ILog log, Func<DateTime>? now = null)
    {
        _pair = pair;
        _log = log;
        _now = now ?? (() => DateTime.Now);
        _name = pair.ToString();
        _filter = new PathFilter(pair.Exclusions);
        _maxFileSize = Math.Max(0, pair.MaxFileSizeMB) * (1L << 20);
        SourceRoot = PathUtil.Normalize(pair.SourcePath);
        DestinationRoot = PathUtil.Normalize(pair.DestinationPath);
        TrashRoot = Path.Combine(DestinationRoot, PathFilter.TrashFolderName);
    }

    public PathFilter Filter => _filter;

    /// <summary>Raised (on the sync worker) when this pair's marker was written to, or first found in, the backup folder.</summary>
    public event Action? BackupMarked;

    private string MarkerPath => Path.Combine(DestinationRoot, PathFilter.MarkerFileName);

    /// <summary>
    /// Whether one path already looks the same on both sides (same file, both folders, or absent from both). Used by the
    /// backup watcher: Mirrorline's own copies, renames and trash moves always leave the path in sync, so only changes made
    /// by someone else get through. Thread-safe (reads the disk only).
    /// </summary>
    public bool IsInSync(string rel)
    {
        if (_filter.IsExcluded(rel)) return true;
        try
        {
            var src = SrcPath(rel);
            var dst = DstPath(rel);
            if (IsLink(dst)) return false; // a link in the backup is always replaced
            if (Directory.Exists(src)) return Directory.Exists(dst);
            if (Directory.Exists(dst)) return false;

            var source = new FileInfo(src);
            var backup = new FileInfo(dst);
            if (!source.Exists) return !backup.Exists || TooLarge(backup); // over-limit backup files are left alone
            if (TooLarge(source)) return true;                              // over-limit source files are never copied
            return backup.Exists && IsSameFile(source, backup);
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return false; // can't tell: let the sync worker look at it
        }
    }

    /// <summary>
    /// Checks both roots before any work, and that the backup folder is this pair's own: a pair that has synced before only
    /// writes to a folder holding its marker file, so a different drive that gets the same letter is never written to.
    /// </summary>
    /// <param name="adoptBackup">The user confirmed this backup folder: create it if needed and (re)write the marker.</param>
    public void EnsureRootsAvailable(bool adoptBackup = false) => EnsureRoots(preview: false, adoptBackup);

    private void EnsureRoots(bool preview, bool adoptBackup)
    {
        if (!Directory.Exists(SourceRoot))
            throw new SyncUnavailableException($"Source is not available: {SourceRoot}");

        // Checked before every job, ahead of creating or marking anything: a link, subst or mapped drive made after the pair
        // was set up can put the backup inside its own source, which would copy the backup into itself over and over.
        if (PhysicalPath.Overlap(SourceRoot, DestinationRoot))
            throw new SyncUnavailableException(
                $"Source {SourceRoot} and backup {DestinationRoot} are the same folder or inside each other (through a link, subst drive or network share). Edit the pair.");

        if (!Directory.Exists(DestinationRoot))
        {
            var root = Path.GetPathRoot(DestinationRoot);
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
                throw new SyncUnavailableException($"Destination drive is not available: {DestinationRoot}");
            if (preview) return; // read-only: a missing backup folder previews as empty
            if (_pair.BackupMarked && !adoptBackup)
                throw new BackupNotRecognisedException(
                    $"Backup folder not found: {DestinationRoot}. If another drive now has this drive letter, Mirrorline won't write to it. " +
                    "If this is the right drive, click 'Use this backup'.");
            Directory.CreateDirectory(DestinationRoot);
            _log.Info(_name, $"Created destination folder {DestinationRoot}");
        }

        if (preview) return;

        var marker = ReadMarker();
        if (marker == _pair.Id)
        {
            if (!_pair.BackupMarked) SetBackupMarked();
            return;
        }

        if (!adoptBackup && (_pair.BackupMarked || marker != null))
            throw new BackupNotRecognisedException(marker == null
                ? $"Backup not recognised: {DestinationRoot} has no Mirrorline marker for this pair, so it may be a different drive with the same letter. " +
                  "If this is the right backup, click 'Use this backup'."
                : $"Backup not recognised: {DestinationRoot} is the backup of a different sync pair (possibly on another PC). " +
                  "Two pairs mirroring into one folder would remove each other's files. If this pair should use it, click 'Use this backup'.");

        WriteMarker();
        _log.Info(_name, $"Marked {DestinationRoot} as this pair's backup ({PathFilter.MarkerFileName})");
        SetBackupMarked();
    }

    private void SetBackupMarked()
    {
        _pair.BackupMarked = true;
        BackupMarked?.Invoke();
    }

    /// <summary>The pair ID in the backup's marker file, or null if there is no readable marker.</summary>
    private Guid? ReadMarker()
    {
        if (!File.Exists(MarkerPath) || IsLink(MarkerPath)) return null;
        foreach (var line in File.ReadLines(MarkerPath))
            if (line.StartsWith("pair=", StringComparison.Ordinal) && Guid.TryParse(line.AsSpan(5).Trim(), out var id))
                return id;
        return null;
    }

    private void WriteMarker()
    {
        if (TryGetAttributes(MarkerPath, out var attributes))
        {
            var isDirectory = attributes.HasFlag(FileAttributes.Directory);
            if (isDirectory && !IsLink(MarkerPath))
                throw new IOException($"Cannot mark the backup: {MarkerPath} is a folder. Rename or remove it.");
            ForceDelete(MarkerPath, isDirectory); // an old marker is hidden (can't be overwritten) or could be a link
        }
        File.WriteAllText(MarkerPath,
            "Mirrorline backup marker: identifies this folder as the backup of one sync pair. Deleting it stops syncing until confirmed again." +
            Environment.NewLine + $"pair={_pair.Id}" + Environment.NewLine);
        File.SetAttributes(MarkerPath, FileAttributes.Hidden);
    }

    /// <summary>
    /// Compares the whole tree and makes the destination match the source. A read-only pass first works out what has to
    /// happen (for the safety checks, and so progress has real totals); the copy pass only runs if there is work to do.
    /// </summary>
    public SyncResult FullSync(bool allowMassDelete, CancellationToken ct)
    {
        try
        {
            var plan = BuildPlan(ct, preview: false);

            if (!allowMassDelete)
            {
                if (plan.SourceEmpty)
                    throw new SafetyStopException(
                        $"Safety stop: the source {SourceRoot} is empty but the backup is not. " +
                        "If you really emptied the source, click 'Approve deletions'.");
                if (_pair.MassDeleteSafetyPercent > 0 && plan.RemoveFiles >= MassDeleteMinimumFiles && plan.RemovePercent > _pair.MassDeleteSafetyPercent)
                    throw new SafetyStopException(
                        $"Safety stop: this sync would remove {plan.RemoveFiles:N0} files ({plan.RemovePercent:0}% of the backup). " +
                        "Check the source drive is the right one, then click 'Approve deletions' to continue.");
            }

            var result = new SyncResult { FilesScanned = plan.FilesScanned, SkippedTooLarge = plan.SkippedTooLarge };
            if (plan.HasWork)
            {
                Progress.BeginCopy(plan.CopyCount + plan.UpdateCount, plan.CopyBytes + plan.UpdateBytes);
                _ct = ct;
                var applied = new SyncResult();
                MirrorDirectory("", applied, ct);
                result.Copied = applied.Copied;
                result.Updated = applied.Updated;
                result.Removed = applied.Removed;
                result.BytesCopied = applied.BytesCopied;
                result.Failures.AddRange(applied.Failures);
            }
            else
            {
                result.Failures.AddRange(plan.Errors);
            }

            PurgeTrash();
            return result;
        }
        finally
        {
            _ct = default;
            Progress.End();
        }
    }

    /// <summary>Applies a batch of watcher events. Every path is re-checked against the disk, so order and duplicates don't matter.</summary>
    public SyncResult ApplyChanges(IReadOnlyList<ChangeEvent> changes, bool allowMassDelete, CancellationToken ct)
    {
        EnsureRootsAvailable();
        if (!allowMassDelete) CheckSourceNotEmpty();

        var result = new SyncResult();
        var dirty = new List<string>();
        var seen = new HashSet<string>(PathUtil.Comparer);

        void Mark(string rel)
        {
            if (rel.Length > 0 && !_filter.IsExcluded(rel) && seen.Add(rel))
                dirty.Add(rel);
        }

        foreach (var change in changes)
        {
            switch (change.Kind)
            {
                case ChangeKind.Renamed when change.OldPath != null:
                    if (!_filter.IsExcluded(change.OldPath) && !_filter.IsExcluded(change.Path))
                        Try(change.Path, result, () => TryRenameInDestination(change.OldPath, change.Path, result));
                    Mark(change.OldPath);
                    Mark(change.Path);
                    break;
                case ChangeKind.Changed:
                    // A folder "changes" whenever something inside it changes; the child events cover that.
                    if (!Directory.Exists(SrcPath(change.Path)))
                        Mark(change.Path);
                    break;
                default:
                    Mark(change.Path);
                    break;
            }
        }

        // Windows reports a move between folders as Deleted + Created, not Renamed.
        DetectMoves(dirty, result);

        // A folder in the backup that is a link (junction/symlink) must never be written through: sync the linked
        // folder itself instead, which replaces the link with a real folder.
        for (var i = 0; i < dirty.Count; i++)
        {
            try
            {
                if (LinkedBackupAncestor(dirty[i]) is { } linked) dirty[i] = linked;
            }
            catch (Exception ex) when (IsIoError(ex)) { } // the guards in each operation still apply
        }

        Progress.BeginCopy(0, 0);
        _ct = ct;
        try
        {
            foreach (var rel in CollapseToTopmost(dirty))
            {
                ct.ThrowIfCancellationRequested();
                Try(rel, result, () => SyncPath(rel, result, ct));
            }
        }
        finally
        {
            _ct = default;
            Progress.End();
        }

        return result;
    }

    /// <summary>
    /// Read-only scan: returns everything FullSync would do, without changing anything on either drive.
    /// </summary>
    public SyncPlan Preview(CancellationToken ct)
    {
        try
        {
            var plan = BuildPlan(ct, preview: true);
            plan.Sort();
            return plan;
        }
        finally
        {
            Progress.End();
        }
    }

    private SyncPlan BuildPlan(CancellationToken ct, bool preview)
    {
        EnsureRoots(preview, adoptBackup: false);
        Progress.BeginScan();
        var plan = new SyncPlan
        {
            CreatedAt = DateTime.Now,
            TrashRetentionDays = _pair.TrashRetentionDays,
            SourceEmpty = IsSourceEmptyButBackupNot(),
        };
        var result = new SyncResult();
        _plan = plan;
        try
        {
            MirrorDirectory("", result, ct);
        }
        finally
        {
            _plan = null;
        }
        plan.FilesScanned = result.FilesScanned;
        plan.SkippedTooLarge = result.SkippedTooLarge;
        plan.Errors.AddRange(result.Failures);
        return plan;
    }

    public void PurgeTrash()
    {
        if (!Directory.Exists(TrashRoot)) return;
        if (IsLink(TrashRoot))
        {
            _log.Warn(_name, $"Not purging {TrashRoot}: it is a link to another location");
            return;
        }

        var cutoff = _now().Date.AddDays(-Math.Max(0, _pair.TrashRetentionDays));
        foreach (var dir in Directory.EnumerateDirectories(TrashRoot))
        {
            if (!DateTime.TryParseExact(Path.GetFileName(dir), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                continue;
            if (day >= cutoff) continue;
            try
            {
                ForceDelete(dir, isDirectory: true);
                _log.Info(_name, $"Purged trash folder {Path.GetFileName(dir)}");
            }
            catch (Exception ex) when (IsIoError(ex))
            {
                _log.Warn(_name, $"Could not purge trash folder {dir}: {ex.Message}");
            }
        }
    }

    // ---- core operations -------------------------------------------------------------------

    private void SyncPath(string rel, SyncResult result, CancellationToken ct)
    {
        ThrowIfLinkedAncestor(rel);
        var src = SrcPath(rel);
        if (File.Exists(src))
        {
            var info = new FileInfo(src);
            if (TooLarge(info)) result.SkippedTooLarge++;
            else SyncFile(rel, info, result);
        }
        else if (Directory.Exists(src))
        {
            if (!IsReparsePoint(src))
                MirrorDirectory(rel, result, ct);
        }
        else
        {
            // Re-check the root right before deleting: the drive may have vanished mid-batch.
            if (!Directory.Exists(SourceRoot))
                throw new SyncUnavailableException($"Source is not available: {SourceRoot}");

            // If the parent folder is gone too, it was renamed/moved/deleted and that folder's own event handles this
            // path. Removing it here would trash the file only for the folder rename to copy it back.
            var parent = Path.GetDirectoryName(rel);
            if (!string.IsNullOrEmpty(parent) && !Directory.Exists(SrcPath(parent))) return;

            // Over-limit files on the backup are not managed: never removed.
            var dst = DstPath(rel);
            if (File.Exists(dst) && TooLarge(new FileInfo(dst))) return;

            RemoveFromDestination(rel, result, overwrite: false);
        }
    }

    private void MirrorDirectory(string rel, SyncResult result, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var src = SrcPath(rel);
        var dst = DstPath(rel);

        // If the source folder can't be listed, skip it entirely so nothing in the backup is removed because of a read error.
        List<FileSystemInfo> sourceEntries;
        try
        {
            sourceEntries = [.. new DirectoryInfo(src).EnumerateFileSystemInfos("*", ListOptions)];
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            Fail(rel, result, ex);
            return;
        }

        // A link here (junction/symlink, e.g. planted on the backup drive) is replaced by a real folder, never followed:
        // following it would copy into, and remove files from, whatever it points to.
        var backupIsLink = false;
        if (rel.Length > 0)
        {
            backupIsLink = IsLink(dst);
            if (backupIsLink || File.Exists(dst)) RemoveFromDestination(rel, result, overwrite: true);
            if (backupIsLink || !Directory.Exists(dst))
            {
                if (_plan != null) _plan.DirectoriesToCreate++;
                else Directory.CreateDirectory(dst);
            }
        }

        var sourceNames = new HashSet<string>(PathUtil.Comparer);
        var subdirectories = new List<string>();

        foreach (var entry in sourceEntries)
        {
            var childRel = Join(rel, entry.Name);
            if (_filter.IsExcluded(childRel)) continue;
            sourceNames.Add(entry.Name);

            if (entry is DirectoryInfo dir)
            {
                // Junctions/symlinks are not followed (avoids loops and copying other drives).
                if (!dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    subdirectories.Add(childRel);
            }
            else if (entry is FileInfo file)
            {
                // Over the size limit: skipped. The name stays in sourceNames, so an older, smaller copy on the
                // backup is kept rather than treated as deleted.
                if (TooLarge(file))
                {
                    result.SkippedTooLarge++;
                    continue;
                }
                result.FilesScanned++;
                Progress.FileScanned();
                Try(childRel, result, () => SyncFile(childRel, file, result));
            }
        }

        foreach (var sub in subdirectories)
            MirrorDirectory(sub, result, ct);

        List<FileSystemInfo> destinationEntries;
        try
        {
            // In a preview the backup folder may not exist yet (or is still a file); treat it as empty.
            destinationEntries = _plan != null && (backupIsLink || !Directory.Exists(dst))
                ? []
                : [.. new DirectoryInfo(dst).EnumerateFileSystemInfos("*", ListOptions)];
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            Fail(rel, result, ex);
            return;
        }

        foreach (var entry in destinationEntries)
        {
            if (entry is FileInfo && PathFilter.IsTempFile(entry.Name))
            {
                // Left over from an interrupted copy.
                if (_plan != null) _plan.LeftoverTempFiles++;
                else Try(Join(rel, entry.Name), result, () => ForceDelete(entry.FullName, isDirectory: false));
                continue;
            }

            var childRel = Join(rel, entry.Name);
            if (_filter.IsExcluded(childRel) || sourceNames.Contains(entry.Name)) continue;
            if (entry is FileInfo destinationFile && TooLarge(destinationFile)) continue;

            Try(childRel, result, () => RemoveFromDestination(childRel, result, overwrite: false));
        }
    }

    private void SyncFile(string rel, FileInfo source, SyncResult result)
    {
        var dst = DstPath(rel);
        if (IsLink(dst) || Directory.Exists(dst)) RemoveFromDestination(rel, result, overwrite: true);

        var existing = new FileInfo(dst);
        if (existing.Exists && IsSameFile(source, existing)) return;

        CopyFile(rel, source, existing.Exists, result);
    }

    private void CopyFile(string rel, FileInfo source, bool replacing, SyncResult result)
    {
        if (_plan != null)
        {
            _plan.Add(new PlanAction(replacing ? PlanActionKind.Update : PlanActionKind.Copy, rel, source.Length, 1, IsDirectory: false));
            return;
        }

        ThrowIfLinkedAncestor(rel);
        var dst = DstPath(rel);
        var tmp = dst + PathFilter.TempSuffix;
        EnsureParent(rel);
        // A leftover temp name could be a link; copying onto it would overwrite the file it points to.
        if (IsLink(tmp) || File.Exists(tmp)) ForceDelete(tmp, isDirectory: false);

        var length = source.Length;
        var lastWrite = source.LastWriteTimeUtc;
        try
        {
            // Copy to a temp name first so a half-written file never replaces a good backup copy.
            Progress.StartFile(rel, length);
            FileCopier.Copy(source.FullName, tmp, Progress.FileBytes, _ct);
            File.SetAttributes(tmp, FileAttributes.Normal);
            File.SetLastWriteTimeUtc(tmp, lastWrite);

            source.Refresh();
            if (!source.Exists || source.Length != length || source.LastWriteTimeUtc != lastWrite)
                throw new IOException("File changed while it was being copied; will retry.");

            if (replacing) RemoveFromDestination(rel, result, overwrite: true);
            File.Move(tmp, dst);

            var attributes = source.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System);
            if (attributes != 0) File.SetAttributes(dst, attributes);
        }
        catch
        {
            Progress.FinishFile(success: false);
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception ex) when (IsIoError(ex)) { }
            throw;
        }

        Progress.FinishFile(success: true);
        result.BytesCopied += length;

        if (replacing)
        {
            result.Updated++;
            _log.Info(_name, $"Updated {rel}");
        }
        else
        {
            result.Copied++;
            _log.Info(_name, $"Copied {rel}");
        }
    }

    /// <param name="overwrite">True when the item is being replaced rather than deleted (not counted as a removal).</param>
    private void RemoveFromDestination(string rel, SyncResult result, bool overwrite)
    {
        var dst = DstPath(rel);
        // Attributes of the entry itself: a link is removed as a link (even one whose target is gone), never followed.
        if (!TryGetAttributes(dst, out var attributes)) return;
        var isDirectory = attributes.HasFlag(FileAttributes.Directory);

        if (_plan != null)
        {
            var (files, bytes) = MeasureEntry(dst, isDirectory);
            _plan.Add(new PlanAction(PlanActionKind.Remove, rel, bytes, files, isDirectory));
            return;
        }

        ThrowIfLinkedAncestor(rel);
        if (_pair.TrashRetentionDays <= 0)
        {
            ForceDelete(dst, isDirectory);
        }
        else
        {
            var target = TrashTarget(rel);
            ThrowIfLinkedAncestor(Path.GetRelativePath(DestinationRoot, target));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (isDirectory) Directory.Move(dst, target);
            else File.Move(dst, target);
        }

        if (!overwrite)
        {
            result.Removed++;
            _log.Info(_name, _pair.TrashRetentionDays <= 0 ? $"Deleted {rel}" : $"Removed {rel} (moved to trash)");
        }
    }

    private void TryRenameInDestination(string oldRel, string newRel, SyncResult result)
    {
        // Never move through a linked backup folder; the follow-up sync of these paths replaces the link.
        if (LinkedBackupAncestor(oldRel) != null || LinkedBackupAncestor(newRel) != null) return;
        var oldDst = DstPath(oldRel);
        var newDst = DstPath(newRel);
        if (IsLink(oldDst)) return;
        var isDirectory = Directory.Exists(oldDst);
        if (!isDirectory && !File.Exists(oldDst)) return;

        // Only replay the rename if the source still reflects it (later events in the batch may have changed things).
        var newSrc = SrcPath(newRel);
        if (isDirectory ? !Directory.Exists(newSrc) : !File.Exists(newSrc)) return;

        var caseOnly = !string.Equals(oldRel, newRel, StringComparison.Ordinal) &&
                       string.Equals(oldRel, newRel, PathUtil.Comparison);
        if (!caseOnly)
        {
            if (Exists(SrcPath(oldRel)) || Exists(newDst)) return;
            if (isDirectory && PathUtil.IsAncestorOf(oldRel, newRel)) return;
        }

        EnsureParent(newRel);
        if (caseOnly)
        {
            // Case-only rename on a case-insensitive file system: hop through a temporary name.
            var hop = oldDst + PathFilter.TempSuffix;
            MoveEntry(oldDst, hop, isDirectory);
            MoveEntry(hop, newDst, isDirectory);
        }
        else
        {
            MoveEntry(oldDst, newDst, isDirectory);
        }

        result.Moved++;
        _log.Info(_name, $"Renamed {oldRel} -> {newRel}");
    }

    /// <summary>
    /// Pairs paths that vanished from the source with paths that appeared, and moves the backup copy instead of
    /// re-copying. Files must match name, size and timestamp; folders must match name. Only unambiguous matches are used.
    /// </summary>
    private void DetectMoves(List<string> dirty, SyncResult result)
    {
        var missing = dirty.Where(p => !Exists(SrcPath(p)) && Exists(DstPath(p))).ToList();
        if (missing.Count == 0) return;
        var added = dirty.Where(p => Exists(SrcPath(p)) && !Exists(DstPath(p))).ToList();

        foreach (var addedRel in added)
        {
            var src = SrcPath(addedRel);
            var isDirectory = Directory.Exists(src);
            if (isDirectory && IsReparsePoint(src)) continue;
            var name = Path.GetFileName(addedRel);

            var candidates = missing
                .Where(m => string.Equals(Path.GetFileName(m), name, PathUtil.Comparison))
                .Where(m => isDirectory
                    ? Directory.Exists(DstPath(m))
                    : File.Exists(DstPath(m)) && IsSameFile(new FileInfo(src), new FileInfo(DstPath(m))))
                .Take(2)
                .ToList();
            if (candidates.Count != 1) continue;

            var fromRel = candidates[0];
            if (PathUtil.IsAncestorOf(fromRel, addedRel)) continue;

            Try(addedRel, result, () =>
            {
                if (IsLink(DstPath(fromRel)) || LinkedBackupAncestor(fromRel) != null || LinkedBackupAncestor(addedRel) != null) return;
                EnsureParent(addedRel);
                MoveEntry(DstPath(fromRel), DstPath(addedRel), isDirectory);
                result.Moved++;
                _log.Info(_name, $"Moved {fromRel} -> {addedRel}");
                missing.Remove(fromRel);
            });
        }
    }

    // ---- helpers ---------------------------------------------------------------------------

    private bool IsSourceEmptyButBackupNot()
    {
        bool HasEntries(string root) =>
            Directory.EnumerateFileSystemEntries(root, "*", ListOptions)
                .Any(e => !_filter.IsExcluded(Path.GetFileName(e)) && !PathFilter.IsTempFile(Path.GetFileName(e)));

        return !HasEntries(SourceRoot) && Directory.Exists(DestinationRoot) && HasEntries(DestinationRoot);
    }

    private static (int Files, long Bytes) MeasureEntry(string path, bool isDirectory)
    {
        if (IsLink(path)) return (1, 0); // only the link itself is removed
        if (!isDirectory) return (1, new FileInfo(path).Length);
        var files = 0;
        long bytes = 0;
        var pending = new Stack<DirectoryInfo>([new DirectoryInfo(path)]);
        while (pending.TryPop(out var dir))
        {
            IEnumerable<FileSystemInfo> entries;
            try { entries = [.. dir.EnumerateFileSystemInfos("*", ListOptions)]; }
            catch (Exception ex) when (IsIoError(ex)) { continue; }
            foreach (var entry in entries)
            {
                if (IsLink(entry)) files++;
                else if (entry is DirectoryInfo sub) pending.Push(sub);
                else if (entry is FileInfo file)
                {
                    files++;
                    bytes += file.Length;
                }
            }
        }
        return (files, bytes);
    }

    private void CheckSourceNotEmpty()
    {
        if (IsSourceEmptyButBackupNot())
            throw new SafetyStopException(
                $"Safety stop: the source {SourceRoot} is empty but the backup is not. " +
                "If you really emptied the source, click 'Approve deletions'.");
    }

    /// <summary>Same file if size matches and timestamps match (2s tolerance only when the backup is on a FAT-style volume).</summary>
    internal static bool IsSameFile(FileInfo source, FileInfo destination)
    {
        if (source.Length != destination.Length) return false;
        var s = source.LastWriteTimeUtc;
        var d = destination.LastWriteTimeUtc;
        if (s == d) return true;

        // FAT/exFAT can't store the source's sub-second precision, so allow its rounding.
        var destinationTruncated = d.Ticks % TimeSpan.TicksPerSecond == 0 && s.Ticks % TimeSpan.TicksPerSecond != 0;
        return destinationTruncated && (s - d).Duration() <= FatTimeTolerance;
    }

    /// <summary>Drops paths whose parent folder is also in the list; syncing the parent covers them.</summary>
    private static IEnumerable<string> CollapseToTopmost(List<string> paths)
    {
        var kept = new HashSet<string>(PathUtil.Comparer);
        foreach (var path in paths.OrderBy(p => p.Length))
        {
            var covered = false;
            var parent = Path.GetDirectoryName(path);
            while (!string.IsNullOrEmpty(parent))
            {
                if (kept.Contains(parent)) { covered = true; break; }
                parent = Path.GetDirectoryName(parent);
            }
            if (!covered && kept.Add(path)) yield return path;
        }
    }

    private string TrashTarget(string rel)
    {
        var now = _now();
        var target = Path.Combine(TrashRoot, now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), rel);
        if (!Exists(target)) return target;

        var directory = Path.GetDirectoryName(target)!;
        var stem = Path.GetFileNameWithoutExtension(target);
        var extension = Path.GetExtension(target);
        for (var i = 0; ; i++)
        {
            var suffix = now.ToString("HHmmss-fff", CultureInfo.InvariantCulture) + (i == 0 ? "" : $"-{i}");
            var candidate = Path.Combine(directory, $"{stem} ({suffix}){extension}");
            if (!Exists(candidate)) return candidate;
        }
    }

    private void Try(string rel, SyncResult result, Action action)
    {
        try { action(); }
        catch (Exception ex) when (IsIoError(ex)) { Fail(rel, result, ex); }
    }

    private void Fail(string rel, SyncResult result, Exception ex)
    {
        result.Failures.Add((rel, ex.Message));
        _log.Warn(_name, $"{(rel.Length == 0 ? "(root)" : rel)}: {ex.Message}");
    }

    private void EnsureParent(string rel)
    {
        ThrowIfLinkedAncestor(rel);
        var parent = Path.GetDirectoryName(rel);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(DstPath(parent));
    }

    /// <summary>
    /// The topmost folder above <paramref name="rel"/> (relative to the backup root, rel itself excluded) that is a link,
    /// or null. Anything written below such a folder would land wherever the link points.
    /// </summary>
    private string? LinkedBackupAncestor(string rel)
    {
        var parts = rel.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        var current = "";
        for (var i = 0; i < parts.Length - 1; i++)
        {
            current = Join(current, parts[i]);
            var path = DstPath(current);
            if (IsLink(path)) return current;
            if (!Directory.Exists(path)) return null; // nothing deeper exists yet
        }
        return null;
    }

    private void ThrowIfLinkedAncestor(string rel)
    {
        if (LinkedBackupAncestor(rel) is { } linked)
            throw new IOException($"Not changed: '{linked}' in the backup is a link to another location. It is replaced with a real folder on the next sync.");
    }

    private static void MoveEntry(string from, string to, bool isDirectory)
    {
        if (isDirectory) Directory.Move(from, to);
        else File.Move(from, to);
    }

    /// <summary>Deletes a file or folder tree. Links inside it (and the path itself, if a link) are deleted as links, never followed.</summary>
    private static void ForceDelete(string path, bool isDirectory)
    {
        if (IsLink(path))
        {
            if (isDirectory) Directory.Delete(path, recursive: false); // removes the junction/symlink only
            else File.Delete(path);
            return;
        }
        if (!isDirectory)
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            return;
        }
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", ListOptions))
            ForceDelete(entry.FullName, entry is DirectoryInfo);
        Directory.Delete(path, recursive: false);
    }

    private bool TooLarge(FileInfo file) => _maxFileSize > 0 && file.Length > _maxFileSize;

    /// <summary>
    /// A symbolic link or junction (including a volume mount point), judged on the entry itself without following it.
    /// Other reparse points, such as OneDrive placeholders and deduplicated files, are ordinary files and folders.
    /// </summary>
    private static bool IsLink(string path)
    {
        if (!TryGetAttributes(path, out var attributes) || !attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        return IsLink(attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(path) : new FileInfo(path));
    }

    private static bool IsLink(FileSystemInfo entry) =>
        entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget != null;

    /// <summary>Attributes of the entry itself (a link is not followed). False if nothing exists at the path.</summary>
    private static bool TryGetAttributes(string path, out FileAttributes attributes)
    {
        try
        {
            attributes = File.GetAttributes(path);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            attributes = 0;
            return false;
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try { return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint); }
        catch (Exception ex) when (IsIoError(ex)) { return false; }
    }
    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    private static bool IsIoError(Exception ex) => ex is IOException or UnauthorizedAccessException;
    private static string Join(string rel, string name) => rel.Length == 0 ? name : Path.Combine(rel, name);
    private string SrcPath(string rel) => rel.Length == 0 ? SourceRoot : Path.Combine(SourceRoot, rel);
    private string DstPath(string rel) => rel.Length == 0 ? DestinationRoot : Path.Combine(DestinationRoot, rel);
}
