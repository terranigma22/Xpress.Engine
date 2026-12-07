using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>Desconexión y reconexión de dispositivos, y parciales que quedaron en ellos.</summary>
public sealed partial class CopyEngine
{
    /// <summary>El dispositivo se fue: su sesión sigue viva y su trabajo espera. Bajo <see cref="Sync"/>.</summary>
    private void MarkDisconnected(Target target)
    {
        if (!target.IsConnected) return;
        target.SetConnected(false);
        _hub.Publish(new TargetDisconnected(target.Id, target.Root));
        // Se corta la E/S que aún espera al dispositivo: sus ficheros se cierran y no quedan bloqueados.
        // Fuera del candado (ver la regla en PauseGate).
        var offline = target.Offline;
        _background.Track(Task.Run(offline.Cancel));
        // Lo que falló antes de notar la desconexión seguramente falló por ella: espera a que vuelva.
        RetryFailed(target);
    }

    /// <summary>
    /// Vuelve a poner en cola lo que falló hacia este dispositivo por un error no definitivo. Se
    /// copia entero cuando el dispositivo esté. Bajo <see cref="Sync"/>.
    /// </summary>
    private void RetryFailed(Target target, bool all = false)
    {
        var retry = target.Work.Failed.Where(t => all || t.Transient).ToList();
        foreach (var t in retry)
        {
            target.Work.Failed.Remove(t);
            target.Work.FilesFailed--;
            // Si otra copia ya va a ese mismo fichero, esa manda: este deja de contar como fallido.
            if (_state.ActiveDestinations.ContainsKey(t.DestinationPath)) { Finished(t); continue; }
            t.State = TransferState.Pending;
            t.Attempts = 0;
            t.Transient = false;
            Count(t, +1);
            t.Job.Open++;   // si el trabajo ya había terminado, el fichero se copia igual
            _state.Transfers[t.Id] = t;
            _state.Use(t);
            _state.ActiveDestinations[t.DestinationPath] = t;
            Enqueue(t);
            _journal.MarkDirty();
            var why = Texts.Reason(all ? ReasonCode.RetryFailed : ReasonCode.DeviceFailed);
            _hub.Publish(new FileRequeued(t.Info, why.Text) { Code = why.Code });
        }
    }

    internal void RetryFailedManually(Target target)
    {
        lock (Sync) RetryFailed(target, all: true);
        Kick();
    }

    /// <summary>Un parcial no se pudo borrar (el dispositivo no estaba): se borra al volver. Bajo <see cref="Sync"/> o fuera.</summary>
    internal void NoteLeftover(Transfer t, FileWriter writer, bool deleted)
    {
        if (!deleted) NoteLeftover(t, writer.PartialPath);
    }

    /// <summary>Un parcial que quedó en el dispositivo (dañado, retenido o sin borrar): se intenta borrar al volver y al terminar.</summary>
    internal void NoteLeftover(Transfer t, string partial)
    {
        lock (Sync) t.Target.Work.Leftovers.Add(Path.GetRelativePath(t.Target.Root, partial));
    }

    /// <summary>Borra los parciales que quedaron en el dispositivo y que ya nadie está escribiendo. Nunca lanza.</summary>
    private void CleanLeftovers(Target target)
    {
        List<string> paths;
        lock (Sync)
        {
            if (!target.IsConnected) return;
            var writing = _state.Transfers.Values.Where(t => t.Target == target && t.State == TransferState.Running)
                .Select(t => t.DestinationPath + FileWriter.PartialExtension).ToHashSet(Planner.PathComparer);
            paths = [.. target.Work.Leftovers.Select(r => Path.Combine(target.Root, r)).Where(p => !writing.Contains(p))];
            target.Work.Leftovers.Clear();
        }
        foreach (var path in paths)
        {
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* se queda: nunca parece completo */ }
        }
    }

    /// <summary>
    /// Reengancha una sesión desconectada en una ruta (la misma u otra): reubica las rutas de destino
    /// de todo lo pendiente y la marca como conectada. Bajo <see cref="Sync"/>.
    /// </summary>
    private void Reattach(Target target, string newRoot, string how)
    {
        var oldRoot = target.Root;
        if (!Planner.PathComparer.Equals(oldRoot, newRoot))
        {
            foreach (var t in _state.Transfers.Values.Where(x => x.Target == target).ToList())
            {
                var relative = Path.GetRelativePath(oldRoot, t.DestinationPath);
                var moved = Path.GetFullPath(Path.Combine(newRoot, relative));
                if (_state.ActiveDestinations.TryGetValue(t.DestinationPath, out var active) && ReferenceEquals(active, t))
                {
                    _state.ActiveDestinations.Remove(t.DestinationPath);
                    _state.ActiveDestinations[moved] = t;
                }
                t.DestinationPath = moved;
            }
            target.SetRoot(newRoot);
            _journal.MarkDirty();
        }
        // Reconocido por su marca, la tiene; si no, se reescribirá antes del próximo fichero.
        target.Marker.OnDisk = how == "marca";
        target.Offline = new CancellationTokenSource();   // la vieja no se libera: puede estar cancelándose
        target.SetConnected(true);
        _hub.Publish(new TargetReconnected(target.Id, oldRoot, newRoot, how));
        RetryFailed(target);
    }

    /// <summary>Tras reenganchar: se borran sus parciales viejos y se despierta a quien tenga su trabajo (fuera del candado).</summary>
    private void AfterReattach(Target target)
    {
        CleanLeftovers(target);
        SkipRestoredDone(target);
        Kick();
    }

    internal void ReconnectManually(Target target, string? newRoot)
    {
        var full = newRoot is null ? target.Root : NormalizeRoot(newRoot);
        if (!Directory.Exists(full)) throw Texts.Error(m => new DirectoryNotFoundException(m), MessageCode.FolderNotFound, full);
        lock (Sync)
        {
            if (target.IsConnected) return;
            // Si el dispositivo ya entró como destino nuevo (caso ambiguo) y no tiene nada, ese sobra.
            var other = _state.Targets.FirstOrDefault(t => t != target && t.IsConnected && Planner.PathComparer.Equals(t.Root, full));
            if (other is not null)
            {
                if (other.Work.Deliveries.FilesTotal + other.Work.FilesSkipped + other.Work.FilesFailed > 0 || other.Work.Running.Count > 0)
                    throw Texts.Error(m => new InvalidOperationException(m), MessageCode.OtherTargetBusy, full);
                _state.Targets.Remove(other);
                other.IsolatedBudget?.Pool.Clear();   // ese destino ya no existe: su RAM no se retiene
            }
            Reattach(target, full, "manual");
        }
        AfterReattach(target);
    }

    // ───────── lo que la reconexión pide al núcleo ─────────

    /// <summary>La marca de sesión de los dispositivos.</summary>
    internal SessionMarkerService Markers => _markers;

    Lock IReconnectHost.Sync => Sync;
    Lock ITelemetryHost.Sync => Sync;
    IReadOnlyCollection<Target> ITelemetryHost.RegisteredTargets => _state.Targets;
    IReadOnlyCollection<ReaderStats> ITelemetryHost.ReaderStats => _readers.AllStats;
    void ITelemetryHost.MarkDisconnected(Target target) => MarkDisconnected(target);
    IReadOnlyCollection<Target> IReconnectHost.RegisteredTargets => _state.Targets;
    void IReconnectHost.MarkDisconnected(Target target) => MarkDisconnected(target);
    void IReconnectHost.Reattach(Target target, string newRoot, string how) => Reattach(target, newRoot, how);
    void IReconnectHost.AfterReattach(Target target) => AfterReattach(target);
    void IReconnectHost.WatchDevices(ISet<Target> alive) => _explorer.WatchDevices(alive);
}
