using System.Diagnostics;

namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Muchos ficheros a varios destinos (como una tirada grande en el Copier): planificar, la lista de
/// trabajo, la foto y la copia van rápido. La interfaz pide la foto y la lista cada poco y las dos
/// cogen el candado del núcleo, que frena la copia: nada de eso puede crecer con el cuadrado.
/// </summary>
public sealed class ListScaleTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>XPRESS_SCALE_FILES cambia cuántos (para medir a mano o perfilar).</summary>
    /// <summary>GitHub Actions (y casi todos los CI) ponen CI=true.</summary>
    private static bool RunningInCi => string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase);

    private static int Files => int.TryParse(Environment.GetEnvironmentVariable("XPRESS_SCALE_FILES"), out var n) ? n : 10_000;

    [Fact]
    public async Task Ten_thousand_small_files_to_three_targets_plan_list_and_copy_fast()
    {
        using var src = new TempDir("src");
        using var a = new TempDir("a");
        using var b = new TempDir("b");
        using var c = new TempDir("c");
        var folder = src.Sub("Muchos");
        for (var i = 0; i < Files; i++) File.WriteAllBytes(Path.Combine(folder, $"f{i:00000}.bin"), [(byte)i, (byte)(i >> 8)]);

        // Nada se lee hasta medir la lista: todo se queda en cola.
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var io = new FakeEngineIo { BeforeRead = (_, _) => hold.Task };
        await using var engine = CopyEngine.Create(null, new EngineServices { Io = io });
        var ta = engine.AddTarget(a.Path);
        var tb = engine.AddTarget(b.Path);
        var tc = engine.AddTarget(c.Path, new TargetConfig { Read = Read.Isolated() });

        var clock = Stopwatch.StartNew();
        var job = engine.Copy([folder], [ta, tb, tc]);
        await WaitAsync(() => ta.WorkCount >= Files && tb.WorkCount >= Files && tc.WorkCount >= Files, TimeSpan.FromMinutes(5));
        var plan = clock.Elapsed;

        var work = Measure(() => ta.GetWork().Count);
        var isolated = Measure(() => tc.GetWork().Count);
        var snapshot = Measure(() => engine.GetSnapshot().Targets.Count);
        var count = Measure(() => ta.WorkCount);

        clock.Restart();
        hold.SetResult();
        await job.Completion.WaitAsync(TimeSpan.FromMinutes(10), Ct);
        var copy = clock.Elapsed;
        output.WriteLine($"{Files} ficheros × 3: planificar {plan.TotalSeconds:0.00} s, copiar {copy.TotalSeconds:0.00} s, "
            + $"GetWork {work.TotalMilliseconds:0.0} ms (aislado {isolated.TotalMilliseconds:0.0} ms), "
            + $"GetSnapshot {snapshot.TotalMilliseconds:0.0} ms, WorkCount {count.TotalMilliseconds:0.00} ms");

        // Antes (lector cuadrático con el candado cogido): 3 000 tardaban 163 s y 10 000 no terminaban.
        // Ahora, en un Mac: 10 000 × 3 se planifican en 0,2 s y se copian en 5,5 s. Los límites son
        // holgados para una máquina de CI lenta (con volcado a disco por fichero).
        Assert.True(plan < TimeSpan.FromSeconds(15), $"Planificar: {plan.TotalSeconds:0.0} s");
        // El tiempo de copia mide sobre todo el disco: cada fichero se vuelca al dispositivo antes de
        // renombrarse, y en el runner de Windows de CI eso cuesta ~16 ms por fichero (10 000 × 3 ≈ 8 min).
        // Ahí no dice nada de la escala, que la vigilan planificar, la lista y la foto.
        if (!RunningInCi)
            Assert.True(copy < TimeSpan.FromSeconds(120), $"Copiar: {copy.TotalSeconds:0.0} s");
        Assert.True(work < TimeSpan.FromMilliseconds(100), $"GetWork: {work.TotalMilliseconds:0} ms");
        Assert.True(isolated < TimeSpan.FromMilliseconds(100), $"GetWork aislado: {isolated.TotalMilliseconds:0} ms");
        Assert.True(snapshot < TimeSpan.FromMilliseconds(50), $"GetSnapshot: {snapshot.TotalMilliseconds:0} ms");
        Assertions.NoPartials(a.Path);
        Assert.Equal(Files, Directory.GetFiles(Path.Combine(a.Path, "Muchos")).Length);
        Assert.Equal(Files, Directory.GetFiles(Path.Combine(c.Path, "Muchos")).Length);
    }

    private static async Task WaitAsync(Func<bool> done, TimeSpan timeout)
    {
        var limit = DateTime.UtcNow + timeout;
        while (!done())
        {
            Assert.True(DateTime.UtcNow < limit, "No llegó a tiempo.");
            await Task.Delay(20, Ct);
        }
    }

    /// <summary>La mejor de cinco: lo que cuesta de verdad, sin el ruido del JIT ni del GC.</summary>
    private static TimeSpan Measure(Func<int> action)
    {
        var best = TimeSpan.MaxValue;
        for (var i = 0; i < 5; i++)
        {
            var clock = Stopwatch.StartNew();
            action();
            if (clock.Elapsed < best) best = clock.Elapsed;
        }
        return best;
    }
}
