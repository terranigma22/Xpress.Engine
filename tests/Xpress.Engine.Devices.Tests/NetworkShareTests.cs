using Xpress.Engine.Copy;

namespace Xpress.Engine.Devices.Tests;

/// <summary>
/// Carpetas de red registradas a mano: salen como dispositivos de red mientras responden, con una
/// identidad estable, y nunca frenan la lista. Y «los del sistema más los míos» con Combine.
/// </summary>
public sealed class NetworkShareTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "xshares", Guid.NewGuid().ToString("N"));

    public NetworkShareTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temporal */ }
    }

    /// <summary>Lista hasta que se cumple (las revisiones van en segundo plano).</summary>
    private static async Task<IReadOnlyList<DeviceInfo>> ListUntil(NetworkShareProvider provider, Func<IReadOnlyList<DeviceInfo>, bool> done)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            var list = provider.List();
            if (done(list)) return list;
            Assert.True(DateTime.UtcNow < deadline, "La lista no llegó al estado esperado.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task A_share_that_responds_is_a_network_device_and_one_that_does_not_is_left_out()
    {
        var nas = Path.Combine(_dir, "NAS");
        Directory.CreateDirectory(nas);
        var missing = Path.Combine(_dir, "Apagado");
        var provider = new NetworkShareProvider(nas + Path.DirectorySeparatorChar, missing);

        var list = await ListUntil(provider, l => l.Count == 1);
        var share = list.Single();
        Assert.Equal(nas, share.Root);
        Assert.Equal("NAS", share.Label);
        Assert.Equal(DeviceKind.Network, share.Kind);
        Assert.Equal(DeviceBus.Network, share.Bus);
        Assert.Equal($"share:{NetworkShareProvider.ShareKey(nas)}", share.Id);
        Assert.True(share.Identity.Matches(DeviceIdentity.Of(("share", nas.ToUpperInvariant().ToLowerInvariant()))));

        var status = provider.Status();
        Assert.Contains(status, s => s.Path == nas && s.Online);
        Assert.Contains(status, s => s.Path == missing && !s.Online);
    }

    [Fact]
    public async Task A_share_that_drops_leaves_the_list_and_comes_back_when_it_returns()
    {
        var nas = Path.Combine(_dir, "NAS");
        var away = Path.Combine(_dir, "NAS-caido");
        Directory.CreateDirectory(nas);
        var provider = new NetworkShareProvider(nas) { Interval = TimeSpan.Zero, RetryInterval = TimeSpan.Zero };

        await ListUntil(provider, l => l.Count == 1);
        Directory.Move(nas, away);
        await ListUntil(provider, l => l.Count == 0);
        Directory.Move(away, nas);
        await ListUntil(provider, l => l.Count == 1);
    }

    [Fact]
    public async Task The_list_of_shares_is_read_each_time_so_it_can_change()
    {
        var a = Directory.CreateDirectory(Path.Combine(_dir, "A")).FullName;
        var b = Directory.CreateDirectory(Path.Combine(_dir, "B")).FullName;
        var shares = new List<string> { a };
        var provider = new NetworkShareProvider(() => [.. shares]);

        await ListUntil(provider, l => l.Count == 1 && l[0].Root == a);
        shares.Add(b);
        await ListUntil(provider, l => l.Count == 2);
        shares.Remove(a);
        await ListUntil(provider, l => l.Count == 1 && l[0].Root == b);
        Assert.Single(provider.Status());
    }

    [Fact]
    public void Combine_adds_providers_and_the_first_wins_on_the_same_device()
    {
        var system = new FakeProvider();
        system.Devices.Add(FakeProvider.Device("/Volumes/A", DeviceKind.External));
        var mine = new FakeProvider();
        mine.Devices.Add(FakeProvider.Device("/Volumes/A", DeviceKind.Memory));   // la misma raíz: gana el sistema
        mine.Devices.Add(FakeProvider.Device("/Volumes/B", DeviceKind.Phone));

        var all = DeviceProvider.Combine(system, mine).List();

        Assert.Equal(["/Volumes/A", "/Volumes/B"], all.Select(d => d.Root));
        Assert.Equal(DeviceKind.External, all[0].Kind);
    }

    [Fact]
    public void Combine_keeps_listing_when_one_provider_fails_and_throws_only_when_all_do()
    {
        var good = new FakeProvider();
        good.Devices.Add(FakeProvider.Device("/Volumes/A", DeviceKind.External));

        Assert.Single(DeviceProvider.Combine(new FailingProvider(), good).List());
        Assert.Throws<AggregateException>(() => DeviceProvider.Combine(new FailingProvider(), new FailingProvider()).List());
    }

    [Theory]
    [InlineData("//usuario@NAS.local/Series", "//nas.local/series")]
    [InlineData("//NAS/Series/", "//nas/series")]
    [InlineData("nas:/export/series", "nas:/export/series")]
    public void Mount_sources_drop_the_user_so_the_identity_is_stable(string source, string expected) =>
        Assert.Equal(expected, DeviceProvider.NormalizeMountSource(source));

    private sealed class FailingProvider : IDeviceProvider
    {
        public IReadOnlyList<DeviceInfo> List() => throw new IOException("sin acceso");
    }
}
