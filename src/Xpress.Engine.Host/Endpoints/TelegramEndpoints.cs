using Xpress.Engine.Host.Services.Telegram;

namespace Xpress.Engine.Host.Endpoints;

/// <summary>
/// Telegram desde la interfaz local: el bot (token), el canal, encender y probar. El token entra
/// pero nunca sale: la respuesta solo dice si lo hay y de qué bot es.
/// </summary>
public static class TelegramEndpoints
{
    /// <summary>Lo que venga se cambia. <c>Token</c> vacío lo borra; uno nuevo se comprueba con Telegram antes de guardarlo.</summary>
    public sealed record TelegramRequest(string? Token, string? Chat, bool? Enabled, int? Interval);

    public static IEndpointRouteBuilder MapTelegramEndpoints(this IEndpointRouteBuilder app)
    {
        var notifier = app.ServiceProvider.GetService<TelegramNotifier>();
        var settings = app.ServiceProvider.GetRequiredService<Settings>();
        if (notifier is null)
        {
            app.MapGet("/api/telegram", () => new TelegramStatus(false, false, false, null, "", Settings.TelegramIntervalDefault, null, null));
            return app;
        }
        var client = app.ServiceProvider.GetRequiredService<TelegramClient>();

        app.MapGet("/api/telegram", () => notifier.Status());
        app.MapPost("/api/telegram", async (TelegramRequest request, CancellationToken ct) =>
        {
            string? bot = null;
            if (request.Token is { } token && token.Trim().Length > 0)
            {
                var me = await client.BotNameAsync(token.Trim(), ct);
                if (!me.Ok) return Results.BadRequest(new { error = me.Error });
                bot = me.Value;
            }
            if (settings.SetTelegram(request.Enabled, request.Chat, request.Interval, request.Token, bot) is { } error)
                return Results.BadRequest(new { error });
            return Results.Ok(notifier.Status());
        });
        // Un mensaje de prueba al canal: así se ve que el bot es administrador y puede publicar.
        app.MapPost("/api/telegram/test", async (CancellationToken ct) =>
        {
            var chat = settings.Telegram().Chat;
            if (settings.TelegramToken() is not { } token || chat.Length == 0)
                return Results.BadRequest(new { error = "Primero guarda el token del bot y el canal." });
            var sent = await client.SendAsync(token, chat, TelegramTexts.Test, silent: false, ct);
            return sent.Ok ? Results.Ok(notifier.Status()) : Results.BadRequest(new { error = sent.Error });
        });
        return app;
    }
}
