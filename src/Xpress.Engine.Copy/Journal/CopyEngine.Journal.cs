using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>Diario de la sesión: guardar lo pendiente y reanudarlo en otra sesión.</summary>
public sealed partial class CopyEngine
{

    /// <summary>Lo que le queda a cada destino, para el diario. Null si no queda nada.</summary>
    public JournalSession? GetJournal()
    {
        lock (Sync)
        {
            var targets = new List<JournalTarget>();
            foreach (var target in _state.Targets)
            {
                var open = _state.Transfers.Values.Where(t => t.Target == target).Concat(target.Work.Failed.Where(f => f.Transient))
                    .OrderBy(t => t.Id).Select(FileOf).ToList();
                var failed = target.Work.Failed.Where(f => !f.Transient).OrderBy(t => t.Id).Select(FileOf).ToList();
                if (open.Count + failed.Count == 0) continue;
                targets.Add(new JournalTarget(target.SessionId, target.Root, target.Identity.Values, JournalConfig.Of(target.Config),
                    target.Marker.Failed, [.. target.Work.Deliveries.All], open, failed, target.Labels));
            }
            if (targets.Count == 0) return null;
            var moves = _moves.Open.Select(MoveOf).ToList();
            return new JournalSession(Clock.UtcNow, targets, moves.Count == 0 ? null : moves);
        }

        static JournalMove MoveOf(MoveEntry e) => new(e.Source, e.Read.Length, e.Read.LastWriteUtc, e.Options.Removal,
            e.Options.RemoveEmptyFolders, e.Read.DropFolder, [.. e.Legs.Values
                .Where(l => !e.Dropped.Contains(l.Session))   // un destino cancelado entero ya no cuenta
                .Select(l => new JournalMoveLeg(l.Session, l.Relative,
                    l.Done || l.Transfer is { State: TransferState.Completed } or { State: TransferState.Skipped, SkipCode: ReasonCode.AlreadyThere },
                    l.Root))]);

        static JournalFile FileOf(Transfer t) =>
            new(t.File.FullPath, t.File.Length, t.File.LastWriteUtc, Path.GetRelativePath(t.Target.Root, t.DestinationPath));
    }

    /// <summary>
    /// Continúa una sesión de un diario (tras un apagón o una sesión guardada). Cada destino vuelve
    /// con su misma sesión, lo entregado y su cola, y espera desconectado: en cuanto su dispositivo
    /// aparece (con su marca), se reengancha solo. Si ese destino ya está en el engine, su cola se le
    /// suma. Lo que ya está completo en el dispositivo no se vuelve a copiar.
    /// Devuelve el trabajo con lo restaurado, o null si no había nada.
    /// </summary>
    public CopyJob? Restore(JournalSession session, CopyOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        options ??= new CopyOptions();
        var volumes = VolumeResolver.Snapshot();
        string VolumeFor(string path) => volumes.VolumeOf(path);

        // Dónde está ahora cada dispositivo: su marca lo dice. Puede que el cliente ya lo registrara
        // al arrancar como destino nuevo (vacío), en su ruta de antes o en otra.
        List<string> roots;
        lock (Sync) roots = [.. session.Targets.Select(e => NormalizeRoot(e.Root)), .. _state.Targets.Where(IsEmptyConnected).Select(t => t.Root)];
        var markers = roots.Distinct(Planner.PathComparer)
            .Select(r => (Root: r, Marker: Directory.Exists(r) ? SessionMarker.Read(r) : null))
            .Where(m => m.Marker is not null).ToList();
        // Sin marca (terminó justo antes del apagón y la quitó): en su ruta, sin marca de otra sesión
        // y con sus ficheros ya completos.
        foreach (var entry in session.Targets)
        {
            var root = NormalizeRoot(entry.Root);
            if (markers.Any(m => m.Marker == entry.SessionId) || !Directory.Exists(root) || SessionMarker.Read(root) is not null) continue;
            var evidence = entry.Delivered.Any(d => IsComplete(new SourceFile(d.SourcePath, d.Length, d.SourceLastWriteUtc, "", null), Path.Combine(root, d.RelativePath)))
                || entry.Pending.Any(f => IsComplete(new SourceFile(f.Source, f.Length, f.LastWriteUtc, "", null), Path.Combine(root, f.Destination)));
            if (evidence) markers.Add((root, entry.SessionId));
        }

        // Lo que ya está completo en el dispositivo (se terminó justo antes del apagón, sin tiempo de
        // anotarlo) no se vuelve a copiar. Se mira antes de encolar: un lector lo cogería al instante.
        Dictionary<Guid, string> present;
        lock (Sync) present = _state.Targets.Where(t => t.IsConnected).ToDictionary(t => t.SessionId, t => t.Root);
        var complete = new HashSet<(Guid, string)>();
        foreach (var entry in session.Targets)
        {
            var root = present.GetValueOrDefault(entry.SessionId) ?? markers.FirstOrDefault(m => m.Marker == entry.SessionId).Root;
            if (root is null) continue;
            foreach (var f in entry.Pending)
                if (IsComplete(new SourceFile(f.Source, f.Length, f.LastWriteUtc, "", null), Path.Combine(root, f.Destination)))
                    complete.Add((entry.SessionId, f.Destination));
        }

        CopyJob job;
        lock (Sync)
        {
            if (_shutdown.IsCancellationRequested) throw new ObjectDisposedException(nameof(CopyEngine));
            var restored = new List<(JournalTarget Entry, Target Target)>();
            foreach (var entry in session.Targets)
            {
                var root = NormalizeRoot(entry.Root);
                var identity = new DeviceIdentity(entry.Identity);
                var target = _state.Targets.FirstOrDefault(t => t.SessionId == entry.SessionId);
                if (target is null)
                {
                    var config = entry.ToConfig();
                    Validate(config);
                    // Con su marca a la vista, está conectado; el destino vacío que se registró ahí sobra.
                    var found = markers.FirstOrDefault(m => m.Marker == entry.SessionId).Root;
                    if (found is not null)
                    {
                        root = found;
                        var empty = _state.Targets.FirstOrDefault(t => Planner.PathComparer.Equals(t.Root, found) && IsEmptyConnected(t));
                        if (empty is not null)
                        {
                            _state.Targets.Remove(empty);
                            empty.IsolatedBudget?.Pool.Clear();   // ese destino ya no existe: su RAM no se retiene
                        }
                    }
                    target = new Target(this, _state.NextTargetId(), root, config, identity, entry.SessionId)
                    {
                        Labels = entry.Labels ?? new Dictionary<string, string>(),
                    };
                    target.Marker.Failed = entry.MarkerFailed;
                    target.Marker.OnDisk = found is not null;   // su marca está ahí: se quita al terminar
                    target.SetConnected(found is not null);
                    _state.Targets.Add(target);
                }
                foreach (var d in entry.Delivered) target.Work.Deliveries.Restore(d);
                target.Work.Deliveries.TrimSample();
                restored.Add((entry, target));
            }

            job = new CopyJob(this, _state.NextJobId(), [.. restored.Select(r => r.Target).Distinct()], options);
            foreach (var (entry, target) in restored)
            {
                foreach (var f in entry.Pending)
                {
                    var t = RestoredTransfer(job, target, f, VolumeFor);
                    if (_state.ActiveDestinations.ContainsKey(t.DestinationPath)) continue;   // ya va hacia ahí
                    job.Transfers.Add(t);
                    t.Repeat = IsDelivered(target, f.Destination);
                    t.Returning = t.Repeat && !target.Work.Deliveries.Contains(f.Destination);
                    t.Restored = true;
                    Count(t, +1);
                    job.Open++;
                    _state.Transfers[t.Id] = t;
                    _state.Use(t);
                    _state.ActiveDestinations[t.DestinationPath] = t;
                    if (target.IsConnected && complete.Contains((entry.SessionId, f.Destination))) CompleteAlreadyThere(t, finish: false);
                    else Enqueue(t);
                }
                foreach (var f in entry.Failed)
                {
                    var t = RestoredTransfer(job, target, f, VolumeFor);
                    job.Transfers.Add(t);
                    t.State = TransferState.Failed;
                    target.Work.FilesFailed++;
                    target.Work.Failed.Add(t);
                    _state.Use(t);   // se puede reintentar: aún leerá su origen
                }
            }
            RestoreMoves(session, job, VolumeFor);
            _journal.MarkDirty();
            job.TryFinish(_hub);
            foreach (var target in job.Targets.Where(t => !t.Work.HasOpenWork)) _markers.ReleaseLater(target);
        }
        Kick();
        return job;
    }

    /// <summary>
    /// Rehace lo que se estaba moviendo: cada destino con su transferencia restaurada o ya entregado.
    /// Un destino que no se puede seguir (no está en el diario) deja el origen donde está. Bajo <see cref="Sync"/>.
    /// </summary>
    private void RestoreMoves(JournalSession session, CopyJob job, Func<string, string> volumeOf)
    {
        var touched = new List<MoveEntry>();
        foreach (var m in session.Moves ?? [])
        {
            var source = Path.GetFullPath(m.Source);
            var file = new SourceFile(source, m.Length, m.LastWriteUtc, volumeOf(source), m.DropFolder);
            var entry = _moves.EntryFor(file, job, new MoveOptions { Removal = m.Removal, RemoveEmptyFolders = m.RemoveEmptyFolders });
            job.MoveSources.Add(source);
            var lost = m.Removal == SourceRemoval.Recycle && _recycleBin is null;
            foreach (var leg in m.Legs)
            {
                var target = _state.Targets.FirstOrDefault(t => t.SessionId == leg.SessionId);
                // Un destino que ya terminó no vuelve con el diario: lo entregado se comprueba en su raíz.
                if (target is null && (!leg.Done || leg.Root is null)) { lost = true; break; }
                var transfer = leg.Done || target is null ? null : job.Transfers.FirstOrDefault(t => t.Target == target
                    && Planner.PathComparer.Equals(RelativeOf(t), leg.Destination));
                _moves.AddLeg(entry, leg.SessionId, target, target?.Root ?? leg.Root!, leg.Destination, transfer, leg.Done);
            }
            if (lost) KeepSource(entry, Texts.Reason(ReasonCode.MoveIncomplete));
            else touched.Add(entry);
        }
        foreach (var entry in touched) EvaluateMove(entry);
    }

    /// <summary>Un destino conectado sin nada hecho ni pendiente (recién registrado). Bajo <see cref="Sync"/>.</summary>
    private bool IsEmptyConnected(Target t) =>
        t.IsConnected && t.Work.Deliveries.FilesTotal + t.Work.FilesSkipped + t.Work.FilesFailed + t.Work.RepeatsOpen == 0 && t.Work.Running.Count == 0
        && t.Work.Deliveries.Count == 0 && !_state.Transfers.Values.Any(x => x.Target == t);

    private Transfer RestoredTransfer(CopyJob job, Target target, JournalFile f, Func<string, string> volumeOf)
    {
        var source = Path.GetFullPath(f.Source);
        var volume = volumeOf(source);
        var file = new SourceFile(source, f.Length, f.LastWriteUtc, volume, null);
        var destination = Path.GetFullPath(Path.Combine(target.Root, f.Destination));
        return new Transfer(_state.NextTransferId(), job, target, volume, file, destination);
    }

    /// <summary>
    /// Lo restaurado de un diario que ya está completo en el dispositivo (se terminó justo antes del
    /// apagón, sin tiempo de anotarlo) se da por copiado. Un fichero con su nombre final, su tamaño y
    /// su fecha está completo. E/S fuera del candado. Nunca lanza.
    /// </summary>
    private void SkipRestoredDone(Target target)
    {
        List<Transfer> restored;
        lock (Sync)
        {
            if (!target.IsConnected) return;
            restored = [.. _state.Transfers.Values.Where(t => t.Target == target && t.Restored)];
            foreach (var t in restored) t.Restored = false;   // se mira una sola vez
        }
        var done = restored.Where(t => IsComplete(t.File, t.DestinationPath)).ToList();
        if (done.Count == 0) return;

        bool idle;
        lock (Sync)
        {
            foreach (var t in done)
            {
                if (t.State != TransferState.Pending || !t.Queued) continue;   // ya se está copiando
                Dequeue(t);
                CompleteAlreadyThere(t);
            }
            idle = !target.Work.HasOpenWork;
        }
        if (idle) _markers.ReleaseIfIdle(target);
    }
}
