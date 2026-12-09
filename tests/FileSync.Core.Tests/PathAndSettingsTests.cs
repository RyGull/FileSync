using System.Diagnostics;
using FileSync.Core;

namespace FileSync.Core.Tests;

public class RelativePathTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "root");

    [Theory]
    [InlineData("..notes.txt")]
    [InlineData("...")]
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
    private string Legacy => Path.Combine(_t.Root, "roaming", "FileSync", "settings.json");
    private string Current => Path.Combine(_t.Root, "local", "FileSync", "settings.json");

    public void Dispose() => _t.Dispose();

    private static AppSettings Settings(string name) => new() { Pairs = [new SyncPair { Name = name, SourcePath = "D:\\", DestinationPath = "E:\\" }] };

    [Fact]
    public void Legacy_settings_are_moved_and_the_roaming_folder_removed()
    {
        SettingsStore.Save(Legacy, Settings("old"));
        Assert.Equal(Legacy, SettingsStore.ExistingPath(Current, Legacy));

        Assert.True(SettingsStore.MigrateLegacy(Legacy, Current));

        Assert.Equal("old", SettingsStore.Load(Current).Pairs[0].Name);
        Assert.False(File.Exists(Legacy));
        Assert.False(Directory.Exists(Path.GetDirectoryName(Legacy)));
        Assert.Equal(Current, SettingsStore.ExistingPath(Current, Legacy));
    }

    [Fact]
    public void Existing_settings_are_never_overwritten_by_legacy_ones()
    {
        SettingsStore.Save(Current, Settings("current"));
        SettingsStore.Save(Legacy, Settings("roamed in from another PC"));

        Assert.False(SettingsStore.MigrateLegacy(Legacy, Current));

        Assert.Equal("current", SettingsStore.Load(Current).Pairs[0].Name);
        Assert.Equal(Current, SettingsStore.ExistingPath(Current, Legacy));
    }

    [Fact]
    public void Other_files_in_the_roaming_folder_are_kept()
    {
        SettingsStore.Save(Legacy, Settings("old"));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(Legacy)!, "keep.txt"), "x");

        Assert.True(SettingsStore.MigrateLegacy(Legacy, Current));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(Legacy)!, "keep.txt")));
    }

    [Fact]
    public void Nothing_to_migrate()
    {
        Assert.False(SettingsStore.MigrateLegacy(Legacy, Current));
        Assert.False(File.Exists(Current));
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
