using Mirrorline.Core;

namespace Mirrorline.Core.Tests;

public class ProgressTests : IDisposable
{
    private readonly TempTree _t = new();

    public void Dispose() => _t.Dispose();

    private static string Sep(string p) => p.Replace('/', Path.DirectorySeparatorChar);

    /// <summary>Takes a progress snapshot each time the engine logs a copy.</summary>
    private sealed class SnapshotLog : ILog
    {
        public MirrorEngine? Engine;
        public List<(string Message, ProgressSnapshot Snapshot)> Entries { get; } = [];

        public void Write(LogLevel level, string source, string message)
        {
            if (Engine != null) Entries.Add((message, Engine.Progress.Snapshot()));
        }
    }

    private MirrorEngine Engine(ILog log, Action<SyncPair>? configure = null)
    {
        var pair = new SyncPair { Id = _t.PairId, Name = "p", SourcePath = _t.Source, DestinationPath = _t.Destination };
        configure?.Invoke(pair);
        return new MirrorEngine(pair, log);
    }

    [Fact]
    public void Full_sync_reports_real_totals_while_copying()
    {
        TempTree.Write(_t.Src("a.bin"), new string('a', 1000));
        TempTree.Write(_t.Src(Sep("sub/b.bin")), new string('b', 3000));
        var yesterday = DateTime.UtcNow.AddDays(-1);
        TempTree.Write(_t.Src("same.txt"), "same", yesterday);
        TempTree.Write(_t.Dst("same.txt"), "same", yesterday);
        var log = new SnapshotLog();
        var engine = Engine(log);
        log.Engine = engine;

        var result = engine.FullSync(false, default);

        var copies = log.Entries.Where(e => e.Message.StartsWith("Copied", StringComparison.Ordinal)).Select(e => e.Snapshot).ToList();
        Assert.Equal(2, copies.Count);
        Assert.All(copies, s =>
        {
            Assert.Equal(ProgressPhase.Copying, s.Phase);
            Assert.Equal(2, s.FilesTotal);
            Assert.Equal(4000, s.BytesTotal);
            Assert.Equal(3, s.FilesScanned);
        });
        Assert.Equal(2, copies[^1].FilesDone);
        Assert.Equal(4000, copies[^1].BytesDone);
        Assert.Equal(100, copies[^1].Percent);

        Assert.Equal(4000, result.BytesCopied);
        Assert.False(engine.Progress.Snapshot().Active);
    }

    [Fact]
    public void Safety_stop_happens_before_anything_is_copied()
    {
        TempTree.Write(_t.Src("new.txt"), "n");
        for (var i = 0; i < 150; i++) TempTree.Write(_t.Dst(Sep($"lots/{i}.txt")), "x");

        Assert.Throws<SafetyStopException>(() => Engine(NullLog.Instance).FullSync(false, default));

        Assert.False(File.Exists(_t.Dst("new.txt")));
        Assert.Equal(150, Directory.GetFiles(_t.Dst("lots")).Length);
    }

    [Fact]
    public void New_empty_folder_alone_is_still_created()
    {
        TempTree.Write(_t.Src("a.txt"), "a");
        Engine(NullLog.Instance).FullSync(false, default);
        Directory.CreateDirectory(_t.Src(Sep("empty/nested")));

        var plan = Engine(NullLog.Instance).Preview(default);
        Engine(NullLog.Instance).FullSync(false, default);

        Assert.Equal(2, plan.DirectoriesToCreate);
        Assert.True(Directory.Exists(_t.Dst(Sep("empty/nested"))));
    }

    [Fact]
    public void Live_batch_reports_copy_progress_without_totals()
    {
        Directory.CreateDirectory(_t.Src("x"));
        Engine(NullLog.Instance).FullSync(false, default);
        TempTree.Write(_t.Src("live.bin"), new string('l', 500));
        var log = new SnapshotLog();
        var engine = Engine(log);
        log.Engine = engine;

        var result = engine.ApplyChanges([new(ChangeKind.Created, "live.bin")], false, default);

        var snapshot = Assert.Single(log.Entries, e => e.Message.StartsWith("Copied", StringComparison.Ordinal)).Snapshot;
        Assert.Equal(ProgressPhase.Copying, snapshot.Phase);
        Assert.False(snapshot.HasTotals);
        Assert.Equal(1, snapshot.FilesDone);
        Assert.Equal(500, result.BytesCopied);
    }
}

public class FormatTests
{
    private static ProgressSnapshot Copying(long filesDone, long filesTotal, long bytesDone, long bytesTotal, string? current = null, long currentDone = 0, long currentSize = 0, double seconds = 60) =>
        new(ProgressPhase.Copying, 10, filesDone, filesTotal, bytesDone, bytesTotal, current, currentDone, currentSize, TimeSpan.FromSeconds(seconds));

    [Fact]
    public void Progress_line_has_counts_sizes_speed_and_time_left()
    {
        const long gb = 1L << 30;
        var text = Format.Progress(Copying(1233, 10_000, 45 * gb, 380 * gb, Path.Combine("Movies", "film.mkv"), 512L << 20, 2 * gb, seconds: 400));

        Assert.StartsWith("Copying 1,234 / 10,000 files · 45 GB / 380 GB (12%)", text);
        Assert.Contains("MB/s", text);
        Assert.Contains("left", text);
        Assert.EndsWith("film.mkv 25% of 2 GB", text);
    }

    [Fact]
    public void Small_current_file_has_no_percentage_and_no_eta_before_measuring()
    {
        var text = Format.Progress(Copying(0, 0, 0, 0, "note.txt", 10, 100, seconds: 2));
        Assert.Equal("Copying · note.txt", text);
    }

    [Fact]
    public void Tray_text_fits_the_63_character_limit()
    {
        var text = "Mirrorline - " + Format.ProgressShort(Copying(5, 10, 1L << 40, 10L << 40, seconds: 3600));
        Assert.True(text.Length <= 63, text);
        Assert.Contains("10% copied", text);
    }

    [Theory]
    [InlineData(30, "30 s")]
    [InlineData(47 * 60, "47 min")]
    [InlineData(2 * 3600 + 5 * 60, "2 h 5 min")]
    public void Durations(int seconds, string expected) => Assert.Equal(expected, Format.Duration(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Only_big_or_initial_jobs_are_worth_a_notification()
    {
        var nothing = new SyncResult { FilesScanned = 1_000_000 };
        var tiny = new SyncResult { Copied = 1, BytesCopied = 100 };
        var big = new SyncResult { Copied = 10_000, BytesCopied = 380L << 30 };

        Assert.False(new SyncSummary(true, false, nothing, TimeSpan.FromMinutes(5)).IsLarge); // routine hourly scan
        Assert.False(new SyncSummary(false, false, tiny, TimeSpan.FromSeconds(1)).IsLarge);
        Assert.True(new SyncSummary(true, false, big, TimeSpan.FromMinutes(52)).IsLarge);
        Assert.True(new SyncSummary(true, true, nothing, TimeSpan.FromSeconds(3)).IsLarge);

        var (title, body) = Format.Summary("Data", new SyncSummary(true, true, big, TimeSpan.FromMinutes(52)));
        Assert.Equal("Data: first sync finished", title);
        Assert.Equal("10,000 copied (380 GB) in 52 min.", body);
    }
}
