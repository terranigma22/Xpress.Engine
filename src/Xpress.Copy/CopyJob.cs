using Xpress.Copy.Internal;

namespace Xpress.Copy;

/// <summary>Un trabajo: ficheros de uno o varios orígenes hacia unos destinos.</summary>
public sealed class CopyJob
{
    private readonly CopyEngine _engine;
    private readonly TaskCompletionSource<JobResult> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal CopyJob(CopyEngine engine, long id, IReadOnlyList<Target> targets, CopyOptions options)
    {
        _engine = engine;
        Id = id;
        Targets = targets;
        Options = options;
    }

    public long Id { get; }
    public IReadOnlyList<Target> Targets { get; }
    public CopyOptions Options { get; }

    /// <summary>Termina cuando todos los ficheros acabaron (copiados, omitidos, fallidos o cancelados).</summary>
    public Task<JobResult> Completion => _completion.Task;

    /// <summary>Añade más ficheros a este trabajo mientras copia.</summary>
    public void Add(Source source) => _engine.AddToJob(this, source);

    public void Add(string path) => Add(Source.Paths(path));

    /// <summary>Cancela un fichero hacia un destino. Los demás destinos siguen.</summary>
    public void CancelFile(long transferId) => _engine.CancelTransfer(transferId);

    public void Cancel() => _engine.CancelJob(this);

    public IReadOnlyList<TransferInfo> GetTransfers()
    {
        lock (_engine.Sync) return [.. Transfers.Select(t => t.Info)];
    }

    // Estado bajo CopyEngine.Sync.
    internal List<Transfer> Transfers { get; } = [];
    internal int Open { get; set; }

    internal void TryFinish(EventHub hub)
    {
        if (Open > 0 || _completion.Task.IsCompleted) return;
        var result = new JobResult(
            Transfers.Count(t => t.State == TransferState.Completed),
            Transfers.Count(t => t.State == TransferState.Skipped),
            Transfers.Count(t => t.State == TransferState.Failed),
            Transfers.Count(t => t.State == TransferState.Cancelled));
        hub.Publish(new JobFinished(Id, result));
        _completion.TrySetResult(result);
    }
}
