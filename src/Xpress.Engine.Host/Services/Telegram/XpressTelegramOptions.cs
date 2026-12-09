namespace Xpress.Engine.Host.Services.Telegram;

/// <summary>
/// Publicar en un canal de Telegram cómo va la copia de cada dispositivo (como la página en vivo,
/// pero sin el fichero en curso ni rutas). Sin esto (<see cref="Hosting.XpressEngineHostOptions.Telegram"/> a null) no se puede
/// encender. Con opciones, el usuario pone su bot y su canal desde la app (apagado de fábrica).
/// </summary>
public sealed class XpressTelegramOptions
{
    /// <summary>Dónde está la Bot API. Por defecto, la de Telegram; otra, para pruebas.</summary>
    public Uri ApiBase { get; init; } = new("https://api.telegram.org/");

    /// <summary>Cuánto se espera una respuesta de Telegram. Por defecto, 15 s.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Llamadas por minuto como mucho, entre todos los dispositivos. Por defecto, 18: Telegram deja
    /// unas 20 por minuto en un mismo canal.
    /// </summary>
    public int CallsPerMinute { get; init; } = 18;
}
