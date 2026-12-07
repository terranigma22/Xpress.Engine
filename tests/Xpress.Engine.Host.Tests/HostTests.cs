using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xpress.Engine.Copy;
using Xpress.Engine.Devices;
using Xpress.Engine.Host.Endpoints;
using Xpress.Engine.Host.Hosting;

namespace Xpress.Engine.Host.Tests;

/// <summary>
/// El host de verdad, en Kestrel en un puerto libre, con sus datos en una carpeta temporal y un
/// proveedor de dispositivos falso: nunca ve los discos del equipo ni sus ajustes.
/// </summary>
public sealed class HostFixture : IAsyncLifetime
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "xhost-tests", Guid.NewGuid().ToString("N"));
    private WebApplication? _app;

    public FakeProvider Devices { get; } = new();
    public HttpClient Http { get; } = new();
    public string DeviceRoot => Path.Combine(_dataDir, "memoria");
    public string DataDir => _dataDir;
    public IServiceProvider Services => _app!.Services;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(DeviceRoot);
        // Los ajustes (y con ellos el diario, el historial y el registro) van a la carpeta temporal.
        Environment.SetEnvironmentVariable("XPRESS_ENGINE_SETTINGS", Path.Combine(_dataDir, "settings.json"));

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddXpressEngine(o => o.Devices = Devices);
        _app = builder.Build();
        _app.UseCors();
        await _app.StartEngineAsync();
        _app.MapXpressEngine();
        _app.StopEngineOnShutdown();
        await _app.StartAsync();
        Http.BaseAddress = new Uri(_app.Urls.First());
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
        Environment.SetEnvironmentVariable("XPRESS_ENGINE_SETTINGS", null);
        try { Directory.Delete(_dataDir, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temporal: el SO la limpiará */ }
    }
}

public sealed class HostTests(HostFixture host) : IClassFixture<HostFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Health_reports_a_healthy_engine()
    {
        var health = await host.Http.GetFromJsonAsync<JsonElement>("/api/health", Ct);

        Assert.True(health.GetProperty("ok").GetBoolean());
        Assert.Equal("Healthy", health.GetProperty("engine").GetProperty("state").GetString());
    }

    [Fact]
    public async Task Snapshot_has_the_shape_the_ui_reads()
    {
        var snapshot = await host.Http.GetFromJsonAsync<JsonElement>("/api/snapshot", Ct);

        foreach (var name in new[] { "targets", "readers", "health", "memoryPreset", "paused", "startedAt" })
            Assert.True(snapshot.TryGetProperty(name, out _), $"falta {name}");
    }

    [Fact]
    public async Task Settings_have_the_documented_defaults_and_reject_unknown_values()
    {
        var settings = await host.Http.GetFromJsonAsync<JsonElement>("/api/settings", Ct);
        Assert.Equal("preserve", settings.GetProperty("diskStructure").GetString());
        Assert.Equal("keepFolder", settings.GetProperty("memoryStructure").GetString());
        Assert.Equal("customFolder", settings.GetProperty("cellStructure").GetString());

        var response = await host.Http.PostAsJsonAsync("/api/settings", new { diskStructure = "nada" }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("Estructura desconocida: nada", error.GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_device_that_appears_is_attached_as_a_target()
    {
        host.Devices.Add(new DeviceInfo("fake-memoria", host.DeviceRoot, "MEMORIA", DeviceKind.Memory, DeviceBus.Usb,
            true, false, "exFAT", 32L * 1024 * 1024 * 1024, 16L * 1024 * 1024 * 1024, null, DeviceIdentity.Empty));

        // El auto-enganche revisa cada 1,5 s.
        JsonElement target = default;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            var snapshot = await host.Http.GetFromJsonAsync<JsonElement>("/api/snapshot", Ct);
            var targets = snapshot.GetProperty("targets");
            // Otros tests pueden añadir destinos propios: se busca el de este dispositivo.
            var mine = targets.EnumerateArray().Where(t => t.ToString().Contains("MEMORIA", StringComparison.Ordinal)).ToList();
            if (mine.Count > 0) { target = mine[0]; break; }
            await Task.Delay(200, Ct);
        }

        Assert.Equal(JsonValueKind.Object, target.ValueKind);
        var devices = await host.Http.GetFromJsonAsync<JsonElement>("/api/devices", Ct);
        var memory = devices.EnumerateArray().Single(d => d.GetProperty("id").GetString() == "fake-memoria");
        Assert.Equal("memory", memory.GetProperty("kind").GetString());
        Assert.Equal("MEMORIA", memory.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Number, memory.GetProperty("targetId").ValueKind);
    }

    [Fact]
    public void A_move_request_resolves_to_the_engine_move_options()
    {
        // Solo se resuelve: no se lanza ninguna copia.
        var engine = host.Services.GetRequiredService<CopyEngine>();
        var resolver = host.Services.GetRequiredService<Services.CopyRequestResolver>();
        var root = Path.Combine(host.DataDir, "destino-mover");
        Directory.CreateDirectory(root);
        var target = engine.AddTarget(root);
        var source = Path.Combine(host.DataDir, "origen.txt");

        var copy = resolver.Resolve(new Models.CopyRequest([source], [target.Id], null), out var error);
        Assert.Null(error);
        Assert.Null(copy!.Options.Move);

        copy = resolver.Resolve(new Models.CopyRequest([source], [target.Id], null, Move: "delete"), out error);
        Assert.Null(error);
        Assert.Equal(SourceRemoval.Delete, copy!.Options.Move!.Removal);
        Assert.True(copy.Options.Move.RemoveEmptyFolders);

        copy = resolver.Resolve(new Models.CopyRequest([source], [target.Id], null, Move: "recycle"), out error);
        Assert.Null(error);
        Assert.Equal(SourceRemoval.Recycle, copy!.Options.Move!.Removal);

        Assert.Null(resolver.Resolve(new Models.CopyRequest([source], [target.Id], null, Move: "tirar"), out error));
        Assert.NotNull(error);
        Assert.Null(resolver.Resolve(new Models.CopyRequest([source], [target.Id], null, Mode: "mirror", Move: "delete"), out error));
        Assert.NotNull(error);
    }

    [Fact]
    public async Task The_log_file_is_written_in_batches_in_order_and_complete_on_flush_and_close()
    {
        var dir = Path.Combine(host.DataDir, "registro-lotes");
        var feed = new Services.EventFeed { LogDir = dir };
        // Desde varios hilos a la vez, como los eventos del engine y las notas del servidor.
        await Task.WhenAll(Enumerable.Range(0, 4).Select(t => Task.Run(() =>
        {
            for (var i = 0; i < 1000; i++) feed.Note($"hilo {t} línea {i}", "ok");
        }, TestContext.Current.CancellationToken)));
        await feed.FlushAsync();
        var file = feed.FileOf(DateOnly.FromDateTime(DateTime.Now))!;
        string[] Lines() { using var r = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); return r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries); }

        var lines = Lines();
        Assert.Equal(4000, lines.Length);
        // El mismo orden que en memoria: cada hilo, en el suyo.
        for (var t = 0; t < 4; t++)
            Assert.Equal(Enumerable.Range(0, 1000).Select(i => $"hilo {t} línea {i}"),
                lines.Where(l => l.Contains($"hilo {t} ")).Select(l => l[l.IndexOf("hilo", StringComparison.Ordinal)..]));

        feed.Note("última", "warn");
        await feed.DisposeAsync();
        Assert.EndsWith("última", Lines()[^1]);
        Assert.Equal(4001, Lines().Length);
    }

    [Fact]
    public async Task Deletes_on_the_same_target_queue_up_instead_of_being_refused()
    {
        // Como el Copier: un borrado no espera a que acabe el anterior para pedirse; se encola.
        var engine = host.Services.GetRequiredService<CopyEngine>();
        var deletes = host.Services.GetRequiredService<Services.DeleteService>();
        var root = Path.Combine(host.DataDir, "destino-borrar");
        foreach (var folder in new[] { "uno", "dos", "tres" })
        {
            Directory.CreateDirectory(Path.Combine(root, folder));
            for (var i = 0; i < 500; i++) File.WriteAllBytes(Path.Combine(root, folder, $"f{i}.bin"), [1]);
        }
        var target = engine.AddTarget(root);

        var outcomes = await Task.WhenAll(
            deletes.DeleteAsync(target, ["uno"]),
            deletes.DeleteAsync(target, ["dos"]),
            deletes.DeleteAsync(target, ["tres"]));

        Assert.All(outcomes, o => Assert.Null(o.Error));
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (Directory.EnumerateDirectories(root).Any() || deletes.StatusOf(target.Id) is not null)
        {
            Assert.True(DateTime.UtcNow < deadline, "Los borrados en cola no terminaron.");
            await Task.Delay(50, Ct);
        }
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
    }

    [Fact]
    public void The_host_plugs_the_system_recycle_bin()
    {
        // Sin papelera, mover a la papelera lanzaría al llamar a Copy; con ella, valida.
        var options = new XpressEngineHostOptions();
        Assert.NotNull(options.EngineServices?.RecycleBin);
    }
}

/// <summary>Proveedor de dispositivos falso: lista lo que el test le ponga (el host lo lee desde otro hilo).</summary>
public sealed class FakeProvider : IDeviceProvider
{
    private readonly Lock _sync = new();
    private readonly List<DeviceInfo> _devices = [];

    public void Add(DeviceInfo device)
    {
        lock (_sync) _devices.Add(device);
    }

    public IReadOnlyList<DeviceInfo> List()
    {
        lock (_sync) return [.. _devices];
    }
}
