using System.Net.Http.Headers;
using System.Security.Authentication;

namespace Xpress.Engine.Host.Services.Network;

/// <summary>
/// Llamadas a otro equipo, siempre por TLS y con su certificado fijado: si la huella no es la que se
/// guardó al emparejar, la conexión se corta antes de mandar nada (ni el token).
/// </summary>
internal static class PeerHttp
{
    /// <param name="pinned">La huella esperada; null para emparejar (se fija la primera que se vea).</param>
    /// <param name="seen">Recibe la huella que presentó el otro equipo.</param>
    public static HttpClient Create(string? pinned, TimeSpan timeout, Action<string>? seen = null, string? token = null)
    {
        string? first = null;
        var handler = new SocketsHttpHandler { ConnectTimeout = timeout };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
        {
            if (certificate is null) return false;
            var hash = PeerIdentity.HashOf(certificate);
            seen?.Invoke(hash);
            // Sin huella fijada (emparejando): la primera que se vea, y todas las conexiones con esa.
            var expected = pinned ?? (first ??= hash);
            return string.Equals(hash, expected, StringComparison.OrdinalIgnoreCase);
        };
        var http = new HttpClient(handler) { Timeout = timeout };
        if (token is not null) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    public static Uri Url(string address, int port, string path) => new UriBuilder(Uri.UriSchemeHttps, address, port, path).Uri;

    /// <summary>El motivo de un fallo, dicho para el usuario.</summary>
    public static string Describe(Exception e, string name) => e switch
    {
        HttpRequestException { InnerException: AuthenticationException } =>
            $"El certificado de {name} cambió: quítalo y vuelve a emparejar",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } =>
            $"{name} ya no está emparejado con este equipo",
        TaskCanceledException or TimeoutException => "No responde",
        HttpRequestException h => h.Message,
        _ => e.Message,
    };
}
