using System.Diagnostics;
using Xpress.Engine.Copy;
using Xpress.Engine.Devices.Platforms.Mtp;

namespace Xpress.Engine.Devices.Tests;

/// <summary>Teléfonos por MTP con un WPD falso: nunca toca dispositivos reales.</summary>
public sealed class MtpDeviceProviderTests
{
    private const long GB = 1024L * 1024 * 1024;

    [Fact]
    public void Each_storage_of_a_phone_is_a_phone_device_with_its_space_and_identity()
    {
        var wpd = new FakeWpd();
        wpd.Devices["pnp-1"] = Phone("R58N123", "Galaxy S21",
            new WpdStorage("s10001", "{storage-int}", "Almacenamiento interno compartido", null, 128 * GB, 40 * GB),
            new WpdStorage("s20002", "{storage-sd}", "Tarjeta SD", null, 64 * GB, 70 * GB));
        var provider = new MtpDeviceProvider(wpd);

        provider.Refresh();
        var devices = provider.List();

        Assert.Equal(2, devices.Count);
        Assert.All(devices, d =>
        {
            Assert.Equal(DeviceKind.Phone, d.Kind);
            Assert.Equal(DeviceBus.Usb, d.Bus);
            Assert.Equal("MTP", d.FileSystem);
            Assert.Equal("samsung SM-G991B", d.Model);
            Assert.False(DevicePaths.IsFolder(d.Root));
        });
        var main = devices.Single(d => d.Identity.Values["storage"] == "{storage-int}");
        Assert.Equal("mtp://R58N123/%7Bstorage-int%7D/", main.Root);
        Assert.Equal("Galaxy S21 · Almacenamiento interno compartido", main.Label);
        Assert.Equal((128 * GB, 40 * GB), (main.TotalBytes, main.FreeBytes));
        Assert.Equal("R58N123", main.Identity.Values["mtp-serial"]);
        Assert.Equal("pnp-1", main.Identity.Values["pnp"]);
        // Un teléfono que dice tener más libre que total: nunca más que el total.
        var sd = devices.Single(d => d.Identity.Values["storage"] == "{storage-sd}");
        Assert.Equal(64 * GB, sd.FreeBytes);
        Assert.NotEqual(main.Id, sd.Id);
    }

    [Fact]
    public void Cameras_locked_phones_and_empty_slots_are_not_listed_until_they_can_be_used()
    {
        var wpd = new FakeWpd();
        wpd.Devices["camara"] = new WpdDevice("PTP: 1.00", "CAM1", "Canon", "EOS", "EOS",
            [new WpdStorage("s1", "{cam}", "SD", null, 32 * GB, 10 * GB)]);
        wpd.Devices["bloqueado"] = Phone("P1", "Pixel");   // bloqueado o en «Solo cargar»: sin almacenamientos
        wpd.Devices["sin-sd"] = Phone("P2", "Moto", new WpdStorage("s2", "{sd}", "Tarjeta SD", null, 0, 0));
        var provider = new MtpDeviceProvider(wpd) { RetryInterval = TimeSpan.Zero };

        provider.Refresh();
        Assert.Empty(provider.List());

        // Se desbloquea: en la siguiente vuelta sale.
        wpd.Devices["bloqueado"] = Phone("P1", "Pixel", new WpdStorage("s3", "{int}", "Interno", null, 100 * GB, 50 * GB));
        provider.Refresh();
        Assert.Equal("mtp://P1/%7Bint%7D/", Assert.Single(provider.List()).Root);
    }

    [Fact]
    public void A_phone_that_fails_does_not_hide_the_others_and_is_reported_once()
    {
        var wpd = new FakeWpd();
        wpd.Devices["bueno"] = Phone("OK1", "Bueno", new WpdStorage("s1", "{a}", "Interno", null, 10 * GB, 5 * GB));
        wpd.Devices["malo"] = Phone("KO1", "Malo");
        wpd.Failing["malo"] = new IOException("El dispositivo no responde");
        var provider = new MtpDeviceProvider(wpd) { RetryInterval = TimeSpan.Zero };
        var reported = new List<string>();
        provider.ReadFailed += (name, e) => reported.Add($"{name}: {e.Message}");

        provider.Refresh();
        provider.Refresh();
        provider.Refresh();

        Assert.Equal("OK1", Assert.Single(provider.List()).Identity.Values["mtp-serial"]);
        Assert.Equal(["malo: El dispositivo no responde"], reported);
    }

    [Fact]
    public void A_failed_read_keeps_what_was_known_until_wpd_stops_listing_the_phone()
    {
        var wpd = new FakeWpd();
        wpd.Devices["redmi"] = Phone("R1", "Redmi", new WpdStorage("s1", "{a}", "Interno", null, 10 * GB, 5 * GB));
        var provider = new MtpDeviceProvider(wpd) { RetryInterval = TimeSpan.Zero, InfoInterval = TimeSpan.Zero };
        provider.Refresh();
        Assert.Single(provider.List());

        // «Ocupado» (otro programa lo usa): un fallo al leer no es que se fuera.
        wpd.Failing["redmi"] = new IOException("Ya se está usando el recurso solicitado.");
        provider.Refresh();
        provider.Refresh();
        Assert.Single(provider.List());

        // Bloqueado: la lectura contesta bien, sin almacenamientos. Eso sí lo quita.
        wpd.Failing.Remove("redmi");
        wpd.Devices["redmi"] = Phone("R1", "Redmi");
        provider.Refresh();
        Assert.Empty(provider.List());

        // Vuelve y luego WPD deja de listarlo (cable fuera): se quita.
        wpd.Devices["redmi"] = Phone("R1", "Redmi", new WpdStorage("s1", "{a}", "Interno", null, 10 * GB, 5 * GB));
        provider.Refresh();
        Assert.Single(provider.List());
        wpd.Devices.Remove("redmi");
        provider.Refresh();
        Assert.Empty(provider.List());
    }

    [Fact]
    public void Without_wpd_the_list_is_empty_and_the_error_is_reported_once()
    {
        var wpd = new FakeWpd { ListError = new InvalidOperationException("Sin WPD") };
        var provider = new MtpDeviceProvider(wpd);
        var reported = new List<string>();
        provider.ReadFailed += (name, e) => reported.Add($"{name}: {e.Message}");

        provider.Refresh();
        provider.Refresh();

        Assert.Empty(provider.List());
        Assert.Equal(["WPD: Sin WPD"], reported);
    }

    [Fact]
    public void An_unplugged_phone_leaves_the_list()
    {
        var wpd = new FakeWpd();
        wpd.Devices["pnp-1"] = Phone("S1", "Tel", new WpdStorage("s1", "{a}", "Interno", null, 10 * GB, 5 * GB));
        var provider = new MtpDeviceProvider(wpd);
        provider.Refresh();
        Assert.Single(provider.List());

        wpd.Devices.Clear();
        provider.Refresh();

        Assert.Empty(provider.List());
    }

    [Fact]
    public async Task The_list_never_waits_for_a_slow_phone()
    {
        var wpd = new FakeWpd();
        wpd.Devices["lento"] = Phone("L1", "Lento", new WpdStorage("s1", "{a}", "Interno", null, 10 * GB, 5 * GB));
        using var gate = new ManualResetEventSlim();
        wpd.Gate = gate;
        var provider = new MtpDeviceProvider(wpd) { Interval = TimeSpan.Zero };

        var watch = Stopwatch.StartNew();
        Assert.Empty(provider.List());   // la lectura sigue colgada en segundo plano
        Assert.Empty(provider.List());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1));

        gate.Set();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (provider.List().Count == 0 && DateTime.UtcNow < deadline) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Single(provider.List());
    }

    [Fact]
    public async Task A_phone_is_listed_but_never_attached_as_a_target()
    {
        var provider = new FakeProvider();
        provider.Devices.Add(MtpDeviceProvider.Describe("pnp-1",
            Phone("S1", "Tel", new WpdStorage("s1", "{a}", "Interno", null, 10 * GB, 5 * GB)))[0]);
        await using var engine = CopyEngine.Create();
        var attacher = new DeviceAttacher<DeviceInfo>(engine, new DefaultAttachPolicy(engine, provider));

        attacher.Scan();

        Assert.Empty(engine.Targets);
    }

    private static WpdDevice Phone(string serial, string name, params WpdStorage[] storages) =>
        new("MTP: 1.00", serial, "samsung", "SM-G991B", name, storages);

    private sealed class FakeWpd : IWpd
    {
        public Dictionary<string, WpdDevice> Devices { get; } = [];
        public Dictionary<string, Exception> Failing { get; } = [];
        public Exception? ListError { get; init; }
        public ManualResetEventSlim? Gate { get; set; }

        IReadOnlyList<string> IWpd.Devices() => ListError is null ? [.. Devices.Keys] : throw ListError;

        public WpdDevice Read(string pnpId)
        {
            Gate?.Wait(TimeSpan.FromSeconds(30));
            return Failing.TryGetValue(pnpId, out var e) ? throw e : Devices[pnpId];
        }
    }
}
