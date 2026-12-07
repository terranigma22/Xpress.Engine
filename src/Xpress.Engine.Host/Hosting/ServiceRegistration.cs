using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xpress.Engine.Server.Hosting;

/// <summary>Registro en DI de todo lo del servidor: JSON, CORS, el engine y los servicios (todos singletons).</summary>
public static class ServiceRegistration
{
    public static IServiceCollection AddXpressServer(this IServiceCollection services)
    {
        services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        });
        // Solo la interfaz local (Vite en desarrollo y la ventana de Tauri).
        services.AddCors(o => o.AddDefaultPolicy(policy => policy
            .SetIsOriginAllowed(origin => origin.StartsWith("http://localhost", StringComparison.Ordinal)
                || origin.StartsWith("http://127.0.0.1", StringComparison.Ordinal)
                || origin.StartsWith("tauri://", StringComparison.Ordinal)
                || origin.StartsWith("http://tauri.localhost", StringComparison.Ordinal))
            .AllowAnyHeader().AllowAnyMethod()));

        // La copia sin terminar de la vez anterior (apagón, cierre) se aparta antes de que el engine
        // empiece su propio diario: el operador decide si continuarla, guardarla o descartarla.
        var sessions = new Sessions(Settings.DataDir);
        sessions.TakePrevious();
        services.AddSingleton(sessions);
        services.AddSingleton(_ => Settings.Load());
        services.AddSingleton(sp => CreateEngine(sp.GetRequiredService<Settings>(), sessions));
        services.AddSingleton(new EventFeed { LogDir = ServerPaths.LogDir });

        services.AddSingleton<AutoAttach>();
        services.AddSingleton<ServerInfo>();
        services.AddSingleton<DesktopShell>();
        services.AddSingleton<DeviceCatalog>();
        services.AddSingleton<JobRegistry>();
        services.AddSingleton<CopyRequestResolver>();
        services.AddSingleton<DeleteService>();
        services.AddSingleton<FolderWatches>();
        services.AddSingleton<SnapshotBuilder>();
        services.AddSingleton<SessionRestorer>();
        services.AddSingleton<LogExporter>();
        return services;
    }

    private static CopyEngine CreateEngine(Settings settings, Sessions sessions) => CopyEngine.Create(new EngineOptions
    {
        JournalPath = sessions.JournalPath,
        // El engine anota cada fichero copiado o fallido en su historial del día.
        HistoryDir = ServerPaths.HistoryDir,
        // El nivel de memoria lo resuelve el engine para la RAM del equipo; Avanzado usa los
        // valores explícitos. El techo se fija al crear el engine: cambiarlo requiere reiniciar.
        Preset = MemoryPresets.Parse(settings.MemoryPreset),
        SharedRam = settings.SharedRamBytes(),
        MemoryMode = Settings.ToMemoryMode(settings.MemoryMode),
        // La app habla español: razones, resultados y errores del engine, en español.
        Culture = ServerCulture.Spanish,
    }, DemoMode.Services());
}
