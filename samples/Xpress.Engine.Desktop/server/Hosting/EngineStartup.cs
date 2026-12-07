namespace Xpress.Engine.Server.Hosting;

/// <summary>Arranque y cierre del engine dentro del proceso web.</summary>
public static class EngineStartup
{
    /// <summary>
    /// Crea el engine y pone en marcha lo que vive con él: modo demo, registro de eventos, ajustes de
    /// memoria y la activación automática de dispositivos.
    /// </summary>
    public static async Task StartEngineAsync(this WebApplication app)
    {
        var engine = app.Services.GetRequiredService<CopyEngine>();
        DemoMode.Apply(engine);
        await app.Services.GetRequiredService<EventFeed>().StartAsync(engine);
        app.Services.GetRequiredService<Settings>().ApplyTo(engine);
        app.Services.GetRequiredService<AutoAttach>().Start(app.Lifetime.ApplicationStopping);
        // La hora de apertura que enseñan la foto y el registro exportado.
        app.Services.GetRequiredService<ServerInfo>();
    }

    /// <summary>Al cerrar el servidor, se cierra el engine (después de lo que se registró antes, como el pipe).</summary>
    public static void StopEngineOnShutdown(this WebApplication app)
    {
        var engine = app.Services.GetRequiredService<CopyEngine>();
        app.Lifetime.ApplicationStopping.Register(() => engine.DisposeAsync().AsTask().GetAwaiter().GetResult());
    }
}
