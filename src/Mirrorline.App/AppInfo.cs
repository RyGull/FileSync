namespace Mirrorline.App;

internal static class AppInfo
{
    /// <summary>Version from Directory.Build.props, as "major.minor.patch".</summary>
    public static string Version { get; } = typeof(AppInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
