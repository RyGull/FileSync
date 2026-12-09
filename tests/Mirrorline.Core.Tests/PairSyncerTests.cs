using System.Diagnostics;
using Mirrorline.Core;

namespace Mirrorline.Core.Tests;

/// <summary>End-to-end tests with a real FileSystemWatcher.</summary>
public class PairSyncerTests : IDisposable
{
    private readonly TempTree _t = new();

    public void Dispose() => _t.Dispose();

    private PairSyncer Start(Action<SyncPair>? configure = null)
    {
        var pair = new SyncPair { Id = _t.PairId, Name = "live", SourcePath = _t.Source, DestinationPath = _t.Destination };
        configure?.Invoke(pair);
        var syncer = new PairSyncer(pair, NullLog.Instance) { QuietPeriod = TimeSpan.FromMilliseconds(300) };
        syncer.Start();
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
    public void Mirrors_live_changes()
    {
        TempTree.Write(_t.Src("existing.txt"), "e");
        using var syncer = Start();
        WaitFor(() => File.Exists(_t.Dst("existing.txt")) && syncer.State == PairState.Idle, "initial scan");

        TempTree.Write(_t.Src(Sep("new/file.txt")), "hello");
        WaitFor(() => File.Exists(_t.Dst(Sep("new/file.txt"))) && File.ReadAllText(_t.Dst(Sep("new/file.txt"))) == "hello", "create");

        File.WriteAllText(_t.Src(Sep("new/file.txt")), "hello world");
        WaitFor(() => File.ReadAllText(_t.Dst(Sep("new/file.txt"))) == "hello world", "edit");

        File.Move(_t.Src(Sep("new/file.txt")), _t.Src(Sep("new/renamed.txt")));
        WaitFor(() => File.Exists(_t.Dst(Sep("new/renamed.txt"))) && !File.Exists(_t.Dst(Sep("new/file.txt"))), "rename");

        Directory.Move(_t.Src("new"), _t.Src("moved"));
        WaitFor(() => File.Exists(_t.Dst(Sep("moved/renamed.txt"))) && !Directory.Exists(_t.Dst("new")), "folder rename");

        File.Delete(_t.Src("existing.txt"));
        WaitFor(() => !File.Exists(_t.Dst("existing.txt")), "delete");

        // Previous version from the edit plus the deleted file. Renames must not have produced trash entries.
        Assert.Equal(2, _t.TrashFiles().Length);
    }

    [Fact]
    public void Names_starting_with_two_dots_are_synced_live()
    {
        using var syncer = Start();
        WaitFor(() => syncer.LastFullSync != null && syncer.State == PairState.Idle, "initial scan");

        // Full scans run daily, so only the watcher can have copied these.
        TempTree.Write(_t.Src("..notes.txt"), "n");
        TempTree.Write(_t.Src(Sep("..folder/inner.txt")), "i");
        WaitFor(() => File.Exists(_t.Dst("..notes.txt")) && File.Exists(_t.Dst(Sep("..folder/inner.txt"))), "copy of .. names");

        // And the backup watcher repairs them.
        File.Delete(_t.Dst("..notes.txt"));
        WaitFor(() => File.Exists(_t.Dst("..notes.txt")), "restore on the backup");
    }

    [Fact]
    public void Move_between_folders_is_replayed_as_a_move()
    {
        TempTree.Write(_t.Src(Sep("inbox/report.pdf")), new string('x', 10_000));
        TempTree.Write(_t.Src(Sep("inbox/album/1.jpg")), "one");
        Directory.CreateDirectory(_t.Src("archive"));
        using var syncer = Start();
        WaitFor(() => File.Exists(_t.Dst(Sep("inbox/album/1.jpg"))) && syncer.State == PairState.Idle, "initial scan");

        File.Move(_t.Src(Sep("inbox/report.pdf")), _t.Src(Sep("archive/report.pdf")));
        Directory.Move(_t.Src(Sep("inbox/album")), _t.Src(Sep("archive/album")));

        WaitFor(() => File.Exists(_t.Dst(Sep("archive/report.pdf"))) && File.Exists(_t.Dst(Sep("archive/album/1.jpg")))
                      && !File.Exists(_t.Dst(Sep("inbox/report.pdf"))) && !Directory.Exists(_t.Dst(Sep("inbox/album"))), "move");

        // A move must not leave a "deleted" copy in the trash.
        Assert.Empty(_t.TrashFiles());
    }

    [Fact]
    public void Catches_up_after_pause()
    {
        using var syncer = Start();
        WaitFor(() => syncer.State == PairState.Idle && syncer.LastFullSync != null, "initial scan");

        syncer.Pause();
        TempTree.Write(_t.Src("while-paused.txt"), "p");
        Thread.Sleep(800);
        Assert.False(File.Exists(_t.Dst("while-paused.txt")));

        syncer.Resume();
        WaitFor(() => File.Exists(_t.Dst("while-paused.txt")), "catch-up scan");
    }

    [Fact]
    public void Safety_stop_waits_for_approval()
    {
        TempTree.Write(_t.Dst("precious.txt"), "p");
        using var syncer = Start();
        WaitFor(() => syncer.State == PairState.SafetyStop, "safety stop");
        Assert.True(File.Exists(_t.Dst("precious.txt")));

        syncer.ApproveDeletions();
        WaitFor(() => !File.Exists(_t.Dst("precious.txt")) && syncer.State == PairState.Idle, "approved sync");
    }

    private static string Sep(string p) => p.Replace('/', Path.DirectorySeparatorChar);
}

public class PairSyncerPreviewTests : IDisposable
{
    private readonly TempTree _t = new();

    public void Dispose() => _t.Dispose();

    private static void WaitFor(Func<bool> condition, string what, int timeoutMs = 15000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try { if (condition()) return; } catch (IOException) { }
            Thread.Sleep(50);
        }
        Assert.Fail($"Timed out waiting for: {what}");
    }

    [Fact]
    public void New_pair_waits_for_review_then_syncs_after_approval()
    {
        TempTree.Write(_t.Src("a.txt"), "a");
        for (var i = 0; i < 150; i++) TempTree.Write(_t.Dst(Path.Combine("extra", $"{i}.txt")), "x");

        var pair = new SyncPair { Id = _t.PairId, Name = "p", SourcePath = _t.Source, DestinationPath = _t.Destination, RequiresPreview = true };
        using var syncer = new PairSyncer(pair, NullLog.Instance) { QuietPeriod = TimeSpan.FromMilliseconds(300) };
        syncer.Start();

        WaitFor(() => syncer.State == PairState.ReviewPending, "preview");
        var plan = syncer.PendingPlan!;
        Assert.Equal(1, plan.CopyCount);
        Assert.Equal(150, plan.RemoveFiles);

        // Nothing happens while waiting, including live changes.
        TempTree.Write(_t.Src("b.txt"), "b");
        Thread.Sleep(800);
        Assert.False(File.Exists(_t.Dst("a.txt")));
        Assert.False(File.Exists(_t.Dst("b.txt")));
        Assert.Equal(150, Directory.GetFiles(_t.Dst("extra")).Length);

        // Approval skips the 50% safety stop (the user saw the removals) and turns on live sync.
        syncer.ApprovePlan();
        WaitFor(() => syncer.State == PairState.Idle && File.Exists(_t.Dst("b.txt")) && !Directory.Exists(_t.Dst("extra")), "approved sync");
        Assert.Null(syncer.PendingPlan);

        TempTree.Write(_t.Src("c.txt"), "c");
        WaitFor(() => File.Exists(_t.Dst("c.txt")), "live sync after approval");
    }
}
