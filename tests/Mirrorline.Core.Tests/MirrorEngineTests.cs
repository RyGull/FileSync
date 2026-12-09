using Mirrorline.Core;

namespace Mirrorline.Core.Tests;

public sealed class TempTree : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "mirrorline-tests", Guid.NewGuid().ToString("N"));

    /// <summary>One pair ID per tree, so engines created again for the same pair recognise the backup's marker.</summary>
    public Guid PairId { get; } = Guid.NewGuid();
    public string Source => Path.Combine(Root, "src");
    public string Destination => Path.Combine(Root, "dst");

    public TempTree()
    {
        Directory.CreateDirectory(Source);
        Directory.CreateDirectory(Destination);
    }

    public string Src(string rel) => Path.Combine(Source, rel);
    public string Dst(string rel) => Path.Combine(Destination, rel);

    public static void Write(string path, string content, DateTime? lastWriteUtc = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        if (lastWriteUtc != null) File.SetLastWriteTimeUtc(path, lastWriteUtc.Value);
    }

    public string[] TrashFiles() =>
        Directory.Exists(Path.Combine(Destination, PathFilter.TrashFolderName))
            ? [.. Directory.GetFiles(Path.Combine(Destination, PathFilter.TrashFolderName), "*", SearchOption.AllDirectories)]
            : [];

    public void Dispose()
    {
        try { Directory.Delete(Root, true); } catch (IOException) { }
    }
}

public class MirrorEngineTests : IDisposable
{
    private readonly TempTree _t = new();
    private DateTime _now = new(2026, 11, 5, 12, 0, 0);

    public void Dispose() => _t.Dispose();

    private MirrorEngine Engine(Action<SyncPair>? configure = null)
    {
        var pair = new SyncPair { Id = _t.PairId, Name = "test", SourcePath = _t.Source, DestinationPath = _t.Destination };
        configure?.Invoke(pair);
        return new MirrorEngine(pair, NullLog.Instance, () => _now);
    }

    private static string Sep(string p) => p.Replace('/', Path.DirectorySeparatorChar);

    [Fact]
    public void FullSync_copies_tree_and_is_idempotent()
    {
        TempTree.Write(_t.Src("a.txt"), "A");
        TempTree.Write(_t.Src(Sep("sub/deep/b.txt")), "B");
        Directory.CreateDirectory(_t.Src("empty"));

        var first = Engine().FullSync(false, default);
        Assert.Equal(2, first.Copied);
        Assert.Equal("A", File.ReadAllText(_t.Dst("a.txt")));
        Assert.Equal("B", File.ReadAllText(_t.Dst(Sep("sub/deep/b.txt"))));
        Assert.True(Directory.Exists(_t.Dst("empty")));
        Assert.Equal(File.GetLastWriteTimeUtc(_t.Src("a.txt")), File.GetLastWriteTimeUtc(_t.Dst("a.txt")));

        var second = Engine().FullSync(false, default);
        Assert.False(second.HasChanges);
        Assert.Equal(2, second.FilesScanned);
    }

    [Fact]
    public void FullSync_moves_removed_files_to_dated_trash()
    {
        TempTree.Write(_t.Src("keep.txt"), "k");
        TempTree.Write(_t.Dst("keep.txt"), "k");
        TempTree.Write(_t.Dst(Sep("old/gone.txt")), "g");

        var result = Engine().FullSync(false, default);

        Assert.Equal(1, result.Removed);
        Assert.False(Directory.Exists(_t.Dst("old")));
        Assert.True(File.Exists(Path.Combine(_t.Destination, PathFilter.TrashFolderName, "2026-11-05", "old", "gone.txt")));
    }

    [Fact]
    public void Updated_file_keeps_previous_version_in_trash()
    {
        TempTree.Write(_t.Src("doc.txt"), "v1", DateTime.UtcNow.AddHours(-1));
        Engine().FullSync(false, default);

        TempTree.Write(_t.Src("doc.txt"), "version 2", DateTime.UtcNow);
        var result = Engine().ApplyChanges([new(ChangeKind.Changed, "doc.txt")], false, default);

        Assert.Equal(1, result.Updated);
        Assert.Equal("version 2", File.ReadAllText(_t.Dst("doc.txt")));
        var trashed = Assert.Single(_t.TrashFiles());
        Assert.Equal("v1", File.ReadAllText(trashed));
    }

    [Fact]
    public void Same_name_deleted_twice_in_a_day_gets_unique_trash_name()
    {
        TempTree.Write(_t.Dst("x.txt"), "first");
        Directory.CreateDirectory(_t.Src("other"));
        Engine().FullSync(false, default);
        TempTree.Write(_t.Dst("x.txt"), "second");
        _now = _now.AddMinutes(5);
        Engine().FullSync(false, default);

        Assert.Equal(2, _t.TrashFiles().Length);
    }

    [Fact]
    public void Zero_retention_deletes_permanently()
    {
        Directory.CreateDirectory(_t.Src("x"));
        TempTree.Write(_t.Dst("gone.txt"), "g");

        Engine(p => p.TrashRetentionDays = 0).FullSync(false, default);

        Assert.False(File.Exists(_t.Dst("gone.txt")));
        Assert.Empty(_t.TrashFiles());
    }

    [Fact]
    public void Empty_source_with_full_backup_is_a_safety_stop()
    {
        TempTree.Write(_t.Dst("precious.txt"), "p");

        Assert.Throws<SafetyStopException>(() => Engine().FullSync(false, default));
        Assert.True(File.Exists(_t.Dst("precious.txt")));
        Assert.Throws<SafetyStopException>(() => Engine().ApplyChanges([new(ChangeKind.Deleted, "precious.txt")], false, default));
        Assert.True(File.Exists(_t.Dst("precious.txt")));

        Engine().FullSync(allowMassDelete: true, default);
        Assert.False(File.Exists(_t.Dst("precious.txt")));
    }

    [Fact]
    public void Removing_most_of_the_backup_is_a_safety_stop()
    {
        TempTree.Write(_t.Src("only.txt"), "o");
        for (var i = 0; i < 150; i++) TempTree.Write(_t.Dst(Sep($"lots/{i}.txt")), "x");

        Assert.Throws<SafetyStopException>(() => Engine().FullSync(false, default));
        Assert.Equal(150, Directory.GetFiles(_t.Dst("lots")).Length);

        Engine(p => p.MassDeleteSafetyPercent = 0).FullSync(false, default);
        Assert.False(Directory.Exists(_t.Dst("lots")));
    }

    [Fact]
    public void Missing_source_throws_unavailable_and_touches_nothing()
    {
        TempTree.Write(_t.Dst("a.txt"), "a");
        Directory.Delete(_t.Source);

        Assert.Throws<SyncUnavailableException>(() => Engine().FullSync(true, default));
        Assert.Throws<SyncUnavailableException>(() => Engine().ApplyChanges([new(ChangeKind.Deleted, "a.txt")], true, default));
        Assert.True(File.Exists(_t.Dst("a.txt")));
    }

    [Fact]
    public void Rename_is_replayed_without_copying()
    {
        TempTree.Write(_t.Src(Sep("folder/a.txt")), "a");
        Engine().FullSync(false, default);

        File.Move(_t.Src(Sep("folder/a.txt")), _t.Src(Sep("folder/b.txt")));
        var fileRename = Engine().ApplyChanges([new(ChangeKind.Renamed, Sep("folder/b.txt"), Sep("folder/a.txt"))], false, default);

        Directory.Move(_t.Src("folder"), _t.Src("renamed"));
        var folderRename = Engine().ApplyChanges([new(ChangeKind.Renamed, "renamed", "folder")], false, default);

        Assert.Equal(1, fileRename.Moved);
        Assert.Equal(1, folderRename.Moved);
        Assert.Equal(0, fileRename.Copied + folderRename.Copied + fileRename.Removed + folderRename.Removed);
        Assert.Equal("a", File.ReadAllText(_t.Dst(Sep("renamed/b.txt"))));
        Assert.False(Directory.Exists(_t.Dst("folder")));
        Assert.Empty(_t.TrashFiles());
    }

    [Fact]
    public void Chained_renames_in_one_batch_still_end_up_correct()
    {
        TempTree.Write(_t.Src(Sep("folder/a.txt")), "a");
        Engine().FullSync(false, default);

        File.Move(_t.Src(Sep("folder/a.txt")), _t.Src(Sep("folder/b.txt")));
        Directory.Move(_t.Src("folder"), _t.Src("renamed"));
        Engine().ApplyChanges(
        [
            new(ChangeKind.Renamed, Sep("folder/b.txt"), Sep("folder/a.txt")),
            new(ChangeKind.Renamed, "renamed", "folder"),
        ], false, default);

        Assert.Equal("a", File.ReadAllText(_t.Dst(Sep("renamed/b.txt"))));
        Assert.False(File.Exists(_t.Dst(Sep("renamed/a.txt"))));
        Assert.False(Directory.Exists(_t.Dst("folder")));
    }

    [Fact]
    public void Stale_event_for_a_file_whose_folder_was_renamed_does_not_trash_it()
    {
        TempTree.Write(_t.Src(Sep("folder/a.txt")), "a");
        Engine().FullSync(false, default);
        Directory.Move(_t.Src("folder"), _t.Src("renamed"));

        // An event for the old child path arrives in an earlier batch than the folder rename.
        var first = Engine().ApplyChanges([new(ChangeKind.Changed, Sep("folder/a.txt"))], false, default);
        var second = Engine().ApplyChanges([new(ChangeKind.Renamed, "renamed", "folder")], false, default);

        Assert.Equal(0, first.Removed);
        Assert.Equal(1, second.Moved);
        Assert.Equal(0, second.Copied);
        Assert.Equal("a", File.ReadAllText(_t.Dst(Sep("renamed/a.txt"))));
        Assert.Empty(_t.TrashFiles());
    }

    [Fact]
    public void Deleted_folder_with_child_events_is_still_removed()
    {
        TempTree.Write(_t.Src(Sep("folder/sub/a.txt")), "a");
        TempTree.Write(_t.Src("keep.txt"), "k");
        Engine().FullSync(false, default);
        Directory.Delete(_t.Src("folder"), true);

        Engine().ApplyChanges(
        [
            new(ChangeKind.Deleted, Sep("folder/sub/a.txt")),
            new(ChangeKind.Deleted, Sep("folder/sub")),
            new(ChangeKind.Deleted, "folder"),
        ], false, default);

        Assert.False(Directory.Exists(_t.Dst("folder")));
        Assert.Single(_t.TrashFiles());
    }

    [Fact]
    public void Delete_plus_create_is_detected_as_a_move()
    {
        TempTree.Write(_t.Src(Sep("inbox/photo.jpg")), "jpeg-bytes");
        TempTree.Write(_t.Src(Sep("inbox/album/1.jpg")), "one");
        Directory.CreateDirectory(_t.Src("archive"));
        Engine().FullSync(false, default);

        File.Move(_t.Src(Sep("inbox/photo.jpg")), _t.Src(Sep("archive/photo.jpg")));
        Directory.Move(_t.Src(Sep("inbox/album")), _t.Src(Sep("archive/album")));

        // How Windows reports moves between folders.
        var result = Engine().ApplyChanges(
        [
            new(ChangeKind.Deleted, Sep("inbox/photo.jpg")),
            new(ChangeKind.Created, Sep("archive/photo.jpg")),
            new(ChangeKind.Deleted, Sep("inbox/album")),
            new(ChangeKind.Created, Sep("archive/album")),
        ], false, default);

        Assert.Equal(2, result.Moved);
        Assert.Equal(0, result.Copied);
        Assert.Equal(0, result.Removed);
        Assert.Equal("jpeg-bytes", File.ReadAllText(_t.Dst(Sep("archive/photo.jpg"))));
        Assert.Equal("one", File.ReadAllText(_t.Dst(Sep("archive/album/1.jpg"))));
        Assert.False(File.Exists(_t.Dst(Sep("inbox/photo.jpg"))));
    }

    [Fact]
    public void Folder_moved_in_from_outside_is_copied_recursively()
    {
        Directory.CreateDirectory(_t.Src("x"));
        Engine().FullSync(false, default);
        TempTree.Write(_t.Src(Sep("newdir/a/b/c.txt")), "c");

        var result = Engine().ApplyChanges([new(ChangeKind.Created, "newdir")], false, default);

        Assert.Equal(1, result.Copied);
        Assert.Equal("c", File.ReadAllText(_t.Dst(Sep("newdir/a/b/c.txt"))));
    }

    [Fact]
    public void Excluded_items_are_ignored_on_both_sides()
    {
        TempTree.Write(_t.Src("Thumbs.db"), "t");
        TempTree.Write(_t.Src("~$report.docx"), "lock");
        TempTree.Write(_t.Src(Sep("proj/bin/out.dll")), "dll");
        TempTree.Write(_t.Src(Sep("proj/main.cs")), "code");
        TempTree.Write(_t.Dst(Sep("$RECYCLE.BIN/junk")), "j");
        TempTree.Write(_t.Dst(Sep("System Volume Information/x")), "x");

        Engine(p => p.Exclusions.Add("proj/bin")).FullSync(false, default);

        Assert.False(File.Exists(_t.Dst("Thumbs.db")));
        Assert.False(File.Exists(_t.Dst("~$report.docx")));
        Assert.False(Directory.Exists(_t.Dst(Sep("proj/bin"))));
        Assert.True(File.Exists(_t.Dst(Sep("proj/main.cs"))));
        Assert.True(File.Exists(_t.Dst(Sep("$RECYCLE.BIN/junk"))));
        Assert.True(File.Exists(_t.Dst(Sep("System Volume Information/x"))));
    }

    [Fact]
    public void File_replaced_by_folder_and_vice_versa()
    {
        TempTree.Write(_t.Src("thing"), "file");
        TempTree.Write(_t.Src("other/inner.txt"), "i");
        Engine().FullSync(false, default);

        File.Delete(_t.Src("thing"));
        TempTree.Write(_t.Src(Sep("thing/child.txt")), "c");
        Directory.Delete(_t.Src("other"), true);
        TempTree.Write(_t.Src("other"), "now a file");

        Engine().FullSync(false, default);

        Assert.Equal("c", File.ReadAllText(_t.Dst(Sep("thing/child.txt"))));
        Assert.Equal("now a file", File.ReadAllText(_t.Dst("other")));
    }

    [Fact]
    public void Leftover_temp_files_are_cleaned_up()
    {
        TempTree.Write(_t.Src("a.txt"), "a");
        TempTree.Write(_t.Dst("a.txt" + PathFilter.TempSuffix), "partial");

        Engine().FullSync(false, default);

        Assert.False(File.Exists(_t.Dst("a.txt" + PathFilter.TempSuffix)));
        Assert.True(File.Exists(_t.Dst("a.txt")));
    }

    [Fact]
    public void Purge_removes_only_expired_trash_days()
    {
        var trash = Path.Combine(_t.Destination, PathFilter.TrashFolderName);
        TempTree.Write(Path.Combine(trash, "2026-09-01", "old.txt"), "o");
        TempTree.Write(Path.Combine(trash, "2026-10-20", "recent.txt"), "r");
        TempTree.Write(Path.Combine(trash, "notes", "keep.txt"), "k");

        Engine(p => p.TrashRetentionDays = 30).PurgeTrash();

        Assert.False(Directory.Exists(Path.Combine(trash, "2026-09-01")));
        Assert.True(Directory.Exists(Path.Combine(trash, "2026-10-20")));
        Assert.True(Directory.Exists(Path.Combine(trash, "notes")));
    }

    [Fact]
    public void Same_size_edit_within_two_seconds_is_still_detected()
    {
        var t0 = new DateTime(2026, 11, 5, 10, 0, 0, 123, DateTimeKind.Utc);
        TempTree.Write(_t.Src("cfg.ini"), "AAAA", t0);
        Engine().FullSync(false, default);

        TempTree.Write(_t.Src("cfg.ini"), "BBBB", t0.AddMilliseconds(900));
        Engine().ApplyChanges([new(ChangeKind.Changed, "cfg.ini")], false, default);

        Assert.Equal("BBBB", File.ReadAllText(_t.Dst("cfg.ini")));
    }

    [Fact]
    public void Fat_timestamp_rounding_is_tolerated()
    {
        var src = _t.Src("a.bin");
        var dst = _t.Dst("a.bin");
        TempTree.Write(src, "same", new DateTime(2026, 1, 1, 10, 0, 1, 500, DateTimeKind.Utc));
        TempTree.Write(dst, "same", new DateTime(2026, 1, 1, 10, 0, 2, DateTimeKind.Utc));

        Assert.True(MirrorEngine.IsSameFile(new FileInfo(src), new FileInfo(dst)));
    }
}

public class ValidatorTests
{
    [Fact]
    public void Rejects_overlapping_paths()
    {
        using var t = new TempTree();
        var nested = new SyncPair { SourcePath = t.Source, DestinationPath = Path.Combine(t.Source, "backup") };
        Assert.Contains(SyncPairValidator.Validate(nested, []), e => e.Contains("inside each other"));

        var a = new SyncPair { SourcePath = t.Source, DestinationPath = t.Destination };
        Assert.Empty(SyncPairValidator.Validate(a, []));

        var b = new SyncPair { SourcePath = t.Source, DestinationPath = Path.Combine(t.Destination, "sub") };
        Assert.Contains(SyncPairValidator.Validate(b, [a]), e => e.Contains("destination of"));
    }

    [Fact]
    public void Filter_matches_names_and_paths()
    {
        var f = new PathFilter(["*.tmp", "node_modules", "Projects/*/obj"]);
        Assert.True(f.IsExcluded("a.tmp"));
        Assert.True(f.IsExcluded(Path.Combine("x", "node_modules", "lib.js")));
        Assert.True(f.IsExcluded(Path.Combine("Projects", "App", "obj", "o.bin")));
        Assert.False(f.IsExcluded(Path.Combine("Projects", "App", "src", "o.cs")));
        Assert.True(f.IsExcluded(PathFilter.TrashFolderName));

        var windowsStyle = new PathFilter([@"Games\Steam\*cache*"]);
        Assert.True(windowsStyle.IsExcluded(Path.Combine("Games", "Steam", "shadercache", "x.bin")));
        Assert.False(windowsStyle.IsExcluded(Path.Combine("Games", "Steam", "saves", "x.sav")));
    }
}

public class AnchoredPatternTests
{
    [Fact]
    public void Leading_backslash_anchors_to_the_source_root()
    {
        var f = new PathFilter([@"\Movies", @"\Private\Vault"]);
        Assert.True(f.IsExcluded("Movies"));
        Assert.True(f.IsExcluded(Path.Combine("Movies", "film.mkv")));
        Assert.False(f.IsExcluded(Path.Combine("Backup", "Movies")));
        Assert.True(f.IsExcluded(Path.Combine("Private", "Vault")));
        Assert.False(f.IsExcluded("Vault"));
    }
}
