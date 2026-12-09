using System.Collections.Concurrent;
using System.Diagnostics;
using Mirrorline.Core;

namespace Mirrorline.Core.Tests;

/// <summary>Changes made directly on the backup are repaired straight away (live, real watchers).</summary>
public class BackupWatchTests : IDisposable
{
    private readonly TempTree _t = new();
    private readonly CountingLog _log = new();

    public void Dispose() => _t.Dispose();

    private sealed class CountingLog : ILog
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public void Write(LogLevel level, string source, string message) => Messages.Enqueue(message);
        public int Count(string prefix) => Messages.Count(m => m.StartsWith(prefix, StringComparison.Ordinal));
    }

    private static string Sep(string p) => p.Replace('/', Path.DirectorySeparatorChar);

    private PairSyncer StartSynced()
    {
        var syncer = new PairSyncer(new SyncPair { Id = _t.PairId, Name = "b", SourcePath = _t.Source, DestinationPath = _t.Destination }, _log)
        {
            QuietPeriod = TimeSpan.FromMilliseconds(300),
        };
        syncer.Start();
        WaitFor(() => syncer.State == PairState.Idle && syncer.LastFullSync != null, "initial scan");
        return syncer;
    }

    private static void WaitFor(Func<bool> condition, string what, int timeoutMs = 15000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try { if (condition()) return; } catch (IOException) { }
            Thread.Sleep(50);
        }
        Assert.Fail($"Timed out waiting for: {what}");
    }

    [Fact]
    public void File_deleted_on_backup_is_restored()
    {
        // Deleting straight after Mirrorline copied it: the case a time-window approach gets wrong.
        TempTree.Write(_t.Src(Sep("docs/a.txt")), "original");
        using var syncer = StartSynced();

        File.Delete(_t.Dst(Sep("docs/a.txt")));

        WaitFor(() => File.Exists(_t.Dst(Sep("docs/a.txt"))), "restore");
        Assert.Equal("original", File.ReadAllText(_t.Dst(Sep("docs/a.txt"))));
    }

    [Fact]
    public void File_edited_on_backup_is_put_back_and_the_edit_kept_in_trash()
    {
        TempTree.Write(_t.Src("a.txt"), "original");
        using var syncer = StartSynced();

        File.WriteAllText(_t.Dst("a.txt"), "edited on the backup");

        WaitFor(() => File.ReadAllText(_t.Dst("a.txt")) == "original", "revert");
        Assert.Contains(_t.TrashFiles(), f => File.ReadAllText(f) == "edited on the backup");
    }

    [Fact]
    public void File_added_only_on_backup_goes_to_trash()
    {
        TempTree.Write(_t.Src("a.txt"), "a");
        using var syncer = StartSynced();

        TempTree.Write(_t.Dst("stray.txt"), "not in source");

        WaitFor(() => !File.Exists(_t.Dst("stray.txt")), "stray removed");
        Assert.Contains(_t.TrashFiles(), f => Path.GetFileName(f) == "stray.txt");
    }

    [Fact]
    public void Folder_deleted_on_backup_is_restored()
    {
        TempTree.Write(_t.Src(Sep("photos/2024/1.jpg")), "1");
        TempTree.Write(_t.Src(Sep("photos/2024/2.jpg")), "2");
        using var syncer = StartSynced();

        Directory.Delete(_t.Dst("photos"), recursive: true);

        WaitFor(() => File.Exists(_t.Dst(Sep("photos/2024/1.jpg"))) && File.Exists(_t.Dst(Sep("photos/2024/2.jpg"))), "folder restore");
    }

    [Fact]
    public void Mirrorlines_own_copies_do_not_trigger_repairs()
    {
        Directory.CreateDirectory(_t.Src("x"));
        using var syncer = StartSynced();

        for (var i = 0; i < 20; i++) TempTree.Write(_t.Src(Sep($"new/{i}.txt")), $"file {i}");
        WaitFor(() => Directory.Exists(_t.Dst("new")) && Directory.GetFiles(_t.Dst("new")).Length == 20, "copies");
        Thread.Sleep(2000); // give any echo events time to be (wrongly) processed

        Assert.Equal(20, _log.Count("Copied"));
        Assert.Equal(0, _log.Count("Updated"));
        Assert.Equal(0, _log.Count("Removed"));
        Assert.Empty(_t.TrashFiles());
    }
}

public class ExcludedOnBothSidesTests : IDisposable
{
    private readonly TempTree _t = new();

    public void Dispose() => _t.Dispose();

    private static string Sep(string p) => p.Replace('/', Path.DirectorySeparatorChar);

    [Fact]
    public void Same_named_folder_with_different_contents_is_left_alone_on_both_drives()
    {
        TempTree.Write(_t.Src(Sep("123/source-only.txt")), "s");
        TempTree.Write(_t.Dst(Sep("123/backup-only.txt")), "b");
        TempTree.Write(_t.Src("normal.txt"), "n");
        var pair = new SyncPair { Id = _t.PairId, SourcePath = _t.Source, DestinationPath = _t.Destination, Exclusions = [@"\123"] };

        new MirrorEngine(pair, NullLog.Instance).FullSync(false, default);
        var engine = new MirrorEngine(pair, NullLog.Instance);
        engine.ApplyChanges([new(ChangeKind.Created, Sep("123/source-only.txt")), new(ChangeKind.Created, Sep("123/backup-only.txt"))], false, default);

        Assert.True(File.Exists(_t.Dst("normal.txt")));
        Assert.False(File.Exists(_t.Dst(Sep("123/source-only.txt"))));
        Assert.True(File.Exists(_t.Dst(Sep("123/backup-only.txt"))));
        Assert.Empty(_t.TrashFiles());
        Assert.True(engine.IsInSync(Sep("123/backup-only.txt"))); // the backup watcher ignores it too
    }
}
