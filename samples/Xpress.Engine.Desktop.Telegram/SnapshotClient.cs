using System.Net.Http.Json;
using System.Text.Json;

namespace Xpress.Engine.Desktop.Telegram;

/// <summary>Lee la foto del estado del motor (<c>/api/snapshot</c>) y la deja como la veía la página en vivo.</summary>
public sealed class SnapshotClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;

    public SnapshotClient(TelegramHostOptions options)
    {
        _http = new HttpClient { BaseAddress = options.EngineBase, Timeout = TimeSpan.FromSeconds(5) };
    }

    public async Task<LiveState> ReadAsync(CancellationToken ct)
    {
        var state = await _http.GetFromJsonAsync<SnapshotState>("api/snapshot", Json, ct);
        var targets = (state?.Targets ?? []).Select(t => new LiveTarget(
            t.Id, LiveNames.Safe(t.Name), t.Device?.Kind, t.State, t.Percent,
            t.FilesDone, t.FilesTotal, t.FilesFailed, t.FilesNoRoom,
            t.BytesDone, t.BytesTotal,
            // La velocidad del momento: la media de la sesión no dice si ahora va o está parado.
            t.State == "copy" ? t.CurrentSpeed : 0,
            t.State is "copy" or "queued" ? t.EtaSeconds : null)).ToList();
        return new LiveState(targets);
    }

    public void Dispose() => _http.Dispose();
}
