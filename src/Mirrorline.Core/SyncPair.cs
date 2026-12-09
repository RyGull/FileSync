namespace Mirrorline.Core;

public sealed class SyncPair
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string DestinationPath { get; set; } = "";
    public bool Enabled { get; set; } = true;

    /// <summary>Days to keep deleted/overwritten files in the destination trash. 0 = delete permanently.</summary>
    public int TrashRetentionDays { get; set; } = 30;

    /// <summary>
    /// Minutes between full source/destination comparisons that catch anything the watcher missed. Default: daily. Each scan
    /// reads folder listings on both drives, so frequent scans keep drives that spin down from sleeping.
    /// </summary>
    public int FullScanIntervalMinutes { get; set; } = 1440;

    /// <summary>If set, the full scan runs once a day at this local time instead of every FullScanIntervalMinutes.</summary>
    public TimeOnly? DailyScanTime { get; set; }

    /// <summary>When the next scheduled full scan is due, given the time the last one finished.</summary>
    public DateTime NextFullScanUtc(DateTime lastScanUtc)
    {
        if (DailyScanTime is not { } time)
            return lastScanUtc + TimeSpan.FromMinutes(Math.Max(1, FullScanIntervalMinutes));

        var local = lastScanUtc.ToLocalTime();
        var next = local.Date + time.ToTimeSpan();
        if (next <= local) next = next.AddDays(1);
        return next.ToUniversalTime();
    }

    /// <summary>
    /// A full scan that would remove more than this percentage of the destination's files pauses and waits
    /// for approval. Protects against a wrong or empty drive being mounted at the source path. 0 = disabled.
    /// </summary>
    public int MassDeleteSafetyPercent { get; set; } = 50;

    /// <summary>Wildcard patterns. A pattern without a slash matches any file/folder name; with a slash it matches the relative path.</summary>
    public List<string> Exclusions { get; set; } = ["Thumbs.db", "~$*"];

    /// <summary>
    /// True until the user has reviewed and approved a dry-run of the first sync. Set for new pairs and when the source or
    /// backup path changes. Defaults to false so pairs saved by older versions keep syncing without a review.
    /// </summary>
    public bool RequiresPreview { get; set; }

    /// <summary>
    /// True once the backup folder holds this pair's marker file. From then on the pair only writes to a folder with that
    /// marker, so a different drive given the same letter is never synced to. Reset when the backup path changes.
    /// False for pairs saved by older versions: they are marked on their next sync.
    /// </summary>
    public bool BackupMarked { get; set; }

    /// <summary>Files larger than this are skipped on both sides (never copied, never removed). 0 = no limit.</summary>
    public long MaxFileSizeMB { get; set; }

    public SyncPair Clone() => new()
    {
        Id = Id,
        Name = Name,
        SourcePath = SourcePath,
        DestinationPath = DestinationPath,
        Enabled = Enabled,
        TrashRetentionDays = TrashRetentionDays,
        FullScanIntervalMinutes = FullScanIntervalMinutes,
        DailyScanTime = DailyScanTime,
        MassDeleteSafetyPercent = MassDeleteSafetyPercent,
        Exclusions = [.. Exclusions],
        RequiresPreview = RequiresPreview,
        MaxFileSizeMB = MaxFileSizeMB,
        BackupMarked = BackupMarked,
    };

    public override string ToString() => string.IsNullOrWhiteSpace(Name) ? $"{SourcePath} -> {DestinationPath}" : Name;
}

public enum ThemeMode { System, Light, Dark }

public sealed class AppSettings
{
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ThemeMode>))]
    public ThemeMode Theme { get; set; } = ThemeMode.System;

    public List<SyncPair> Pairs { get; set; } = [];
    public bool StartWithWindows { get; set; } = true;
}
