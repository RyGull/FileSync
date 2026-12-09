using System.Drawing.Drawing2D;
using Mirrorline.Core;

namespace Mirrorline.App;

/// <summary>Tray icons drawn at runtime, coloured by overall status.</summary>
internal static class TrayIcons
{
    public static readonly Icon InSync = Create(Color.FromArgb(46, 160, 67));
    public static readonly Icon Syncing = Create(Color.FromArgb(32, 120, 200));
    public static readonly Icon SyncingPulse = Create(Color.FromArgb(90, 170, 240));
    public static readonly Icon Attention = Create(Color.FromArgb(215, 120, 20));
    public static readonly Icon Paused = Create(Color.FromArgb(128, 128, 128));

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

    private static Icon Create(Color color)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var fill = new SolidBrush(color);
            g.FillEllipse(fill, 1, 1, 30, 30);
            using var pen = new Pen(Color.White, 3f) { CustomEndCap = new AdjustableArrowCap(2.5f, 2.5f) };
            g.DrawLine(pen, 8, 12, 23, 12);
            g.DrawLine(pen, 24, 20, 9, 20);
        }
        // Four icons for the life of the process, so the GDI handles are intentionally never freed.
        return Icon.FromHandle(bmp.GetHicon());
    }
}
