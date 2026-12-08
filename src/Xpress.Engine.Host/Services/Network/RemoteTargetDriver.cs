using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Xpress.Engine.Host.Services.Network;

/// <summary>
/// Un disco de otro equipo como destino: cada operación del engine es una llamada TLS a la app de
/// ese equipo, que escribe con su driver de carpetas. Si el equipo no responde, el disco «no está»
/// (<see cref="RootExists"/> false) y el destino pasa a desconectado sin gastar reintentos.
/// <para>También es su explorador (<see cref="ITargetBrowser"/>): mirar, carpeta nueva, renombrar y borrar.</para>
/// <para>La raíz es una ruta de este equipo que nunca existe: solo es la clave del destino.</para>
/// </summary>
internal sealed class RemoteTargetDriver : ITargetDriver, ITargetBrowser
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    private readonly Peer _peer;
    private readonly string _device;
    private readonly HttpClient _probe;
    private readonly HttpClient _quick;
    private readonly HttpClient _data;
    private readonly Func<bool> _offline;

    /// <param name="offline">El equipo se sabe que no responde (lo dice la lista de discos): no se le pregunta.</param>
    public RemoteTargetDriver(Peer peer, string device, string root, Func<bool>? offline = null)
    {
        _peer = peer;
        _device = device;
        Root = root;
        _offline = offline ?? (() => false);
        // Por debajo del plazo de las sondas del engine (2 s): un equipo apagado, o un cortafuegos que
        // no contesta, tiene que dar «no está» y no «tarda», o el destino nunca pasa a desconectado.
        _probe = PeerHttp.Create(peer.CertificateHash, TimeSpan.FromMilliseconds(1500), token: peer.Token);
        _quick = PeerHttp.Create(peer.CertificateHash, TimeSpan.FromSeconds(4), token: peer.Token);
        // Un trozo de varios MB por wifi, o un disco lento al otro lado: más margen.
        _data = PeerHttp.Create(peer.CertificateHash, TimeSpan.FromMinutes(2), token: peer.Token);
    }

    public string Root { get; }

    public TargetDriverCapabilities Capabilities { get; } = new()
    {
        WritesInChunks = true,
        WritesAtOffset = false,
        Renames = true,
        SetsDate = true,
        Unbuffered = false,
        FileSystem = false,
    };

    public bool RootExists() => State()?.Exists == true;

    public bool Responds() => State()?.Responds == true;

    public long? FreeSpace() => State()?.Free;

    private AgentDeviceState? State()
    {
        if (_offline()) return null;
        try { return Send<AgentDeviceState>(_probe, HttpMethod.Get, "state"); }
        catch (Exception e) when (e is IOException or HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;   // no responde: para el engine, el disco no está
        }
    }

    public IReadOnlyList<TargetFileStat?> Stat(IReadOnlyList<string> paths) =>
        Send<List<TargetFileStat?>>(_data, HttpMethod.Post, "stat", paths) ?? throw new IOException($"{_peer.Name} no respondió bien.");

    public ITargetPart OpenPart(TargetPartRequest request, Action<string>? abandoned = null)
    {
        var opened = Send<AgentPartOpened>(_data, HttpMethod.Post, "parts",
            new AgentPartRequest(request.Path, request.Length, request.LastWriteUtc, request.Verify))
            ?? throw new IOException($"{_peer.Name} no respondió bien.");
        foreach (var path in opened.Abandoned) abandoned?.Invoke(path);
        return new Part(this, opened.Id, opened.Path);
    }

    public bool DeletePart(string path)
    {
        try { return Send<bool>(_quick, HttpMethod.Post, "delete-part", path); }
        catch (Exception e) when (e is IOException or HttpRequestException or TaskCanceledException or JsonException)
        {
            return false;   // se queda: nunca parece completo
        }
    }

    public Guid? ReadMarker()
    {
        if (_offline()) return null;
        try { return Send<Guid?>(_probe, HttpMethod.Get, "marker"); }
        catch (Exception e) when (e is IOException or HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    public void WriteMarker(Guid sessionId) => Send<bool>(_quick, HttpMethod.Put, "marker", sessionId);

    public void DeleteMarker() => Send<bool>(_quick, HttpMethod.Delete, "marker");

    // ───── Explorador ─────

    public IReadOnlyList<TargetEntry>? List(string folder, bool recursive = false, bool hidden = false) =>
        (Send<AgentListing>(recursive ? _data : _quick, HttpMethod.Get, "list",
            extra: $"&path={Uri.EscapeDataString(folder)}&recursive={(recursive ? "true" : "false")}&hidden={(hidden ? "true" : "false")}")
            ?? throw new IOException($"{_peer.Name} no respondió bien.")).Entries;

    public TargetEntry? Entry(string path) =>
        (Send<AgentFound>(_quick, HttpMethod.Get, "entry", extra: $"&path={Uri.EscapeDataString(path)}")
            ?? throw new IOException($"{_peer.Name} no respondió bien.")).Entry;

    public (long Free, long Total)? Space()
    {
        try { return Send<AgentSpace>(_quick, HttpMethod.Get, "space") is { } s ? (s.Free, s.Total) : null; }
        catch (IOException) { return null; }   // no se sabe: el explorador lo deja en blanco
    }

    public void CreateFolder(string path) => Send<bool>(_quick, HttpMethod.Post, "folder", path);

    public void Move(string from, string to) => Send<bool>(_quick, HttpMethod.Post, "move", new AgentMove(from, to));

    // Una carpeta grande puede tardar en irse: más margen.
    public void Delete(string path) => Send<bool>(_data, HttpMethod.Post, "delete", path);

    private Uri Url(string action, string? extra = null) =>
        PeerHttp.Url(_peer.Address, _peer.Port, $"/agent/fs/{action}") is var u
            ? new UriBuilder(u) { Query = $"device={Uri.EscapeDataString(_device)}{extra}" }.Uri
            : throw new InvalidOperationException();

    /// <summary>Llamada síncrona (las del driver lo son); los fallos salen como <see cref="IOException"/>.</summary>
    private T? Send<T>(HttpClient http, HttpMethod method, string action, object? body = null, string? extra = null)
    {
        using var request = new HttpRequestMessage(method, Url(action, extra));
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        HttpResponseMessage response;
        try { response = http.Send(request); }
        catch (HttpRequestException e) { throw new IOException(PeerHttp.Describe(e, _peer.Name), e); }
        catch (TaskCanceledException e) { throw new IOException($"{_peer.Name} no responde.", e); }
        using (response)
        {
            using var stream = response.Content.ReadAsStream();
            if (!response.IsSuccessStatusCode) throw Failure(response.StatusCode, stream);
            return stream.CanSeek && stream.Length == 0 ? default : JsonSerializer.Deserialize<T>(stream, Json);
        }
    }

    private async Task<T?> SendAsync<T>(HttpMethod method, string action, string? extra, HttpContent? content, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, Url(action, extra)) { Content = content };
        HttpResponseMessage response;
        try { response = await _data.SendAsync(request, ct).ConfigureAwait(false); }
        catch (HttpRequestException e) { throw new IOException(PeerHttp.Describe(e, _peer.Name), e); }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested) { throw new IOException($"{_peer.Name} no responde.", e); }
        using (response)
        {
            var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode) throw Failure(response.StatusCode, stream);
                return stream.CanSeek && stream.Length == 0 ? default : await JsonSerializer.DeserializeAsync<T>(stream, Json, ct).ConfigureAwait(false);
            }
        }
    }

    private IOException Failure(HttpStatusCode status, Stream body)
    {
        string? error = null;
        try { error = JsonSerializer.Deserialize<AgentError>(body, Json)?.Error; }
        catch (JsonException) { error = null; }   // sin cuerpo legible: vale el código
        return status == HttpStatusCode.Unauthorized
            ? new IOException($"{_peer.Name} ya no está emparejado con este equipo.")
            : new IOException(error ?? $"{_peer.Name} respondió {(int)status}.");
    }

    private sealed record AgentError(string? Error);

    private sealed class Part(RemoteTargetDriver driver, Guid id, string path) : ITargetPart
    {
        public string Path { get; } = path;

        public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, long offset, CancellationToken cancellationToken) =>
            await driver.SendAsync<bool>(HttpMethod.Put, "write", $"&part={id}&offset={offset}",
                new ReadOnlyMemoryContent(data), cancellationToken).ConfigureAwait(false);

        public async ValueTask CompleteAsync(CancellationToken cancellationToken) =>
            await driver.SendAsync<bool>(HttpMethod.Post, "complete", $"&part={id}", null, cancellationToken).ConfigureAwait(false);

        public async ValueTask<bool> AbortAsync()
        {
            try { return await driver.SendAsync<bool>(HttpMethod.Post, "abort", $"&part={id}", null, CancellationToken.None).ConfigureAwait(false); }
            catch (IOException) { return false; }   // el engine lo borra cuando el equipo vuelva
        }
    }
}
