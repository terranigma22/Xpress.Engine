using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xpress.Engine.Devices;

namespace Xpress.Engine.Host.Hosting;

/// <summary>Lo que se puede cambiar del host al registrarlo.</summary>
/// <example>
/// <code>
/// services.AddXpressEngine(o =>
/// {
///     o.AddDevices(new MisDispositivos());                       // se suman a los del sistema
///     o.ShouldAttach(d => d.Kind != "network");                   // qué se engancha solo
///     o.ConfigureTarget((d, c) => c with { MaxRam = 256.MB() });  // cómo se engancha
/// });
/// </code>
/// </example>
public sealed class XpressEngineHostOptions
{
    private readonly List<IDeviceProvider> _extraDevices = [];

    /// <summary>
    /// De dónde salen los dispositivos. Por defecto, el proveedor del sistema. Asignarlo lo
    /// sustituye entero; para sumar los tuyos a los del sistema, <see cref="AddDevices"/>.
    /// </summary>
    public IDeviceProvider Devices { get; set; } = DeviceProvider.System;

    /// <summary>
    /// Piezas enchufables del engine (por ejemplo, el modo demo). Lo que se deje sin poner usa la
    /// pieza de serie; la papelera, la del sistema. Un historial propio recibe lo mismo que el
    /// fichero del día, que se sigue escribiendo para «Hoy».
    /// </summary>
    public EngineServices? EngineServices { get; set; }

    /// <summary>Suma un proveedor de dispositivos a los del sistema (y a las carpetas de red registradas).</summary>
    public XpressEngineHostOptions AddDevices(IDeviceProvider provider)
    {
        _extraDevices.Add(provider);
        return this;
    }

    /// <summary>
    /// Decide qué dispositivos se enganchan solos como destino. Se aplica después de los ajustes:
    /// un dispositivo oculto nunca se engancha.
    /// </summary>
    public XpressEngineHostOptions ShouldAttach(Func<Device, bool> rule)
    {
        AttachRule = rule;
        return this;
    }

    /// <summary>
    /// Ajusta la configuración de cada destino antes de engancharlo (lectura, escritura, RAM…).
    /// Recibe la que sale de los ajustes de la app y devuelve la que se usa.
    /// </summary>
    public XpressEngineHostOptions ConfigureTarget(Func<Device, TargetConfig, TargetConfig> configure)
    {
        TargetConfigurator = configure;
        return this;
    }

    /// <summary>
    /// La app en otros equipos de la red (encontrarse, emparejar, ver sus discos). Null por defecto:
    /// el host no abre nada a la red. Quien lo active abre además el puerto con
    /// <see cref="Services.Network.NetworkListen.ListenForPeers"/>.
    /// </summary>
    public Services.Network.XpressNetworkOptions? Network { get; set; }

    /// <summary>
    /// La página en vivo para los clientes (solo lectura, en un puerto propio). Null por defecto: no
    /// se puede encender. Con opciones, el usuario la enciende desde la app (apagada de fábrica).
    /// </summary>
    public Services.Live.XpressLiveOptions? Live { get; set; }

    /// <summary>
    /// Publicar en un canal de Telegram cómo va cada dispositivo (lo de la página en vivo). Null por
    /// defecto: no se puede encender. Con opciones, el usuario pone su bot y su canal (apagado de fábrica).
    /// </summary>
    public Services.Telegram.XpressTelegramOptions? Telegram { get; set; }

    /// <summary>Los discos de otros equipos (con <see cref="Network"/>): para engancharlos con su driver.</summary>
    internal Services.Network.RemoteDeviceProvider? Remote { get; set; }

    internal Func<Device, bool>? AttachRule { get; private set; }
    internal Func<Device, TargetConfig, TargetConfig>? TargetConfigurator { get; private set; }

    /// <summary>Todos los proveedores: el principal, los sumados y las carpetas de red.</summary>
    internal IDeviceProvider DevicesWith(NetworkShareProvider shares, IDeviceProvider? remote = null) =>
        DeviceProvider.Combine([Devices, .. _extraDevices, shares, .. remote is null ? Array.Empty<IDeviceProvider>() : [remote]]);
}

/// <summary>
/// Registro en DI de todo lo del host: JSON, CORS, el engine y los servicios (todos singletons).
/// Los servicios se registran con <c>TryAdd</c>: quien registre antes el suyo, lo sustituye.
/// </summary>
public static class ServiceRegistration
{
    public static IServiceCollection AddXpressEngine(this IServiceCollection services, Action<XpressEngineHostOptions>? configure = null)
    {
        var options = new XpressEngineHostOptions();
        configure?.Invoke(options);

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
        services.AddSingleton(options);
        services.TryAddSingleton<HistoryFile>();
        services.AddSingleton(sp => CreateEngine(sp.GetRequiredService<Settings>(), sessions, sp, options.EngineServices));
        // Con fábrica: así el contenedor lo cierra al parar y escribe lo que quede en cola.
        services.AddSingleton(_ => new EventFeed { LogDir = ServerPaths.LogDir });

        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<Settings>();
            return new NetworkShareProvider(settings.NetworkShareList);
        });
        if (options.Network is { } network)
        {
            services.AddSingleton(network);
            services.AddSingleton(_ => new Services.Network.PeerStore(network.DataDir));
            services.AddSingleton(_ => new Services.Network.PairingCode(network.CodeLifetime));
            services.AddSingleton<Services.Network.PeerDiscovery>();
            services.AddSingleton(sp => options.Remote = new Services.Network.RemoteDeviceProvider(
                sp.GetRequiredService<Services.Network.PeerStore>(), network));
            services.AddSingleton<Services.Network.AgentFiles>();
            services.AddSingleton<Services.Network.NetworkService>();
            services.AddSingleton<Services.Network.PeerRelay>();
        }
        if (options.Live is { } live)
        {
            services.AddSingleton(live);
            services.AddSingleton<Services.Live.LiveServer>();
            services.AddHostedService(sp => sp.GetRequiredService<Services.Live.LiveServer>());
        }
        if (options.Telegram is { } telegram)
        {
            services.AddSingleton(telegram);
            services.AddSingleton<Services.Telegram.TelegramClient>();
            services.AddSingleton<Services.Telegram.TelegramNotifier>();
            services.AddHostedService(sp => sp.GetRequiredService<Services.Telegram.TelegramNotifier>());
        }
        services.AddSingleton(sp => new DeviceScanner(options.DevicesWith(
            sp.GetRequiredService<NetworkShareProvider>(), sp.GetService<Services.Network.RemoteDeviceProvider>())));
        services.TryAddSingleton<AutoAttach>();
        services.TryAddSingleton<WriteModeFallback>();
        services.TryAddSingleton<ServerInfo>();
        services.TryAddSingleton<DesktopShell>();
        services.TryAddSingleton<DeviceCatalog>();
        services.TryAddSingleton<JobRegistry>();
        services.TryAddSingleton<CopyRequestResolver>();
        services.TryAddSingleton<DeleteService>();
        services.TryAddSingleton<FolderWatches>();
        services.TryAddSingleton<SnapshotBuilder>();
        services.TryAddSingleton<SessionRestorer>();
        services.TryAddSingleton<LogExporter>();
        return services;
    }

    private static CopyEngine CreateEngine(Settings settings, Sessions sessions, IServiceProvider sp, EngineServices? custom)
    {
        var engineServices = (custom ?? new EngineServices()) with
        {
            // Mover a la papelera necesita la del sistema; quien no ponga la suya, tiene esta.
            RecycleBin = custom?.RecycleBin ?? Platform.RecycleBin.Default,
            // «Hoy» lee el fichero del día: un historial propio va además, no en su lugar.
            HistorySink = custom?.HistorySink is { } theirs ? sp.GetRequiredService<HistoryFile>().With(theirs) : null,
        };
        return CopyEngine.Create(EngineOptionsFor(settings, sessions), engineServices);
    }

    private static EngineOptions EngineOptionsFor(Settings settings, Sessions sessions) => settings.ApplyCopy(new EngineOptions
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
    });
}
