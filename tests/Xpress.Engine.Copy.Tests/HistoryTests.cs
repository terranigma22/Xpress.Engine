namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Historial del día: cada fichero copiado o fallido queda anotado en disco al momento, con su
/// dispositivo, y una línea a medias (un corte) no estropea el resto.
/// </summary>
public sealed class HistoryTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    private static async Task<IReadOnlyList<HistoryEntry>> WaitForAsync(string dir, int count)
    {
        var limit = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (true)
        {
            var read = DayHistory.Read(dir, Today);
            if (read.Count >= count) return read;
            if (DateTime.UtcNow > limit) throw new TimeoutException($"Solo {read.Count} de {count} líneas");
            await Task.Delay(20, Ct);
        }
    }

    [Fact]
    public async Task Each_copied_file_is_written_down_with_its_device_while_the_engine_runs()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        using var data = new TempDir("data");
        for (var i = 0; i < 3; i++) src.File($"Show/e{i}.bin", 100_000, seed: i);
        var dir = Path.Combine(data.Path, "historial");

        await using var engine = CopyEngine.Create(new EngineOptions { HistoryDir = dir });
        var target = engine.AddTarget(dst.Path, null, DeviceIdentity.Of(("VolumeSerial", "1234")));
        target.Labels = new Dictionary<string, string> { ["name"] = "USB Ana", ["kind"] = "usb" };
        await engine.Copy([Path.Combine(src.Path, "Show")], [target]).Completion.WaitAsync(Timeout, Ct);

        // Sin cerrar el engine: ya está en disco.
        var entries = await WaitForAsync(dir, 3);
        Assert.Equal(3, entries.Count);
        Assert.All(entries, e =>
        {
            Assert.Equal(HistoryEvent.Copied, e.Event);
            Assert.Equal(target.SessionId, e.Session);
            Assert.Equal("1234", e.Device["VolumeSerial"]);
            Assert.Equal("USB Ana", e.Labels["name"]);
            Assert.Equal(100_000, e.Size);
            Assert.False(e.Repeat);
        });
        Assert.Equal(
            ["e0.bin", "e1.bin", "e2.bin"],
            entries.Select(e => Path.GetFileName(e.Path)).Order());
        Assert.All(entries, e => Assert.StartsWith("Show", e.Path));
    }

    [Fact]
    public async Task A_recopy_is_marked_as_repeat_and_a_failure_is_written_down()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        using var data = new TempDir("data");
        src.File("Show/e0.bin", 100_000, seed: 0);
        src.File("Show/e1.bin", 100_000, seed: 1);
        var show = Path.Combine(src.Path, "Show");
        var dir = Path.Combine(data.Path, "historial");

        var io = new FakeEngineIo();
        await using var engine = CopyEngine.Create(new EngineOptions { HistoryDir = dir }, new EngineServices { Io = io });
        var target = engine.AddTarget(dst.Path);
        await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);
        File.Delete(Path.Combine(dst.Path, "Show", "e0.bin"));
        io.BeforeWrite = (_, _) => throw new IOException("Error de E/S.");
        await engine.Copy([show], [target], new CopyOptions { Retries = 0 }).Completion.WaitAsync(Timeout, Ct);
        io.BeforeWrite = null;
        target.RetryFailed();

        var entries = await WaitForAsync(dir, 4);
        var e0 = entries.Where(e => e.Path.EndsWith("e0.bin")).ToList();
        Assert.Equal([HistoryEvent.Copied, HistoryEvent.Failed, HistoryEvent.Copied], e0.Select(e => e.Event));
        Assert.False(e0[0].Repeat);
        Assert.Equal("Error de E/S.", e0[1].Reason);
        Assert.True(e0[2].Repeat);
    }

    [Fact]
    public async Task A_line_cut_in_half_is_skipped_and_the_next_one_starts_clean()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        using var data = new TempDir("data");
        src.File("Show/e0.bin", 50_000, seed: 0);
        var dir = Path.Combine(data.Path, "historial");
        Directory.CreateDirectory(dir);
        // Lo que dejó un apagón: una línea buena y otra a medias.
        File.WriteAllText(DayHistory.PathOf(dir, Today),
            $"{{\"at\":\"{DateTime.UtcNow:O}\",\"event\":\"copied\",\"session\":\"{Guid.NewGuid()}\",\"root\":\"/x\",\"path\":\"a.bin\",\"source\":\"/s/a.bin\",\"size\":1,\"repeat\":false,\"ms\":0}}\n" +
            "{\"at\":\"2026-");

        Assert.Single(DayHistory.Read(dir, Today));
        await using var engine = CopyEngine.Create(new EngineOptions { HistoryDir = dir });
        await engine.Copy([Path.Combine(src.Path, "Show")], [engine.AddTarget(dst.Path)]).Completion.WaitAsync(Timeout, Ct);
        var entries = await WaitForAsync(dir, 2);
        Assert.Equal(["a.bin", "e0.bin"], entries.Select(e => Path.GetFileName(e.Path)));
    }

    [Fact]
    public async Task A_burst_of_lines_is_all_on_disk_while_open_and_after_closing()
    {
        using var data = new TempDir("data");
        var dir = Path.Combine(data.Path, "historial");
        var sink = new FileHistorySink(dir);
        var empty = new Dictionary<string, string>();
        HistoryEntry Entry(int i) => new(DateTime.UtcNow, HistoryEvent.Copied, Guid.Empty, "/x", empty, empty, $"f{i}.bin", $"/s/f{i}.bin", i, false, 0, null);

        for (var i = 0; i < 3000; i++) sink.Write(Entry(i));
        // Abierto: todo llega al fichero (el volcado al dispositivo va aparte, como mucho cada segundo).
        Assert.Equal(3000, (await WaitForAsync(dir, 3000)).Count);

        sink.Write(Entry(3000));
        await sink.DisposeAsync();
        var all = DayHistory.Read(dir, Today);
        Assert.Equal(3001, all.Count);
        Assert.Equal(Enumerable.Range(0, 3001).Select(i => $"f{i}.bin"), all.Select(e => e.Path));
    }

    /// <summary>
    /// Volcar el historial en cada lote (en macOS, F_FULLFSYNC: la caché del disco entero) frenaba
    /// trece veces la copia de ficheros pequeños en el mismo disco. Con historial, la copia va casi igual.
    /// </summary>
    [Fact]
    public async Task The_history_does_not_slow_down_copying_many_small_files()
    {
        using var src = new TempDir("src");
        using var data = new TempDir("data");
        var folder = src.Sub("Muchos");
        for (var i = 0; i < 2000; i++) File.WriteAllBytes(Path.Combine(folder, $"f{i:0000}.bin"), new byte[2048 + i]);

        async Task<TimeSpan> CopyAsync(string? historyDir)
        {
            using var dst = new TempDir("dst");
            await using var engine = CopyEngine.Create(new EngineOptions { HistoryDir = historyDir });
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await engine.Copy([folder], [engine.AddTarget(dst.Path)]).Completion.WaitAsync(TimeSpan.FromMinutes(5), Ct);
            return clock.Elapsed;
        }

        await CopyAsync(null);   // calentar: JIT y caché del origen
        var without = await CopyAsync(null);
        var with = await CopyAsync(Path.Combine(data.Path, "historial"));
        // Antes, en un Mac: ×13. Margen holgado para máquinas lentas o con el disco ocupado.
        Assert.True(with < without * 3 + TimeSpan.FromSeconds(2),
            $"Con historial {with.TotalSeconds:0.00} s, sin historial {without.TotalSeconds:0.00} s");
        Assert.Equal(2000, DayHistory.Read(Path.Combine(data.Path, "historial"), Today).Count);
    }

    [Fact]
    public void Without_history_there_is_nothing_to_read()
    {
        using var data = new TempDir("data");
        Assert.Empty(DayHistory.Read(Path.Combine(data.Path, "nada"), Today));
    }
}
