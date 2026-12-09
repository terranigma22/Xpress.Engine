using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Xpress.Engine.Desktop.Telegram.Tests;

/// <summary>
/// Una Bot API de mentira en 127.0.0.1: anota cada llamada y contesta como Telegram. El token bueno
/// es <see cref="GoodToken"/>; se le puede pedir que la siguiente llamada falle.
/// </summary>
public sealed class FakeTelegram : IAsyncDisposable
{
    public const string GoodToken = "123456:AAH-bueno_de_prueba";

    public sealed record Call(string Method, JsonElement Body)
    {
        public string Text => Body.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
        public bool Silent => Body.TryGetProperty("disable_notification", out var s) && s.GetBoolean();
    }

    private readonly WebApplication _app;
    private readonly ConcurrentQueue<(int Status, string Body)> _failures = new();
    private long _nextId = 100;

    public ConcurrentQueue<Call> Calls { get; } = new();
    public Uri BaseUri { get; }

    private FakeTelegram(WebApplication app, Uri baseUri)
    {
        _app = app;
        BaseUri = baseUri;
    }

    public static async Task<FakeTelegram> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        FakeTelegram? fake = null;
        app.MapPost("/{bot}/{method}", async (string bot, string method, HttpContext context) =>
        {
            var body = await JsonSerializer.DeserializeAsync<JsonElement>(context.Request.Body);
            return fake!.Answer(bot, method, body);
        });
        await app.StartAsync();
        fake = new FakeTelegram(app, new Uri(app.Urls.First() + "/"));
        return fake;
    }

    /// <summary>La siguiente llamada (con token bueno) contesta esto.</summary>
    public void FailNext(int status, string description, int? retryAfter = null) =>
        _failures.Enqueue((status, JsonSerializer.Serialize(new
        {
            ok = false, error_code = status, description,
            parameters = retryAfter is { } r ? new { retry_after = r } : null,
        })));

    public void Clear() => Calls.Clear();

    private IResult Answer(string bot, string method, JsonElement body)
    {
        if (bot != "bot" + GoodToken)
            return Results.Json(new { ok = false, error_code = 401, description = "Unauthorized" }, statusCode: 401);
        Calls.Enqueue(new Call(method, body));
        if (_failures.TryDequeue(out var failure)) return Results.Content(failure.Body, "application/json", statusCode: failure.Status);
        return method switch
        {
            "getMe" => Results.Json(new { ok = true, result = new { id = 123456, is_bot = true, username = "prueba_bot" } }),
            "sendMessage" => Results.Json(new { ok = true, result = new { message_id = Interlocked.Increment(ref _nextId) } }),
            "editMessageText" => Results.Json(new { ok = true, result = new { message_id = body.GetProperty("message_id").GetInt64() } }),
            "deleteMessage" => Results.Json(new { ok = true, result = true }),
            _ => Results.Json(new { ok = false, error_code = 404, description = "Not Found" }, statusCode: 404),
        };
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
