using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>Ciclo de vida de una transferencia: empezar, avanzar, completar, cancelar, reintentar o fallar.</summary>
public sealed partial class CopyEngine
{
    internal void MarkRunning(Transfer t)
    {
        lock (Sync)
        {
            t.State = TransferState.Running;
            t.Target.Work.Running.Add(t);
        }
    }

    internal void OnStarted(Transfer t)
    {
        t.Writing = true;
        t.StartedUtc = Clock.UtcNow;
        t.Target.Speed.LastProgressUtc = Clock.UtcNow;
        Io.OnStarted(t.Info);
        _hub.Publish(new FileStarted(t.Info));
    }

    /// <summary>
    /// Vuelve a leer tamaño y fecha del origen al empezar un intento, y ajusta los totales del
    /// destino si cambió desde que se planificó. Devuelve la foto que se va a copiar.
    /// </summary>
    internal SourceFile RefreshSource(Transfer t)
    {
        var fresh = Planner.Refresh(t.File);
        lock (Sync)
        {
            // Se cambió de lector mientras se leía: este intento lee lo que ya abrió, pero el fichero
            // queda apuntando al nuevo origen para los siguientes.
            if (!Planner.PathComparer.Equals(t.File.FullPath, fresh.FullPath)) return fresh;
            Count(t, -1);
            t.File = fresh;
            // Si el origen cambió, ya no es el mismo fichero entregado: es contenido nuevo y cuenta.
            Count(t, +1);
        }
        return fresh;
    }

    internal void OnProgress(Transfer t, int bytes)
    {
        t.AddBytes(bytes);
        if (t.CountsAsNew) t.Target.Work.AddRunningBytes(bytes);
        t.Target.Speed.AddWritten(bytes);
    }

    internal void OnCompleted(Transfer t)
    {
        bool idle;
        lock (Sync)
        {
            LeaveRunning(t, completed: true);
            t.State = TransferState.Completed;
            var deliveries = t.Target.Work.Deliveries;
            Deliver(t);
            ForgetFailed(t);   // ya está en el dispositivo: un fallo anterior de esa ruta deja de contar
            t.Job.Open--;
            deliveries.Sample.Add((RelativeOf(t), t.File.Length));
            deliveries.TrimSample();
            Forget(t);
            Finished(t);
            _journal.MarkDirty();
            _history.File(t, HistoryEvent.Copied);
            _hub.Publish(new FileCompleted(t.Info, t.Repeat));
            idle = !t.Target.Work.HasOpenWork;
            // Terminó su trabajo: el libre de verdad, ya con todo en el disco.
            if (idle) t.Target.Work.FreeStale = true;
            if (!idle) t.Job.TryFinish(_hub);
        }
        if (!idle) return;
        // Era lo último de este dispositivo: se quita su marca ANTES de dar el trabajo por terminado,
        // así nunca queda en la memoria del cliente aunque la retire en cuanto termina.
        CleanLeftovers(t.Target);   // parciales viejos (dañados o sin borrar): se intenta otra vez
        _markers.ReleaseIfIdle(t.Target);
        lock (Sync) t.Job.TryFinish(_hub);
    }

    internal void OnCancelled(Transfer t)
    {
        lock (Sync)
        {
            if (t.IsTerminal) return;
            if (t.State == TransferState.Running) LeaveRunning(t);
            if (t.Queued) Dequeue(t);
            t.State = TransferState.Cancelled;
            Count(t, -1);
            t.Target.Work.FilesCancelled++;
            // Quitado de la lista de trabajo: el usuario lo sacó del trabajo, no lo dejó a medias. No
            // cuenta en lo que se ve de la tirada (el destino acaba «terminado», no «cancelado»).
            if (!t.RemovedFromWork)
            {
                t.Target.Work.CancelledRecentFiles++;
                t.Target.Work.CancelledRecentBytes += t.File.Length;
            }
            t.Job.Open--;
            Forget(t);
            Finished(t);
            _journal.MarkDirty();
            _hub.Publish(new FileCancelled(t.Info));
            t.Job.TryFinish(_hub);
            if (!t.Target.Work.HasOpenWork) TargetIdle(t.Target);
        }
    }

    /// <summary>Un destino compartido pausado se soltó: vuelve a la cola y se copiará entero.</summary>
    internal void Requeue(Transfer t, ReasonCode reason)
    {
        lock (Sync)
        {
            if (t.IsTerminal) return;
            if (t.IsCancelled) { OnCancelled(t); return; }
            LeaveRunning(t);
            t.State = TransferState.Pending;
            Enqueue(t);
            var why = Texts.Reason(reason);
            _hub.Publish(new FileRequeued(t.Info, why.Text) { Code = why.Code });
        }
        Kick();
    }

    /// <summary>
    /// Falló un intento. Si el error es definitivo (disco lleno, fichero demasiado grande...) falla
    /// ya. Si el dispositivo ya no está, el fichero espera a que vuelva sin gastar reintentos.
    /// Si no, antes de contar el intento se comprueba un momento el dispositivo: al desconectarlo,
    /// el error de escritura llega antes de que la unidad desaparezca. Agotados los reintentos,
    /// falla, pero no se pierde: se vuelve a copiar si ese dispositivo se desconecta o vuelve.
    /// </summary>
    internal void OnAttemptFailed(Transfer t, Exception error)
    {
        var gone = !t.Target.IsConnected || !t.Target.RootExists;
        var permanent = Errors.Permanent(error) is not null ? Texts.Reason(error) : (Reason?)null;
        lock (Sync)
        {
            if (t.IsTerminal) return;
            if (t.IsCancelled) { OnCancelled(t); return; }
            if (t.State == TransferState.Running) LeaveRunning(t);

            if (gone)
            {
                WaitForDevice(t);
            }
            else if (permanent is not null)
            {
                Count(t, -1);
                FailForGood(t, permanent.Value, countAsOpen: true);
            }
            else
            {
                t.State = TransferState.Pending;   // fuera de la cola mientras se comprueba el dispositivo
                _background.Track(ProbeThenRetryAsync(t, error));
                return;
            }
        }
        Kick();
    }

    /// <summary>El dispositivo no está: el fichero espera en su cola, sin gastar reintentos, a que vuelva. Bajo <see cref="Sync"/>.</summary>
    private void WaitForDevice(Transfer t)
    {
        MarkDisconnected(t.Target);
        t.State = TransferState.Pending;
        Enqueue(t);
        var why = Texts.Reason(ReasonCode.TargetDisconnected);
        _hub.Publish(new FileRequeued(t.Info, why.Text) { Code = why.Code });
    }


    /// <summary>
    /// Tras un error de escritura: vigila el dispositivo durante <see cref="EngineTimings.DeviceProbeWindow"/>.
    /// Si deja de responder, es una desconexión; si sigue bien, cuenta el intento y reintenta
    /// (tras su espera) o falla. Nunca lanza.
    /// </summary>
    private async Task ProbeThenRetryAsync(Transfer t, Exception error)
    {
        try
        {
            var delays = t.Job.Options.RetryDelays;
            var delay = delays.Count == 0 ? TimeSpan.Zero : delays[Math.Min(t.Attempts + 1, delays.Count) - 1];
            // Un error de red da más margen: un recurso SMB tarda en dejar de responder del todo.
            var network = Errors.Disconnected(error);
            var until = Clock.UtcNow + (network ? Timings.NetworkProbeWindow : Timings.DeviceProbeWindow);
            while (true)
            {
                if (!await ReconnectMonitor.RespondsAsync(t.Target).ConfigureAwait(false))
                {
                    lock (Sync)
                    {
                        if (t.State != TransferState.Pending || t.Queued) return;   // cancelado mientras
                        WaitForDevice(t);
                    }
                    Kick();
                    return;
                }
                if (Clock.UtcNow >= until) break;
                await Task.Delay(200, _shutdown.Token).ConfigureAwait(false);
            }

            // El destino responde. Con un error de red, quien falla puede ser el origen (una carpeta
            // de red de la que se lee): el fichero espera a que vuelva sin gastar un intento.
            if (network && !await SourceRespondsAsync(t).ConfigureAwait(false))
            {
                if (await WaitForSourceAsync(t).ConfigureAwait(false))
                {
                    lock (Sync)
                    {
                        if (t.State != TransferState.Pending || t.Queued) return;
                        Enqueue(t);
                    }
                    Kick();
                    return;
                }
            }

            lock (Sync)
            {
                if (t.State != TransferState.Pending || t.Queued) return;
                if (t.IsCancelled) { OnCancelled(t); return; }
                if (!t.Target.IsConnected) { WaitForDevice(t); }
                else if (++t.Attempts <= t.Job.Options.Retries)
                {
                    var why = Texts.Reason(error);
                    _hub.Publish(new FileRetrying(t.Info, t.Attempts, why.Text) { Code = why.Code });
                    // La espera del reintento cuenta desde aquí: la comprobación del dispositivo va antes.
                    if (delay <= TimeSpan.Zero) Enqueue(t);
                    else _background.Track(RequeueAfterAsync(t, delay));
                }
                else
                {
                    Count(t, -1);
                    t.Transient = true;
                    FailForGood(t, Texts.Reason(error), countAsOpen: true);
                }
            }
            Kick();
        }
        catch (OperationCanceledException)
        {
            OnCancelled(t);   // el engine se cierra
        }
    }

    /// <summary>Si la raíz del volumen de origen responde, con plazo: si tarda, se da por que no.</summary>
    private async Task<bool> SourceRespondsAsync(Transfer t)
    {
        var root = t.File.VolumeRoot;
        if (string.IsNullOrEmpty(root)) return true;
        var probe = Task.Run(() => Directory.Exists(root));
        try { return await probe.WaitAsync(Timings.ProbeTimeout).ConfigureAwait(false); }
        catch (TimeoutException) { return false; }
    }

    /// <summary>
    /// El origen no responde: se espera a que vuelva, sondeando cada <see cref="EngineTimings.ProbeBackoff"/>,
    /// hasta <see cref="EngineTimings.SourceWaitLimit"/>. True si volvió (el fichero se reencola sin
    /// gastar intento); false si no, y entonces cuenta como un intento normal. Se cancela con el engine.
    /// </summary>
    private async Task<bool> WaitForSourceAsync(Transfer t)
    {
        var why = Texts.Reason(ReasonCode.SourceUnavailable);
        lock (Sync)
        {
            if (t.State != TransferState.Pending || t.Queued) return false;
            _hub.Publish(new FileRequeued(t.Info, why.Text) { Code = why.Code });
        }
        var until = Clock.UtcNow + Timings.SourceWaitLimit;
        while (Clock.UtcNow < until)
        {
            await Task.Delay(Timings.ProbeBackoff, _shutdown.Token).ConfigureAwait(false);
            lock (Sync) if (t.State != TransferState.Pending || t.Queued || t.IsCancelled) return false;
            if (await SourceRespondsAsync(t).ConfigureAwait(false)) return true;
        }
        return false;
    }

    /// <summary>Vuelve a poner en cola un reintento tras su espera. Nunca lanza.</summary>
    private async Task RequeueAfterAsync(Transfer t, TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, _shutdown.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            OnCancelled(t);   // el engine se cierra
            return;
        }
        lock (Sync)
        {
            // Si se canceló mientras esperaba, OnCancelled ya lo cerró.
            if (t.State != TransferState.Pending || t.Queued) return;
            Enqueue(t);
        }
        Kick();
    }

    /// <summary>
    /// Suma (+1) o quita (−1) un fichero abierto de los contadores de su destino. Una recopia va
    /// aparte: no es una entrega nueva. Bajo <see cref="Sync"/>.
    /// </summary>
    private static void Count(Transfer t, int sign)
    {
        if (!t.CountsAsNew)
        {
            t.Target.Work.RepeatsOpen += sign;
            t.Target.Work.RepeatBytesOpen += sign * t.File.Length;
        }
        else
        {
            t.Target.Work.Deliveries.Plan(sign, t.File.Length);
        }
    }

    /// <summary>Ruta del fichero dentro de su destino (la clave del registro de entregados).</summary>
    private static string RelativeOf(Transfer t) => Path.GetRelativePath(t.Target.Root, t.DestinationPath);

    /// <summary>
    /// ¿Esa ruta del destino ya se entregó en la sesión? Una ruta cuenta como una sola entrega: si se
    /// vuelve a copiar (desde otro origen, o con otra fecha u otro tamaño) se reemplaza, pero nunca
    /// se cuenta ni se cobra dos veces. Bajo <see cref="Sync"/>.
    /// </summary>
    private static bool IsDelivered(Target target, string relative) => target.Work.Deliveries.WasDelivered(relative);

    /// <summary>
    /// Anota la entrega y la cuenta en el dispositivo. Una recopia de algo que se borró mientras
    /// tanto (o antes de planificar) vuelve a contar como presente, sin cobrarse otra vez: así los
    /// contadores dicen lo que hay en el disco aunque el borrado y la copia lleguen en cualquier
    /// orden. Bajo <see cref="Sync"/>.
    /// </summary>
    private void Deliver(Transfer t)
    {
        var deliveries = t.Target.Work.Deliveries;
        if (t.Repeat)
        {
            Count(t, -1);   // una recopia no es una entrega nueva: sale de lo abierto
            t.Target.Work.FilesRecopied++;
            t.Target.Work.RecopiedBytes += t.File.Length;
            // Vuelve a estar en el dispositivo: si ya se contaba como pendiente (Returning), Count lo
            // acaba de quitar y aquí se cuenta como presente; si se borró a mitad, entra ahora.
            if (deliveries.Record(RelativeOf(t), t.File, Clock.UtcNow)) deliveries.Arrive(t.File.Length);
        }
        else
        {
            deliveries.Complete(t.File.Length);
            deliveries.Record(RelativeOf(t), t.File, Clock.UtcNow);
        }
        // La memoria del explorador lo ve sin leer el disco.
        _explorer.IndexOf(t.Target)?.FileWritten(t.DestinationPath, t.File.Length);
    }

    /// <summary>
    /// Olvida los fallos anteriores hacia la misma ruta que <paramref name="t"/>: en la lista de trabajo
    /// cada ruta sale una vez por estado. Bajo <see cref="Sync"/>.
    /// </summary>
    private void ForgetFailed(Transfer t)
    {
        var failed = t.Target.Work.Failed;
        for (var i = failed.Count - 1; i >= 0; i--)
        {
            var f = failed[i];
            if (f == t || !Planner.PathComparer.Equals(f.DestinationPath, t.DestinationPath)) continue;
            failed.RemoveAt(i);
            Finished(f);   // ya no se reintentará: deja de leer su origen
        }
    }

    private void Skip(Transfer t, ReasonCode code)
    {
        t.State = TransferState.Skipped;
        t.SkipCode = code;
        t.Target.Work.FilesSkipped++;
        var why = Texts.Reason(code);
        _hub.Publish(new FileSkipped(t.Info, why.Text) { Code = why.Code });
    }

    /// <summary>
    /// Un destino se quedó sin trabajo: se le quita la marca de sesión y, por si al final quedó más
    /// sitio del que se contaba, se mira su «No caben». Bajo <see cref="Sync"/>.
    /// </summary>
    private void TargetIdle(Target target)
    {
        _markers.ReleaseLater(target);
        RoomMayHaveFreed(target);
    }

    /// <summary>
    /// No cabe en el espacio libre del destino: no se encola, no es un fallo y no cuenta en el
    /// dispositivo; va a su lista «No caben». Bajo <see cref="Sync"/>.
    /// </summary>
    private void NoRoom(Transfer t)
    {
        t.State = TransferState.Skipped;
        t.SkipCode = ReasonCode.NoRoom;
        t.Target.Work.NoRoom.Add(new NoRoomEntry(t.Id, t.File, RelativeOf(t)));
        _journal.MarkDirty();
    }

    /// <summary>
    /// Lo que aún falta por escribir en un destino: lo nuevo y las recopias pendientes, menos lo ya
    /// escrito de lo que está en curso (eso ya no está en su espacio libre). Bajo <see cref="Sync"/>.
    /// </summary>
    private static long RemainingBytes(Target t)
    {
        var deliveries = t.Work.Deliveries;
        var done = deliveries.CompletedBytes + t.Work.RunningBytes;
        var repeatWritten = t.Work.Running.Where(r => !r.CountsAsNew).Sum(r => r.BytesWritten);
        return Math.Max(0, deliveries.TotalBytes - done) + Math.Max(0, t.Work.RepeatBytesOpen - repeatWritten);
    }

    private void FailForGood(Transfer t, Reason why, bool countAsOpen)
    {
        var reason = why.Text;
        t.State = TransferState.Failed;
        t.FailReason = reason;
        t.Target.Work.FilesFailed++;
        ForgetFailed(t);   // un fallo anterior de la misma ruta no sale dos veces
        t.Target.Work.Failed.Add(t);
        if (countAsOpen) t.Job.Open--;
        Forget(t);
        _journal.MarkDirty();
        _history.File(t, HistoryEvent.Failed, reason);
        _hub.Publish(new FileFailed(t.Info, reason) { Code = why.Code });
        t.Job.TryFinish(_hub);
        if (!t.Target.Work.HasOpenWork) TargetIdle(t.Target);
    }

    /// <summary>¿Está ese fichero completo en el destino? Su nombre final, su tamaño y su fecha. Nunca lanza.</summary>
    private static bool IsComplete(SourceFile file, string destination)
    {
        try { return Planner.IsIdentical(file, destination, TimeSpan.FromSeconds(2)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>Un fichero restaurado que ya está completo en el dispositivo: se da por copiado sin copiarlo. Bajo <see cref="Sync"/>.</summary>
    /// <param name="t">El fichero, ya contado como abierto.</param>
    /// <param name="finish">Si el trabajo puede terminar ya (no mientras se restaura: faltan ficheros por añadir).</param>
    private void CompleteAlreadyThere(Transfer t, bool finish = true)
    {
        t.State = TransferState.Completed;
        Deliver(t);
        t.Job.Open--;
        Forget(t);
        Finished(t);
        _journal.MarkDirty();
        _hub.Publish(new FileCompleted(t.Info, t.Repeat));
        if (!finish) return;
        t.Job.TryFinish(_hub);
        if (!t.Target.Work.HasOpenWork) TargetIdle(t.Target);
    }
}
