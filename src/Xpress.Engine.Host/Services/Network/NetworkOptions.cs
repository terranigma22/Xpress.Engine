using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Xpress.Engine.Host.Services.Network;

/// <summary>
/// La app en otros equipos de la red: se encuentran, se emparejan con un código y cada una ve los
/// discos de la otra. Sin esto (<see cref="Hosting.XpressEngineHostOptions.Network"/> a null), el
/// host no abre nada a la red.
/// </summary>
public sealed class XpressNetworkOptions
{
    private PeerIdentity? _identity;

    /// <summary>Puerto TLS para los otros equipos (solo <c>/agent/…</c>). Por defecto, 5200.</summary>
    public int AgentPort { get; init; } = 5200;

    /// <summary>Puerto UDP en el que se anuncia y escucha anuncios; null, sin anuncios (solo alta por IP). Por defecto, 5201.</summary>
    public int? DiscoveryPort { get; init; } = 5201;

    /// <summary>Carpeta del id, el certificado y los equipos emparejados. Por defecto, <c>network</c> en la carpeta de datos.</summary>
    public string DataDir { get; init; } = Path.Combine(Settings.DataDir, "network");

    /// <summary>Nombre de este equipo para los demás. Por defecto, el del sistema.</summary>
    public string? Name { get; init; }

    /// <summary>Lo que dura un código de emparejamiento. Por defecto, 5 min.</summary>
    public TimeSpan CodeLifetime { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Cada cuánto se piden los discos de cada equipo emparejado. Por defecto, 5 s.</summary>
    public TimeSpan RefreshInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Lo que se espera a otro equipo en cada petición. Por defecto, 5 s.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>El id y el certificado de este equipo (se crean la primera vez).</summary>
    public PeerIdentity Identity => _identity ??= PeerIdentity.LoadOrCreate(DataDir, Name);

    /// <summary>Las IPv4 de este equipo en la red (sin la de bucle local).</summary>
    public static IReadOnlyList<string> LocalAddresses()
    {
        try
        {
            return [.. NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
                .Select(a => a.Address.ToString())
                .Distinct()];
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }
}

/// <summary>Cómo se abre el puerto para los otros equipos.</summary>
public static class NetworkListen
{
    /// <summary>Escucha en todas las interfaces, con TLS y el certificado propio, en <see cref="XpressNetworkOptions.AgentPort"/>.</summary>
    public static void ListenForPeers(this KestrelServerOptions kestrel, XpressNetworkOptions network) =>
        kestrel.ListenAnyIP(network.AgentPort, listen => listen.UseHttps(network.Identity.Certificate));
}
