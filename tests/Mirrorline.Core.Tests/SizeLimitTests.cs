using Mirrorline.Core;

namespace Mirrorline.Core.Tests;

public class SizeLimitTests : IDisposable
{
    private const int Mb = 1 << 20;
    private readonly TempTree _t = new();

    public void Dispose() => _t.Dispose();

    private static string Sep(string p) => p.Replace('/', Path.DirectorySeparatorChar);

    /// <summary>Pairs here skip files over 1 MB.</summary>
    private MirrorEngine Engine() =>
        new(new SyncPair { Id = _t.PairId, Name = "p", SourcePath = _t.Source, DestinationPath = _t.Destination, MaxFileSizeMB = 1 }, NullLog.Instance);

    private static void WriteSize(string path, int bytes, DateTime? lastWriteUtc = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        if (lastWriteUtc != null) File.SetLastWriteTimeUtc(path, lastWriteUtc.Value);
    }

    [Fact]
    public void Files_over_the_limit_are_not_copied()
    {
        WriteSize(_t.Src("small.txt"), 1000);
        WriteSize(_t.Src(Sep("Private/Vault")), 2 * Mb);
        WriteSize(_t.Src("exactly-limit.bin"), Mb);

        var result = Engine().FullSync(false, default);

        Assert.True(File.Exists(_t.Dst("small.txt")));
        Assert.True(File.Exists(_t.Dst("exactly-limit.bin")));
        Assert.False(File.Exists(_t.Dst(Sep("Private/Vault"))));
        Assert.Equal(1, result.SkippedTooLarge);
        Assert.Contains("1 over the size limit skipped", result.ToString());
    }

    [Fact]
    public void Large_files_on_the_backup_are_never_removed()
    {
        Directory.CreateDirectory(_t.Src("x"));
        WriteSize(_t.Dst("old-vault"), 2 * Mb);
        WriteSize(_t.Dst("small-extra.txt"), 10);

        Engine().FullSync(false, default);

        Assert.True(File.Exists(_t.Dst("old-vault")));
        Assert.False(File.Exists(_t.Dst("small-extra.txt")));
    }

    [Fact]
    public void Older_small_copy_is_kept_when_the_source_grows_past_the_limit()
    {
        var old = DateTime.UtcNow.AddDays(-1);
        WriteSize(_t.Src("Vault"), 1000, old);
        Engine().FullSync(false, default);
        WriteSize(_t.Src("Vault"), 2 * Mb);

        Engine().FullSync(false, default);
        Engine().ApplyChanges([new(ChangeKind.Changed, "Vault")], false, default);

        Assert.Equal(1000, new FileInfo(_t.Dst("Vault")).Length);
        Assert.Empty(_t.TrashFiles());
    }

    [Fact]
    public void Live_changes_skip_large_files_and_keep_their_backup_copies()
    {
        Directory.CreateDirectory(_t.Src("x"));
        WriteSize(_t.Dst("big-backup-only"), 2 * Mb);
        Engine().FullSync(false, default);

        WriteSize(_t.Src("new-vault"), 2 * Mb);
        var created = Engine().ApplyChanges([new(ChangeKind.Created, "new-vault")], false, default);
        var deleted = Engine().ApplyChanges([new(ChangeKind.Deleted, "big-backup-only")], false, default);

        Assert.False(File.Exists(_t.Dst("new-vault")));
        Assert.Equal(1, created.SkippedTooLarge);
        Assert.True(File.Exists(_t.Dst("big-backup-only")));
        Assert.Equal(0, deleted.Removed);
    }

    [Fact]
    public void Preview_counts_skipped_files()
    {
        WriteSize(_t.Src("Vault1"), 2 * Mb);
        WriteSize(_t.Src("Vault2"), 3 * Mb);
        WriteSize(_t.Src("doc.txt"), 10);

        var plan = Engine().Preview(default);

        Assert.Equal(2, plan.SkippedTooLarge);
        Assert.Equal(1, plan.CopyCount);
    }

    [Fact]
    public void Zero_means_no_limit()
    {
        WriteSize(_t.Src("Vault"), 2 * Mb);
        new MirrorEngine(new SyncPair { Id = _t.PairId, SourcePath = _t.Source, DestinationPath = _t.Destination, MaxFileSizeMB = 0 }, NullLog.Instance)
            .FullSync(false, default);
        Assert.True(File.Exists(_t.Dst("Vault")));
    }
}
