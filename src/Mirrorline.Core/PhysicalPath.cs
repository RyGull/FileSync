using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Mirrorline.Core;

/// <summary>
/// Overlap checks that see through aliases: two different paths can reach the same folder through links (junctions,
/// symlinks, volume mount points), and on Windows also subst drives, mapped drives and shares such as \\localhost\c$.
/// Comparing the text of the paths alone misses those, and a backup that is secretly inside its own source copies
/// itself forever.
/// </summary>
public static class PhysicalPath
{
    private const int MaxLinkDepth = 16;

    public static bool Overlap(string a, string b) => IsSameOrInside(a, b) || IsSameOrInside(b, a);

    /// <summary>True if <paramref name="path"/> is <paramref name="parent"/> or inside it, by name or on disk.</summary>
    public static bool IsSameOrInside(string path, string parent)
    {
        if (PathUtil.IsSameOrInside(path, parent)) return true;

        string resolvedPath, resolvedParent;
        try
        {
            resolvedPath = ResolveLinks(path);
            resolvedParent = ResolveLinks(parent);
        }
        catch (Exception ex) when (IsIoError(ex))
        {
            return false; // can't look: the plain name comparison above is all there is
        }
        if (PathUtil.IsSameOrInside(resolvedPath, resolvedParent)) return true;

        return OperatingSystem.IsWindows() && SameFolderOnTheWayUp(resolvedPath, resolvedParent);
    }

    /// <summary>
    /// The path with every link in it replaced by its final target. Parts that don't exist yet are kept as they are, so a
    /// backup folder that hasn't been created is checked through its existing parents.
    /// </summary>
    public static string ResolveLinks(string path) => ResolveLinks(path, 0);

    private static string ResolveLinks(string path, int depth)
    {
        var full = PathUtil.Normalize(path);
        if (depth > MaxLinkDepth) return full; // a link loop: stop following

        var root = Path.GetPathRoot(full) ?? "";
        var segments = full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        var current = root;
        for (var i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            if (!Directory.Exists(current) && !File.Exists(current)) return full; // nothing below exists to be a link

            var target = Directory.ResolveLinkTarget(current, returnFinalTarget: true);
            if (target == null) continue;

            // The target's own parents can be links too, so resolve the whole result again.
            var rest = string.Join(Path.DirectorySeparatorChar, segments[(i + 1)..]);
            return ResolveLinks(rest.Length == 0 ? target.FullName : Path.Combine(target.FullName, rest), depth + 1);
        }
        return full;
    }

    /// <summary>
    /// Walks up from the deepest existing folder of <paramref name="path"/>, looking for the same folder on disk as
    /// <paramref name="parent"/>. Also walks the folder's real path, because the parents of a subst drive's root (or of a
    /// mapped folder) can't be reached from its own name.
    /// </summary>
    private static bool SameFolderOnTheWayUp(string path, string parent)
    {
        if (FolderId(parent) is not { } parentId) return false;

        string? existing = path;
        while (existing != null && !Directory.Exists(existing)) existing = Path.GetDirectoryName(existing);
        if (existing == null) return false;

        foreach (var start in new[] { existing, FinalPath(existing) })
            for (var current = start; current != null; current = Path.GetDirectoryName(current))
                if (FolderId(current) == parentId) return true;
        return false;
    }

    // ---- Windows file identity -------------------------------------------------------------

    private readonly record struct FolderIdentity(uint VolumeSerial, ulong FileIndex);

    /// <summary>
    /// Volume serial number and file index: the same for every name that reaches a folder (subst drive, mapped drive,
    /// \\localhost share, mount point). On ReFS the 64-bit index isn't guaranteed unique, so a match there can be a false
    /// alarm; that only makes the pair editor refuse a pair, never allows an overlap.
    /// </summary>
    private static FolderIdentity? FolderId(string path)
    {
        using var handle = CreateFile(path, FileReadAttributes, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid) return null;
        if (!GetFileInformationByHandle(handle, out var info)) return null;
        return new FolderIdentity(info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
    }

    /// <summary>The folder's real path with subst drives and links resolved (e.g. X:\ -> C:\Data), or null.</summary>
    private static string? FinalPath(string path)
    {
        using var handle = CreateFile(path, FileReadAttributes, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid) return null;
        var buffer = new char[32768];
        var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0); // VOLUME_NAME_DOS
        if (length == 0 || length >= buffer.Length) return null;
        var final = new string(buffer, 0, (int)length);
        if (final.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + final[8..];
        if (final.StartsWith(@"\\?\", StringComparison.Ordinal) && final.Length >= 6 && final[5] == ':') return final[4..];
        return final;
    }

    private const uint FileReadAttributes = 0x80;
    private const uint FileShareAll = 0x1 | 0x2 | 0x4;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000; // needed to open a folder

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow, CreationTimeHigh;
        public uint LastAccessTimeLow, LastAccessTimeHigh;
        public uint LastWriteTimeLow, LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh, FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, uint length, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    private static bool IsIoError(Exception ex) => ex is IOException or UnauthorizedAccessException or ArgumentException;
}
