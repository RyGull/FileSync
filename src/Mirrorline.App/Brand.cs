using System.Drawing.Drawing2D;

namespace Mirrorline.App;

/// <summary>The Mirrorline logo, embedded as an .ico (window/taskbar) and PNGs at a few sizes (tray, About box).</summary>
internal static class Brand
{
    private static readonly int[] LogoSizes = [16, 20, 24, 32, 40, 48, 128];

    /// <summary>Window icon. Windows picks the right frame for the title bar, taskbar and Alt+Tab.</summary>
    public static readonly Icon AppIcon = LoadIcon();

    /// <summary>The logo at <paramref name="size"/> pixels, from the closest embedded PNG at or above that size.</summary>
    public static Bitmap Logo(int size)
    {
        var source = LogoSizes.FirstOrDefault(s => s >= size, LogoSizes[^1]);
        using var stream = Resource($"logo-{source}.png");
        using var original = new Bitmap(stream);
        if (source == size) return new Bitmap(original);

        var scaled = new Bitmap(size, size);
        using var g = Graphics.FromImage(scaled);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.DrawImage(original, 0, 0, size, size);
        return scaled;
    }

    private static Icon LoadIcon()
    {
        using var stream = Resource("app.ico");
        return new Icon(stream);
    }

    private static Stream Resource(string name) =>
        typeof(Brand).Assembly.GetManifestResourceStream($"Mirrorline.{name}")
        ?? throw new InvalidOperationException($"Embedded resource Mirrorline.{name} is missing");
}
