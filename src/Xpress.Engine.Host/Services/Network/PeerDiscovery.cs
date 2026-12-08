using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace Xpress.Engine.Host.Services.Network;

/// <summary>Un equipo con la app, visto en la red o añadido a mano por su IP.</summary>
public sealed record FoundPeer(Guid Id, string Name, string Address, int Port, bool Manual, DateTime SeenUtc);

/// <summary>
/// Se anuncia en la red local cada pocos segundos (UDP a la dirección de difusión de cada red) y
/// escucha los anuncios de los demás. Solo dice «aquí estoy, soy tal, mi puerto es este»: emparejar
/// y todo lo demás va por TLS. Un equipo que deja de anunciarse sale de la lista.
/// </summary>
public sealed class PeerDiscovery(EventFeed feed) : IDisposable
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Expiry = TimeSpan.FromSeconds(12);
    private const string App = "xpress-copy";

    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _sync = new();
    private readonly Dictionary<Guid, FoundPeer> _found = [];

    public IReadOnlyList<FoundPeer> List()
    {
        var now = DateTime.UtcNow;
        lock (_sync)
        {
            foreach (var old in _found.Values.Where(f => !f.Manual && now - f.SeenUtc > Expiry).ToList()) _found.Remove(old.Id);
            return [.. _found.Values.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
    }

    /// <summary>Uno añadido a mano (por su IP): se queda aunque no se anuncie.</summary>
    public void Add(FoundPeer peer)
    {
        lock (_sync) _found[peer.Id] = peer;
    }

    /// <summary>Empieza a anunciarse y a escuchar en <paramref name="port"/>.</summary>
    public void Start(int port, PeerIdentity me, Func<int> agentPort)
    {
        UdpClient udp;
        try
        {
            udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));
            udp.EnableBroadcast = true;
        }
        catch (SocketException e)
        {
            feed.Note($"Red: no se puede escuchar anuncios en el puerto {port} ({e.Message}). Añade los equipos por su IP.", "warn");
            return;
        }
        _ = Listen(udp, me.Id);
        _ = Announce(udp, port, me, agentPort);
    }

    private async Task Listen(UdpClient udp, Guid me)
    {
        while (!_stop.IsCancellationRequested)
        {
            UdpReceiveResult received;
            try { received = await udp.ReceiveAsync(_stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { continue; }   // un paquete que no llegó entero: el siguiente vale
            Beacon? beacon;
            try { beacon = JsonSerializer.Deserialize<Beacon>(received.Buffer); }
            catch (JsonException) { continue; }     // no es nuestro
            if (beacon is null || beacon.App != App || beacon.Id == me || beacon.Id == Guid.Empty) continue;
            var found = new FoundPeer(beacon.Id, beacon.Name, received.RemoteEndPoint.Address.ToString(), beacon.Port, false, DateTime.UtcNow);
            lock (_sync) _found[beacon.Id] = found;
        }
    }

    private async Task Announce(UdpClient udp, int port, PeerIdentity me, Func<int> agentPort)
    {
        while (!_stop.IsCancellationRequested)
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(new Beacon(App, 1, me.Id, me.Name, agentPort()));
            foreach (var address in Broadcasts())
            {
                try { await udp.SendAsync(payload, new IPEndPoint(address, port), _stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { /* esa red no deja difundir: las demás siguen */ }
            }
            try { await Task.Delay(Every, _stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
        udp.Dispose();
    }

    /// <summary>La difusión de cada red IPv4 activa, más la general.</summary>
    private static List<IPAddress> Broadcasts()
    {
        var result = new List<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.IPv4Mask is null) continue;
                    var ip = unicast.Address.GetAddressBytes();
                    var mask = unicast.IPv4Mask.GetAddressBytes();
                    var broadcast = new byte[4];
                    for (var i = 0; i < 4; i++) broadcast[i] = (byte)(ip[i] | ~mask[i]);
                    var address = new IPAddress(broadcast);
                    if (!result.Contains(address)) result.Add(address);
                }
            }
        }
        catch (NetworkInformationException) { /* sin la lista de interfaces, la general basta */ }
        return result;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }

    private sealed record Beacon(string App, int V, Guid Id, string Name, int Port);
}
