using Xpress.Engine.Copy.Internal;
using static Xpress.Engine.Copy.Internal.ExplorerPaths;

namespace Xpress.Engine.Copy;

/// <summary>
/// Lo que el explorador (<see cref="ExplorerService"/>) pide al núcleo: qué se está copiando, qué
/// falló o se entregó, y qué cambia en las cuentas cuando se borra o renombra algo.
/// </summary>
public sealed partial class CopyEngine : IExplorerHost
{
    /// <summary>Motivo en el historial de lo que se borró sin el engine.</summary>
    public const string OutsideDeleteReason = "Borrado fuera de la app";

    /// <summary>Motivo en el historial de lo que se copió al destino sin el engine.</summary>
    public const string OutsideCopyReason = "Copiado fuera de la app";

    /// <summary>El explorador de los destinos.</summary>
    internal ExplorerService Explorer => _explorer;

    IReadOnlyList<Target> IExplorerHost.TargetsSnapshot()
    {
        lock (Sync) return [.. _state.Targets];
    }

    bool IExplorerHost.IsRegistered(Target target)
    {
        lock (Sync) return _state.Targets.Contains(target);
    }

    ExplorerView IExplorerHost.ViewUnder(Target target, string prefix)
    {
        lock (Sync)
        {
            List<LiveEntry> live = [.. _state.Transfers.Values
                .Where(t => t.Target == target && !t.IsTerminal && t.DestinationPath.StartsWith(prefix, PathCase))
                .Select(t => new LiveEntry(t.DestinationPath,
                    t.Writing ? EntryState.Copying : EntryState.Queued,
                    t.Writing && t.File.Length > 0 ? Math.Clamp((double)t.BytesWritten / t.File.Length, 0, 1) : 0,
                    t.File.Length))];
            var failed = target.Work.Failed.Where(t => t.DestinationPath.StartsWith(prefix, PathCase))
                .Select(t => t.DestinationPath).ToHashSet(Planner.PathComparer);
            var delivered = target.Work.Deliveries.Paths.ToHashSet(Planner.PathComparer);
            return new ExplorerView(live, failed, delivered);
        }
    }

    bool IExplorerHost.IsBusy(Target target, string full)
    {
        lock (Sync) return IsBusy(target, full);
    }

    bool IExplorerHost.IsWriting(Target target)
    {
        lock (Sync) return _state.Transfers.Values.Any(t => t.Target == target && t.Writing);
    }

    bool IExplorerHost.HasLiveAt(Target target, string full)
    {
        var inside = WithSeparator(full);
        lock (Sync)
            return _state.Transfers.Values.Any(t => t.Target == target && !t.IsTerminal
                && (Planner.PathComparer.Equals(t.DestinationPath, full) || t.DestinationPath.StartsWith(inside, PathCase)));
    }

    /// <summary>
    /// Ejecuta un borrado en el destino: se niega sin hacer nada si algo de <paramref name="items"/> se
    /// está copiando o espera turno. Mientras dura, el planificador no decide nada para este destino: si
    /// no, podría omitir un fichero «idéntico» que se borra justo después, o el borrado quitaría una copia nueva.
    /// </summary>
    T IExplorerHost.WhileDeleting<T>(Target target, IReadOnlyList<string> items, Func<T> work)
    {
        lock (Sync)
        {
            foreach (var full in items)
                if (IsBusy(target, full)) throw Texts.Error(m => new InvalidOperationException(m), MessageCode.BeingCopied, Path.GetFileName(full));
            target.Work.DeletesRunning++;
            target.Work.DeletesDone ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try
        {
            return work();
        }
        finally
        {
            TaskCompletionSource? done = null;
            lock (Sync)
            {
                // Borrar deja sitio: el libre se pregunta otra vez en cuanto esté quieto.
                target.Work.FreeStale = true;
                if (--target.Work.DeletesRunning == 0)
                {
                    done = target.Work.DeletesDone;
                    target.Work.DeletesDone = null;
                }
            }
            done?.TrySetResult();   // fuera del candado
            RoomMayHaveFreed(target);   // borrar deja sitio: lo que no cabía quizá ya sí
        }
    }

    void IExplorerHost.Deleted(Target target, IReadOnlyList<(string Rel, long Length)> deleted)
    {
        lock (Sync)
            foreach (var (rel, length) in deleted)
            {
                target.Work.Deliveries.Forget(rel);
                _history.Device(target, HistoryEvent.Deleted, rel, "", length);
                _hub.Publish(new FileDeleted(0, target.Id, rel, length));
            }
    }

    void IExplorerHost.DeletedOutside(Target target, IReadOnlyList<(string Rel, long Length)> gone, ISet<string> back)
    {
        var root = target.Root;
        lock (Sync)
        {
            foreach (var (rel, length) in gone)
            {
                if (back.Contains(rel) || _state.ActiveDestinations.ContainsKey(Path.GetFullPath(Path.Combine(root, rel)))) continue;
                // Ya no está: una tirada nueva lo vuelve a copiar y deja de contar en el dispositivo.
                target.Work.Deliveries.Forget(rel);
                _history.Device(target, HistoryEvent.Deleted, rel, "", length, OutsideDeleteReason);
                _hub.Publish(new FileDeleted(0, target.Id, rel, length));
            }
            // Se borró desde fuera: el libre cambió y hay que preguntarlo otra vez.
            if (gone.Count > 0) target.Work.FreeStale = true;
        }
        if (gone.Count > 0) RoomMayHaveFreed(target);   // se borró desde fuera: quizá ya cabe algo
    }

    void IExplorerHost.CopiedOutside(Target target, IReadOnlyList<(string Rel, long Length)> arrived)
    {
        lock (Sync)
            foreach (var (rel, length) in arrived)
                _history.Device(target, HistoryEvent.Copied, rel, "", length, OutsideCopyReason);
    }

    void IExplorerHost.Renamed(Target target, string oldRel, string newRel)
    {
        lock (Sync)
        {
            target.Work.Deliveries.RenamePrefix(oldRel, newRel, PathCase);
            target.Work.Order.Move(oldRel, newRel);
            target.Work.Order.RenamePrefix(oldRel, newRel, PathCase);
        }
    }

    /// <summary>Hay trabajo vivo en esa ruta (o dentro, si es carpeta). Bajo <see cref="Sync"/>.</summary>
    private bool IsBusy(Target target, string full)
    {
        var inside = WithSeparator(full);
        return _state.Transfers.Values.Any(t => t.Target == target && !t.IsTerminal
            && (Planner.PathComparer.Equals(t.DestinationPath, full)
                || t.DestinationPath.StartsWith(inside, PathCase)
                || full.StartsWith(t.DestinationPath + ".", PathCase) && full.EndsWith(PartFiles.Extension, PathCase)));
    }
}
