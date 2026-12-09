using System.Diagnostics;
using Mirrorline.Core;

namespace Mirrorline.Core.Tests;

/// <summary>Links planted in the backup are never followed: nothing outside the backup is written, moved or deleted.</summary>
public class BackupLinkTests : IDisposable
{
    private readonly TempTree _t = new();
    private readonly string _outside;

    public BackupLinkTests()
    {
        _outside = Path.Combine(_t.Root, "outside");
        TempTree.Write(Path.Combine(_outside, "precious.txt"), "keep me");
    }

    public void Dispose() => _t.Dispose();

    private MirrorEngine Engine(int retentionDays = 30) =>
        new(new SyncPair { Id = _t.PairId, Name = "links", SourcePath = _t.Source, DestinationPath = _t.Destination, TrashRetentionDays = retentionDays },
            NullLog.Instance);

    /// <summary>A junction on Windows (what a prepared backup drive would carry; no privileges needed), a symlink elsewhere.</summary>
    internal static void LinkFolder(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            })!;
            mklink.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }
    }

    private void AssertOutsideUntouched()
    {
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(_outside, "precious.txt")));
        Assert.Single(Directory.GetFileSystemEntries(_outside));
    }

    private static bool IsLink(string path) =>
        File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) && new DirectoryInfo(path).LinkTarget != null;

    [Theory]
    [InlineData(30)]
    [InlineData(0)]
    public void Full_sync_replaces_a_linked_backup_folder_instead_of_writing_through_it(int retentionDays)
    {
        TempTree.Write(_t.Src(Path.Combine("Docs", "a.txt")), "a");
        LinkFolder(_t.Dst("Docs"), _outside);

        var result = Engine(retentionDays).FullSync(false, default);

        Assert.Empty(result.Failures);
        AssertOutsideUntouched();
        Assert.False(IsLink(_t.Dst("Docs")));
        Assert.Equal("a", File.ReadAllText(_t.Dst(Path.Combine("Docs", "a.txt"))));
    }

    [Fact]
    public void Live_change_below_a_linked_backup_folder_replaces_the_link()
    {
        TempTree.Write(_t.Src(Path.Combine("Docs", "a.txt")), "a");
        LinkFolder(_t.Dst("Docs"), _outside);

        var result = Engine(retentionDays: 0).ApplyChanges([new ChangeEvent(ChangeKind.Created, Path.Combine("Docs", "a.txt"))], false, default);

        Assert.Empty(result.Failures);
        AssertOutsideUntouched();
        Assert.False(IsLink(_t.Dst("Docs")));
        Assert.Equal("a", File.ReadAllText(_t.Dst(Path.Combine("Docs", "a.txt"))));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(0)]
    public void Link_with_no_source_counterpart_is_removed_as_a_link(int retentionDays)
    {
        TempTree.Write(_t.Src("a.txt"), "a");
        LinkFolder(_t.Dst("Planted"), _outside);

        var result = Engine(retentionDays).FullSync(false, default);

        Assert.Empty(result.Failures);
        AssertOutsideUntouched();
        Assert.False(Directory.Exists(_t.Dst("Planted")));
        Assert.Equal(1, result.Removed);
    }

    [Fact]
    public void Deleting_a_backup_folder_does_not_follow_links_inside_it()
    {
        TempTree.Write(_t.Src("a.txt"), "a");
        TempTree.Write(_t.Dst(Path.Combine("Old", "old.txt")), "old");
        LinkFolder(_t.Dst(Path.Combine("Old", "inner")), _outside);

        var result = Engine(retentionDays: 0).FullSync(false, default);

        Assert.Empty(result.Failures);
        AssertOutsideUntouched();
        Assert.False(Directory.Exists(_t.Dst("Old")));
    }

    [Fact]
    public void Preview_counts_a_linked_folder_as_one_entry_and_changes_nothing()
    {
        TempTree.Write(_t.Src("a.txt"), "a");
        for (var i = 0; i < 5; i++) TempTree.Write(Path.Combine(_outside, "more", $"{i}.txt"), "x");
        LinkFolder(_t.Dst("Planted"), _outside);

        var plan = Engine().Preview(default);

        Assert.Equal(1, plan.RemoveFiles);
        Assert.True(IsLink(_t.Dst("Planted")));
        Assert.Equal(5, Directory.GetFiles(Path.Combine(_outside, "more")).Length);
    }

    [Fact]
    public void Linked_trash_folder_is_never_written_to_or_purged()
    {
        Directory.CreateDirectory(Path.Combine(_outside, "2020-01-01"));
        File.WriteAllText(Path.Combine(_outside, "2020-01-01", "old.txt"), "old");
        TempTree.Write(_t.Src("a.txt"), "a");
        TempTree.Write(_t.Dst("gone.txt"), "gone");
        LinkFolder(_t.Dst(PathFilter.TrashFolderName), _outside);

        var result = Engine().FullSync(false, default);

        Assert.Single(result.Failures); // gone.txt can't be moved to the trash, so it stays
        Assert.True(File.Exists(_t.Dst("gone.txt")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(_outside, "2020-01-01", "old.txt")));
        Assert.Equal(2, Directory.GetFileSystemEntries(_outside).Length);
    }

    [Fact]
    public void Backup_watcher_treats_a_linked_folder_as_out_of_sync()
    {
        Directory.CreateDirectory(_t.Src("Docs"));
        var engine = Engine();
        engine.FullSync(false, default);
        Directory.Delete(_t.Dst("Docs"));
        LinkFolder(_t.Dst("Docs"), _outside);

        Assert.False(engine.IsInSync("Docs"));
    }

    [Fact]
    public void Leftover_temp_file_that_is_a_link_is_not_written_through()
    {
        if (OperatingSystem.IsWindows() && !CanCreateFileSymlinks()) return; // needs admin or Developer Mode on Windows
        var victim = Path.Combine(_outside, "precious.txt");
        TempTree.Write(_t.Src("a.txt"), "new content");
        File.CreateSymbolicLink(_t.Dst("a.txt" + PathFilter.TempSuffix), victim);

        var result = Engine().FullSync(false, default);

        Assert.Empty(result.Failures);
        AssertOutsideUntouched();
        Assert.Equal("new content", File.ReadAllText(_t.Dst("a.txt")));
    }

    private bool CanCreateFileSymlinks()
    {
        var probe = Path.Combine(_t.Root, "probe-link");
        try
        {
            File.CreateSymbolicLink(probe, Path.Combine(_outside, "precious.txt"));
            File.Delete(probe);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}

/// <summary>A pair only syncs into a backup folder that carries its marker, so a different drive with the same letter is left alone.</summary>
public class BackupMarkerTests : IDisposable
{
    private readonly TempTree _t = new();

    public void Dispose() => _t.Dispose();

    private SyncPair Pair(bool marked = false, string? destination = null) =>
        new() { Id = _t.PairId, Name = "marker", SourcePath = _t.Source, DestinationPath = destination ?? _t.Destination, BackupMarked = marked };

    private string MarkerPath => _t.Dst(PathFilter.MarkerFileName);

    private static void WriteMarker(string path, Guid id) => File.WriteAllText(path, $"Mirrorline backup marker{Environment.NewLine}pair={id}{Environment.NewLine}");

    [Fact]
    public void First_sync_marks_the_backup()
    {
        TempTree.Write(_t.Src("a.txt"), "a");
        var pair = Pair();
        var engine = new MirrorEngine(pair, NullLog.Instance);
        var raised = 0;
        engine.BackupMarked += () => raised++;

        engine.FullSync(false, default);

        Assert.True(pair.BackupMarked);
        Assert.Equal(1, raised);
        Assert.Contains($"pair={_t.PairId}", File.ReadAllText(MarkerPath));
        Assert.True(File.GetAttributes(MarkerPath).HasFlag(FileAttributes.Hidden));

        // Later syncs leave the marker alone and don't report it as a change.
        var second = new MirrorEngine(pair, NullLog.Instance).FullSync(false, default);
        Assert.False(second.HasChanges);
        Assert.True(File.Exists(MarkerPath));
    }

    [Fact]
    public void Marked_pair_does_not_sync_into_a_folder_without_its_marker()
    {
        TempTree.Write(_t.Src("a.txt"), "a");
        var engine = new MirrorEngine(Pair(marked: true), NullLog.Instance);

        Assert.Throws<BackupNotRecognisedException>(() => engine.FullSync(false, default));
        Assert.Throws<BackupNotRecognisedException>(() => engine.ApplyChanges([new ChangeEvent(ChangeKind.Created, "a.txt")], false, default));
        Assert.Empty(Directory.GetFileSystemEntries(_t.Destination));
    }

    [Fact]
    public void Marked_pair_does_not_recreate_a_missing_backup_folder()
    {
        TempTree.Write(_t.Src("a.txt"), "a");
        var missing = Path.Combine(_t.Root, "gone");

        Assert.Throws<BackupNotRecognisedException>(() => new MirrorEngine(Pair(marked: true, missing), NullLog.Instance).FullSync(false, default));
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public void Unmarked_pair_creates_and_marks_a_missing_backup_folder()
    {
        TempTree.Write(_t.Src("a.txt"), "a");
        var fresh = Path.Combine(_t.Root, "fresh");

        new MirrorEngine(Pair(destination: fresh), NullLog.Instance).FullSync(false, default);

        Assert.True(File.Exists(Path.Combine(fresh, "a.txt")));
        Assert.True(File.Exists(Path.Combine(fresh, PathFilter.MarkerFileName)));
    }

    [Fact]
    public void Backup_of_another_pair_is_not_synced_into_until_confirmed()
    {
        TempTree.Write(_t.Src("a.txt"), "a");
        WriteMarker(MarkerPath, Guid.NewGuid());
        var pair = Pair();
        var engine = new MirrorEngine(pair, NullLog.Instance);

        Assert.Throws<BackupNotRecognisedException>(() => engine.FullSync(false, default));
        Assert.False(File.Exists(_t.Dst("a.txt")));

        engine.EnsureRootsAvailable(adoptBackup: true);
        engine.FullSync(false, default);

        Assert.True(File.Exists(_t.Dst("a.txt")));
        Assert.Contains($"pair={_t.PairId}", File.ReadAllText(MarkerPath));
        Assert.True(pair.BackupMarked);
    }

    [Fact]
    public void Marker_in_the_source_root_is_not_copied()
    {
        // Chained backups: the source is itself another pair's backup.
        var otherPair = Guid.NewGuid();
        WriteMarker(_t.Src(PathFilter.MarkerFileName), otherPair);
        TempTree.Write(_t.Src("a.txt"), "a");

        var result = new MirrorEngine(Pair(), NullLog.Instance).FullSync(false, default);

        Assert.Equal(1, result.Copied);
        Assert.Contains($"pair={_t.PairId}", File.ReadAllText(MarkerPath));
    }

    [Fact]
    public void Preview_does_not_mark_the_backup()
    {
        TempTree.Write(_t.Src("a.txt"), "a");
        var pair = Pair();

        new MirrorEngine(pair, NullLog.Instance).Preview(default);

        Assert.False(File.Exists(MarkerPath));
        Assert.False(pair.BackupMarked);
    }

    [Fact]
    public void Syncer_waits_for_confirmation_when_the_backup_is_not_recognised()
    {
        TempTree.Write(_t.Src("a.txt"), "a");
        using var syncer = new PairSyncer(Pair(marked: true), NullLog.Instance) { QuietPeriod = TimeSpan.FromMilliseconds(300) };
        syncer.Start();

        WaitFor(() => syncer.State == PairState.Unavailable && syncer.BackupNotRecognised, "backup not recognised");
        Assert.False(File.Exists(_t.Dst("a.txt")));

        syncer.ApproveBackup();
        WaitFor(() => syncer.State == PairState.Idle && File.Exists(_t.Dst("a.txt")), "sync after confirmation");
        Assert.False(syncer.BackupNotRecognised);
        Assert.True(File.Exists(MarkerPath));
    }

    private static void WaitFor(Func<bool> condition, string what, int timeoutMs = 15000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return;
            Thread.Sleep(50);
        }
        Assert.Fail($"Timed out waiting for: {what}");
    }
}
