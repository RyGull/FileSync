using System.Globalization;

namespace Mirrorline.Core;

/// <summary>Human-readable text for sizes, durations, progress and job summaries.</summary>
public static class Format
{
    private static readonly CultureInfo Culture = CultureInfo.CurrentCulture;

    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? string.Format(Culture, "{0:N0} B", bytes) : string.Format(Culture, "{0:0.#} {1}", value, units[unit]);
    }

    public static string Duration(TimeSpan t)
    {
        if (t < TimeSpan.FromMinutes(1)) return $"{Math.Max(1, (int)Math.Round(t.TotalSeconds))} s";
        if (t < TimeSpan.FromHours(1)) return $"{(int)Math.Round(t.TotalMinutes)} min";
        return $"{(int)t.TotalHours} h {t.Minutes} min";
    }

    /// <summary>One line for the main window's status column.</summary>
    public static string Progress(ProgressSnapshot p)
    {
        switch (p.Phase)
        {
            case ProgressPhase.Scanning:
                return string.Format(Culture, "Checking files... {0:N0} scanned", p.FilesScanned);
            case ProgressPhase.Copying:
                var parts = new List<string>();
                if (p.HasTotals)
                {
                    parts.Add(string.Format(Culture, "Copying {0:N0} / {1:N0} files", Math.Min(p.FilesDone + (p.CurrentFile != null ? 1 : 0), p.FilesTotal), p.FilesTotal));
                    parts.Add($"{Bytes(p.BytesDone)} / {Bytes(p.BytesTotal)} ({p.Percent:0}%)");
                }
                else
                {
                    parts.Add(p.FilesDone > 0 ? string.Format(Culture, "Copying - {0:N0} done, {1}", p.FilesDone, Bytes(p.BytesDone)) : "Copying");
                }
                if (p.BytesPerSecond > 0) parts.Add($"{Bytes((long)p.BytesPerSecond)}/s");
                if (p.Remaining is { } left) parts.Add($"~{Duration(left)} left");
                if (CurrentFile(p) is { } file) parts.Add(file);
                return string.Join(" · ", parts);
            default:
                return "";
        }
    }

    /// <summary>Short form for the tray tooltip (Windows limits it to 63 characters).</summary>
    public static string ProgressShort(ProgressSnapshot p)
    {
        switch (p.Phase)
        {
            case ProgressPhase.Scanning:
                return string.Format(Culture, "checking {0:N0} files", p.FilesScanned);
            case ProgressPhase.Copying when p.Percent is { } percent:
                var text = $"{percent:0}% copied";
                if (p.Remaining is { } left) text += $", ~{Duration(left)} left";
                return text;
            case ProgressPhase.Copying:
                return p.CurrentFile != null ? $"copying {Path.GetFileName(p.CurrentFile)}" : "copying";
            default:
                return "";
        }
    }

    /// <summary>"name.mkv 34%" for the file being copied; the percentage only for files big enough to take a while.</summary>
    public static string? CurrentFile(ProgressSnapshot p)
    {
        if (p.CurrentFile == null) return null;
        var name = Path.GetFileName(p.CurrentFile);
        return p.CurrentFileSize >= 10L << 20
            ? $"{name} {p.CurrentFileDone * 100.0 / p.CurrentFileSize:0}% of {Bytes(p.CurrentFileSize)}"
            : name;
    }

    /// <summary>Notification text for a finished job.</summary>
    public static (string Title, string Body) Summary(string pairName, SyncSummary s)
    {
        var r = s.Result;
        var title = s.Initial ? $"{pairName}: first sync finished" : $"{pairName}: sync finished";
        var parts = new List<string>();
        if (r.Copied > 0) parts.Add(string.Format(Culture, "{0:N0} copied", r.Copied));
        if (r.Updated > 0) parts.Add(string.Format(Culture, "{0:N0} updated", r.Updated));
        if (r.Moved > 0) parts.Add(string.Format(Culture, "{0:N0} moved/renamed", r.Moved));
        if (r.Removed > 0) parts.Add(string.Format(Culture, "{0:N0} moved to trash", r.Removed));
        if (parts.Count == 0) parts.Add("backup already matched");
        var body = string.Join(", ", parts);
        if (r.BytesCopied > 0) body += $" ({Bytes(r.BytesCopied)})";
        body += $" in {Duration(s.Duration)}.";
        if (r.Failures.Count > 0) body += string.Format(Culture, " {0:N0} file(s) failed and will be retried - see the activity log.", r.Failures.Count);
        return (title, body);
    }
}
