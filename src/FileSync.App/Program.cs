namespace FileSync.App;

internal static class Program
{
    private const string MutexName = @"Local\FileSync.SingleInstance";
    private const string ShowEventName = @"Local\FileSync.ShowWindow";

    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var firstInstance);
        if (!firstInstance)
        {
            // Already running: ask that instance to show its window.
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out var showEvent))
                using (showEvent) showEvent.Set();
            return;
        }

        using var showWindow = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

        ApplicationConfiguration.Initialize();
        var startMinimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        Application.Run(new TrayContext(startMinimized, showWindow));
    }
}
