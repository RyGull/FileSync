using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Mirrorline.Core;

/// <summary>
/// Copies a file with byte-level progress and cancellation. On Windows this is CopyFileEx (the API Explorer uses:
/// keeps alternate data streams and attributes, and can be cancelled mid-file). Elsewhere it falls back to File.Copy,
/// which reports only completion.
/// </summary>
internal static class FileCopier
{
    private const uint ProgressContinue = 0;
    private const uint ProgressCancel = 1;
    private const int ErrorRequestAborted = 1235;

    public static void Copy(string source, string destination, Action<long> onBytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            File.Copy(source, destination, overwrite: true);
            return;
        }

        CopyProgressRoutine callback = (_, transferred, _, _, _, _, _, _, _) =>
        {
            onBytes(transferred);
            return ct.IsCancellationRequested ? ProgressCancel : ProgressContinue;
        };

        var cancel = 0;
        var ok = CopyFileEx(LongPath(source), LongPath(destination), callback, IntPtr.Zero, ref cancel, 0);
        GC.KeepAlive(callback);
        if (ok) return;

        var error = Marshal.GetLastPInvokeError();
        if (error == ErrorRequestAborted && ct.IsCancellationRequested) throw new OperationCanceledException(ct);
        throw new IOException(new Win32Exception(error).Message, unchecked((int)0x80070000 | error));
    }

    /// <summary>The raw Win32 API needs the \\?\ prefix for paths over MAX_PATH (.NET's own file APIs add it automatically).</summary>
    private static string LongPath(string path)
    {
        if (path.Length < 248 || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    private delegate uint CopyProgressRoutine(
        long totalFileSize, long totalBytesTransferred, long streamSize, long streamBytesTransferred,
        uint streamNumber, uint callbackReason, IntPtr sourceFile, IntPtr destinationFile, IntPtr data);

    [DllImport("kernel32.dll", EntryPoint = "CopyFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CopyFileEx(string existingFileName, string newFileName, CopyProgressRoutine progressRoutine,
        IntPtr data, ref int cancel, uint copyFlags);
}
