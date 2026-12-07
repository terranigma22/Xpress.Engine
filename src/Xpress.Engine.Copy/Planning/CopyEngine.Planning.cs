using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>Planificar una tirada: expandir lo tirado, decidir destino a destino y encolar.</summary>
public sealed partial class CopyEngine
{
    // Fixed: ficheros con su ruta dentro del destino ya decidida (Clonar lista).
    private sealed record PlanRequest(CopyJob Job, IReadOnlyList<string> Paths, IReadOnlyList<(string Source, string Relative)>? Fixed = null);

    /// <summary>Encola una petición para planificarla en segundo plano. No bloquea.</summary>
    internal void Enqueue(CopyJob job, IEnumerable<string> paths, IReadOnlyList<(string Source, string Relative)>? fixedItems = null)
    {
        var list = paths.ToList();
        lock (Sync)
        {
            if (job.IsFinished)
                throw Texts.Error(m => new InvalidOperationException(m), MessageCode.JobFinished);
            if (_shutdown.IsCancellationRequested)
                throw new ObjectDisposedException(nameof(CopyEngine));
            job.BeginPlan();
        }
        if (!_plans.Writer.TryWrite(new PlanRequest(job, list, fixedItems)))
            PlanDropped(job);
    }

    private async Task RunPlannerAsync(CancellationToken ct)
    {
        await Task.Yield();
        try
        {
            await foreach (var request in _plans.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                // Un plan malo no puede llevarse por delante al planificador ni dejar el trabajo colgado.
                try
                {
                    await WaitForDeletesAsync(request.Job.Targets, ct).ConfigureAwait(false);
                    Plan(request);
                    _health.Clear("planificador");
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _health.Fault("planificador", e);
                    PlanDropped(request.Job);
                }
            }
        }
        catch (OperationCanceledException) { /* cierre normal */ }
    }

    /// <summary>Espera a que terminen los borrados en curso de esos destinos: el plan ve el disco ya borrado.</summary>
    private Task WaitForDeletesAsync(IReadOnlyList<Target> targets, CancellationToken ct)
    {
        List<Task> waits;
        lock (Sync) waits = [.. targets.Select(t => t.Work.DeletesDone?.Task).OfType<Task>()];
        return waits.Count == 0 ? Task.CompletedTask : Task.WhenAll(waits).WaitAsync(ct);
    }

    /// <summary>Recorre las rutas, crea las transferencias y las reparte a lectores y escritores.</summary>
    private void Plan(PlanRequest request)
    {
        var job = request.Job;
        var files = new List<SourceFile>();
        var failures = new List<(string Path, Reason Reason)>();
        var volumes = VolumeResolver.Snapshot();
        string VolumeFor(string path) => volumes.VolumeOf(path);
        foreach (var path in request.Paths)
        {
            try { files.AddRange(Planner.Expand([path], VolumeFor, FileFilter, Texts)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                failures.Add((path, e is FileNotFoundException or DirectoryNotFoundException
                    ? Missing(path) : new Reason(ReasonCode.Other, e.Message)));
            }
        }
        // Clonar lista: cada fichero ya trae su ruta en el destino; se lee solo del original.
        var fixedRelative = new Dictionary<SourceFile, string>(ReferenceEqualityComparer.Instance);
        foreach (var (source, relative) in request.Fixed ?? [])
        {
            var info = new FileInfo(source);
            if (!info.Exists) { failures.Add((source, Missing(source))); continue; }
            var file = new SourceFile(info.FullName, info.Length, info.LastWriteTimeUtc, VolumeFor(info.FullName), null);
            files.Add(file);
            fixedRelative[file] = relative;
        }
        files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.FullPath, b.FullPath));

        // Diferencias, Espejo, Sincronización: primero se borra y se mueve (fuera del candado: es disco),
        // y después se copia lo que falte. Si algún origen no se pudo recorrer, no se borra nada:
        // faltaría en lo tirado y se tomaría por sobrante.
        var mode = job.Options.Mode;
        var synced = mode == CopyMode.Copy ? null
            : job.Targets.ToDictionary(t => t, t => failures.Count > 0
                ? (Work: SyncRefused(t, Texts.Reason(ReasonCode.SourceIncomplete)), Done: default)
                : SyncTarget(t, request.Paths, files, job.Options, VolumeFor));

        var move = job.Options.Move is not null;
        var touched = new HashSet<MoveEntry>();
        lock (Sync)
        {
            foreach (var (path, reason) in failures)
            {
                job.PlanFailures++;
                _hub.Publish(new ItemFailed(job.Id, path, reason.Text) { Code = reason.Code });
            }

            foreach (var target in job.Targets)
            {
                HashSet<string>? moved = null;
                if (synced is not null)
                {
                    var (work, done) = synced[target];
                    if (work.Refused is { } refused)
                    {
                        job.PlanFailures++;
                        _hub.Publish(new ItemFailed(job.Id, target.Root, refused.Text) { Code = refused.Code });
                        continue;   // ese destino no se toca
                    }
                    moved = PublishSync(job, target, done);
                    if (mode == CopyMode.Differences) continue;
                }
                var free = Planner.FreeSpace(target.Root);
                var reserved = target.Work.Deliveries.TotalBytes - target.Work.Deliveries.CompletedBytes;
                // Cada destino con su estructura: el cliente puede dar una distinta a cada uno.
                var structure = StructureFor(job.Options, target);

                foreach (var file in files)
                {
                    var relative = fixedRelative.TryGetValue(file, out var cloned) ? cloned
                        : StructureResolver.Relative(file, structure, job.Options.OnlyFiles);
                    var destination = Path.GetFullPath(Path.Combine(target.Root, relative));
                    var volume = file.VolumeRoot;
                    var t = new Transfer(_state.NextTransferId(), job, target, volume, file, destination);
                    job.Transfers.Add(t);
                    // Al mover, la copia que ya va hacia ese fichero de destino se espera antes de quitar el origen.
                    var waitFor = move && _state.ActiveDestinations.TryGetValue(destination, out var active) ? active : null;

                    if (file.Length == 0 && !Options.CopyEmptyFiles)
                        Skip(t, ReasonCode.EmptyFile);
                    else if (Planner.PathComparer.Equals(destination, file.FullPath))
                        Skip(t, ReasonCode.SameFile);
                    else if (_state.ActiveDestinations.ContainsKey(destination))
                        Skip(t, ReasonCode.AlreadyQueued);
                    else if (moved is not null && moved.Contains(destination))
                        Skip(t, ReasonCode.MovedInPlace);
                    else if ((job.Options.SkipIdentical || mode != CopyMode.Copy) && Planner.IsIdentical(file, destination, job.Options.IdenticalTolerance))
                        Skip(t, ReasonCode.AlreadyThere);
                    else if (free is long available && reserved + file.Length > available)
                        FailForGood(t, Texts.Reason(ReasonCode.NotEnoughSpace), countAsOpen: false);
                    else
                    {
                        reserved += file.Length;
                        t.Repeat = IsDelivered(target, relative);
                        // Entregado pero ya no está (borrado fuera y aún sin aviso): deja de contar ya,
                        // y el total vuelve a sumarlo desde ahora como pendiente, no al terminar.
                        if (t.Repeat && target.Work.Deliveries.Contains(relative) && !File.Exists(destination))
                            target.Work.Deliveries.Forget(relative);
                        t.Returning = t.Repeat && !target.Work.Deliveries.Contains(relative);
                        // Una tirada nueva: lo cancelado antes deja de pesar en el progreso.
                        target.Work.CancelledRecentFiles = 0;
                        target.Work.CancelledRecentBytes = 0;
                        Count(t, +1);
                        job.Open++;
                        _state.Transfers[t.Id] = t;
                        _state.Use(t);
                        _state.ActiveDestinations[destination] = t;
                        Enqueue(t);
                    }
                    if (move) NoteMoveLeg(job, file, t, relative, t.SkipCode == ReasonCode.AlreadyQueued ? waitFor : null, touched);
                }
            }
            // Lo que ya está en todos los destinos se puede quitar ya (y lo imposible se queda ya).
            foreach (var entry in touched) EvaluateMove(entry);
            job.EndPlan();
            job.TryFinish(_hub);
            _journal.MarkDirty();
        }
        Kick();
    }

    private void PlanDropped(CopyJob job)
    {
        lock (Sync)
        {
            job.EndPlan();
            job.TryFinish(_hub);
        }
    }

    /// <summary>Un origen que no existe: si se movió en la sesión, se dice así.</summary>
    private Reason Missing(string path)
    {
        lock (Sync) return Texts.Reason(_moves.WasMoved(Path.GetFullPath(path)) ? ReasonCode.SourceMoved : ReasonCode.SourceMissing);
    }

    /// <summary>La estructura de un destino en un trabajo: la que diga el cliente para él, o la general.</summary>
    private static Structure StructureFor(CopyOptions options, Target target) =>
        options.StructureOf?.Invoke(target) ?? options.Structure;
}
