using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xpress.Engine.Copy;
using Xpress.Engine.Devices;
using Xpress.Engine.Host.Endpoints;
using Xpress.Engine.Host.Hosting;
using Xpress.Engine.Host.Services.Network;

namespace Xpress.Engine.Host.Tests;

/// <summary>
/// Dos apps de verdad en el mismo equipo, cada una con su puerto local, su puerto TLS para equipos y
/// sus datos en una carpeta temporal: se emparejan y se ven los discos (falsos) por la red.
/// </summary>
[Collection("host")]
public sealed class NetworkTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Paired_apps_see_each_others_devices()
    {
        await using var a = await Node.Start("PC-A", "DATOS");
        await using var b = await Node.Start("MAC-B", "FOTOS");

        var code = await a.Code();
        var pair = await b.Http.PostAsJsonAsync("/api/network/pair", new { address = "127.0.0.1", port = a.AgentPort, code }, Ct);
        Assert.Equal(HttpStatusCode.OK, pair.StatusCode);

        Assert.Equal("PC-A", Assert.Single((await b.Status()).Peers).Name);
        Assert.Equal("MAC-B", Assert.Single((await a.Status()).Peers).Name);
        Assert.Null((await a.Status()).Code);   // el código se gastó

        // Cada uno ve el disco del otro, con el nombre del equipo; nunca los que el otro ve de terceros.
        var fromA = await b.WaitForDevice("DATOS · PC-A");
        Assert.Equal("external", fromA.GetProperty("kind").GetString());
        await a.WaitForDevice("FOTOS · MAC-B");
        var names = (await a.Devices()).Select(d => d.GetProperty("name").GetString()).ToList();
        Assert.DoesNotContain(names, n => n!.Contains("PC-A", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_disk_hidden_on_its_computer_never_reaches_the_other()
    {
        await using var a = await Node.Start("PC-A", "DATOS");
        await using var b = await Node.Start("MAC-B", "FOTOS");
        await b.Pair(a);
        await b.WaitForDevice("DATOS · PC-A");

        // Se oculta en su equipo: deja de llegar al otro, y el otro ya no puede escribir en él.
        var hide = await a.Http.PostAsJsonAsync("/api/devices/visible", new { ids = new[] { "DATOS" }, visible = false }, Ct);
        Assert.Equal(HttpStatusCode.OK, hide.StatusCode);
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while ((await b.Devices()).Any(d => d.GetProperty("name").GetString() == "DATOS · PC-A"))
        {
            Assert.True(DateTime.UtcNow < deadline, "El disco oculto sigue llegando al otro equipo.");
            await Task.Delay(50, Ct);
        }
        var peer = Assert.Single((await b.Status()).Peers);
        var driver = b.Services.GetRequiredService<RemoteDeviceProvider>();
        Assert.Null(driver.DriverFor(RemoteDeviceProvider.RootOf(peer.Id, "DATOS")));
        Assert.Null(a.Services.GetRequiredService<AgentFiles>().Driver("DATOS"));   // el agente tampoco escribe en él

        // Visible otra vez: vuelve.
        var show = await a.Http.PostAsJsonAsync("/api/devices/visible", new { ids = new[] { "DATOS" }, visible = true }, Ct);
        Assert.Equal(HttpStatusCode.OK, show.StatusCode);
        await b.WaitForDevice("DATOS · PC-A");
    }

    [Fact]
    public async Task A_disk_of_a_computer_that_goes_away_is_disconnected_and_keeps_its_name()
    {
        var a = await Node.Start("PC-A", "DATOS");
        await using var b = await Node.Start("MAC-B", "FOTOS");
        try
        {
            await b.Pair(a);
            await b.WaitForTarget(t => t.GetProperty("name").GetString() == "DATOS · PC-A" && t.GetProperty("isConnected").GetBoolean());
        }
        finally
        {
            await a.DisposeAsync();   // se cierra la app del otro equipo
        }
        // Como un disco desenchufado: desconectado (sin gastar reintentos) y, sin trabajo, fuera de Destinos.
        var engine = b.Services.GetRequiredService<CopyEngine>();
        var target = engine.Targets.Single(t => t.Root.Contains("xpress-remote", StringComparison.Ordinal));
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (target.IsConnected)
        {
            Assert.True(DateTime.UtcNow < deadline, "El disco del otro equipo sigue como conectado.");
            await Task.Delay(100, Ct);
        }
        var snapshot = await b.Http.GetFromJsonAsync<JsonElement>("/api/snapshot", Ct);
        Assert.DoesNotContain(snapshot.GetProperty("targets").EnumerateArray(), t => t.GetProperty("root").GetString()!.Contains("xpress-remote", StringComparison.Ordinal));
        // Con su nombre, no con la clave interna.
        var catalog = b.Services.GetRequiredService<Xpress.Engine.Host.Services.DeviceCatalog>();
        Assert.Equal("DATOS · PC-A", catalog.TargetName(engine.GetSnapshot().Targets.Single(t => t.Id == target.Id)));
    }

    [Fact]
    public async Task Files_are_copied_byte_by_byte_to_a_disk_of_another_computer()
    {
        await using var a = await Node.Start("PC-A", "DATOS");
        await using var b = await Node.Start("MAC-B", "FOTOS");
        await b.Pair(a);

        // Visible desde el principio: se engancha solo como destino.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        int? targetId = null;
        while (targetId is null && DateTime.UtcNow < deadline)
        {
            var remote = (await b.Devices()).FirstOrDefault(d => d.GetProperty("name").GetString() == "DATOS · PC-A");
            if (remote.ValueKind != JsonValueKind.Undefined && remote.TryGetProperty("targetId", out var id)) targetId = id.GetInt32();
            else await Task.Delay(50, Ct);
        }
        Assert.NotNull(targetId);

        var source = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "xnet-src", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var files = new Dictionary<string, byte[]>
            {
                ["uno.bin"] = [42],
                [Path.Combine("sub", "medio.bin")] = RandomNumberGenerator.GetBytes(3 << 20),
                [Path.Combine("sub", "otra", "grande.bin")] = RandomNumberGenerator.GetBytes(9 << 20),   // más de un trozo
            };
            foreach (var (name, data) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(source, name))!);
                await File.WriteAllBytesAsync(Path.Combine(source, name), data, Ct);
            }

            var engine = b.Services.GetRequiredService<CopyEngine>();
            var target = engine.Targets.Single(t => t.Id == targetId.Value);
            var job = engine.Copy(new[] { source }, new[] { target });
            var result = await job.Completion.WaitAsync(TimeSpan.FromSeconds(60), Ct);
            Assert.Equal(files.Count, result.Completed);

            var copied = Directory.GetFiles(a.DeviceRoot, "*", SearchOption.AllDirectories)
                .Where(f => Path.GetFileName(f) != ".xpress-session").ToList();
            Assert.DoesNotContain(copied, f => f.EndsWith(".xpart", StringComparison.Ordinal));
            foreach (var (name, data) in files)
            {
                var file = Assert.Single(copied, f => f.EndsWith(Path.DirectorySeparatorChar + name, StringComparison.Ordinal));
                Assert.Equal(data, await File.ReadAllBytesAsync(file, Ct));
            }

            // El equipo que recibe lo ve: quién le copia, a qué disco y cuánto.
            var incoming = Assert.Single(Assert.Single((await a.Status()).Peers).Incoming);
            Assert.Equal(("DATOS", files.Count), (incoming.DeviceName, incoming.Files));
            Assert.Equal(files.Values.Sum(f => (long)f.Length), incoming.Bytes);

            // El explorador entra en el disco del otro equipo: mirar, carpeta nueva, renombrar y borrar.
            var folder = Path.GetFileName(source);
            var root = await b.Http.GetFromJsonAsync<JsonElement>($"/api/targets/{targetId}/browse", Ct);
            var entry = Assert.Single(root.GetProperty("entries").EnumerateArray());
            Assert.Equal(folder, entry.GetProperty("name").GetString());
            Assert.True(root.GetProperty("total").GetInt64() > 0);
            var inside = await b.Http.GetFromJsonAsync<JsonElement>($"/api/targets/{targetId}/browse?path={folder}", Ct);
            Assert.Contains(inside.GetProperty("entries").EnumerateArray(), e => e.GetProperty("name").GetString() == "uno.bin" && e.GetProperty("state").GetString() == "delivered");
            var created = await b.Http.PostAsJsonAsync($"/api/targets/{targetId}/folder", new { path = folder, name = "Nueva" }, Ct);
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            Assert.True(Directory.Exists(Path.Combine(a.DeviceRoot, folder, "Nueva")));
            var renamed = await b.Http.PostAsJsonAsync($"/api/targets/{targetId}/rename", new { path = Path.Combine(folder, "uno.bin"), name = "dos.bin" }, Ct);
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
            Assert.True(File.Exists(Path.Combine(a.DeviceRoot, folder, "dos.bin")));
            var deleted = await b.Http.PostAsJsonAsync($"/api/targets/{targetId}/delete", new { paths = new[] { folder } }, Ct);
            Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
            Assert.False(Directory.Exists(Path.Combine(a.DeviceRoot, folder)));
        }
        finally
        {
            Directory.Delete(source, recursive: true);
        }
    }

    [Fact]
    public async Task A_wrong_code_is_refused_and_five_failures_burn_the_code()
    {
        await using var a = await Node.Start("PC-A", "DATOS");
        await using var b = await Node.Start("MAC-B", "FOTOS");
        var code = await a.Code();

        for (var i = 0; i < PairingCode.MaxAttempts; i++)
        {
            var wrong = await b.Http.PostAsJsonAsync("/api/network/pair", new { address = "127.0.0.1", port = a.AgentPort, code = "ZZZZ-ZZZZ" }, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        }
        var right = await b.Http.PostAsJsonAsync("/api/network/pair", new { address = "127.0.0.1", port = a.AgentPort, code }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, right.StatusCode);
        Assert.Empty((await a.Status()).Peers);
        Assert.Empty((await b.Status()).Peers);
    }

    [Fact]
    public async Task An_expired_code_is_refused()
    {
        await using var a = await Node.Start("PC-A", "DATOS", codeLifetime: TimeSpan.FromMilliseconds(200));
        await using var b = await Node.Start("MAC-B", "FOTOS");
        var code = await a.Code();
        await Task.Delay(400, Ct);

        var pair = await b.Http.PostAsJsonAsync("/api/network/pair", new { address = "127.0.0.1", port = a.AgentPort, code }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, pair.StatusCode);
        Assert.Empty((await b.Status()).Peers);
    }

    [Fact]
    public async Task A_changed_certificate_is_not_trusted()
    {
        await using var a = await Node.Start("PC-A", "DATOS");
        await using var b = await Node.Start("MAC-B", "FOTOS");
        await b.Pair(a);
        await b.WaitForDevice("DATOS · PC-A");

        // Como si PC-A fuera otro equipo con su IP: la huella guardada ya no coincide.
        var store = b.Services.GetRequiredService<PeerStore>();
        var peer = Assert.Single(store.All);
        store.Save(peer with { CertificateHash = new string('0', 64) });

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        NetworkPeer state;
        do
        {
            _ = await b.Devices();
            state = Assert.Single((await b.Status()).Peers);
            if (state.Error is not null) break;
            await Task.Delay(50, Ct);
        } while (DateTime.UtcNow < deadline);

        Assert.False(state.Online);
        Assert.Contains("certificado", state.Error);
        Assert.DoesNotContain(await b.Devices(), d => d.GetProperty("name").GetString() == "DATOS · PC-A");
    }

    [Fact]
    public async Task Unpairing_removes_it_on_both_sides()
    {
        await using var a = await Node.Start("PC-A", "DATOS");
        await using var b = await Node.Start("MAC-B", "FOTOS");
        await b.Pair(a);
        var id = Assert.Single((await b.Status()).Peers).Id;

        var removed = await b.Http.DeleteAsync($"/api/network/peers/{id}", Ct);

        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Empty((await b.Status()).Peers);
        Assert.Empty((await a.Status()).Peers);
    }

    [Fact]
    public async Task The_network_port_only_serves_agent_and_the_local_port_never_does()
    {
        await using var a = await Node.Start("PC-A", "DATOS");
        using var tls = new HttpClient(new SocketsHttpHandler
        {
            SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
        });

        var api = await tls.GetAsync($"https://127.0.0.1:{a.AgentPort}/api/health", Ct);
        var devices = await tls.GetAsync($"https://127.0.0.1:{a.AgentPort}/agent/devices", Ct);
        var hello = await tls.GetAsync($"https://127.0.0.1:{a.AgentPort}/agent/hello", Ct);
        var localAgent = await a.Http.GetAsync("/agent/hello", Ct);

        Assert.Equal(HttpStatusCode.NotFound, api.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, devices.StatusCode);   // sin emparejar no se ve nada
        Assert.Equal(HttpStatusCode.OK, hello.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, localAgent.StatusCode);
    }

    [Fact]
    public async Task The_device_list_never_waits_for_a_peer_that_hangs()
    {
        await using var b = await Node.Start("MAC-B", "FOTOS");
        // Acepta la conexión y nunca contesta (ni el saludo TLS).
        using var hung = new TcpListener(IPAddress.Loopback, 0);
        hung.Start();
        var port = ((IPEndPoint)hung.LocalEndpoint).Port;
        b.Services.GetRequiredService<PeerStore>().Save(new Peer(Guid.NewGuid(), "COLGADO", "127.0.0.1", port, new string('A', 64), "t", "h"));

        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 5; i++) _ = await b.Devices();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"La lista tardó {watch.Elapsed}");
    }

    [Fact]
    public async Task From_one_computer_you_see_and_pause_the_destinations_of_the_other()
    {
        await using var a = await Node.Start("PC-A", "DATOS");
        await using var b = await Node.Start("MAC-B", "FOTOS");
        await b.Pair(a);
        var peer = (await b.Status()).Peers.Single().Id;
        // Emparejar es mutuo: A también tiene el disco de B; ese no sale en su pantalla vista desde B.
        await a.WaitForTarget(t => t.GetProperty("name").GetString() == "FOTOS · MAC-B");

        var screen = await b.Http.GetFromJsonAsync<JsonElement>($"/api/peers/{peer}/snapshot", Ct);
        var targets = screen.GetProperty("targets").EnumerateArray().ToList();
        var datos = Assert.Single(targets);
        Assert.Equal("DATOS", datos.GetProperty("name").GetString());

        var id = datos.GetProperty("id").GetInt32();
        var pause = await b.Http.PostAsync($"/api/peers/{peer}/targets/{id}/pause", null, Ct);
        Assert.Equal(HttpStatusCode.OK, pause.StatusCode);
        Assert.True(a.Services.GetRequiredService<CopyEngine>().Targets.Single(t => t.Id == id).IsPaused);
        var notes = await a.Http.GetFromJsonAsync<List<JsonElement>>("/api/events", Ct);
        Assert.Contains(notes!, n => n.GetProperty("text").GetString() == "MAC-B pausó DATOS");

        var resume = await b.Http.PostAsync($"/api/peers/{peer}/targets/{id}/resume", null, Ct);
        Assert.Equal(HttpStatusCode.OK, resume.StatusCode);
        Assert.False(a.Services.GetRequiredService<CopyEngine>().Targets.Single(t => t.Id == id).IsPaused);

        // Ni abrir en el Finder del otro, ni tocar el disco de B que A tiene: eso se maneja en B.
        var open = await b.Http.PostAsync($"/api/peers/{peer}/targets/{id}/open", null, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, open.StatusCode);
        var remote = a.Services.GetRequiredService<CopyEngine>().Targets.Single(t => t.Root.Contains("xpress-remote", StringComparison.Ordinal));
        var foreign = await b.Http.PostAsync($"/api/peers/{peer}/targets/{remote.Id}/pause", null, Ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.False(remote.IsPaused);
    }

    [Fact]
    public async Task The_screen_of_another_computer_needs_pairing_and_the_right_port()
    {
        await using var a = await Node.Start("PC-A", "DATOS");
        using var tls = new HttpClient(new SocketsHttpHandler
        {
            SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
        });

        var stranger = await tls.GetAsync($"https://127.0.0.1:{a.AgentPort}/agent/v1/snapshot", Ct);
        var strangerPause = await tls.PostAsync($"https://127.0.0.1:{a.AgentPort}/agent/v1/pause", null, Ct);
        var relayOverTls = await tls.GetAsync($"https://127.0.0.1:{a.AgentPort}/api/peers/{Guid.NewGuid()}/snapshot", Ct);
        var agentOverLocal = await a.Http.GetAsync("/agent/v1/snapshot", Ct);
        var unknown = await a.Http.GetAsync($"/api/peers/{Guid.NewGuid()}/snapshot", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, stranger.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, strangerPause.StatusCode);
        Assert.False(a.Services.GetRequiredService<CopyEngine>().IsPaused);
        Assert.Equal(HttpStatusCode.NotFound, relayOverTls.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, agentOverLocal.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task The_screen_of_a_computer_that_is_off_answers_at_once()
    {
        var a = await Node.Start("PC-A", "DATOS");
        await using var b = await Node.Start("MAC-B", "FOTOS");
        Guid peer;
        try
        {
            await b.Pair(a);
            peer = (await b.Status()).Peers.Single().Id;
        }
        finally
        {
            await a.DisposeAsync();
        }

        var watch = Stopwatch.StartNew();
        var screen = await b.Http.GetAsync($"/api/peers/{peer}/snapshot", Ct);

        Assert.Equal(HttpStatusCode.BadGateway, screen.StatusCode);
        Assert.Contains("PC-A", (await screen.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"Tardó {watch.Elapsed}");
    }

    /// <summary>Una app con red, en puertos libres.</summary>
    private sealed class Node : IAsyncDisposable
    {
        private readonly string _dir;
        private readonly WebApplication _app;

        private Node(string dir, WebApplication app, int agentPort)
        {
            _dir = dir;
            _app = app;
            AgentPort = agentPort;
            Http = new HttpClient { BaseAddress = new Uri(app.Urls.First(u => u.StartsWith("http://", StringComparison.Ordinal))) };
        }

        public HttpClient Http { get; }
        public int AgentPort { get; }
        public string DeviceRoot { get; private init; } = "";
        public IServiceProvider Services => _app.Services;

        public static async Task<Node> Start(string name, string device, TimeSpan? codeLifetime = null)
        {
            var dir = Path.Combine(Path.GetTempPath(), "xnet-tests", Guid.NewGuid().ToString("N"));
            var root = Directory.CreateDirectory(Path.Combine(dir, device)).FullName;
            Environment.SetEnvironmentVariable("XPRESS_ENGINE_SETTINGS", Path.Combine(dir, "settings.json"));
            var devices = new FakeProvider();
            devices.Add(new DeviceInfo(device, root, device, DeviceKind.External, DeviceBus.Usb, false, false, "APFS",
                100L << 30, 50L << 30, null, DeviceIdentity.Empty));
            var network = new XpressNetworkOptions
            {
                AgentPort = 0,
                DiscoveryPort = null,
                DataDir = Path.Combine(dir, "network"),
                Name = name,
                CodeLifetime = codeLifetime ?? TimeSpan.FromMinutes(5),
                RefreshInterval = TimeSpan.FromMilliseconds(200),
                RequestTimeout = TimeSpan.FromSeconds(2),
            };

            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.ConfigureKestrel(k =>
            {
                k.Listen(IPAddress.Loopback, 0);
                k.ListenForPeers(network);
            });
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Services.AddXpressEngine(o =>
            {
                o.Devices = devices;
                o.Network = network;
            });
            var app = builder.Build();
            await app.StartEngineAsync();
            app.MapXpressEngine();
            app.StopEngineOnShutdown();
            await app.StartAsync();
            var https = app.Urls.First(u => u.StartsWith("https://", StringComparison.Ordinal));
            return new Node(dir, app, new Uri(https.Replace("[::]", "localhost", StringComparison.Ordinal).Replace("0.0.0.0", "localhost", StringComparison.Ordinal)).Port)
            {
                DeviceRoot = root,
            };
        }

        public async Task<string> Code()
        {
            var response = await Http.PostAsync("/api/network/code", null, Ct);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<NetworkStatus>(Ct))!.Code!.Code;
        }

        public async Task Pair(Node other)
        {
            var code = await other.Code();
            var response = await Http.PostAsJsonAsync("/api/network/pair", new { address = "127.0.0.1", port = other.AgentPort, code }, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        public async Task<NetworkStatus> Status() => (await Http.GetFromJsonAsync<NetworkStatus>("/api/network", Ct))!;

        public async Task<List<JsonElement>> Devices() => (await Http.GetFromJsonAsync<List<JsonElement>>("/api/devices", Ct))!;

        public async Task<JsonElement> WaitForTarget(Func<JsonElement, bool> match)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (true)
            {
                var snapshot = await Http.GetFromJsonAsync<JsonElement>("/api/snapshot", Ct);
                foreach (var t in snapshot.GetProperty("targets").EnumerateArray())
                    if (t.GetProperty("root").GetString()!.Contains("xpress-remote", StringComparison.Ordinal) && match(t)) return t;
                Assert.True(DateTime.UtcNow < deadline, "El destino del otro equipo no llegó al estado esperado.");
                await Task.Delay(100, Ct);
            }
        }

        public async Task<JsonElement> WaitForDevice(string name)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                var found = (await Devices()).FirstOrDefault(d => d.GetProperty("name").GetString() == name);
                if (found.ValueKind != JsonValueKind.Undefined) return found;
                await Task.Delay(50, Ct);
            }
            throw new Xunit.Sdk.XunitException($"No apareció «{name}»");
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
            Environment.SetEnvironmentVariable("XPRESS_ENGINE_SETTINGS", null);
            try { Directory.Delete(_dir, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temporal: el SO la limpiará */ }
        }
    }
}
