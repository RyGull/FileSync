using System.Diagnostics;
using Mirrorline.Core;

namespace Mirrorline.Core.Tests;

public class RelativePathTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "root");

    [Theory]
    [InlineData("..notes.txt")]
    [InlineData("..hidden/inner.txt")]
    [InlineData("a/..b")]
    public void Names_starting_with_dots_are_inside_the_root(string rel)
    {
        var native = rel.Replace('/', Path.DirectorySeparatorChar);
        Assert.True(PathUtil.TryGetRelative(Root, Path.Combine(Root, native), out var result));
        Assert.Equal(native, result);
    }

    [Fact]
    public void Root_itself_and_paths_outside_are_rejected()
    {
        Assert.False(PathUtil.TryGetRelative(Root, Root, out _));
        Assert.False(PathUtil.TryGetRelative(Root, Path.GetTempPath(), out _));
        Assert.False(PathUtil.TryGetRelative(Root, Path.Combine(Path.GetTempPath(), "rootsibling", "x.txt"), out _));
    }
}

public class SettingsMigrationTests : IDisposable
{
    private readonly TempTree _t = new();
    // FileSync 1.9-1.10 (local, before the rename), then FileSync before 1.9 (roaming): the order SettingsStore.LegacyPaths uses.
    private string LocalFileSync => Path.Combine(_t.Root, "local", "FileSync", "settings.json");
    private string RoamingFileSync => Path.Combine(_t.Root, "roaming", "FileSync", "settings.json");
    private string[] Legacy => [LocalFileSync, RoamingFileSync];
    private string Current => Path.Combine(_t.Root, "local", "Mirrorline", "settings.json");

    public void Dispose() => _t.Dispose();

    private static AppSettings Settings(string name) => new() { Pairs = [new SyncPair { Name = name, SourcePath = "D:\\", DestinationPath = "E:\\" }] };

    [Fact]
    public void Settings_from_before_the_rename_are_moved()
    {
        var pair = Settings("old");
        SettingsStore.Save(LocalFileSync, pair);
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(LocalFileSync)!, "logs"));
        Assert.Equal(LocalFileSync, SettingsStore.ExistingPath(Current, Legacy));

        Assert.Equal(LocalFileSync, SettingsStore.MigrateLegacy(Legacy, Current));

        var moved = SettingsStore.Load(Current).Pairs[0];
        Assert.Equal("old", moved.Name);
        Assert.Equal(pair.Pairs[0].Id, moved.Id); // same ID, so the backups' markers still match
        Assert.False(File.Exists(LocalFileSync));
        Assert.True(Directory.Exists(Path.GetDirectoryName(LocalFileSync))); // logs are still there
        Assert.Equal(Current, SettingsStore.ExistingPath(Current, Legacy));
    }

    [Fact]
    public void Roaming_settings_are_moved_and_the_roaming_folder_removed()
    {
        SettingsStore.Save(RoamingFileSync, Settings("roaming"));

        Assert.Equal(RoamingFileSync, SettingsStore.MigrateLegacy(Legacy, Current));

        Assert.Equal("roaming", SettingsStore.Load(Current).Pairs[0].Name);
        Assert.False(Directory.Exists(Path.GetDirectoryName(RoamingFileSync)));
    }

    [Fact]
    public void Newest_legacy_settings_win()
    {
        SettingsStore.Save(LocalFileSync, Settings("newer"));
        SettingsStore.Save(RoamingFileSync, Settings("older"));

        SettingsStore.MigrateLegacy(Legacy, Current);

        Assert.Equal("newer", SettingsStore.Load(Current).Pairs[0].Name);
    }

    [Fact]
    public void Existing_settings_are_never_overwritten_by_legacy_ones()
    {
        SettingsStore.Save(Current, Settings("current"));
        SettingsStore.Save(RoamingFileSync, Settings("roamed in from another PC"));

        Assert.Null(SettingsStore.MigrateLegacy(Legacy, Current));

        Assert.Equal("current", SettingsStore.Load(Current).Pairs[0].Name);
        Assert.Equal(Current, SettingsStore.ExistingPath(Current, Legacy));
    }

    [Fact]
    public void Nothing_to_migrate()
    {
        Assert.Null(SettingsStore.MigrateLegacy(Legacy, Current));
        Assert.False(File.Exists(Current));
    }

    [Fact]
    public void Real_legacy_locations_are_FileSync_folders()
    {
        Assert.All(SettingsStore.LegacyDirectories, d => Assert.Equal("FileSync", Path.GetFileName(d)));
        Assert.Equal("Mirrorline", Path.GetFileName(SettingsStore.DefaultDirectory));
    }
}

public class FolderCleanupTests : IDisposable
{
    private readonly TempTree _t = new();

    public void Dispose() => _t.Dispose();

    [Fact]
    public void Deletes_a_folder_whose_name_is_full_of_cmd_special_characters()
    {
        if (!OperatingSystem.IsWindows()) return; // runs cmd.exe

        var folder = Path.Combine(_t.Root, "odd %PATH% & ^name! (x) ;=,");
        var sibling = Path.Combine(_t.Root, "odd %PATH% & ^name! (x) ;=, keep");
        TempTree.Write(Path.Combine(folder, "sub", "file.txt"), "x");
        TempTree.Write(Path.Combine(sibling, "file.txt"), "keep");

        using var process = Process.Start(FolderCleanup.DeleteAfterDelay(folder, delaySeconds: 0))!;
        Assert.True(process.WaitForExit(30_000));

        Assert.False(Directory.Exists(folder));
        Assert.True(File.Exists(Path.Combine(sibling, "file.txt")));
    }
}
