namespace Xpress.Engine.Host.Services;

/// <summary>
/// Un destino que no admite escribir sin búfer (muchos recursos SMB, algunos sistemas de ficheros)
/// hace fallar sus ficheros con <see cref="ReasonCode.UnbufferedNotSupported"/>. El engine no cambia
/// nada por su cuenta; esta app sí decide: pasa ese destino a «con búfer», lo anota en el registro y
/// reintenta lo fallado.
/// </summary>
public sealed class WriteModeFallback(CopyEngine engine, EventFeed feed)
{
    public Task StartAsync()
    {
        var listening = new TaskCompletionSource();
        _ = Task.Run(async () =>
        {
            var events = engine.Events.GetAsyncEnumerator();
            var next = events.MoveNextAsync();
            listening.TrySetResult();
            try
            {
                while (await next)
                {
                    if (events.Current is FileFailed { Code: ReasonCode.UnbufferedNotSupported } failed) Handle(failed.Transfer.TargetId);
                    next = events.MoveNextAsync();
                }
            }
            catch (OperationCanceledException) { /* cierre */ }
            finally { await events.DisposeAsync(); }
        });
        return listening.Task;
    }

    internal void Handle(int targetId)
    {
        if (engine.FindTarget(targetId) is not { } target) return;
        try
        {
            if (target.WriteMode == WriteMode.Unbuffered)
            {
                target.SetWriteMode(WriteMode.Buffered);
                var name = target.Labels.TryGetValue("name", out var label) ? label : target.Root;
                feed.Note($"{name} no admite escritura sin búfer: se usa con búfer", "warn");
            }
            // También los que fallaron justo después del cambio (ya estaban en marcha): se reintentan.
            target.RetryFailed();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or ObjectDisposedException)
        {
            feed.Note($"No se pudo pasar {target.Root} a escritura con búfer: {e.Message}", "bad");
        }
    }
}
