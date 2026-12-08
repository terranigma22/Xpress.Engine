using System.Net;

namespace Xpress.Engine.Host.Services.Live;

/// <summary>
/// La página en vivo: una web de solo lectura, en un puerto propio, con cómo va la copia de cada
/// dispositivo, para que los clientes la miren desde el móvil. Sin esto
/// (<see cref="Hosting.XpressEngineHostOptions.Live"/> a null) no se puede encender.
/// </summary>
public sealed class XpressLiveOptions
{
    /// <summary>Puerto HTTP de la página. Por defecto, 5202. 0: uno libre (pruebas).</summary>
    public int Port { get; init; } = 5202;

    /// <summary>Dónde escucha. Por defecto, todas las interfaces (se ve en la red local).</summary>
    public IPAddress Address { get; init; } = IPAddress.Any;
}
