using System.Drawing.Drawing2D;
using Mirrorline.Core;

namespace Mirrorline.App;

/// <summary>Tray icons: the logo with a status dot in the bottom-right corner.</summary>
internal static class TrayIcons
{
    public static readonly Icon InSync = Create(Color.FromArgb(46, 160, 67));
    public static readonly Icon Syncing = Create(Color.FromArgb(32, 120, 200));
    public static readonly Icon SyncingPulse = Create(Color.FromArgb(120, 190, 250));
    public static readonly Icon Attention = Create(Color.FromArgb(230, 130, 20));
    public static readonly Icon Paused = Create(Color.FromArgb(140, 140, 140));

    /// <param name="busy">Something is syncing now or did so in the last few seconds.</param>
    /// <param name="pulse">Alternate frame, toggled while work is running so the icon visibly blinks.</param>
    public static Icon For(IReadOnlyList<PairSyncer> syncers, bool busy, bool pulse)
    {
        var active = syncers.Where(s => s.State is not (PairState.Disabled or PairState.Stopped)).ToList();
        if (active.Any(s => s.State is PairState.SafetyStop or PairState.Error or PairState.Unavailable or PairState.ReviewPending)) return Attention;
        if (busy) return pulse ? SyncingPulse : Syncing;
        if (active.Count == 0 || active.All(s => s.State == PairState.Paused)) return Paused;
        return InSync;
    }

    private static Icon Create(Color status)
    {
        // The notification area uses the small icon size, which already includes the display scaling.
        var size = Math.Max(16, SystemInformation.SmallIconSize.Width);
        using var bmp = Brand.Logo(size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var dot = (int)Math.Round(size * 0.5);
            var rect = new RectangleF(size - dot, size - dot, dot - 0.5f, dot - 0.5f);
            using var fill = new SolidBrush(status);
            using var ring = new Pen(Color.White, Math.Max(1f, size / 16f));
            g.FillEllipse(fill, rect);
            g.DrawEllipse(ring, rect);
        }
        // Five icons for the life of the process, so the GDI handles are intentionally never freed.
        return Icon.FromHandle(bmp.GetHicon());
    }
}
