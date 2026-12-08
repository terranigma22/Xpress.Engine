using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// Un trabajo: rutas de uno o varios orígenes hacia unos destinos. Se le pueden seguir tirando
/// rutas mientras copia; cada una se encola y el engine la reparte.
/// </summary>
public sealed class CopyJob
{
    private readonly CopyEngine _engine;
    private readonly TaskCompletionSource<JobResult> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource _planned = NewPlanned(completed: true);
    private int _pendingPlans;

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

    /// <summary>Termina cuando todo acabó (copiado, omitido, fallido o cancelado).</summary>
    public Task<JobResult> Completion => _completion.Task;

    /// <summary>
    /// Termina cuando todo lo tirado hasta ahora ya se recorrió y está en cola (por ejemplo, para
    /// ver la lista de ficheros con <see cref="GetTransfers"/>).
    /// </summary>
    public Task WhenPlanned
    {
        get { lock (_engine.Sync) return _planned.Task; }
    }

    /// <summary>Tira más rutas a este trabajo. Vuelve al instante.</summary>
    public void Add(IEnumerable<string> paths) => _engine.Enqueue(this, paths);

    public void Add(string path) => Add([path]);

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
    internal int PlanFailures { get; set; }
    /// <summary>Orígenes que este trabajo mueve.</summary>
    internal HashSet<string> MoveSources { get; } = new(Planner.PathComparer);
    internal int SourcesRemoved { get; set; }
    /// <summary>Orígenes que se están comprobando y quitando: el trabajo espera a saber cómo acaban.</summary>
    internal int Removing { get; set; }
    internal bool IsFinished => _completion.Task.IsCompleted;

    internal void BeginPlan()
    {
        if (_pendingPlans++ == 0) _planned = NewPlanned(completed: false);
    }

    internal void EndPlan()
    {
        // RunContinuationsAsynchronously: completarla bajo el candado no ejecuta código ajeno aquí.
        if (--_pendingPlans == 0) _planned.TrySetResult();
    }

    internal void TryFinish(EventHub hub)
    {
        if (Open > 0 || _pendingPlans > 0 || Removing > 0 || _completion.Task.IsCompleted) return;
        var result = new JobResult(
            Transfers.Count(t => t.State == TransferState.Completed),
            Transfers.Count(t => t.State == TransferState.Skipped && t.SkipCode != ReasonCode.NoRoom),
            Transfers.Count(t => t.State == TransferState.Failed) + PlanFailures,
            Transfers.Count(t => t.State == TransferState.Cancelled),
            SourcesRemoved,
            MoveSources.Count - SourcesRemoved,
            Transfers.Count(t => t.SkipCode == ReasonCode.NoRoom));
        hub.Publish(new JobFinished(Id, result));
        _completion.TrySetResult(result);
    }

    private static TaskCompletionSource NewPlanned(bool completed)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (completed) tcs.SetResult();
        return tcs;
    }
}
