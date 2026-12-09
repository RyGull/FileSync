using System.Diagnostics;

namespace Mirrorline.Core;

/// <summary>Removes a folder from a separate process once the current one has exited (an exe can't delete its own folder). Windows only.</summary>
public static class FolderCleanup
{
    private const string FolderVariable = "MIRRORLINE_REMOVE_DIR";

    /// <summary>
    /// A hidden cmd that waits <paramref name="delaySeconds"/> and then deletes <paramref name="folder"/> recursively.
    /// cmd and ping are run from System32 by full path, so nothing in the (user-writable) folder or working directory can
    /// stand in for them; /d skips AutoRun commands. The folder is passed in an environment variable read with delayed
    /// expansion (/v:on), whose result cmd never re-parses, so no character in the path (%, &amp;, ^, !) can change the command.
    /// </summary>
    public static ProcessStartInfo DeleteAfterDelay(string folder, int delaySeconds)
    {
        var system = Environment.SystemDirectory;
        // /c strips the first and last quote of a command containing several, hence the outer pair.
        var command = $"\"\"{Path.Combine(system, "PING.EXE")}\" 127.0.0.1 -n {delaySeconds + 1} > nul & rmdir /s /q \"!{FolderVariable}!\"\"";
        var info = new ProcessStartInfo(Path.Combine(system, "cmd.exe"), $"/d /v:on /c {command}")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = system, // a process whose working directory is the folder would block its removal
        };
        info.Environment[FolderVariable] = folder;
        return info;
    }
}
