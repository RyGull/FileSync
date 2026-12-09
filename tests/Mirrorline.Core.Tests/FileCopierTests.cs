using Mirrorline.Core;

namespace Mirrorline.Core.Tests;

/// <summary>CopyFileEx path; runs on the Windows CI job (returns early elsewhere, where File.Copy is used).</summary>
public class FileCopierTests : IDisposable
{
    private readonly TempTree _t = new();

    public void Dispose() => _t.Dispose();

    private string MakeFile(int megabytes)
    {
        var path = _t.Src("big.bin");
        var block = new byte[1 << 20];
        Random.Shared.NextBytes(block);
        using var stream = File.Create(path);
        for (var i = 0; i < megabytes; i++) stream.Write(block);
        return path;
    }

    [Fact]
    public void Windows_copy_reports_byte_progress()
    {
        if (!OperatingSystem.IsWindows()) return;
        var source = MakeFile(64);
        var reports = new List<long>();

        FileCopier.Copy(source, _t.Dst("big.bin"), reports.Add, default);

        Assert.True(reports.Count > 1, $"only {reports.Count} progress report(s)");
        Assert.Equal(new FileInfo(source).Length, reports[^1]);
        Assert.Equal(reports.Order(), reports);
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(_t.Dst("big.bin")));
    }

    [Fact]
    public void Windows_copy_can_be_cancelled_mid_file()
    {
        if (!OperatingSystem.IsWindows()) return;
        var source = MakeFile(64);
        using var cts = new CancellationTokenSource();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            FileCopier.Copy(source, _t.Dst("big.bin"), done => { if (done > 0) cts.Cancel(); }, cts.Token));
    }

    [Fact]
    public void Already_cancelled_copy_does_nothing()
    {
        var source = _t.Src("a.txt");
        File.WriteAllText(source, "a");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => FileCopier.Copy(source, _t.Dst("a.txt"), _ => { }, cts.Token));
        Assert.False(File.Exists(_t.Dst("a.txt")));
    }
}
