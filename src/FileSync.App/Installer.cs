using System.Diagnostics;
using System.Runtime.InteropServices;
using FileSync.Core;
using Microsoft.Win32;

namespace FileSync.App;

/// <summary>
/// Per-user self-install: copies the exe to %LOCALAPPDATA%\Programs\FileSync, adds a Start Menu shortcut and an
/// "Installed apps" entry (HKCU, no admin rights). Running a downloaded exe offers to install or upgrade.
/// </summary>
internal static class Installer
{
    public const string ExitEventName = @"Local\FileSync.Exit";
    public const string MutexName = @"Local\FileSync.SingleInstance";

    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FileSync";

    public static string InstallDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FileSync");

    public static string InstalledExe { get; } = Path.Combine(InstallDirectory, "FileSync.exe");

    private static string ShortcutPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "FileSync.lnk");

    private static string CurrentExe => Environment.ProcessPath!;

    public static bool IsRunningInstalledCopy =>
        string.Equals(Path.GetFullPath(CurrentExe), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Called at startup when running from somewhere other than the install folder.
    /// Returns true if this process should exit (installed copy launched, or user cancelled).
    /// </summary>
    public static bool OfferInstall()
    {
        var current = ParseVersion(AppInfo.Version);
        var installed = File.Exists(InstalledExe) ? InstalledVersion() : null;

        string message;
        bool yesInstalls;
        if (installed == null && !File.Exists(InstalledExe))
        {
            message = $"Install FileSync {AppInfo.Version}?\n\nIt will be copied to:\n{InstallDirectory}\n\n" +
                      "This lets you delete the downloaded file without breaking 'start with Windows'. " +
                      "It also adds a Start menu shortcut and an entry in Settings > Apps for uninstalling.\n\n" +
                      "Yes = install (recommended)\nNo = run this copy without installing\nCancel = quit";
            yesInstalls = true;
        }
        else if (installed == null || current > installed)
        {
            message = $"Upgrade the installed FileSync {installed?.ToString(3) ?? "(unknown version)"} to {AppInfo.Version}?\n\n" +
                      "Your sync pairs and settings are kept. If FileSync is running it will be restarted.\n\n" +
                      "Yes = upgrade\nNo = run this copy without installing\nCancel = quit";
            yesInstalls = true;
        }
        else
        {
            var newer = installed > current;
            message = (newer
                          ? $"A newer FileSync ({installed.ToString(3)}) is already installed. This file is {AppInfo.Version}.\n\n"
                          : $"FileSync {AppInfo.Version} is already installed.\n\n") +
                      "Yes = open the installed copy\nNo = run this copy without installing\nCancel = quit";
            yesInstalls = false;
        }

        var answer = MessageBox.Show(message, "FileSync", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (answer == DialogResult.Cancel) return true;
        if (answer == DialogResult.No) return false;

        if (!yesInstalls)
        {
            Process.Start(new ProcessStartInfo(InstalledExe) { UseShellExecute = true });
            return true;
        }

        try
        {
            Install();
        }
        catch (TimeoutException ex)
        {
            MessageBox.Show(ex.Message, "FileSync", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Installation failed: {ex.Message}\n\nThis copy will run without installing.", "FileSync",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        Process.Start(new ProcessStartInfo(InstalledExe) { UseShellExecute = true });
        return true;
    }

    /// <summary>Keeps the "Installed apps" entry and Start Menu shortcut current. Called on each launch of the installed copy.</summary>
    public static void RefreshRegistration()
    {
        RegisterUninstallEntry();
        if (!File.Exists(ShortcutPath)) TryCreateShortcut();
    }

    /// <summary>Handles "FileSync.exe --uninstall" (from Settings > Apps or the app's own menu).</summary>
    public static void Uninstall()
    {
        var answer = MessageBox.Show(
            "Uninstall FileSync?\n\nSyncing stops. Your backup drives and the files on them are NOT touched.",
            "Uninstall FileSync", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return;

        var deleteData = MessageBox.Show(
            $"Also delete FileSync's settings (your list of sync pairs) and logs?\n\n{SettingsStore.DefaultDirectory}\n{LogDirectory}\n\n" +
            "Choose No if you might reinstall later.",
            "Uninstall FileSync", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

        try
        {
            StopRunningInstance();
        }
        catch (TimeoutException ex)
        {
            MessageBox.Show(ex.Message, "Uninstall FileSync", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        StartupRegistration.Apply(false);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        TryDelete(() => File.Delete(ShortcutPath));
        if (deleteData)
        {
            TryDelete(() => Directory.Delete(SettingsStore.DefaultDirectory, recursive: true));
            TryDelete(() => Directory.Delete(LogDirectory, recursive: true));
        }

        if (IsRunningInstalledCopy)
        {
            // A running exe can't delete itself: a hidden cmd removes the folder once this process has exited.
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{InstallDirectory}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
        else
        {
            TryDelete(() => Directory.Delete(InstallDirectory, recursive: true));
        }

        MessageBox.Show("FileSync has been uninstalled.", "FileSync", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    public static string LogDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileSync", "logs");

    // ---- internals -------------------------------------------------------------------------

    private static void Install()
    {
        StopRunningInstance();
        Directory.CreateDirectory(InstallDirectory);

        // The previous process can hold the file briefly after its window closes.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Copy(CurrentExe, InstalledExe, overwrite: true);
                break;
            }
            catch (IOException) when (attempt < 20)
            {
                Thread.Sleep(500);
            }
        }

        RegisterUninstallEntry();
        TryCreateShortcut();
    }

    /// <summary>Asks a running FileSync (installed or portable) to exit, and waits until it has.</summary>
    private static void StopRunningInstance()
    {
        if (!Mutex.TryOpenExisting(MutexName, out var existing)) return;
        existing.Dispose();

        const string manualExit = "FileSync is already running. Right-click its tray icon (near the clock), choose Exit, then run this file again.";
        if (!EventWaitHandle.TryOpenExisting(ExitEventName, out var exitEvent))
            throw new TimeoutException(manualExit); // a version older than 1.2.0 can't be asked to exit
        using (exitEvent) exitEvent.Set();

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (!Mutex.TryOpenExisting(MutexName, out var stillThere)) return;
            stillThere.Dispose();
            Thread.Sleep(250);
        }
        throw new TimeoutException(manualExit);
    }

    private static void RegisterUninstallEntry()
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "FileSync");
        key.SetValue("DisplayVersion", AppInfo.Version);
        key.SetValue("Publisher", "FileSync");
        key.SetValue("DisplayIcon", $"{InstalledExe},0");
        key.SetValue("InstallLocation", InstallDirectory);
        key.SetValue("UninstallString", $"\"{InstalledExe}\" --uninstall");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        if (File.Exists(InstalledExe))
            key.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
    }

    private static void TryCreateShortcut()
    {
        object? shell = null;
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return;
            shell = Activator.CreateInstance(type);
            dynamic link = ((dynamic)shell!).CreateShortcut(ShortcutPath);
            link.TargetPath = InstalledExe;
            link.WorkingDirectory = InstallDirectory;
            link.Description = "FileSync - real-time drive mirror";
            link.IconLocation = $"{InstalledExe},0";
            link.Save();
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            // A missing shortcut is cosmetic; the app still works.
        }
        finally
        {
            if (shell != null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }

    private static Version? InstalledVersion()
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(InstalledExe);
            return Version.TryParse(info.ProductVersion?.Split('+')[0], out var v) ? v
                : Version.TryParse(info.FileVersion, out v) ? v
                : null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private static Version ParseVersion(string s) => Version.TryParse(s, out var v) ? v : new Version(0, 0, 0);

    private static void TryDelete(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
