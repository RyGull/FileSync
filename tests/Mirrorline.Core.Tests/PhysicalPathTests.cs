using System.Diagnostics;
using Mirrorline.Core;

namespace Mirrorline.Core.Tests;

/// <summary>Overlap checks see through links (all platforms) and subst drives / \\localhost shares (Windows).</summary>
public class PhysicalPathTests : IDisposable
{
    private readonly TempTree _t = new();

    public void Dispose() => _t.Dispose();

    private string Alias(string name, string target)
    {
        var link = Path.Combine(_t.Root, name);
        BackupLinkTests.LinkFolder(link, target);
        return link;
    }

    [Fact]
    public void Backup_reached_through_a_link_into_the_source_overlaps()
    {
        var alias = Alias("alias", _t.Source);
        var backup = Path.Combine(alias, "backup"); // doesn't exist yet: checked through its existing parent

        Assert.False(PathUtil.IsSameOrInside(backup, _t.Source)); // the names alone don't show it
        Assert.True(PhysicalPath.Overlap(_t.Source, backup));
        Assert.True(PhysicalPath.Overlap(_t.Source, alias));
    }

    [Fact]
    public void Link_to_a_parent_of_the_source_overlaps()
    {
        var alias = Alias("up", _t.Root);
        Assert.True(PhysicalPath.Overlap(_t.Source, alias)); // the source is inside the backup
    }

    [Fact]
    public void Chained_links_are_followed()
    {
        var first = Alias("first", _t.Source);
        var second = Alias("second", first);
        Assert.True(PhysicalPath.Overlap(Path.Combine(second, "x"), _t.Source));
    }

    [Fact]
    public void Separate_folders_do_not_overlap_even_through_links()
    {
        var alias = Alias("alias", _t.Destination);
        Assert.False(PhysicalPath.Overlap(_t.Source, alias));
        Assert.False(PhysicalPath.Overlap(_t.Source, Path.Combine(alias, "sub")));
        Assert.False(PhysicalPath.Overlap(_t.Source, Path.Combine(_t.Root, "src2"))); // "src2" starts with "src" as text only
    }

    [Fact]
    public void Validator_rejects_a_backup_aliased_into_the_source()
    {
        var alias = Alias("alias", _t.Source);
        var pair = new SyncPair { SourcePath = _t.Source, DestinationPath = Path.Combine(alias, "backup") };
        Assert.Contains(SyncPairValidator.Validate(pair, []), e => e.Contains("inside each other"));
    }

    [Fact]
    public void Validator_rejects_two_pairs_sharing_a_backup_through_a_link()
    {
        var other = new SyncPair { SourcePath = Path.Combine(_t.Root, "elsewhere"), DestinationPath = _t.Destination };
        var alias = Alias("alias", _t.Destination);
        var pair = new SyncPair { SourcePath = _t.Source, DestinationPath = alias };
        Assert.Contains(SyncPairValidator.Validate(pair, [other]), e => e.Contains("destination of"));
    }

    [Fact]
    public void Full_scan_refuses_a_backup_that_became_an_alias_of_the_source()
    {
        TempTree.Write(_t.Src("a.txt"), "a");
        var alias = Alias("alias", _t.Source);
        var engine = new MirrorEngine(new SyncPair { Id = _t.PairId, SourcePath = _t.Source, DestinationPath = Path.Combine(alias, "backup") }, NullLog.Instance);

        Assert.Throws<SyncUnavailableException>(() => engine.FullSync(false, default));
        Assert.Throws<SyncUnavailableException>(() => engine.Preview(default));
        Assert.False(Directory.Exists(_t.Src("backup")));
    }

    [Fact]
    public void Subst_drive_of_the_source_overlaps()
    {
        if (!OperatingSystem.IsWindows()) return;
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        var letter = "PQRSTUVWXYZ".Reverse().First(c => !used.Contains(c));
        var drive = $"{letter}:";

        RunSubst($"{drive} \"{_t.Source}\"");
        try
        {
            Assert.False(PathUtil.IsSameOrInside($@"{drive}\backup", _t.Source));
            Assert.True(PhysicalPath.Overlap(_t.Source, $@"{drive}\backup"));
            Assert.True(PhysicalPath.Overlap(_t.Root, $@"{drive}\"));
            Assert.False(PhysicalPath.Overlap(_t.Destination, $@"{drive}\"));
        }
        finally
        {
            RunSubst($"{drive} /d");
        }
    }

    [Fact]
    public void Localhost_admin_share_of_the_source_overlaps()
    {
        if (!OperatingSystem.IsWindows()) return;
        var full = Path.GetFullPath(_t.Source);
        var share = $@"\\localhost\{full[0]}${full[2..]}";
        if (!Directory.Exists(share)) return; // admin shares off on this machine

        Assert.True(PhysicalPath.Overlap(_t.Source, Path.Combine(share, "backup")));
        Assert.False(PhysicalPath.Overlap(_t.Destination, share));
    }

    private static void RunSubst(string arguments)
    {
        using var subst = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "subst.exe"), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        subst.WaitForExit();
        Assert.Equal(0, subst.ExitCode);
    }
}
