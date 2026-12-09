using Mirrorline.Core;

namespace Mirrorline.App;

/// <summary>Light/dark handling. The colour mode is applied once at startup (WinForms can't switch it live).</summary>
internal static class Theme
{
    public static ThemeMode LoadSetting()
    {
        try
        {
            // Runs before TrayContext migrates settings from the legacy location.
            return SettingsStore.Load(SettingsStore.ExistingPath(SettingsStore.DefaultPath, SettingsStore.LegacyPaths)).Theme;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return ThemeMode.System; // TrayContext reports the broken settings file
        }
    }

    public static SystemColorMode ToColorMode(ThemeMode mode) => mode switch
    {
        ThemeMode.Dark => SystemColorMode.Dark,
        ThemeMode.Light => SystemColorMode.Classic,
        _ => SystemColorMode.System,
    };

    /// <summary>True when the active palette is dark (works for "System" too, since SystemColors follow the mode).</summary>
    public static bool IsDark => SystemColors.Window.GetBrightness() < 0.5f;

    public static Color Good => IsDark ? Color.FromArgb(120, 205, 130) : Color.FromArgb(30, 120, 50);
    public static Color Busy => IsDark ? Color.FromArgb(110, 175, 245) : Color.FromArgb(20, 90, 170);
    public static Color Warning => IsDark ? Color.FromArgb(245, 165, 80) : Color.FromArgb(180, 70, 0);

    // Brand colours from the logo: blue is the source side, red is the backup side. Never used for status.
    public static Color Source => IsDark ? Color.FromArgb(105, 180, 255) : Color.FromArgb(20, 95, 195);
    public static Color Backup => IsDark ? Color.FromArgb(255, 115, 125) : Color.FromArgb(185, 30, 50);
    public static readonly Color BrandBlue = Color.FromArgb(35, 140, 235);
    public static readonly Color BrandRed = Color.FromArgb(225, 45, 65);
}
