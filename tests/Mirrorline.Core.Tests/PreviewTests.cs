using Mirrorline.Core;

namespace Mirrorline.Core.Tests;

public class PreviewTests : IDisposable
{
    private readonly TempTree _t = new();

    public void Dispose() => _t.Dispose();

    private MirrorEngine Engine(Action<SyncPair>? configure = null)
    {
        var pair = new SyncPair { Id = _t.PairId, Name = "preview", SourcePath = _t.Source, DestinationPath = _t.Destination };
        configure?.Invoke(pair);
        return new MirrorEngine(pair, NullLog.Instance);
    }

    private static string Sep(string p) => p.Replace('/', Path.DirectorySeparatorChar);

    private string Snapshot() => string.Join("\n",
        Directory.GetFileSystemEntries(_t.Destination, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(p => File.Exists(p) ? $"{p}|{File.ReadAllText(p)}|{File.GetLastWriteTimeUtc(p).Ticks}" : p));

    [Fact]
    public void Preview_lists_every_action_and_changes_nothing()
    {
        var old = DateTime.UtcNow.AddDays(-1);
        TempTree.Write(_t.Src("same.txt"), "same", old);
        TempTree.Write(_t.Dst("same.txt"), "same", old);
        TempTree.Write(_t.Src("changed.txt"), "new content", DateTime.UtcNow);
        TempTree.Write(_t.Dst("changed.txt"), "old", old);
        TempTree.Write(_t.Src(Sep("new/deep/file.bin")), "12345");
        TempTree.Write(_t.Dst("only-on-backup.txt"), "extra");
        TempTree.Write(_t.Dst(Sep("old-folder/a.txt")), "aa");
        TempTree.Write(_t.Dst(Sep("old-folder/b.txt")), "bbb");
        TempTree.Write(_t.Dst("leftover" + PathFilter.TempSuffix), "partial");
        var before = Snapshot();

        var plan = Engine().Preview(default);

        Assert.Equal(before, Snapshot());
        Assert.False(Directory.Exists(_t.Dst("new")));

        Assert.Equal(1, plan.CopyCount);
        Assert.Equal(5, plan.CopyBytes);
        Assert.Equal(1, plan.UpdateCount);
        Assert.Equal(3, plan.RemoveFiles);
        Assert.Equal("extra".Length + "aa".Length + "bbb".Length, plan.RemoveBytes);
        Assert.Equal(3, plan.FilesScanned);

        Assert.Equal(
            [
                (PlanActionKind.Remove, "old-folder", 2, true),
                (PlanActionKind.Remove, "only-on-backup.txt", 1, false),
                (PlanActionKind.Update, "changed.txt", 1, false),
                (PlanActionKind.Copy, Sep("new/deep/file.bin"), 1, false),
            ],
            plan.Actions.Select(a => (a.Kind, a.Path, a.Files, a.IsDirectory)).ToList());
    }

    [Fact]
    public void Preview_matches_what_full_sync_then_does()
    {
        TempTree.Write(_t.Src(Sep("a/1.txt")), "1");
        TempTree.Write(_t.Src("thing"), "now a file");
        TempTree.Write(_t.Dst(Sep("thing/inner.txt")), "was a folder");
        TempTree.Write(_t.Dst("gone.txt"), "g");

        var plan = Engine().Preview(default);
        var result = Engine().FullSync(allowMassDelete: true, default);

        Assert.Equal(plan.CopyCount, result.Copied);
        Assert.Equal(plan.UpdateCount, result.Updated);
        Assert.Equal(2, plan.RemoveFiles);
        Assert.Equal("now a file", File.ReadAllText(_t.Dst("thing")));
        Assert.False(Engine().Preview(default).HasChanges);
    }

    [Fact]
    public void Preview_flags_empty_source_and_does_not_throw()
    {
        TempTree.Write(_t.Dst("precious.txt"), "p");

        var plan = Engine().Preview(default);

        Assert.True(plan.SourceEmpty);
        Assert.Equal(100, plan.RemovePercent);
        Assert.True(File.Exists(_t.Dst("precious.txt")));
    }

    [Fact]
    public void Preview_works_when_backup_folder_does_not_exist_yet()
    {
        TempTree.Write(_t.Src(Sep("x/y.txt")), "y");
        var engine = Engine(p => p.DestinationPath = Path.Combine(_t.Root, "brand-new"));

        var plan = engine.Preview(default);

        Assert.Equal(1, plan.CopyCount);
        Assert.False(Directory.Exists(Path.Combine(_t.Root, "brand-new"))); // a preview changes nothing, not even creating the folder
    }
}
