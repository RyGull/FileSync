using Mirrorline.Core;

namespace Mirrorline.App;

internal static class Program
{
    private const string ShowEventName = @"Local\Mirrorline.ShowWindow";

    [STAThread]
    private static void Main(string[] args)
    {
        bool Has(string flag) => args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

        ApplicationConfiguration.Initialize();
        Application.SetColorMode(Theme.ToColorMode(Theme.LoadSetting()));

        if (Has("--uninstall"))
        {
            Installer.Uninstall();
            return;
        }

        var restarting = Has("--restart");
        var startMinimized = Has("--minimized");
        if (restarting) WaitForPreviousInstanceToExit();

        // Offer to install when launched by hand from a download (not at sign-in or on a theme restart).
        if (!restarting && !startMinimized && !Has("--portable") && !Installer.IsRunningInstalledCopy && Installer.OfferInstall())
            return;

        using var mutex = new Mutex(initiallyOwned: true, Installer.MutexName, out var firstInstance);
        if (!firstInstance)
        {
            // Already running: ask that instance to show its window.
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out var showEvent))
                using (showEvent) showEvent.Set();
            return;
        }

        if (Installer.IsRunningInstalledCopy)
        {
            try { Installer.RefreshRegistration(); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        }

        using var showWindow = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        using var exitApp = new EventWaitHandle(false, EventResetMode.AutoReset, Installer.ExitEventName);
        Application.Run(new TrayContext(startMinimized, showWindow, exitApp));
    }

    private static void WaitForPreviousInstanceToExit()
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline && Mutex.TryOpenExisting(Installer.MutexName, out var existing))
        {
            existing.Dispose();
            Thread.Sleep(200);
        }
    }
}
