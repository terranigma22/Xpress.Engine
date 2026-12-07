using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xpress.Engine.Copy;

/// <summary>Una tarea de copia recibida por el pipe.</summary>
/// <param name="Sources">Ficheros o carpetas a copiar (rutas completas).</param>
/// <param name="Target">Carpeta o dispositivo de destino; sin él, el cliente decide (p. ej. todos los activos).</param>
public sealed record PipeCopy(IReadOnlyList<string> Sources, string? Target);

/// <summary>
/// Named pipe para que cualquier shell (Windows, macOS, Linux) mande una tarea de copia al engine.
/// Cada conexión manda una línea JSON y recibe otra:
/// <code>
/// → {"sources":["/ruta/Serie"],"target":"/Volumes/USB"}
/// ← {"ok":true,"jobId":3}      o      {"ok":false,"error":"..."}
/// </code>
/// En Windows es <c>\\.\pipe\{nombre}</c>; en macOS y Linux, un socket de dominio Unix
/// (si el nombre es una ruta absoluta, esa ruta: <c>nc -U ruta</c>). Solo el usuario que corre el
/// engine puede conectarse. Lo activa el cliente con <see cref="Start"/>; por defecto no hay pipe.
/// </summary>
public static class CopyPipe
{
    private const int MaxMessage = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record Request(string[]? Sources, string? Target);
    private sealed record Reply(bool Ok, long? JobId = null, string? Error = null);

    /// <summary>
    /// Empieza a escuchar en el pipe <paramref name="name"/> hasta que se cancela <paramref name="ct"/>.
    /// </summary>
    /// <param name="engine">El engine que copia.</param>
    /// <param name="name">Nombre del pipe, o una ruta absoluta del socket en macOS y Linux.</param>
    /// <param name="resolve">A qué destinos va cada tarea (el engine no sabe de dispositivos). Vacío: se rechaza.</param>
    /// <param name="ct">Cierra el pipe.</param>
    /// <param name="options">Cómo se copia (estructura, etc.), como en <see cref="CopyEngine.Copy(IEnumerable{string}, IEnumerable{Target}, CopyOptions?)"/>.</param>
    /// <param name="started">Opcional: se llama con cada trabajo creado (para registrarlo o anotarlo).</param>
    /// <returns>La escucha; termina al cancelar.</returns>
    public static Task Start(CopyEngine engine, string name, Func<PipeCopy, IReadOnlyList<Target>> resolve,
        CancellationToken ct, CopyOptions? options = null, Action<CopyJob, PipeCopy>? started = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (Path.IsPathRooted(name) && Path.GetDirectoryName(name) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        return Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                NamedPipeServerStream server;
                try
                {
                    server = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return; }
                catch (IOException)
                {
                    // Nombre ocupado un instante (otra instancia cerrándose): se reintenta.
                    try { await Task.Delay(200, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                    continue;
                }
                // Cada conexión en su tarea: la escucha sigue para la siguiente shell.
                _ = Task.Run(() => ServeAsync(server, engine, resolve, options, started, ct), CancellationToken.None);
            }
        }, CancellationToken.None);
    }

    private static async Task ServeAsync(NamedPipeServerStream pipe, CopyEngine engine,
        Func<PipeCopy, IReadOnlyList<Target>> resolve, CopyOptions? options, Action<CopyJob, PipeCopy>? started, CancellationToken ct)
    {
        await using var _ = pipe;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var line = await ReadLineAsync(pipe, timeout.Token).ConfigureAwait(false);
            var reply = Handle(line, engine, resolve, options, started);
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply, Json) + "\n");
            await pipe.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
            await pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
            if (OperatingSystem.IsWindows()) pipe.WaitForPipeDrain();
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // La shell se fue antes de tiempo o se cierra el engine: nada que responder.
        }
    }

    private static Reply Handle(string? line, CopyEngine engine, Func<PipeCopy, IReadOnlyList<Target>> resolve,
        CopyOptions? options, Action<CopyJob, PipeCopy>? started)
    {
        var texts = engine.Texts;
        if (line is null) return new Reply(false, Error: texts.Get(MessageCode.PipeEmpty));
        Request? request;
        try { request = JsonSerializer.Deserialize<Request>(line, Json); }
        catch (JsonException) { return new Reply(false, Error: texts.Get(MessageCode.PipeInvalidJson)); }
        var sources = request?.Sources?.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToArray() ?? [];
        if (sources.Length == 0) return new Reply(false, Error: texts.Get(MessageCode.PipeNoSources));
        var missing = sources.FirstOrDefault(s => !File.Exists(s) && !Directory.Exists(s));
        if (missing is not null) return new Reply(false, Error: texts.Format(MessageCode.PipeSourceNotFound, missing));

        var copy = new PipeCopy(sources, string.IsNullOrWhiteSpace(request!.Target) ? null : request.Target.Trim());
        IReadOnlyList<Target> targets;
        try { targets = resolve(copy); }
        catch (Exception e) { return new Reply(false, Error: e.Message); }
        if (targets.Count == 0) return new Reply(false, Error: copy.Target is null ? texts.Get(MessageCode.PipeNoTargets) : texts.Format(MessageCode.PipeNoDevice, copy.Target));

        try
        {
            var job = engine.Copy(sources, targets, options);
            started?.Invoke(job, copy);
            return new Reply(true, job.Id);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException)
        {
            return new Reply(false, Error: e.Message);
        }
    }

    /// <summary>Lee hasta el primer salto de línea (o el final). Null si está vacío o pasa de 4 MB.</summary>
    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0) break;
            var end = Array.IndexOf(chunk, (byte)'\n', 0, read);
            buffer.Write(chunk, 0, end >= 0 ? end : read);
            if (buffer.Length > MaxMessage) return null;
            if (end >= 0) break;
        }
        var text = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length).Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>Manda una tarea de copia a un engine que escucha en <paramref name="name"/> y devuelve su respuesta (una línea JSON).</summary>
    public static async Task<string> SendAsync(string name, PipeCopy copy, CancellationToken ct = default)
    {
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        var line = JsonSerializer.Serialize(new Request([.. copy.Sources], copy.Target), Json) + "\n";
        await client.WriteAsync(Encoding.UTF8.GetBytes(line), ct).ConfigureAwait(false);
        await client.FlushAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(client, Encoding.UTF8);
        return await reader.ReadLineAsync(ct).ConfigureAwait(false) ?? "";
    }
}
