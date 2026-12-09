using System.IO.Enumeration;

namespace Mirrorline.Core;

/// <summary>Decides which relative paths are ignored on both the source and destination side.</summary>
public sealed class PathFilter
{
    public const string TrashFolderName = ".filesync-trash";
    public const string TempSuffix = ".filesync-tmp";

    /// <summary>Marker in the backup root naming the pair it belongs to. Ignored at the root of both sides, never copied or removed.</summary>
    public const string MarkerFileName = ".filesync-pair";

    // Always ignored at any depth. Ignored on the destination too, so the backup drive's own
    // recycle bin / volume info / trash are never touched.
    private static readonly string[] BuiltInNames =
    [
        TrashFolderName,
        "$RECYCLE.BIN",
        "System Volume Information",
        "pagefile.sys",
        "hiberfil.sys",
        "swapfile.sys",
        "DumpStack.log.tmp",
    ];

    private readonly string[] _namePatterns;
    private readonly string[] _pathPatterns;

    public PathFilter(IEnumerable<string>? userPatterns)
    {
        var patterns = (userPatterns ?? [])
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();

        _namePatterns = [.. BuiltInNames, .. patterns.Where(p => !ContainsSeparator(p))];
        // Path patterns are matched with '/' separators: MatchesSimpleExpression treats '\\' as an escape character.
        _pathPatterns = [.. patterns.Where(ContainsSeparator).Select(p => p.Replace('\\', '/').Trim('/'))];
    }

    public static bool IsTempFile(string name) => name.EndsWith(TempSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>True if the relative path, or any of its parent folders, is excluded.</summary>
    public bool IsExcluded(string relativePath)
    {
        if (relativePath.Length == 0) return false;
        if (relativePath.Equals(MarkerFileName, StringComparison.OrdinalIgnoreCase)) return true;

        var segments = relativePath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            if (IsTempFile(segment)) return true;
            foreach (var pattern in _namePatterns)
                if (FileSystemName.MatchesSimpleExpression(pattern, segment, ignoreCase: true))
                    return true;
        }

        if (_pathPatterns.Length > 0)
        {
            // Match the path and each of its ancestors, so "Projects\bin" also excludes "Projects\bin\x.dll".
            var current = string.Join('/', segments);
            while (current.Length > 0)
            {
                foreach (var pattern in _pathPatterns)
                    if (FileSystemName.MatchesSimpleExpression(pattern, current, ignoreCase: true))
                        return true;
                var cut = current.LastIndexOf('/');
                current = cut < 0 ? "" : current[..cut];
            }
        }

        return false;
    }

    private static bool ContainsSeparator(string p) => p.Contains('/') || p.Contains('\\');
}
