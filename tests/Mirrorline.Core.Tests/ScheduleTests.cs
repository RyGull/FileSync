using System.Text.Json;
using Mirrorline.Core;

namespace Mirrorline.Core.Tests;

public class ScheduleTests
{
    private static DateTime LocalToUtc(int day, int hour, int minute) =>
        new DateTime(2026, 11, day, hour, minute, 0, DateTimeKind.Local).ToUniversalTime();

    [Fact]
    public void New_pairs_scan_daily_by_default()
    {
        var pair = new SyncPair();
        var last = LocalToUtc(5, 10, 0);
        Assert.Equal(last.AddDays(1), pair.NextFullScanUtc(last));
    }

    [Fact]
    public void Interval_is_used_when_no_time_is_set()
    {
        var pair = new SyncPair { FullScanIntervalMinutes = 60 };
        var last = LocalToUtc(5, 10, 0);
        Assert.Equal(last.AddHours(1), pair.NextFullScanUtc(last));
    }

    [Fact]
    public void Daily_time_later_today_runs_today()
    {
        var pair = new SyncPair { DailyScanTime = new TimeOnly(15, 30), FullScanIntervalMinutes = 60 };
        Assert.Equal(LocalToUtc(5, 15, 30), pair.NextFullScanUtc(LocalToUtc(5, 10, 0)));
    }

    [Fact]
    public void Daily_time_already_passed_runs_tomorrow()
    {
        var pair = new SyncPair { DailyScanTime = new TimeOnly(3, 0) };
        Assert.Equal(LocalToUtc(6, 3, 0), pair.NextFullScanUtc(LocalToUtc(5, 10, 0)));
        Assert.Equal(LocalToUtc(6, 3, 0), pair.NextFullScanUtc(LocalToUtc(5, 3, 0)));
    }

    [Fact]
    public void Settings_round_trip_and_old_files_keep_their_interval()
    {
        var json = JsonSerializer.Serialize(new AppSettings { Pairs = [new SyncPair { DailyScanTime = new TimeOnly(3, 15) }] });
        Assert.Equal(new TimeOnly(3, 15), JsonSerializer.Deserialize<AppSettings>(json)!.Pairs[0].DailyScanTime);

        // A settings file written by an older version: explicit 60, no daily time.
        var old = JsonSerializer.Deserialize<AppSettings>("""{"Pairs":[{"SourcePath":"D:\\","DestinationPath":"E:\\","FullScanIntervalMinutes":60}]}""")!;
        Assert.Equal(60, old.Pairs[0].FullScanIntervalMinutes);
        Assert.Null(old.Pairs[0].DailyScanTime);
    }
}
