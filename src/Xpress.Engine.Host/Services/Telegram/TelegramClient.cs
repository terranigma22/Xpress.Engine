using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xpress.Engine.Host.Services.Telegram;

/// <summary>
/// Lo que se pide a la Bot API de Telegram: solo lo justo para publicar en un canal. Sin librerías:
/// <c>POST {base}/bot{token}/{método}</c> con JSON y una respuesta <c>{ ok, result | description }</c>.
/// </summary>
public sealed class TelegramClient(XpressTelegramOptions options) : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = options.Timeout };

    /// <summary>El bot del token (su @usuario, sin la arroba).</summary>
    public async Task<TelegramResult<string>> BotNameAsync(string token, CancellationToken ct)
    {
        var r = await CallAsync(token, "getMe", new { }, ct);
        return r.Ok && r.Result is { } user && user.TryGetProperty("username", out var name)
            ? TelegramResult<string>.Success(name.GetString() ?? "")
            : TelegramResult<string>.From(r);
    }

    /// <summary>Publica un texto y devuelve el id del mensaje (para editarlo después).</summary>
    public async Task<TelegramResult<long>> SendAsync(string token, string chat, string text, bool silent, CancellationToken ct)
    {
        var r = await CallAsync(token, "sendMessage", new { chat_id = chat, text, disable_notification = silent }, ct);
        return r.Ok && r.Result is { } message && message.TryGetProperty("message_id", out var id)
            ? TelegramResult<long>.Success(id.GetInt64())
            : TelegramResult<long>.From(r);
    }

    /// <summary>Cambia el texto de un mensaje ya publicado. Que no haya cambiado nada cuenta como bien.</summary>
    public async Task<TelegramResult<bool>> EditAsync(string token, string chat, long messageId, string text, CancellationToken ct)
    {
        var r = await CallAsync(token, "editMessageText", new { chat_id = chat, message_id = messageId, text }, ct);
        if (!r.Ok && r.Description?.Contains("not modified", StringComparison.OrdinalIgnoreCase) == true)
            return TelegramResult<bool>.Success(true);
        // Alguien lo borró del canal: se publicará otro.
        if (!r.Ok && r.Description?.Contains("message to edit not found", StringComparison.OrdinalIgnoreCase) == true)
            return TelegramResult<bool>.From(r) with { Missing = true };
        return r.Ok ? TelegramResult<bool>.Success(true) : TelegramResult<bool>.From(r);
    }

    /// <summary>Borra un mensaje ya publicado (el de progreso al terminar). Que ya no esté cuenta como bien.</summary>
    public async Task<TelegramResult<bool>> DeleteAsync(string token, string chat, long messageId, CancellationToken ct)
    {
        var r = await CallAsync(token, "deleteMessage", new { chat_id = chat, message_id = messageId }, ct);
        var gone = r.Description?.Contains("message to delete not found", StringComparison.OrdinalIgnoreCase) == true
            || r.Description?.Contains("message can't be deleted", StringComparison.OrdinalIgnoreCase) == true;
        return r.Ok || gone ? TelegramResult<bool>.Success(true) : TelegramResult<bool>.From(r);
    }

    private async Task<Reply> CallAsync(string token, string method, object body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return new Reply(false, null, "Falta el token del bot.", null, null);
        // Concatenado, no relativo: «bot123:AAE…» se tomaría por un esquema de URL.
        var url = new Uri($"{options.ApiBase.AbsoluteUri.TrimEnd('/')}/bot{Uri.EscapeDataString(token.Trim())}/{method}");
        try
        {
            using var response = await _http.PostAsJsonAsync(url, body, ct);
            var raw = await response.Content.ReadFromJsonAsync<RawReply>(ct);
            if (raw is null) return new Reply(false, null, $"Telegram respondió {(int)response.StatusCode} sin contenido.", (int)response.StatusCode, null);
            return new Reply(raw.Ok, raw.Result, raw.Description, raw.ErrorCode ?? (int)response.StatusCode, raw.Parameters?.RetryAfter);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            // El mensaje nunca lleva la URL: dentro va el token.
            return new Reply(false, null, e is TaskCanceledException ? "Telegram no respondió a tiempo." : "No se pudo hablar con Telegram (¿hay internet?).", null, null);
        }
    }

    public void Dispose() => _http.Dispose();

    internal sealed record Reply(bool Ok, JsonElement? Result, string? Description, int? ErrorCode, int? RetryAfter);

    private sealed record RawReply(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("result")] JsonElement? Result,
        [property: JsonPropertyName("description")] string? Description,
        [property: JsonPropertyName("error_code")] int? ErrorCode,
        [property: JsonPropertyName("parameters")] RawParameters? Parameters);

    private sealed record RawParameters([property: JsonPropertyName("retry_after")] int? RetryAfter);
}

/// <summary>Lo que salió: el valor, o el error de Telegram en claro y cuánto esperar si pide calma (429).</summary>
public sealed record TelegramResult<T>(bool Ok, T? Value, string? Error, int? RetryAfter)
{
    /// <summary>El mensaje que se quería editar ya no está.</summary>
    public bool Missing { get; init; }

    public static TelegramResult<T> Success(T value) => new(true, value, null, null);

    internal static TelegramResult<T> From(TelegramClient.Reply r) => new(false, default, Explain(r), r.RetryAfter);

    // Los errores de siempre, dichos para quien no sabe de bots.
    private static string Explain(TelegramClient.Reply r) => (r.ErrorCode, r.Description ?? "") switch
    {
        (401 or 404, _) => "El token no es válido: cópialo de nuevo de @BotFather.",
        (403, _) => "El bot no puede publicar en el canal: hazlo administrador con «Publicar mensajes».",
        (400, var d) when d.Contains("chat not found", StringComparison.OrdinalIgnoreCase) => "No se encuentra el canal: revisa el @nombre y que el bot sea administrador.",
        (400, var d) when d.Contains("not enough rights", StringComparison.OrdinalIgnoreCase) => "El bot no puede publicar en el canal: dale el permiso «Publicar mensajes».",
        (429, _) => $"Telegram pide esperar {r.RetryAfter ?? 0} s.",
        (_, { Length: > 0 } d) => d,
        _ => $"Telegram respondió con el error {r.ErrorCode}.",
    };
}
