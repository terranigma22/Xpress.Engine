namespace Xpress.Engine.Copy.Tests;

/// <summary>Ficheros vacíos (0 bytes): opción general del engine, descartados por defecto como el Copier.</summary>
public sealed class EmptyFileTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Empty_files_are_skipped_by_default_with_a_reason()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 1000, seed: 1);
        src.File("Show/vacio.txt", 0, seed: 2);

        await using var engine = CopyEngine.Create();
        await using var log = await EventLog.StartAsync(engine);
        var result = await engine.Copy(Path.Combine(src.Path, "Show"), [dst.Path]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(1, result.Completed);
        Assert.Equal(1, result.Skipped);
        Assert.False(File.Exists(Path.Combine(dst.Path, "Show", "vacio.txt")));
        await log.WaitForAsync(e => e is FileSkipped, Timeout);
        var skipped = Assert.Single(log.Of<FileSkipped>());   // no en silencio
        Assert.Equal(ReasonCode.EmptyFile, skipped.Code);
        Assert.Contains("Empty file", skipped.Reason);
    }

    [Fact]
    public async Task Empty_files_are_copied_when_the_engine_option_says_so()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/E01.mkv", 1000, seed: 1);
        src.File("Show/vacio.txt", 0, seed: 2);

        await using var engine = CopyEngine.Create(new EngineOptions { CopyEmptyFiles = true });
        var result = await engine.Copy(Path.Combine(src.Path, "Show"), [dst.Path]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(2, result.Completed);
        Assert.Equal(0, new FileInfo(Path.Combine(dst.Path, "Show", "vacio.txt")).Length);
    }
}
