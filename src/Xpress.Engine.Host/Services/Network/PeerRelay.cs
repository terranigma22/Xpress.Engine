using System.Collections.Concurrent;
using System.Net.Http.Headers;

namespace Xpress.Engine.Host.Services.Network;

/// <summary>
/// La interfaz de este equipo manejando otro: reenvía sus peticiones a <c>/agent/v1/…</c> del otro
/// equipo, por TLS, con su certificado fijado y nuestro token. La interfaz nunca habla con otro
/// equipo directamente. Una conexión por equipo, reutilizada (la foto se pide cada segundo).
/// </summary>
public sealed class PeerRelay(PeerStore store, XpressNetworkOptions options) : IDisposable
{
    private readonly ConcurrentDictionary<Guid, (string Key, HttpClient Http)> _clients = new();

    /// <summary>Lo que respondió el otro equipo, tal cual, o un 502 con el motivo si no respondió.</summary>
    public async Task<IResult> ForwardAsync(Guid id, string method, string path, string? query, Stream body, string? contentType, CancellationToken ct)
    {
        if (store.Find(id) is not { } peer) return Results.NotFound(new { error = "Ese equipo no está emparejado." });
        using var request = new HttpRequestMessage(new HttpMethod(method),
            new UriBuilder(PeerHttp.Url(peer.Address, peer.Port, "/agent/v1/" + path)) { Query = query?.TrimStart('?') ?? "" }.Uri);
        if (method != HttpMethods.Get)
        {
            using var buffer = new MemoryStream();
            await body.CopyToAsync(buffer, ct).ConfigureAwait(false);
            request.Content = new ByteArrayContent(buffer.ToArray());
            if (contentType is not null) request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        }
        try
        {
            using var response = await ClientFor(peer).SendAsync(request, ct).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            // Un 404 sin motivo: su app no conoce esta ruta (es de antes de poder manejarla desde otro equipo).
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound && text.Length == 0)
                return Results.Json(new { error = $"{peer.Name} tiene una versión anterior de la app: actualízala allí para manejarla desde aquí" },
                    statusCode: StatusCodes.Status501NotImplemented);
            return Results.Content(text, response.Content.Headers.ContentType?.ToString() ?? "application/json", statusCode: (int)response.StatusCode);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            // Certificado cambiado o emparejamiento quitado lo dicen con su nombre; lo demás (apagado,
            // app cerrada, wifi), «no responde».
            var why = PeerHttp.Describe(e, peer.Name);
            return Results.Json(new { error = why.Contains(peer.Name, StringComparison.Ordinal) ? why : $"{peer.Name} no responde" },
                statusCode: StatusCodes.Status502BadGateway);
        }
    }

    private HttpClient ClientFor(Peer peer)
    {
        var key = peer.CertificateHash + "|" + peer.Token;
        if (_clients.TryGetValue(peer.Id, out var known) && known.Key == key) return known.Http;
        var http = PeerHttp.Create(peer.CertificateHash, options.RequestTimeout, token: peer.Token);
        _clients[peer.Id] = (key, http);
        // El de antes (otro emparejamiento): se suelta sin cortar lo que aún esté en vuelo.
        return http;
    }

    public void Dispose()
    {
        foreach (var (_, http) in _clients.Values) http.Dispose();
        _clients.Clear();
    }
}
