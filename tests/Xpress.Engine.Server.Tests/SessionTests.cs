using System.Text.Json.Nodes;
using Xpress.Engine.Copy.Tests;

namespace Xpress.Engine.Server.Tests;

/// <summary>Se cierra a mitad y se abre otra vez: lo que faltaba sigue, se guarda con nombre o se olvida.</summary>
public sealed class SessionTests : IDisposable
{
    private readonly TempDir _data = new("data");
    private readonly TempDir _src = new("src");
    private readonly TempDir _dst = new("dst");

    [Fact]
    public async Task What_was_left_unfinished_goes_on()
    {
        await LeaveUnfinishedAsync();
        await using var server = await OpenAsync();
        var unfinished = (await server.GetAsync("copy/sessions")).Body!["unfinished"]!;
        Assert.Equal((2, 30L), ((int)unfinished["files"]!, (long)unfinished["bytes"]!));

        var copies = (await server.PostAsync("copy/unfinished/continue")).Body!["copies"]!.AsArray();
        foreach (var copy in copies)
        {
            await server.FinishedAsync((long)copy!);
        }

        Assert.Equal(["a.bin", "b.bin"], Assertions.Files(_dst.Path));
        Assert.Null((await server.GetAsync("copy/sessions")).Body!["unfinished"]);
        Assert.Equal((404, "NoUnfinishedCopy"), Code(await server.PostAsync("copy/unfinished/continue")));
    }

    [Fact]
    public async Task A_move_from_where_it_is_no_longer_allowed_waits_until_it_is()
    {
        await LeaveUnfinishedAsync(move: "delete");
        await using var server = await TestServer.StartAsync(data: _data.Path, devices: new FakeDevices().Plug(_src.Path).Source);
        while ((await server.GetAsync("copy/devices")).Body!.AsArray() is not [{ } device] || device["target"] is null)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        var allow = $"copy/devices?id={Path.GetFileName(_src.Path)}";
        await server.PatchAsync(allow, new { canMove = false });
        Assert.Equal((409, "MoveNotAllowed"), Code(await server.PostAsync("copy/unfinished/continue")));
        Assert.NotNull((await server.GetAsync("copy/sessions")).Body!["unfinished"]);

        await server.PatchAsync(allow, new { canMove = true });
        foreach (var copy in (await server.PostAsync("copy/unfinished/continue")).Body!["copies"]!.AsArray())
        {
            await server.FinishedAsync((long)copy!);
        }

        Assert.Equal(["a.bin", "b.bin"], Assertions.Files(_dst.Path));
        Assert.DoesNotContain(Assertions.Files(_src.Path), f => f.EndsWith(".bin", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_snapshot_tells_what_is_leaving_also_after_opening_again()
    {
        async Task<string[]> MovingAsync(TestServer server) => [.. (await server.GetAsync("copy/snapshot")).Body!["moving"]!.AsArray().Select(p => (string)p!)];
        var folder = Path.GetDirectoryName(_src.File("Series/a.bin", 10))!;
        var single = _src.File("b.bin", 20);
        await using (var before = await OpenAsync())
        {
            var target = await before.AddTargetAsync(_dst.Path);
            await before.PostAsync($"copy/targets/{target}/pause");
            Assert.Empty(await MovingAsync(before));
            await before.PostAsync("copy/copies", new { paths = new[] { _src.File("copied.bin", 5) }, targets = new[] { target } });
            var id = (long)(await before.PostAsync("copy/copies", new { paths = new[] { folder }, targets = new[] { target }, move = "delete" })).Body!["id"]!;
            await before.PostAsync($"copy/copies/{id}/paths", new { paths = new[] { single } });
            Assert.Equal([folder, single], await MovingAsync(before));
            while ((await before.GetAsync($"copy/targets/{target}/work")).Body!.AsArray().Count < 3)
            {
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            await before.StopAsync();
        }

        await using var server = await OpenAsync();
        Assert.Empty(await MovingAsync(server));
        await server.PostAsync("copy/pause");
        var copies = (await server.PostAsync("copy/unfinished/continue")).Body!["copies"]!.AsArray();
        Assert.Equal([folder, single], (await MovingAsync(server)).OrderBy(p => p == single));

        await server.PostAsync("copy/resume");
        foreach (var copy in copies)
        {
            await server.FinishedAsync((long)copy!);
        }

        Assert.Empty(await MovingAsync(server));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task It_goes_on_by_itself_when_the_device_comes_back()
    {
        await LeaveUnfinishedAsync(copyFirst: true);
        await using var server = await OpenAsync();
        await server.AddTargetAsync(_dst.Path);
        for (var limit = DateTime.UtcNow.AddSeconds(20); Assertions.Files(_dst.Path).Count(f => f.EndsWith(".bin", StringComparison.Ordinal)) < 3 && DateTime.UtcNow < limit;)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Equal(["a.bin", "b.bin", "first.bin"], Assertions.Files(_dst.Path));
        Assert.Null((await server.GetAsync("copy/sessions")).Body!["unfinished"]);
    }

    [Fact]
    public async Task It_is_saved_with_a_name_for_another_day()
    {
        await LeaveUnfinishedAsync();
        await using var server = await OpenAsync();
        Assert.Equal((400, "SessionNameInvalid"), Code(await server.PostAsync("copy/unfinished/save", new { name = "../fuera" })));
        Assert.Equal(200, (await server.PostAsync("copy/unfinished/save", new { name = "Cliente 1" })).Status);
        var sessions = (await server.GetAsync("copy/sessions")).Body!;
        Assert.Null(sessions["unfinished"]);
        Assert.Equal("Cliente 1", (string)Assert.Single(sessions["saved"]!.AsArray())!["name"]!);

        var copies = (await server.PostAsync("copy/sessions/Cliente%201/continue")).Body!["copies"]!.AsArray();
        foreach (var copy in copies)
        {
            await server.FinishedAsync((long)copy!);
        }

        Assert.Equal(["a.bin", "b.bin"], Assertions.Files(_dst.Path));
        Assert.Equal((404, "SessionNotFound"), Code(await server.DeleteAsync("copy/sessions/Cliente%201")));
    }

    [Fact]
    public async Task Nothing_undecided_is_lost_and_what_is_discarded_is_forgotten()
    {
        using var other = new TempDir("other");
        await LeaveUnfinishedAsync();
        await LeaveUnfinishedAsync(to: other.Path);   // arranca sin decidir y deja otra
        await using var server = await OpenAsync();
        var sessions = (await server.GetAsync("copy/sessions")).Body!;
        Assert.NotNull(sessions["unfinished"]);
        var name = (string)Assert.Single(sessions["saved"]!.AsArray())!["name"]!;

        Assert.Equal(200, (await server.DeleteAsync("copy/unfinished")).Status);
        Assert.Equal(200, (await server.DeleteAsync($"copy/sessions/{Uri.EscapeDataString(name)}")).Status);
        sessions = (await server.GetAsync("copy/sessions")).Body!;
        Assert.Null(sessions["unfinished"]);
        Assert.Empty(sessions["saved"]!.AsArray());
    }

    private Task<TestServer> OpenAsync() => TestServer.StartAsync(data: _data.Path);

    /// <summary>Un arranque que se cierra con dos ficheros en la cola de un destino en pausa.</summary>
    private async Task LeaveUnfinishedAsync(bool copyFirst = false, string? to = null, string? move = null)
    {
        await using var server = await OpenAsync();
        var target = await server.AddTargetAsync(to ?? _dst.Path);
        if (copyFirst)
        {
            await server.FinishedAsync(await CopyAsync(_src.File("first.bin", 5)));
        }

        await server.PostAsync($"copy/targets/{target}/pause");
        await CopyAsync(_src.File("a.bin", 10), _src.File("b.bin", 20));
        while ((await server.GetAsync($"copy/targets/{target}/work")).Body!.AsArray().Count(w => (string)w!["state"]! == "queued") < 2)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        await server.StopAsync();

        async Task<long> CopyAsync(params string[] paths) =>
            (long)(await server.PostAsync("copy/copies", new { paths, targets = new[] { target }, move })).Body!["id"]!;
    }

    private static (int, string) Code((int Status, JsonNode? Body) answer) => (answer.Status, (string)answer.Body!["code"]!);

    public void Dispose()
    {
        _data.Dispose();
        _src.Dispose();
        _dst.Dispose();
    }
}
