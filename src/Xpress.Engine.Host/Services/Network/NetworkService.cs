using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Xpress.Engine.Host.Services.Network;

/// <summary>Lo que se manda al emparejar: quién soy, cómo me llamas y la prueba de que sé tu código.</summary>
public sealed record PairRequest(Guid Id, string Name, int Port, string CertificateHash, string Token, string Proof);

/// <summary>La respuesta: quién soy y con qué token me llamas.</summary>
public sealed record PairResponse(Guid Id, string Name, string Token);

/// <summary>Este equipo y lo que hay alrededor, para la interfaz.</summary>
public sealed record NetworkStatus(bool Enabled, NetworkSelf? Self, NetworkCode? Code, IReadOnlyList<FoundPeer> Found, IReadOnlyList<NetworkPeer> Peers);

public sealed record NetworkSelf(Guid Id, string Name, int Port, IReadOnlyList<string> Addresses);

public sealed record NetworkCode(string Code, DateTimeOffset Expires);

public sealed record NetworkPeer(Guid Id, string Name, string Address, int Port, bool Online, string? Error, int Devices, DateTime? CheckedUtc)
{
    /// <summary>Lo que ese equipo está copiando (o acaba de copiar) a los discos de este.</summary>
    public IReadOnlyList<NetworkIncoming> Incoming { get; init; } = [];
}

/// <summary>
/// Emparejar, quitar y contar cómo está la red. Emparejar es mutuo: el que teclea el código le da
/// al otro un token para llamarle y recibe el suyo; desde entonces cada uno ve los discos del otro.
/// </summary>
public sealed class NetworkService(
    XpressNetworkOptions options, PeerStore store, PairingCode code, PeerDiscovery discovery,
    RemoteDeviceProvider remote, EventFeed feed, IServer server, AgentFiles files)
{
    private int _port;

    public PeerIdentity Me => options.Identity;

    /// <summary>El puerto en el que escucha de verdad (puede ser uno libre, en las pruebas).</summary>
    public int AgentPort
    {
        get
        {
            if (_port != 0) return _port;
            var https = server.Features.Get<IServerAddressesFeature>()?.Addresses
                .FirstOrDefault(a => a.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
            if (https is not null && Uri.TryCreate(https.Replace("[::]", "localhost", StringComparison.Ordinal).Replace("0.0.0.0", "localhost", StringComparison.Ordinal), UriKind.Absolute, out var uri))
                _port = uri.Port;
            return _port != 0 ? _port : options.AgentPort;
        }
    }

    public void StartDiscovery()
    {
        if (options.DiscoveryPort is { } port) discovery.Start(port, Me, () => AgentPort);
    }

    public NetworkStatus Status()
    {
        var peers = store.All;
        var current = code.Current;
        return new NetworkStatus(true,
            new NetworkSelf(Me.Id, Me.Name, AgentPort, XpressNetworkOptions.LocalAddresses()),
            current is { } c ? new NetworkCode(c.Code, c.Expires) : null,
            [.. discovery.List().Where(f => peers.All(p => p.Id != f.Id))],
            [.. peers.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(p =>
                remote.StateOf(p.Id) is { } s
                    ? new NetworkPeer(p.Id, p.Name, p.Address, p.Port, s.Online, s.Error, s.Devices, s.CheckedUtc) { Incoming = files.Incoming(p.Id) }
                    : new NetworkPeer(p.Id, p.Name, p.Address, p.Port, false, null, 0, null) { Incoming = files.Incoming(p.Id) })]);
    }

    public NetworkCode CreateCode()
    {
        var (value, expires) = code.Create();
        feed.Note("Red: código para emparejar creado (vale 5 minutos)", "acc");
        return new NetworkCode(value, expires);
    }

    /// <summary>¿Quién está en esa IP? Si es una app, sale en la lista para emparejarla.</summary>
    public async Task<FoundPeer> ProbeAsync(string address, int? port, CancellationToken ct)
    {
        var at = port ?? options.AgentPort;
        using var http = PeerHttp.Create(null, options.RequestTimeout);
        var hello = await http.GetFromJsonAsync<Hello>(PeerHttp.Url(address, at, "/agent/hello"), ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("No es una app de Xpress Copy.");
        if (hello.App != "xpress-copy") throw new InvalidOperationException("No es una app de Xpress Copy.");
        if (hello.Id == Me.Id) throw new InvalidOperationException("Es este mismo equipo.");
        var found = new FoundPeer(hello.Id, hello.Name, address, at, true, DateTime.UtcNow);
        discovery.Add(found);
        return found;
    }

    /// <summary>Empareja con el equipo de esa IP usando el código que enseña su pantalla.</summary>
    public async Task<Peer> PairAsync(string address, int? port, string pairingCode, CancellationToken ct)
    {
        var at = port ?? options.AgentPort;
        string? seen = null;
        using var http = PeerHttp.Create(null, options.RequestTimeout, h => seen ??= h);
        var hello = await http.GetFromJsonAsync<Hello>(PeerHttp.Url(address, at, "/agent/hello"), ct).ConfigureAwait(false);
        if (hello is null || hello.App != "xpress-copy" || seen is null) throw new InvalidOperationException("No es una app de Xpress Copy.");
        if (hello.Id == Me.Id) throw new InvalidOperationException("Es este mismo equipo.");

        var tokenForThem = PeerStore.NewToken();
        var request = new PairRequest(Me.Id, Me.Name, AgentPort, Me.CertificateHash, tokenForThem, PairingCode.Proof(pairingCode, seen, Me.Id));
        using var response = await http.PostAsJsonAsync(PeerHttp.Url(address, at, "/agent/pair"), request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("El código no es correcto o ya caducó: pide otro en el otro equipo.");
        var answer = await response.Content.ReadFromJsonAsync<PairResponse>(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("El otro equipo no respondió bien.");

        var peer = new Peer(answer.Id, answer.Name, address, at, seen, answer.Token, PeerStore.TokenHash(tokenForThem));
        store.Save(peer);
        remote.Refresh(peer.Id);
        feed.Note($"Red: emparejado con {peer.Name} ({address})", "acc");
        return peer;
    }

    /// <summary>El otro lado de <see cref="PairAsync"/>: null si la prueba no vale.</summary>
    public PairResponse? AcceptPair(PairRequest request, string address)
    {
        if (request.Id == Me.Id || request.Id == Guid.Empty || string.IsNullOrWhiteSpace(request.Token)) return null;
        if (!code.TryUse(request.Proof, Me.CertificateHash, request.Id))
        {
            feed.Note($"Red: intento de emparejar con un código que no vale desde {address}", "warn");
            return null;
        }
        var token = PeerStore.NewToken();
        store.Save(new Peer(request.Id, request.Name, address, request.Port, request.CertificateHash, request.Token, PeerStore.TokenHash(token)));
        remote.Refresh(request.Id);
        feed.Note($"Red: {request.Name} ({address}) se emparejó con este equipo", "acc");
        return new PairResponse(Me.Id, Me.Name, token);
    }

    /// <summary>El equipo emparejado que hace esta petición, o null.</summary>
    public Peer? Authenticate(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal)) return null;
        var peer = store.ByToken(header["Bearer ".Length..].Trim());
        if (peer is not null && context.Connection.RemoteIpAddress is { } ip)
            store.Seen(peer.Id, (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString());
        return peer;
    }

    /// <summary>Lo quita aquí y se lo dice al otro (si responde; si no, al llamarnos verá que ya no vale).</summary>
    public async Task<bool> UnpairAsync(Guid id, CancellationToken ct)
    {
        var peer = store.Find(id);
        if (peer is null) return false;
        try
        {
            using var http = PeerHttp.Create(peer.CertificateHash, TimeSpan.FromSeconds(2), token: peer.Token);
            using var _ = await http.DeleteAsync(PeerHttp.Url(peer.Address, peer.Port, "/agent/pair"), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            feed.Note($"Red: {peer.Name} no respondió al quitarlo; se quita solo aquí", "warn");
        }
        store.Remove(id);
        feed.Note($"Red: {peer.Name} quitado", "acc");
        return true;
    }

    /// <summary>El otro equipo nos quitó.</summary>
    public void Forget(Peer peer)
    {
        store.Remove(peer.Id);
        feed.Note($"Red: {peer.Name} quitó el emparejamiento", "warn");
    }

    internal sealed record Hello(string App, Guid Id, string Name);
}
