namespace FileSync.Core;

public static class PathUtil
{
    public static StringComparison Comparison { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static StringComparer Comparer { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>Full path with no trailing separator (except for a drive/filesystem root such as "D:\").</summary>
    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path.Trim());
        var root = Path.GetPathRoot(full) ?? "";
        if (full.Length > root.Length)
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full;
    }

    public static bool IsSameOrInside(string path, string parent)
    {
        var p = WithTrailingSeparator(Normalize(path));
        var r = WithTrailingSeparator(Normalize(parent));
        return p.StartsWith(r, Comparison);
    }

    public static bool PathsOverlap(string a, string b) => IsSameOrInside(a, b) || IsSameOrInside(b, a);

    public static bool IsAncestorOf(string ancestorRel, string rel) =>
        ancestorRel.Length == 0 ||
        (rel.Length > ancestorRel.Length &&
         rel.StartsWith(ancestorRel, Comparison) &&
         (rel[ancestorRel.Length] == Path.DirectorySeparatorChar || rel[ancestorRel.Length] == Path.AltDirectorySeparatorChar));

    /// <summary>
    /// The path of <paramref name="fullPath"/> relative to <paramref name="root"/>, if it lies strictly inside it.
    /// Only a ".." segment means outside: names that merely start with dots (e.g. "..notes.txt") are inside.
    /// </summary>
    public static bool TryGetRelative(string root, string fullPath, out string relative)
    {
        relative = Path.GetRelativePath(root, fullPath);
        if (relative == "." || Path.IsPathRooted(relative)) return false;
        var firstSegment = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return firstSegment != "..";
    }

    private static string WithTrailingSeparator(string p) =>
        p.EndsWith(Path.DirectorySeparatorChar) ? p : p + Path.DirectorySeparatorChar;
}
