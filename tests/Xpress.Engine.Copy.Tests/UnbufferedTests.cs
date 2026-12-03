namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Escritura sin la caché del sistema (WriteMode.Unbuffered), como el Copier en los discos: bloques
/// alineados, el último rellenado y recortado al final. El fichero tiene que quedar idéntico.
/// </summary>
public sealed class UnbufferedTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const int Chunk = 64 * 1024;   // trozo pequeño (múltiplo de 4096) para cruzar varios bloques

    public static TheoryData<long> Sizes() =>
    [
        1, 4095, 4096, 4097, Chunk - 1, Chunk, Chunk + 1, 3 * Chunk + 123, 5 * 1024 * 1024 + 7,
    ];

    [Theory]
    [MemberData(nameof(Sizes))]
    public async Task Every_size_is_copied_exactly_to_shared_and_isolated_targets(long size)
    {
        using var src = new TempDir("src");
        using var shared = new TempDir("shared");
        using var isolated = new TempDir("iso");
        var file = src.File("x.bin", size, seed: (int)(size % 1000) + 1);

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = Chunk });
        var ts = engine.AddTarget(shared.Path, new TargetConfig { WriteMode = WriteMode.Unbuffered });
        var ti = engine.AddTarget(isolated.Path, new TargetConfig
        {
            WriteMode = WriteMode.Unbuffered,
            Read = Read.Isolated(chunk: Chunk, maxRam: 4 * Chunk),
        });

        var result = await engine.Copy([file], [ts, ti]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(2, result.Completed);
        Assertions.SameFile(file, Path.Combine(shared.Path, "x.bin"));       // mismo tamaño y mismos bytes
        Assertions.SameFile(file, Path.Combine(isolated.Path, "x.bin"));
        Assertions.NoPartials(shared.Path);
        Assertions.NoPartials(isolated.Path);
    }

    [Fact]
    public async Task Buffered_and_unbuffered_targets_share_the_same_throw()
    {
        using var src = new TempDir("src");
        using var buffered = new TempDir("buf");
        using var unbuffered = new TempDir("unbuf");
        src.File("Show/E01.mkv", 3 * Chunk + 17, seed: 1);
        src.File("Show/E02.mkv", 5000, seed: 2);
        var show = Path.Combine(src.Path, "Show");

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = Chunk });
        var tb = engine.AddTarget(buffered.Path);
        var tu = engine.AddTarget(unbuffered.Path, new TargetConfig { WriteMode = WriteMode.Unbuffered });

        var result = await engine.Copy([show], [tb, tu]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(4, result.Completed);
        Assertions.SameTree(show, Path.Combine(buffered.Path, "Show"));
        Assertions.SameTree(show, Path.Combine(unbuffered.Path, "Show"));
    }

    [Fact]
    public async Task An_unaligned_chunk_is_rejected_when_the_target_is_added()
    {
        using var dst = new TempDir("dst");
        await using var engine = CopyEngine.Create();
        Assert.Throws<ArgumentException>(() => engine.AddTarget(dst.Path, new TargetConfig
        {
            WriteMode = WriteMode.Unbuffered,
            Read = Read.Isolated(chunk: 1000, maxRam: 10_000),
        }));
    }

    [Fact]
    public async Task The_default_shared_chunk_is_aligned()
    {
        using var dst = new TempDir("dst");
        await using var engine = CopyEngine.Create();   // 7 MB por defecto
        var target = engine.AddTarget(dst.Path, new TargetConfig { WriteMode = WriteMode.Unbuffered });
        Assert.Equal(WriteMode.Unbuffered, target.Config.WriteMode);
    }
}
