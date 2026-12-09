namespace Mirrorline.Core;

/// <summary>
/// Edits a pair's exclusion list from a tick-box tree. Unticking adds an anchored path pattern ("\Folder\File", relative
/// to the source root); ticking removes it again. Patterns the user typed (names, wildcards) are never changed here.
/// </summary>
public sealed class ExclusionEditor
{
    private readonly List<string> _patterns;
    private PathFilter _filter;

    public ExclusionEditor(IEnumerable<string> patterns)
    {
        _patterns = [.. patterns.Select(p => p.Trim()).Where(p => p.Length > 0)];
        _filter = new PathFilter(_patterns);
    }

    public IReadOnlyList<string> Patterns => _patterns;

    /// <summary>"\Private\Vault" for the relative path "Private\Vault" (or "Private/Vault").</summary>
    public static string Anchored(string rel) => "\\" + Normalize(rel);

    public bool IsExcluded(string rel) => _filter.IsExcluded(rel);

    /// <summary>True if this exact item was excluded from the tree (so ticking it can undo that).</summary>
    public bool IsDirectlyExcluded(string rel) => _patterns.Any(p => IsAnchoredFor(p, rel));

    public void Exclude(string rel)
    {
        if (IsExcluded(rel)) return;
        // Anchored entries for things inside this folder are now redundant.
        _patterns.RemoveAll(p => IsAnchoredInside(p, rel));
        _patterns.Add(Anchored(rel));
        _filter = new PathFilter(_patterns);
    }

    /// <summary>Includes rel again if it was excluded from the tree. Returns why it is still excluded, or null if it now syncs.</summary>
    public string? Include(string rel)
    {
        _patterns.RemoveAll(p => IsAnchoredFor(p, rel));
        _filter = new PathFilter(_patterns);
        return WhyExcluded(rel);
    }

    /// <summary>Human-readable reason rel is excluded, or null if it isn't.</summary>
    public string? WhyExcluded(string rel)
    {
        if (!IsExcluded(rel)) return null;

        var parent = Path.GetDirectoryName(rel);
        for (var p = parent; !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
            if (IsDirectlyExcluded(p))
                return $"its folder \\{Normalize(p)} is excluded";

        foreach (var pattern in _patterns)
            if (new PathFilter([pattern]).IsExcluded(rel) && !BuiltInExcludes(rel))
                return $"it matches the pattern '{pattern}'";

        return "it is always skipped (system or Mirrorline folder)";
    }

    private static bool BuiltInExcludes(string rel) => new PathFilter(null).IsExcluded(rel);

    private static bool IsAnchoredFor(string pattern, string rel) =>
        pattern.StartsWith('\\') || pattern.StartsWith('/')
            ? string.Equals(Normalize(pattern), Normalize(rel), StringComparison.OrdinalIgnoreCase)
            : false;

    private static bool IsAnchoredInside(string pattern, string folderRel)
    {
        if (!(pattern.StartsWith('\\') || pattern.StartsWith('/'))) return false;
        var p = Normalize(pattern);
        var f = Normalize(folderRel);
        return p.Length > f.Length + 1 && p.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalize(string path) => path.Replace('/', '\\').Trim('\\');
}
