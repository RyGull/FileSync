using System.Text.Json;

namespace FileSync.Core;

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>
    /// %LOCALAPPDATA%\FileSync: settings belong to this PC. Pairs name drive letters, which mean different drives on another
    /// PC, so they must not follow a roaming profile.
    /// </summary>
    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileSync");

    public static string DefaultPath => Path.Combine(DefaultDirectory, "settings.json");

    /// <summary>Where versions before 1.9.0 kept settings: %APPDATA%\FileSync, which roams with the user profile.</summary>
    public static string LegacyDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FileSync");

    public static string LegacyPath => Path.Combine(LegacyDirectory, "settings.json");

    /// <summary>The settings file to read: the current one, or the legacy one if it hasn't been migrated yet.</summary>
    public static string ExistingPath(string path, string legacyPath) =>
        !File.Exists(path) && File.Exists(legacyPath) ? legacyPath : path;

    /// <summary>
    /// Moves settings from the legacy roaming location, unless settings already exist at the new one. The legacy file is
    /// removed so it stops roaming to other PCs. Returns true if settings were moved.
    /// </summary>
    public static bool MigrateLegacy(string legacyPath, string path)
    {
        if (File.Exists(path) || !File.Exists(legacyPath)) return false;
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
        return true;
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
