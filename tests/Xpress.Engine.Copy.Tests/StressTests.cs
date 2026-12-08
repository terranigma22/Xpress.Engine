namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Intenta romper el engine con caos: pausas, cancelaciones, duplicados, copias nuevas desde el
/// mismo origen y cambios de prioridad, todo al azar mientras copia con poca RAM. Con semilla fija
/// para que un fallo se pueda reproducir.
/// </summary>
public sealed class StressTests
{
    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        var limit = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException("Quedaron lectores o escritores vivos sin trabajo.");
            await Task.Delay(10, ct);
        }
    }

    public static TheoryData<int> Seeds => [.. Enumerable.Range(1, 20)];

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task Chaos_never_breaks_the_invariants(int seed)
    {
        var ct = TestContext.Current.CancellationToken;
        var random = new Random(seed);

        using var src = new TempDir($"stress{seed}-src");
        for (var i = 0; i < 30; i++)
        {
            var size = random.Next(4) == 0 ? random.Next(0, 2_000) : random.Next(0, 1_500_000);
            src.File($"Show/T{i % 3}/f{i:00}.bin", size, seed: seed * 100 + i);
        }
        var show = Path.Combine(src.Path, "Show");
        var allFiles = Directory.GetFiles(show, "*", SearchOption.AllDirectories);

        var dirs = Enumerable.Range(0, 5).Select(i => new TempDir($"stress{seed}-t{i}")).ToList();
        try
        {
            await using var engine = CopyEngine.Create(new EngineOptions { SharedRam = 1.MB(), SharedChunk = 64.KB() });
            await using var log = await EventLog.StartAsync(engine);
            // Dos teléfonos de mentira (MTP: solo en orden, tamaño declarado, id que cambia al renombrar).
            var phones = new[] { new FakeMtpDriver(), new FakeMtpDriver() };

            var targets = new List<Target>
            {
                engine.AddTarget(dirs[0].Path, new TargetConfig { Read = Read.Shared(maxRam: 128.KB()) }),
                engine.AddTarget(dirs[1].Path, new TargetConfig { Read = Read.Shared(maxRam: 256.KB()) }),
                engine.AddTarget(dirs[2].Path),
                engine.AddTarget(dirs[3].Path, new TargetConfig { Read = Read.Isolated(chunk: 32.KB(), maxRam: 128.KB()) }),
                engine.AddTarget(dirs[4].Path, new TargetConfig { Read = Read.Isolated(chunk: 64.KB(), maxRam: 64.KB()) }),
                engine.AddTarget(phones[0], new TargetConfig { Read = Read.Isolated(chunk: 64.KB(), maxRam: 128.KB()) }),
                engine.AddTarget(phones[1], new TargetConfig { Read = Read.Shared(maxRam: 128.KB()) }),
            };
            var jobs = new List<CopyJob> { engine.Copy([show], targets) };

            // ── Caos mientras copia ──
            for (var step = 0; step < 150 && !jobs.All(j => j.Completion.IsCompleted); step++)
            {
                await Task.Delay(random.Next(0, 4), ct);
                var target = targets[random.Next(targets.Count)];
                switch (random.Next(7))
                {
                    case 0: target.Pause(); break;
                    case 1: target.Resume(); break;
                    case 2: target.Priority = random.Next(-3, 4); break;
                    case 3:
                        var transfers = jobs[random.Next(jobs.Count)].GetTransfers();
                        if (transfers.Count > 0) jobs[0].CancelFile(transfers[random.Next(transfers.Count)].Id);
                        break;
                    case 4:
                        // Los mismos ficheros otra vez, al mismo trabajo si sigue vivo.
                        try { jobs[0].Add(allFiles[random.Next(allFiles.Length)]); }
                        catch (InvalidOperationException) { /* el trabajo ya terminó: vale */ }
                        break;
                    case 5:
                        // Una copia nueva desde el mismo origen hacia algunos destinos.
                        var some = targets.Where(_ => random.Next(2) == 0).DefaultIfEmpty(targets[0]);
                        jobs.Add(engine.Copy([allFiles[random.Next(allFiles.Length)]], some));
                        break;
                    case 6:
                        jobs.Add(engine.Copy([show], [target]));
                        break;
                }
            }

            foreach (var t in targets) t.Resume();
            JobResult[] results;
            try { results = await Task.WhenAll(jobs.Select(j => j.Completion)).WaitAsync(TimeSpan.FromSeconds(30), ct); }
            catch (TimeoutException)
            {
                Assert.Fail($"Algún trabajo no terminó (semilla {seed}).\n{engine.DebugState()}");
                throw;
            }
            foreach (var job in jobs) await log.WaitForAsync(e => e is JobFinished f && f.JobId == job.Id);

            // ── Invariantes ──
            Assert.All(results, r => Assert.Equal(0, r.Failed));
            Assert.Empty(log.Of<FileFailed>());
            Assert.Empty(log.Of<FileRetrying>());        // nada de choques entre copias al mismo destino

            foreach (var dir in dirs)
            {
                Assertions.NoPartials(dir.Path);
                foreach (var copied in Directory.EnumerateFiles(dir.Path, "*", SearchOption.AllDirectories)
                             .Where(f => Path.GetFileName(f) != Internal.SessionMarker.FileName))
                {
                    var relative = Path.GetRelativePath(dir.Path, copied);
                    var original = relative.StartsWith("Show" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                        ? Path.Combine(src.Path, relative)
                        : allFiles.Single(f => Path.GetFileName(f) == relative);
                    Assertions.SameFile(original, copied);
                }
            }
            foreach (var phone in phones)
            {
                Assert.Empty(phone.Violations);   // en orden, sin pasarse, una subida a la vez
                foreach (var (relative, data) in phone.Files)
                {
                    Assert.False(relative.EndsWith(".xpart", StringComparison.Ordinal), $"Parcial en el teléfono: {relative}");
                    var original = relative.StartsWith("Show/", StringComparison.Ordinal)
                        ? Path.Combine(src.Path, relative)
                        : allFiles.Single(f => Path.GetFileName(f) == relative);
                    Assert.Equal(File.ReadAllBytes(original), data);
                }
            }
            foreach (var completed in log.Of<FileCompleted>())
            {
                var phone = phones.FirstOrDefault(p => completed.Transfer.DestinationPath.StartsWith(p.Root, StringComparison.Ordinal));
                var there = phone is null
                    ? File.Exists(completed.Transfer.DestinationPath)
                    : phone.Files.ContainsKey(Path.GetRelativePath(phone.Root, completed.Transfer.DestinationPath).Replace('\\', '/'));
                Assert.True(there, $"Falta {completed.Transfer.DestinationPath}");
            }

            var snapshot = engine.GetSnapshot();
            Assert.Equal(0, snapshot.SharedRamInUse);
            Assert.All(targets.Where(t => t.IsolatedBudget is not null), t => Assert.Equal(0, t.IsolatedBudget!.InUse));
            Assert.Equal(0, engine.ActiveTransferCount);
            Assert.Equal(0, engine.ActiveDestinationCount);
            Assert.All(engine.MaxReadsByVolume, v => Assert.Equal(1, v.Value));
            // Lectores y escritores son temporales: al terminar todo, no queda ninguno.
            await WaitUntilAsync(() => engine.ActiveReaderCount == 0 && engine.ActiveIsolatedWriterCount == 0, ct);
            // Sin trabajo, ningún dispositivo conserva la marca de sesión.
            await WaitUntilAsync(() => dirs.All(d => !File.Exists(Internal.SessionMarker.PathIn(d.Path))) && phones.All(p => !p.HasMarker), ct);
        }
        finally
        {
            foreach (var dir in dirs) dir.Dispose();
        }
    }
}
