using System.Text.Json;

namespace Mirrorline.Core;

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>
    /// %LOCALAPPDATA%\Mirrorline: settings belong to this PC. Pairs name drive letters, which mean different drives on another
    /// PC, so they must not follow a roaming profile.
    /// </summary>
    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mirrorline");

    public static string DefaultPath => Path.Combine(DefaultDirectory, "settings.json");

    /// <summary>
    /// Settings folders of earlier versions, newest first: %LOCALAPPDATA%\FileSync (FileSync 1.9-1.10, before the rename)
    /// and %APPDATA%\FileSync (before 1.9, which roamed with the user profile).
    /// </summary>
    public static IReadOnlyList<string> LegacyDirectories =>
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileSync"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FileSync"),
    ];

    public static IReadOnlyList<string> LegacyPaths => [.. LegacyDirectories.Select(d => Path.Combine(d, "settings.json"))];

    /// <summary>The settings file to read: the current one, or the newest legacy one if it hasn't been migrated yet.</summary>
    public static string ExistingPath(string path, IEnumerable<string> legacyPaths) =>
        File.Exists(path) ? path : legacyPaths.FirstOrDefault(File.Exists) ?? path;

    /// <summary>
    /// Moves settings from the newest legacy location that has them, unless settings already exist at the new one. The legacy
    /// file is removed (so a roaming copy stops roaming), and its folder too if nothing else is left in it.
    /// Returns the path moved from, or null if nothing was moved.
    /// </summary>
    public static string? MigrateLegacy(IEnumerable<string> legacyPaths, string path)
    {
        if (File.Exists(path)) return null;
        var legacyPath = legacyPaths.FirstOrDefault(File.Exists);
        if (legacyPath == null) return null;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.Copy(legacyPath, tmp, overwrite: true);
        File.Move(tmp, path);
        File.Delete(legacyPath);

        var legacyDirectory = Path.GetDirectoryName(legacyPath)!;
        try
        {
            if (!Directory.EnumerateFileSystemEntries(legacyDirectory).Any()) Directory.Delete(legacyDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return legacyPath;
    }

    public static AppSettings Load(string path)
    {
        if (!File.Exists(path)) return new AppSettings();
        return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options) ?? new AppSettings();
    }

    /// <summary>Writes to a temp file and swaps it in, so a crash mid-save can't corrupt the settings.</summary>
    public static void Save(string path, AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
        File.Move(tmp, path, overwrite: true);
    }
}

public static class SyncPairValidator
{
    public static List<string> Validate(SyncPair pair, IEnumerable<SyncPair> otherPairs)
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(pair.SourcePath)) errors.Add("Choose a source folder or drive.");
        if (string.IsNullOrWhiteSpace(pair.DestinationPath)) errors.Add("Choose a destination folder or drive.");
        if (errors.Count > 0) return errors;

        string source, destination;
        try
        {
            source = PathUtil.Normalize(pair.SourcePath);
            destination = PathUtil.Normalize(pair.DestinationPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errors.Add($"Invalid path: {ex.Message}");
            return errors;
        }

        if (!Path.IsPathFullyQualified(source)) errors.Add("Source must be a full path (e.g. D:\\).");
        if (!Path.IsPathFullyQualified(destination)) errors.Add("Destination must be a full path (e.g. E:\\Backup).");
        if (!Directory.Exists(source)) errors.Add($"Source does not exist: {source}");

        // Physical comparison: a link, subst drive, mapped drive or \\localhost share can make different names reach the same folder.
        if (PhysicalPath.Overlap(source, destination))
            errors.Add("Source and destination cannot be the same folder or inside each other (including through a link, subst drive or network share).");

        foreach (var other in otherPairs.Where(o => o.Id != pair.Id))
        {
            if (string.IsNullOrWhiteSpace(other.DestinationPath)) continue;
            if (PhysicalPath.Overlap(destination, other.DestinationPath))
                errors.Add($"Destination overlaps the destination of '{other}'. Two pairs writing to the same place would remove each other's files.");
            if (PhysicalPath.Overlap(destination, other.SourcePath))
                errors.Add($"Destination overlaps the source of '{other}'.");
        }

        if (pair.TrashRetentionDays < 0) errors.Add("Trash retention cannot be negative.");
        if (pair.FullScanIntervalMinutes < 1) errors.Add("Full scan interval must be at least 1 minute.");
        if (pair.MassDeleteSafetyPercent is < 0 or > 100) errors.Add("Safety percentage must be between 0 and 100.");
        if (pair.MaxFileSizeMB < 0) errors.Add("Size limit cannot be negative.");

        return errors;
    }
}
