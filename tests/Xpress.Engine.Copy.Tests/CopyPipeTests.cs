using System.IO.Pipes;
using System.Text;

namespace Xpress.Engine.Copy.Tests;

/// <summary>El pipe por el que una shell manda una tarea de copia al engine.</summary>
public sealed class CopyPipeTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Nombre corto y único (en Unix va a un socket con límite de longitud de ruta).
    private static string NewName() => $"xpt{Guid.NewGuid():N}"[..14];

    /// <summary>Lo que haría una shell: escribir una línea y leer la respuesta.</summary>
    private static async Task<string> RawAsync(string name, string line)
    {
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(TimeSpan.FromSeconds(5), Ct);
        await client.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), Ct);
        await client.FlushAsync(Ct);
        using var reader = new StreamReader(client, Encoding.UTF8);
        return await reader.ReadLineAsync(Ct) ?? "";
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var limit = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!condition())
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException($"No se cumplió: {what}");
            await Task.Delay(20, Ct);
        }
    }

    [Fact]
    public async Task A_copy_sent_through_the_pipe_reaches_the_target()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("Show/e0.bin", 100_000, seed: 0);
        src.File("Show/e1.bin", 100_000, seed: 1);
        var show = Path.Combine(src.Path, "Show");
        var name = NewName();

        await using var engine = CopyEngine.Create();
        using var stop = new CancellationTokenSource();
        PipeCopy? received = null;
        CopyJob? job = null;
        var listening = CopyPipe.Start(engine, name, c => { received = c; return [engine.AddTarget(dst.Path)]; }, stop.Token,
            started: (j, _) => job = j);

        var reply = await CopyPipe.SendAsync(name, new PipeCopy([show], dst.Path), Ct);
        Assert.StartsWith("{\"ok\":true,\"jobId\":", reply);
        Assert.Equal(dst.Path, received!.Target);
        await WaitUntilAsync(() => job is not null, "trabajo creado");
        await job!.Completion.WaitAsync(Timeout, Ct);
        Assertions.SameTree(show, Path.Combine(dst.Path, "Show"));

        await stop.CancelAsync();
        await listening.WaitAsync(Timeout, Ct);
    }

    [Fact]
    public async Task A_bad_message_gets_an_error_and_the_next_one_works()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("a.bin", 10_000, seed: 0);
        var name = NewName();

        await using var engine = CopyEngine.Create();
        using var stop = new CancellationTokenSource();
        _ = CopyPipe.Start(engine, name, _ => [engine.AddTarget(dst.Path)], stop.Token);

        Assert.Equal("{\"ok\":false,\"error\":\"Invalid JSON.\"}", await RawAsync(name, "esto no es json"));
        Assert.Equal("{\"ok\":false,\"error\":\"No sources.\"}", await RawAsync(name, "{\"sources\":[]}"));
        Assert.Contains("Source not found", await RawAsync(name, "{\"sources\":[\"/no/existe/x\"]}"));
        Assert.StartsWith("{\"ok\":true", await RawAsync(name, $"{{\"sources\":[{System.Text.Json.JsonSerializer.Serialize(Path.Combine(src.Path, "a.bin"))}]}}"));
        await stop.CancelAsync();
    }

    [Fact]
    public async Task Without_targets_the_task_is_refused()
    {
        using var src = new TempDir("src");
        src.File("a.bin", 10_000, seed: 0);
        var name = NewName();
        await using var engine = CopyEngine.Create();
        using var stop = new CancellationTokenSource();
        _ = CopyPipe.Start(engine, name, _ => [], stop.Token);

        var reply = await CopyPipe.SendAsync(name, new PipeCopy([Path.Combine(src.Path, "a.bin")], "/nada"), Ct);
        Assert.Equal("{\"ok\":false,\"error\":\"No device for target: /nada\"}", reply);
        await stop.CancelAsync();
    }

    [Fact]
    public async Task Several_shells_at_once_are_all_served()
    {
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        for (var i = 0; i < 6; i++) src.File($"f{i}.bin", 50_000, seed: i);
        var name = NewName();

        await using var engine = CopyEngine.Create();
        using var stop = new CancellationTokenSource();
        var target = engine.AddTarget(dst.Path);
        _ = CopyPipe.Start(engine, name, _ => [target], stop.Token);

        var replies = await Task.WhenAll(Enumerable.Range(0, 6).Select(i =>
            CopyPipe.SendAsync(name, new PipeCopy([Path.Combine(src.Path, $"f{i}.bin")], null), Ct)));
        Assert.All(replies, r => Assert.StartsWith("{\"ok\":true", r));
        await WaitUntilAsync(() => Enumerable.Range(0, 6).All(i => File.Exists(Path.Combine(dst.Path, $"f{i}.bin"))), "los 6 copiados");
        await stop.CancelAsync();
    }

    [Fact]
    public async Task On_unix_the_name_can_be_a_socket_path_and_it_survives_a_restart()
    {
        if (OperatingSystem.IsWindows()) return;
        using var src = new TempDir("src");
        using var dst = new TempDir("dst");
        src.File("a.bin", 10_000, seed: 0);
        // Ruta corta: los sockets Unix admiten ~104 caracteres.
        var dir = Path.Combine("/tmp", $"xp{Guid.NewGuid():N}"[..10]);
        var path = Path.Combine(dir, "engine.pipe");
        try
        {
            for (var round = 0; round < 2; round++)   // la segunda vez el fichero del socket ya existe
            {
                await using var engine = CopyEngine.Create();
                using var stop = new CancellationTokenSource();
                var listening = CopyPipe.Start(engine, path, _ => [engine.AddTarget(dst.Path)], stop.Token);
                await WaitUntilAsync(() => File.Exists(path), "socket creado");
                var reply = await CopyPipe.SendAsync(path, new PipeCopy([Path.Combine(src.Path, "a.bin")], null), Ct);
                Assert.StartsWith("{\"ok\":true", reply);
                await stop.CancelAsync();
                await listening.WaitAsync(Timeout, Ct);
            }
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
