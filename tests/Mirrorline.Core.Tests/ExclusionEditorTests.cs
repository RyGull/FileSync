using Mirrorline.Core;

namespace Mirrorline.Core.Tests;

public class ExclusionEditorTests
{
    private static string P(string p) => p.Replace('\\', Path.DirectorySeparatorChar);

    [Fact]
    public void Unticking_adds_an_anchored_path_and_ticking_removes_it()
    {
        var editor = new ExclusionEditor(["Thumbs.db"]);

        editor.Exclude(P(@"Private\Vault"));
        Assert.Equal(["Thumbs.db", @"\Private\Vault"], editor.Patterns);
        Assert.True(editor.IsExcluded(P(@"Private\Vault")));
        Assert.False(editor.IsExcluded("Vault"));

        Assert.Null(editor.Include(P(@"Private\Vault")));
        Assert.Equal(["Thumbs.db"], editor.Patterns);
    }

    [Fact]
    public void Excluding_a_folder_covers_its_contents_and_drops_redundant_entries()
    {
        var editor = new ExclusionEditor([]);
        editor.Exclude(P(@"Games\Steam\big.bin"));
        editor.Exclude("Games");

        Assert.Equal([@"\Games"], editor.Patterns);
        Assert.True(editor.IsExcluded(P(@"Games\Steam\other.bin")));
        Assert.Equal(@"its folder \Games is excluded", editor.WhyExcluded(P(@"Games\Steam")));
    }

    [Fact]
    public void Typed_patterns_are_reported_and_not_removed()
    {
        var editor = new ExclusionEditor(["*.tmp"]);

        var reason = editor.Include("scratch.tmp");

        Assert.Equal("it matches the pattern '*.tmp'", reason);
        Assert.Equal(["*.tmp"], editor.Patterns);
    }

    [Fact]
    public void Built_in_skips_are_explained()
    {
        Assert.Equal("it is always skipped (system or Mirrorline folder)", new ExclusionEditor([]).WhyExcluded("$RECYCLE.BIN"));
    }

    [Fact]
    public void Item_inside_an_excluded_folder_cannot_be_ticked_back_alone()
    {
        var editor = new ExclusionEditor([@"\Games"]);
        Assert.Equal(@"its folder \Games is excluded", editor.Include(P(@"Games\save.dat")));
        Assert.Equal([@"\Games"], editor.Patterns);
    }
}
