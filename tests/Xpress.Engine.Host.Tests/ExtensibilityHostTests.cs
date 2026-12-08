using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xpress.Engine.Copy;
using Xpress.Engine.Devices;
using Xpress.Engine.Host.Hosting;

namespace Xpress.Engine.Host.Tests;

/// <summary>
/// Un host con las piezas de un desarrollador: sus dispositivos sumados a los «del sistema», su
/// regla de qué se engancha, su configuración de destino y su propio historial.
/// </summary>
public sealed class CustomHostFixture : HostFixture
{
    public FakeProvider Mine { get; } = new();
    public RecordingHistory History { get; } = new();

    protected override void Configure(XpressEngineHostOptions o)
    {
        o.Devices = Devices;   // el «sistema» de la prueba (falso: nunca los discos del equipo)
        o.AddDevices(Mine)
            .ShouldAttach(d => d.Name != "IGNORADA")
            .ConfigureTarget((d, config) => config with { Read = Read.Isolated(), WriteMode = WriteMode.Buffered });
        // Sin papelera: el host pone la del sistema.
        o.EngineServices = new EngineServices { HistorySink = History };
    }
}

public sealed class RecordingHistory : IHistorySink
{
    public ConcurrentQueue<HistoryEntry> Entries { get; } = new();
    public void Write(HistoryEntry entry) => Entries.Enqueue(entry);
}

[Collection("host")]
public sealed class ExtensibilityHostTests(CustomHostFixture host) : IClassFixture<CustomHostFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DeviceInfo Fake(string id, string label)
    {
        var root = Path.Combine(host.DataDir, label);
        Directory.CreateDirectory(root);
        return new DeviceInfo(id, root, label, DeviceKind.External, DeviceBus.Usb, false, false, "exFAT",
            64L * 1024 * 1024 * 1024, 32L * 1024 * 1024 * 1024, null, DeviceIdentity.Empty);
    }

    [Fact]
    public async Task Added_devices_are_listed_attached_by_the_rule_with_their_config_and_history_reaches_both_sinks()
    {
        var mine = Fake("mio-1", "MIO");
        var ignored = Fake("mio-2", "IGNORADA");
        host.Mine.Add(mine);
        host.Mine.Add(ignored);
        var engine = host.Services.GetRequiredService<CopyEngine>();

        // Se engancha solo (revisión cada 1,5 s) con la configuración del desarrollador.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        Target? target;
        while ((target = engine.Targets.FirstOrDefault(t => t.Root.TrimEnd(Path.DirectorySeparatorChar) == mine.Root)) is null)
        {
            Assert.True(DateTime.UtcNow < deadline, "El dispositivo propio no se enganchó.");
            await Task.Delay(100, Ct);
        }
        Assert.IsType<IsolatedRead>(target.Config.Read);

        var devices = await host.Http.GetFromJsonAsync<JsonElement>("/api/devices", Ct);
        Assert.Contains(devices.EnumerateArray(), d => d.GetProperty("id").GetString() == "mio-1");
        var skipped = devices.EnumerateArray().Single(d => d.GetProperty("id").GetString() == "mio-2");
        Assert.Equal(JsonValueKind.Null, skipped.TryGetProperty("targetId", out var id) ? id.ValueKind : JsonValueKind.Null);
        Assert.DoesNotContain(engine.Targets, t => t.Root.TrimEnd(Path.DirectorySeparatorChar) == ignored.Root);

        // Copia de verdad (carpetas temporales): el historial llega al del desarrollador y a «Hoy».
        var source = Path.Combine(host.DataDir, "origen-ext", "peli.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        File.WriteAllBytes(source, new byte[100_000]);
        var result = await engine.Copy([source], [target]).Completion.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(1, result.Completed);
        Assert.True(File.Exists(Path.Combine(mine.Root, "peli.bin")) || Directory.EnumerateFiles(mine.Root, "peli.bin", SearchOption.AllDirectories).Any());

        while (!host.History.Entries.Any(e => e.Event == HistoryEvent.Copied) || !(await TodayHas("peli.bin")))
        {
            Assert.True(DateTime.UtcNow < deadline + TimeSpan.FromSeconds(15), "El historial no llegó a los dos sitios.");
            await Task.Delay(100, Ct);
        }
    }

    [Fact]
    public void A_custom_engine_services_without_recycle_bin_still_gets_the_system_one() =>
        HostAsserts.RecycleBinIsPlugged(host);

    private async Task<bool> TodayHas(string name)
    {
        var today = await host.Http.GetFromJsonAsync<JsonElement>("/api/today", Ct);
        return today.ToString().Contains(name, StringComparison.Ordinal);
    }
}
