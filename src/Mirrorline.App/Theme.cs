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
}
