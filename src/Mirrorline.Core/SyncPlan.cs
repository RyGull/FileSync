namespace Mirrorline.Core;

public enum PlanActionKind { Remove, Update, Copy }

/// <param name="Files">Number of files affected (more than 1 for a folder removal).</param>
public sealed record PlanAction(PlanActionKind Kind, string Path, long Bytes, int Files, bool IsDirectory);

/// <summary>What a full sync would do, produced by MirrorEngine.Preview without changing anything.</summary>
public sealed class SyncPlan
{
    /// <summary>Copies are listed individually up to this many; beyond that only totals are kept (a first backup can be millions of files).</summary>
    public const int MaxListedCopies = 100_000;

    private readonly List<PlanAction> _actions = [];

    public IReadOnlyList<PlanAction> Actions => _actions;
    public DateTime CreatedAt { get; init; }
    public int TrashRetentionDays { get; init; }
    public bool SourceEmpty { get; init; }
    public int FilesScanned { get; set; }
    public List<(string Path, string Error)> Errors { get; } = [];

    public int CopyCount { get; private set; }
    public long CopyBytes { get; private set; }
    public int UpdateCount { get; private set; }
    public long UpdateBytes { get; private set; }
    public int RemoveFiles { get; private set; }
    public long RemoveBytes { get; private set; }
    public int UnlistedCopies { get; private set; }
    public int DirectoriesToCreate { get; set; }
    public int SkippedTooLarge { get; set; }
    public int LeftoverTempFiles { get; set; }

    public bool HasChanges => CopyCount + UpdateCount + RemoveFiles + DirectoriesToCreate > 0 || _actions.Any(a => a.Kind == PlanActionKind.Remove);

    /// <summary>True if a sync would change anything, including housekeeping the user doesn't need to review.</summary>
    public bool HasWork => HasChanges || LeftoverTempFiles > 0;

    /// <summary>Share of the files currently in the backup that would be moved to trash.</summary>
    public double RemovePercent
    {
        get
        {
            var backupFiles = FilesScanned - CopyCount + RemoveFiles;
            return backupFiles <= 0 ? 0 : RemoveFiles * 100.0 / backupFiles;
        }
    }

    internal void Add(PlanAction action)
    {
        switch (action.Kind)
        {
            case PlanActionKind.Copy:
                CopyCount++;
                CopyBytes += action.Bytes;
                if (CopyCount > MaxListedCopies)
                {
                    UnlistedCopies++;
                    return;
                }
                break;
            case PlanActionKind.Update:
                UpdateCount++;
                UpdateBytes += action.Bytes;
                break;
            case PlanActionKind.Remove:
                RemoveFiles += action.Files;
                RemoveBytes += action.Bytes;
                break;
        }
        _actions.Add(action);
    }

    /// <summary>Removals first (the risky part), then updates, then copies; alphabetical within each.</summary>
    internal void Sort() =>
        _actions.Sort((a, b) => a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
}
