namespace Xpress.Engine.Copy.Tests;

/// <summary>Varios ficheros pequeños a la vez por destino (SmallFileWriters), sin perder el orden ni la seguridad.</summary>
public sealed class SmallFileWritersTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Ficheros cada vez más pequeños: escribir el primero es lo que más tarda (la espera de escritura
    /// va por tamaño), así que los siguientes terminan de escribirse antes y tienen que esperar para
    /// renombrarse. Devuelve la carpeta.
    /// </summary>
    private static string Shrinking(TempDir src, int files)
    {
        for (var i = 0; i < files; i++) src.File($"Show/f{i:D2}.bin", 60_000 - i * 2_500, seed: i + 1);
        return Path.Combine(src.Path, "Show");
    }

    private static async Task<(int MaxAtOnce, List<string> Completed)> CopyAsync(TargetConfig? config, int files, WriteMode? mode = null)
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        var show = Shrinking(src, files);
        var atOnce = 0;
        var max = 0;
        var io = new FakeEngineIo
        {
            BeforeWrite = async (_, size) =>
            {
                var now = Interlocked.Increment(ref atOnce);
                InterlockedMax(ref max, now);
                try { await Task.Delay(size / 1_000, Ct); }
                finally { Interlocked.Decrement(ref atOnce); }
            },
        };
        await using var engine = CopyEngine.Create(null, new EngineServices { Io = io });
        await using var log = await EventLog.StartAsync(engine);
        var target = engine.AddTarget(dst.Path, mode is { } m ? (config ?? new TargetConfig()) with { WriteMode = m } : config);
        var job = engine.Copy([show], [target], new CopyOptions { Structure = Structure.KeepFolder });
        Assert.Equal(new JobResult(files, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        await log.WaitForAsync(e => log.Of<FileCompleted>().Count() == files);

        Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));
        Assert.Empty(Directory.EnumerateFiles(dst.Path, "*.xpart", SearchOption.AllDirectories));
        return (max, [.. log.Of<FileCompleted>().Select(e => Path.GetFileName(e.Transfer.DestinationPath))]);
    }

    private static void InterlockedMax(ref int location, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref location)) < value && Interlocked.CompareExchange(ref location, value, seen) != seen) { }
    }

    private static List<string> InOrder(int files) => [.. Enumerable.Range(0, files).Select(i => $"f{i:D2}.bin")];

    [Fact]
    public async Task By_default_a_target_writes_one_file_after_another()
    {
        var (max, completed) = await CopyAsync(null, 12);
        Assert.Equal(1, max);
        Assert.Equal(InOrder(12), completed);
    }

    [Fact]
    public async Task Several_small_files_are_written_at_once_and_get_their_names_in_queue_order()
    {
        var (max, completed) = await CopyAsync(new TargetConfig { SmallFileWriters = 4 }, 12);
        Assert.InRange(max, 2, 4);
        // Aunque los de detrás terminan de escribirse antes, el nombre final llega en el orden de la cola.
        Assert.Equal(InOrder(12), completed);
    }

    [Fact]
    public async Task A_big_file_is_never_written_together_with_others()
    {
        // Con el límite por debajo de todos, ninguno es pequeño: uno tras otro aunque se pidan cuatro.
        var (max, completed) = await CopyAsync(new TargetConfig { SmallFileWriters = 4, SmallFileLimit = 1_000 }, 8);
        Assert.Equal(1, max);
        Assert.Equal(InOrder(8), completed);
    }

    [Fact]
    public async Task Small_files_on_an_unbuffered_target_are_copied_whole_through_the_cache()
    {
        var (_, completed) = await CopyAsync(new TargetConfig { SmallFileWriters = 4 }, 10, WriteMode.Unbuffered);
        Assert.Equal(InOrder(10), completed);
    }

    [Fact]
    public async Task Impossible_small_file_settings_are_refused_when_adding_the_target()
    {
        using var dst = new TempDir("dst");
        await using var engine = CopyEngine.Create();
        // Un aislado copia siempre de uno en uno y en orden: nunca se le cambia en silencio.
        Assert.Throws<ArgumentException>(() => engine.AddTarget(dst.Path, new TargetConfig { Read = Read.Isolated(), SmallFileWriters = 2 }));
        Assert.Throws<ArgumentException>(() => engine.AddTarget(dst.Path, new TargetConfig { SmallFileWriters = 0 }));
        Assert.Throws<ArgumentException>(() => engine.AddTarget(dst.Path, new TargetConfig { SmallFileWriters = CopyEngine.MaxSmallFileWriters + 1 }));
        Assert.Throws<ArgumentException>(() => engine.AddTarget(dst.Path, new TargetConfig { SmallFileLimit = 0 }));
        Assert.Empty(engine.Targets);
        // Por defecto: de uno en uno, y pequeño hasta 1 MB.
        Assert.Equal(1, new TargetConfig().SmallFileWriters);
        Assert.Equal(1.MB(), new TargetConfig().SmallFileLimit);
    }
}
