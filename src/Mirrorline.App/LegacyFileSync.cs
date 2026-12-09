using Microsoft.Win32;
using Mirrorline.Core;

namespace Mirrorline.App;

/// <summary>
/// Mirrorline was called FileSync before 2.0.0. These are the old install's names, kept only to replace it: stop it if it
/// runs, then remove its sign-in entry, Installed apps entry, Start menu shortcut and program folder, and bring its logs over.
/// Its settings are moved by <see cref="SettingsStore.MigrateLegacy"/>. Every step is idempotent and runs on each launch of
/// the installed copy, so anything locked the first time is finished later.
/// The backup drives' .filesync-trash, .filesync-tmp and .filesync-pair names are unchanged on purpose: they are not here.
/// </summary>
internal static class LegacyFileSync
{
    private const string MutexName = @"Local\FileSync.SingleInstance";
    private const string ExitEventName = @"Local\FileSync.Exit";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FileSync";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "FileSync";

    private static string InstallDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FileSync");

    private static string ShortcutPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "FileSync.lnk");

    private static string LogDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileSync", "logs");

    public static bool IsInstalled => Directory.Exists(InstallDirectory);

    public static bool IsRunning
    {
        get
        {
            if (!Mutex.TryOpenExisting(MutexName, out var mutex)) return false;
            mutex.Dispose();
            return true;
        }
    }

    /// <summary>Asks a running FileSync to exit and waits for it. Throws TimeoutException if it doesn't.</summary>
    public static void Stop() => Installer.StopRunningInstance(MutexName, ExitEventName, "FileSync (the previous name of Mirrorline)");

    /// <summary>Removes what is left of a FileSync install. Returns what was removed, for the log (empty if nothing was there).</summary>
    public static List<string> Retire()
    {
        var removed = new List<string>();
        if (IsRunning) return removed; // never pull the program out from under a running copy

        using (var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true))
        {
            if (run?.GetValue(RunValue) != null)
            {
                run.DeleteValue(RunValue, throwOnMissingValue: false);
                removed.Add("start-at-sign-in entry");
            }
        }

        using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey))
            if (key != null) removed.Add("Installed apps entry");
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);

        if (File.Exists(ShortcutPath))
        {
            Installer.TryDelete(() => File.Delete(ShortcutPath));
            if (!File.Exists(ShortcutPath)) removed.Add("Start menu shortcut");
        }

        if (Directory.Exists(InstallDirectory))
        {
            // The exe can stay locked for a moment after the old process exits.
            for (var attempt = 0; attempt < 10 && Directory.Exists(InstallDirectory); attempt++)
            {
                if (attempt > 0) Thread.Sleep(300);
                Installer.TryDelete(() => Directory.Delete(InstallDirectory, recursive: true));
            }
            if (!Directory.Exists(InstallDirectory)) removed.Add(InstallDirectory);
        }

        if (MoveLogs() is var moved and > 0) removed.Add($"{moved} log file(s), moved to {Installer.LogDirectory}");
        return removed;
    }

    /// <summary>Moves filesync-yyyyMMdd.log files into Mirrorline's log folder (renamed, so its 14-day clean-up covers them).</summary>
    private static int MoveLogs()
    {
        if (!Directory.Exists(LogDirectory)) return 0;
        var moved = 0;
        try
        {
            Directory.CreateDirectory(Installer.LogDirectory);
            foreach (var file in Directory.EnumerateFiles(LogDirectory, "filesync-*.log").ToList())
            {
                var target = Path.Combine(Installer.LogDirectory, "mirrorline-" + Path.GetFileName(file)["filesync-".Length..]);
                if (File.Exists(target)) continue;
                File.Move(file, target);
                moved++;
            }
            if (!Directory.EnumerateFileSystemEntries(LogDirectory).Any()) Directory.Delete(LogDirectory);
            var parent = Path.GetDirectoryName(LogDirectory)!;
            if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return moved;
    }
}
