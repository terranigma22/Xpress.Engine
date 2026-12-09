using Xpress.Engine.Copy;

namespace Xpress.Engine.Devices.Tests;

/// <summary>
/// El driver MTP de verdad (<see cref="MtpTargetDriver"/>) contra un teléfono falso a nivel de WPD
/// (<see cref="FakeMtpPhone"/>): se copia como a un disco, byte a byte, sin parciales al terminar,
/// y cancelar, quitar el cable o colgarse nunca dejan un fichero a medias con su nombre final.
/// </summary>
public sealed class MtpTargetDriverTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TargetConfig Config => new() { Read = Read.Isolated(chunk: 64.KB(), maxRam: 256.KB()) };

    private static (MtpDeviceProvider Provider, ITargetDriver Driver) Connect(FakeMtpPhone phone, TimeSpan? watchdog = null)
    {
        var provider = new MtpDeviceProvider(phone, phone)
        {
            Watchdog = watchdog ?? TimeSpan.FromSeconds(60),
            HungPause = TimeSpan.FromMilliseconds(500),
            InfoInterval = TimeSpan.Zero,    // cada repaso vuelve a leerlo (si puede)
            RetryInterval = TimeSpan.Zero,
        };
        provider.Refresh();
        var root = Assert.Single(provider.List()).Root;
        Assert.Equal(FakeMtpPhone.Root, root);
        return (provider, provider.DriverFor(root)!);
    }

    private static string MakeShow(TempDir src, int files, int size)
    {
        var show = Path.Combine(src.Path, "Show");
        Directory.CreateDirectory(Path.Combine(show, "Extras"));
        for (var i = 0; i < files; i++)
        {
            var data = new byte[size + i * 1000];
            new Random(i).NextBytes(data);
            File.WriteAllBytes(Path.Combine(show, i % 2 == 0 ? "" : "Extras", $"e{i}.bin"), data);
        }
        return show;
    }

    /// <summary>Cada fichero del origen está en el teléfono, byte a byte, y no hay nada más (ni parciales).</summary>
    private static void SameTree(string show, FakeMtpPhone phone)
    {
        var expected = Directory.EnumerateFiles(show, "*", SearchOption.AllDirectories)
            .ToDictionary(f => "Show/" + Path.GetRelativePath(show, f).Replace('\\', '/'), File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);
        var files = phone.Files;
        Assert.Equal(expected.Keys.Order(StringComparer.OrdinalIgnoreCase), files.Keys.Order(StringComparer.OrdinalIgnoreCase));
        foreach (var (path, data) in expected) Assert.Equal(data, files[path]);
        Assert.Empty(phone.Violations);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var limit = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException($"No se cumplió: {what}");
            await Task.Delay(20, Ct);
        }
    }

    [Fact]
    public async Task A_phone_is_a_target_and_gets_every_file_byte_by_byte_with_no_partials_left()
    {
        using var src = new TempDir();
        var show = MakeShow(src, files: 6, size: 200_000);
        var phone = new FakeMtpPhone();
        var (_, driver) = Connect(phone);
        Assert.False(driver.Capabilities.FileSystem);

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        var target = engine.AddTarget(driver, Config);
        Assert.True(target.IsConnected);

        var result = await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(new JobResult(6, 0, 0, 0), result);
        SameTree(show, phone);
        Assert.Equal(6, phone.IdChanges);   // cada renombrado cambió el id: el driver lo volvió a buscar
        await WaitUntilAsync(() => !phone.HasMarker, "la marca se quita al terminar");
    }

    [Fact]
    public async Task The_device_list_never_asks_the_phone_while_it_copies_and_it_never_shows_disconnected()
    {
        using var src = new TempDir();
        var show = MakeShow(src, files: 6, size: 400_000);
        var phone = new FakeMtpPhone();
        var (provider, driver) = Connect(phone);

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        var target = engine.AddTarget(driver, Config);
        var job = engine.Copy([show], [target]);
        var everDisconnected = false;
        // La lista se repasa sin parar mientras copia (en la app, cada 2 s; aquí, sin pausa).
        var refresher = Task.Run(async () =>
        {
            while (!job.Completion.IsCompleted)
            {
                provider.Refresh();
                if (!target.IsConnected) everDisconnected = true;
                await Task.Delay(5);
            }
        }, Ct);

        Assert.Equal(new JobResult(6, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        await refresher;
        Assert.False(everDisconnected, "nunca sale desconectado mientras copia");
        Assert.Equal(0, phone.ReadsWhileBusy);   // nunca se le preguntó mientras trabajaba
        Assert.Single(provider.List());
        SameTree(show, phone);
    }

    [Fact]
    public async Task A_phone_busy_for_a_moment_is_asked_again_and_nothing_fails()
    {
        using var src = new TempDir();
        var show = MakeShow(src, files: 3, size: 100_000);
        var phone = new FakeMtpPhone { BusyRenames = 2 };
        var (_, driver) = Connect(phone);

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        var target = engine.AddTarget(driver, Config);
        var result = await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(new JobResult(3, 0, 0, 0), result);
        Assert.Equal(0, phone.BusyRenames);
        SameTree(show, phone);
    }

    [Fact]
    public async Task A_file_already_on_the_phone_is_replaced_by_the_new_copy()
    {
        using var src = new TempDir();
        var show = MakeShow(src, files: 2, size: 100_000);
        var phone = new FakeMtpPhone();
        phone.Put("Show/e0.bin", [1, 2, 3]);
        var (_, driver) = Connect(phone);

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        var target = engine.AddTarget(driver, Config);
        var result = await engine.Copy([show], [target]).Completion.WaitAsync(Timeout, Ct);

        Assert.Equal(new JobResult(2, 0, 0, 0), result);
        SameTree(show, phone);   // uno solo con ese nombre, con lo nuevo
    }

    [Fact]
    public async Task Cancelling_reverts_the_upload_and_leaves_nothing_half_written()
    {
        using var src = new TempDir();
        var show = MakeShow(src, files: 4, size: 1_500_000);
        var phone = new FakeMtpPhone();
        var (_, driver) = Connect(phone);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancelledNow = new ManualResetEventSlim();
        var once = 0;
        phone.BeforeWrite = (_, written) =>
        {
            // A mitad del segundo fichero se cancela; esa escritura espera a que se haya pedido.
            if (written < 512.KB() || phone.Files.Count < 1 || Interlocked.Exchange(ref once, 1) != 0) return;
            reached.TrySetResult();
            cancelledNow.Wait(Timeout);
        };

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        var target = engine.AddTarget(driver, Config);
        var job = engine.Copy([show], [target]);
        await reached.Task.WaitAsync(Timeout, Ct);
        job.Cancel();
        cancelledNow.Set();

        var result = await job.Completion.WaitAsync(Timeout, Ct);
        Assert.True(result.Cancelled > 0);
        Assert.True(phone.Reverts > 0, "cancelar hace Revert");
        Assert.DoesNotContain(phone.Files.Keys, k => k.EndsWith(".xpart", StringComparison.Ordinal));
        foreach (var (path, data) in phone.Files)   // lo que tiene su nombre final está completo
            Assert.Equal(File.ReadAllBytes(Path.Combine(src.Path, path)), data);
        Assert.Empty(phone.Violations);
    }

    [Fact]
    public async Task Pulling_the_cable_mid_file_disconnects_at_once_and_finishes_when_it_comes_back()
    {
        using var src = new TempDir();
        var show = MakeShow(src, files: 5, size: 600_000);
        var phone = new FakeMtpPhone();
        var (provider, driver) = Connect(phone);
        var pulled = 0;
        phone.BeforeWrite = (_, written) =>
        {
            if (written >= 256.KB() && phone.Files.Count >= 2 && Interlocked.Exchange(ref pulled, 1) == 0) phone.Unplug();
        };

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        var target = engine.AddTarget(driver, Config);
        var job = engine.Copy([show], [target]);

        // La lista de teléfonos aún no se ha enterado (no se refresca): el driver lo nota solo.
        await WaitUntilAsync(() => !target.IsConnected, "el teléfono queda desconectado");
        Assert.False(job.Completion.IsCompleted);
        Assert.Equal(0, engine.GetSnapshot().Targets.Single(t => t.Id == target.Id).FilesFailed);
        Assert.Contains(phone.Files.Keys, k => k.EndsWith(".xpart", StringComparison.Ordinal));   // a medias, nunca con el nombre final

        phone.BeforeWrite = null;
        phone.Plug();
        provider.Refresh();

        Assert.Equal(new JobResult(5, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        await WaitUntilAsync(() => !phone.Files.Keys.Any(k => k.EndsWith(".xpart", StringComparison.Ordinal)), "el parcial viejo se borra al volver");
        SameTree(show, phone);
    }

    [Fact]
    public async Task A_phone_that_hangs_is_cancelled_by_the_watchdog_and_the_copy_finishes()
    {
        using var src = new TempDir();
        var show = MakeShow(src, files: 3, size: 400_000);
        var phone = new FakeMtpPhone();
        var (_, driver) = Connect(phone, watchdog: TimeSpan.FromMilliseconds(400));
        var hung = 0;
        phone.BeforeWrite = (_, written) =>
        {
            if (written >= 128.KB() && phone.Files.Count >= 1 && Interlocked.Exchange(ref hung, 1) == 0) phone.Hang();
        };

        await using var engine = CopyEngine.Create(new EngineOptions { SharedChunk = 64.KB() });
        var target = engine.AddTarget(driver, Config);
        var job = engine.Copy([show], [target]);

        Assert.Equal(new JobResult(3, 0, 0, 0), await job.Completion.WaitAsync(Timeout, Ct));
        Assert.Equal(1, hung);
        await WaitUntilAsync(() => !phone.Files.Keys.Any(k => k.EndsWith(".xpart", StringComparison.Ordinal)), "sin parciales");
        SameTree(show, phone);
    }

    [Fact]
    public async Task Without_the_phone_listed_it_is_not_there_like_an_unplugged_disk()
    {
        var phone = new FakeMtpPhone();
        var (provider, driver) = Connect(phone);
        phone.Unplug();
        provider.Refresh();

        Assert.False(driver.RootExists());
        Assert.Null(driver.ReadMarker());
        Assert.False(driver.DeletePart("Show/e0.bin.xpart"));
        Assert.Null(driver.FreeSpace());
        // Como un disco que no está: no se puede añadir (el host solo engancha lo que está).
        await using var engine = CopyEngine.Create();
        Assert.Throws<DirectoryNotFoundException>(() => engine.AddTarget(driver, Config));
    }

    [Fact]
    public void Only_phone_roots_get_a_driver_and_always_the_same_one()
    {
        var phone = new FakeMtpPhone();
        var (provider, driver) = Connect(phone);
        Assert.Same(driver, provider.DriverFor(FakeMtpPhone.Root));
        Assert.Null(provider.DriverFor("/Volumes/USB"));
        Assert.Null(provider.DriverFor(@"E:\"));
        Assert.Null(new MtpDeviceProvider(phone).DriverFor(FakeMtpPhone.Root));   // sin conector, solo lista
    }
}
