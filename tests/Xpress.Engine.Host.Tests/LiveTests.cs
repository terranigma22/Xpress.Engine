using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xpress.Engine.Copy;
using Xpress.Engine.Host.Hosting;
using Xpress.Engine.Host.Services.Live;

namespace Xpress.Engine.Host.Tests;

/// <summary>El host con la página en vivo disponible, en un puerto libre y solo en 127.0.0.1.</summary>
public sealed class LiveHostFixture : HostFixture
{
    protected override void Configure(XpressEngineHostOptions o)
    {
        base.Configure(o);
        o.Live = new XpressLiveOptions { Port = 0, Address = IPAddress.Loopback };
    }
}

[Collection("host")]
public sealed class LiveTests(LiveHostFixture host) : IClassFixture<LiveHostFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<JsonElement> SetLive(bool? enabled, bool? showFiles = null)
    {
        var response = await host.Http.PostAsJsonAsync("/api/live", new { enabled, showFiles }, Ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static HttpClient Client(JsonElement status) =>
        new() { BaseAddress = new Uri($"http://127.0.0.1:{status.GetProperty("port").GetInt32()}/"), Timeout = TimeSpan.FromSeconds(5) };

    [Fact]
    public async Task It_is_off_by_default_and_off_means_the_port_does_not_answer()
    {
        var status = await host.Http.GetFromJsonAsync<JsonElement>("/api/live", Ct);
        Assert.True(status.GetProperty("available").GetBoolean());
        Assert.False(status.GetProperty("enabled").GetBoolean());
        Assert.True(status.GetProperty("showFiles").GetBoolean());
        Assert.False(status.GetProperty("running").GetBoolean());

        // Encendida responde; apagada, en ese puerto ya no escucha nadie.
        var on = await SetLive(true);
        Assert.True(on.GetProperty("running").GetBoolean());
        using var client = Client(on);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("state", Ct)).StatusCode);

        var off = await SetLive(false);
        Assert.False(off.GetProperty("running").GetBoolean());
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("state", Ct));
    }

    [Fact]
    public async Task On_it_shows_each_device_and_how_it_goes_without_paths_or_file_names()
    {
        var engine = host.Services.GetRequiredService<CopyEngine>();
        var source = Path.Combine(host.DataDir, "origen-vivo", "Boda Ana y Luis");
        Directory.CreateDirectory(source);
        File.WriteAllBytes(Path.Combine(source, "secreto-IMG_0001.jpg"), new byte[300_000]);
        File.WriteAllBytes(Path.Combine(source, "secreto-IMG_0002.jpg"), new byte[200_000]);
        var root = Path.Combine(host.DataDir, "cliente-vivo");
        Directory.CreateDirectory(root);
        var target = engine.AddTarget(root);
        await engine.Copy([source], [target]).Completion.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        try
        {
            using var client = Client(await SetLive(true));
            var json = await client.GetStringAsync("state", Ct);
            var mine = JsonDocument.Parse(json).RootElement.GetProperty("targets").EnumerateArray()
                .Single(t => t.GetProperty("id").GetInt32() == target.Id);

            Assert.EndsWith("cliente-vivo", mine.GetProperty("name").GetString());
            Assert.Equal("done", mine.GetProperty("state").GetString());
            Assert.Equal(100, mine.GetProperty("percent").GetDouble());
            Assert.Equal(2, mine.GetProperty("filesDone").GetInt32());
            Assert.Equal(2, mine.GetProperty("filesTotal").GetInt32());
            Assert.Equal(500_000, mine.GetProperty("bytesDone").GetInt64());
            Assert.Equal(500_000, mine.GetProperty("bytesTotal").GetInt64());
            foreach (var name in new[] { "speed", "filesFailed", "filesNoRoom" })
                Assert.True(mine.TryGetProperty(name, out _), $"falta {name}");

            // Nada de rutas del equipo, ni carpetas ni ficheros del cliente, ni datos de la app.
            Assert.DoesNotContain(host.DataDir, json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(root, json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secreto", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Boda", json, StringComparison.OrdinalIgnoreCase);
            foreach (var name in new[] { "root", "device", "readers", "process", "file" })
                Assert.False(mine.TryGetProperty(name, out _), $"sobra {name}");

            // La página: HTML ligero, sin caché ni nada de fuera.
            var page = await client.GetAsync("", Ct);
            Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
            Assert.Equal("no-store", page.Headers.CacheControl?.ToString());
            var html = await page.Content.ReadAsStringAsync(Ct);
            Assert.Contains("Estado de la copia", html, StringComparison.Ordinal);
            Assert.DoesNotContain("http://", html, StringComparison.Ordinal);
            Assert.DoesNotContain("https://", html, StringComparison.Ordinal);
        }
        finally
        {
            await SetLive(false);
        }
    }

    [Fact]
    public async Task By_its_port_nothing_else_is_served_neither_the_api_nor_agent()
    {
        try
        {
            using var client = Client(await SetLive(true));
            foreach (var path in new[] { "api/snapshot", "api/settings", "api/live", "api/devices", "api/health", "agent/hello", "agent/devices", "docs/", "api/targets/1/work" })
                Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path, Ct)).StatusCode);
            foreach (var path in new[] { "api/copy", "api/pause", "api/live", "api/settings", "state", "" })
                Assert.False((await client.PostAsJsonAsync(path, new { enabled = false }, Ct)).IsSuccessStatusCode, $"POST {path}");
            Assert.False((await client.DeleteAsync("api/targets/1", Ct)).IsSuccessStatusCode);

            // Y sigue encendida: nadie la ha podido apagar desde fuera.
            var status = await host.Http.GetFromJsonAsync<JsonElement>("/api/live", Ct);
            Assert.True(status.GetProperty("running").GetBoolean());
        }
        finally
        {
            await SetLive(false);
        }
    }

    [Fact]
    public async Task Showing_file_names_is_on_by_default_and_turning_it_off_is_kept()
    {
        try
        {
            var status = await SetLive(null, showFiles: false);
            Assert.False(status.GetProperty("showFiles").GetBoolean());
            Assert.False(status.GetProperty("enabled").GetBoolean());
            Assert.False((await host.Http.GetFromJsonAsync<JsonElement>("/api/live", Ct)).GetProperty("showFiles").GetBoolean());
        }
        finally
        {
            await SetLive(false, showFiles: true);
        }
    }

    [Theory]
    [InlineData("MEMORIA", "MEMORIA")]
    [InlineData("/Volumes/CLIENTE", "CLIENTE")]
    [InlineData(@"C:\Users\ana\Fotos\", "Fotos")]
    [InlineData("Datos · Portátil", "Datos · Portátil")]
    public void A_device_name_never_carries_a_path(string name, string shown) =>
        Assert.Equal(shown, LiveStates.SafeName(name));
}
