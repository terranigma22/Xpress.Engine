using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Xpress.Engine.Desktop.Telegram.Tests;

/// <summary>Un dispositivo tal como lo enseña /api/snapshot, con el fichero en curso para probar que no se filtra.</summary>
public sealed record EngineTarget(
    int Id, string Name, string State, double Percent, int FilesDone, int FilesTotal,
    int FilesFailed = 0, int FilesNoRoom = 0, long BytesDone = 0, long BytesTotal = 0,
    double CurrentSpeed = 0, int? EtaSeconds = null, string? Kind = null, string? CurrentFile = null);

/// <summary>Un motor de mentira en 127.0.0.1 que solo sirve <c>/api/snapshot</c>.</summary>
public sealed class FakeEngine : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly Lock _sync = new();
    private EngineTarget[] _targets = [];

    public Uri BaseUri { get; }

    private FakeEngine(WebApplication app, Uri baseUri)
    {
        _app = app;
        BaseUri = baseUri;
    }

    public static async Task<FakeEngine> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        FakeEngine? engine = null;
        app.MapGet("/api/snapshot", () => engine!.Snapshot());
        await app.StartAsync();
        engine = new FakeEngine(app, new Uri(app.Urls.First() + "/"));
        return engine;
    }

    public void Set(params EngineTarget[] targets)
    {
        lock (_sync) _targets = [.. targets];
    }

    private IResult Snapshot()
    {
        lock (_sync)
        {
            return Results.Json(new
            {
                targets = _targets.Select(t => new
                {
                    t.Id, t.Name, t.State, t.Percent, t.FilesDone, t.FilesTotal, t.FilesFailed, t.FilesNoRoom,
                    t.BytesDone, t.BytesTotal, t.CurrentSpeed, t.EtaSeconds,
                    device = t.Kind is null ? null : new { kind = t.Kind },
                    // El publicador no debe leer esto nunca.
                    current = t.CurrentFile is null ? null : new { name = t.CurrentFile, percent = 50.0 },
                }),
            });
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
