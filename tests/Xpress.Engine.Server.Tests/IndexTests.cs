using System.Text.Json.Nodes;
using Xpress.Engine.Copy.Tests;

namespace Xpress.Engine.Server.Tests;

/// <summary>Buscar por nombre en lo indexado, como lo haría la app.</summary>
public sealed class IndexTests
{
    private static async Task<JsonNode> ReadyAsync(TestServer server, string path)
    {
        var (status, added) = await server.PostAsync("index/places", new { path });
        Assert.Equal(200, status);
        for (var limit = DateTime.UtcNow.AddSeconds(20); DateTime.UtcNow < limit; await Task.Delay(20, TestContext.Current.CancellationToken))
        {
            if ((await server.GetAsync("index/places")).Body!.AsArray().Single(p => (string)p!["id"]! == (string)added!["id"]!) is { } place && (string)place["state"]! == "ready")
            {
                return place;
            }
        }

        throw new TimeoutException();
    }

    [Fact]
    public async Task A_disk_is_indexed_searched_and_forgotten()
    {
        await using var server = await TestServer.StartAsync();
        using var disk = new TempDir("disk");
        disk.File("Películas/Canción triste.mkv", 40);
        disk.File("Películas/otra.mkv", 10);

        var place = await ReadyAsync(server, disk.Path);
        Assert.Equal((2, 1, 50L), ((int)place["files"]!, (int)place["folders"]!, (long)place["bytes"]!));

        var found = (await server.GetAsync("index/search?text=cancion%20peliculas")).Body!;
        Assert.Equal(1, (int)found["total"]!);
        var entry = found["entries"]![0]!;
        Assert.Equal(("Canción triste.mkv", "video", 40L), ((string)entry["name"]!, (string)entry["kind"]!, (long)entry["length"]!));
        Assert.True((bool)entry["copies"]![0]!["isConnected"]!);
        Assert.True(File.Exists((string)entry["copies"]![0]!["path"]!));

        Assert.Equal(1, (int)(await server.GetAsync("index/search?text=o&kind=video&minLength=20&order=length&descending=true&limit=1")).Body!["total"]!);
        Assert.Equal(200, (await server.PostAsync($"index/places/{place["id"]}/refresh")).Status);
        Assert.Equal(200, (await server.DeleteAsync($"index/places/{place["id"]}")).Status);
        Assert.Empty((await server.GetAsync("index/places")).Body!.AsArray());
        Assert.Equal(0, (int)(await server.GetAsync("index/search?text=cancion")).Body!["total"]!);
    }

    /// <summary>Los discos de prueba no tienen tabla: aquí solo se comprueba que las rutas contestan, y con qué. Lo demás, en TableTests.</summary>
    [Fact]
    public async Task What_nobody_waits_for_is_not_taken()
    {
        await using var server = await TestServer.StartAsync();
        using var disk = new TempDir("disk");
        var place = await ReadyAsync(server, disk.Path);
        Assert.Equal(("nothing", null), ((string)place["needs"]!, place["stamp"]));

        var (status, body) = await server.PostAsync($"index/places/{place["id"]}/changes", new { folders = new[] { "Series" }, stamp = "a" });
        Assert.Equal((409, "TableNotExpected"), (status, (string)body!["code"]!));
        Assert.Equal(404, (await server.PostAsync($"index/places/{Guid.NewGuid()}/changes", new { folders = Array.Empty<string>(), stamp = "a" })).Status);
    }

    [Fact]
    public async Task It_remembers_its_places_after_a_restart()
    {
        using var data = new TempDir("data");
        using var disk = new TempDir("disk");
        disk.File("peli.mkv", 1);
        await using (var server = await TestServer.StartAsync(data: data.Path))
        {
            await ReadyAsync(server, disk.Path);
        }

        await using var again = await TestServer.StartAsync(data: data.Path);
        Assert.Single((await again.GetAsync("index/places")).Body!.AsArray());
    }

    [Fact]
    public async Task Each_mistake_says_what_it_is()
    {
        await using var server = await TestServer.StartAsync();
        using var disk = new TempDir("disk");
        await ReadyAsync(server, disk.Path);
        await FailsAsync(server.PostAsync("index/places", new { path = disk.Path }), 409, "PlaceOverlaps");
        await FailsAsync(server.PostAsync("index/places", new { path = Path.Combine(disk.Path, "nada") }), 400, "PlaceNotFolder");
        await FailsAsync(server.PostAsync("index/places", new { path = "relativa" }), 400, "PlaceNotFolder");
        await FailsAsync(server.DeleteAsync($"index/places/{Guid.NewGuid()}"), 404, "PlaceNotFound");
        await FailsAsync(server.PostAsync($"index/places/{Guid.NewGuid()}/refresh"), 404, "PlaceNotFound");
        await FailsAsync(server.GetAsync("index/search?text=%20"), 400, "SearchEmpty");
        await FailsAsync(server.GetAsync("index/search?text=a&kind=pelicula"), 400, "InvalidRequest");

        static async Task FailsAsync(Task<(int Status, JsonNode? Body)> asked, int status, string code)
        {
            var (got, body) = await asked;
            Assert.Equal((status, code), (got, (string)body!["code"]!));
        }
    }

    /// <summary>Mientras se copia en ese disco, leerlo va poco a poco, pero acaba.</summary>
    [Fact]
    public async Task A_copy_in_the_same_disk_does_not_stop_it_forever()
    {
        await using var server = await TestServer.StartAsync();
        using var source = new TempDir("source");
        using var target = new TempDir("target");
        source.File("grande.bin", 60 * 1024 * 1024);
        source.File("Dentro/peli.mkv", 10);
        var to = await server.AddTargetAsync(target.Path);
        var copy = (await server.PostAsync("copy/copies", new { paths = new[] { source.Path }, targets = new[] { to } })).Body!;
        await ReadyAsync(server, source.Path);
        Assert.Equal(1, (int)(await server.GetAsync("index/search?text=peli")).Body!["total"]!);
        await server.FinishedAsync((long)(copy["copy"] ?? copy["id"])!);
    }
}
