namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Arma las líneas del historial del día y las manda a su destino (<see cref="IHistorySink"/>). Sin
/// destino, no hace nada. No tiene estado propio que proteger: el destino encola y vuelve.
/// </summary>
internal sealed class HistoryLog(IHistorySink? sink, bool ownsSink, IClock clock) : IAsyncDisposable
{
    /// <summary>Un fichero copiado o fallido.</summary>
    public void File(Transfer t, HistoryEvent what, string? reason = null)
    {
        if (sink is null) return;
        var now = clock.UtcNow;
        var ms = t.StartedUtc is { } started ? Math.Max(0, (long)(now - started).TotalMilliseconds) : 0;
        sink.Write(new HistoryEntry(now, what, t.Target.SessionId, t.Target.Root, t.Target.Identity.Values, t.Target.Labels,
            Path.GetRelativePath(t.Target.Root, t.DestinationPath), t.File.FullPath, t.File.Length,
            what == HistoryEvent.Copied && t.Repeat, ms, reason));
    }

    /// <summary>Algo que pasa en el dispositivo sin ser una copia (mover, borrar, un cambio de fuera).</summary>
    public void Device(Target target, HistoryEvent what, string path, string source, long size, string? reason = null) =>
        sink?.Write(new HistoryEntry(clock.UtcNow, what, target.SessionId, target.Root, target.Identity.Values, target.Labels,
            path, source, size, false, 0, reason));

    /// <summary>Cierra el destino si es el de serie; uno del cliente lo cierra el cliente.</summary>
    public async ValueTask DisposeAsync()
    {
        if (ownsSink && sink is IAsyncDisposable disposable) await disposable.DisposeAsync().ConfigureAwait(false);
    }
}
