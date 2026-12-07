using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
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
            if (targets.GetArrayLength() > 0) { target = targets[0]; break; }
            await Task.Delay(200, Ct);
        }

        Assert.Equal(JsonValueKind.Object, target.ValueKind);
        var devices = await host.Http.GetFromJsonAsync<JsonElement>("/api/devices", Ct);
        var memory = devices.EnumerateArray().Single(d => d.GetProperty("id").GetString() == "fake-memoria");
        Assert.Equal("memory", memory.GetProperty("kind").GetString());
        Assert.Equal("MEMORIA", memory.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Number, memory.GetProperty("targetId").ValueKind);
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
