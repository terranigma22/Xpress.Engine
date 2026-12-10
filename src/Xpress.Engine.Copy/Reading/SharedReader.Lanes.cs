using System.Threading.Channels;

namespace Xpress.Engine.Copy.Internal;

/// <summary>El carril de cada destino: su cola de bloques y el escritor que la vacía.</summary>
internal sealed partial class SharedReader
{
    private async Task WriteLaneAsync(Lane lane)
    {
        var t = lane.Transfer;
        try
        {
            await Task.Yield();
            // Su turno: el destino termina antes el fichero anterior. Si se pausa mientras espera,
            // se suelta (se copiará entero al continuar) para no retener RAM.
            lane.Stage = "esperando turno";
            await WaitTurnAsync(lane).ConfigureAwait(false);
            lane.Token.ThrowIfCancellationRequested();   // cancelado mientras esperaba: ni se abre
            lane.Stage = "escribiendo";

            _engine.Markers.Ensure(t.Target);   // marca de sesión antes de escribir nada
            // Hueco entre ficheros: el anterior ya se cerró y este aún no se abrió. Se mide exacto.
            await _engine.MeasureFreeAtBoundaryAsync(t.Target, lane.Token).ConfigureAwait(false);
            // Pausado mientras se medía: se suelta el carril (se copiará entero al continuar).
            if (t.Target.IsPaused)
            {
                lane.Detach();
                lane.Token.ThrowIfCancellationRequested();
            }
            lane.Token.ThrowIfCancellationRequested();   // cancelado mientras se medía: ni se abre
            lane.Writer = PartFiles.Open(t, partial => _engine.NoteLeftover(t, partial));
            _engine.OnStarted(t);

            await foreach (var block in lane.Channel.Reader.ReadAllAsync(lane.Token).ConfigureAwait(false))
            {
                try
                {
                    // Pausado a mitad: se suelta el carril (y su RAM) en lugar de quedarse esperando.
                    if (t.Target.IsPaused)
                    {
                        lane.Detach();
                        lane.Token.ThrowIfCancellationRequested();
                    }
                    await _engine.Io.BeforeWriteAsync(t.Target, block.Length).ConfigureAwait(false);
                    await lane.Writer!.WriteAsync(block.Data, block.Offset, lane.Token).ConfigureAwait(false);
                    _engine.OnProgress(t, block.Length);
                }
                finally
                {
                    Release(lane, block);
                }
            }

            lane.Token.ThrowIfCancellationRequested();
            if (lane.Failure is { } failure) throw failure;
            await lane.Writer!.CompleteAsync(lane.Token).ConfigureAwait(false);
            _engine.OnCompleted(t);
        }
        catch (Exception e)
        {
            await FailLaneAsync(lane, e).ConfigureAwait(false);
        }
        finally
        {
            EndLane(lane);
        }
    }

    /// <summary>Un pequeño copiado entero por su destino (<see cref="DirectCopy"/>), en su carril.</summary>
    private async Task CopyDirectAsync(Lane lane)
    {
        try
        {
            await Task.Yield();
            lane.Stage = "esperando turno";
            await WaitTurnAsync(lane).ConfigureAwait(false);
            lane.Token.ThrowIfCancellationRequested();
            if (lane.Transfer.Target.IsPaused)
            {
                lane.Detach();   // pausado antes de empezar: vuelve a la cola
                lane.Token.ThrowIfCancellationRequested();
            }
            lane.Stage = "copiando entero";
            await DirectCopy.CopyAsync(_engine, lane.Transfer, part => lane.Writer = part, lane.Token).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await FailLaneAsync(lane, e).ConfigureAwait(false);
        }
        finally
        {
            EndLane(lane);
        }
    }

    /// <summary>El carril falló, se canceló o se soltó: vacía su cola, aborta el parcial y lo cuenta.</summary>
    private async Task FailLaneAsync(Lane lane, Exception e)
    {
        var t = lane.Transfer;
        lane.MarkFailedIfAlive(e);
        // Primero se cierra la cola (lo que el lector publique después se suelta allí) y luego se vacía.
        lane.Channel.Writer.TryComplete();
        while (lane.Channel.Reader.TryRead(out var block)) Release(lane, block);
        if (lane.Writer is { } writer) _engine.NoteLeftover(t, writer, await writer.AbortAsync().ConfigureAwait(false));

        if (lane.IsDetached) _engine.Requeue(t, ReasonCode.TargetPaused);
        else if (t.IsCancelled || lane.EngineToken.IsCancellationRequested) _engine.OnCancelled(t);
        else _engine.OnAttemptFailed(t, lane.Failure ?? e);
    }

    /// <summary>Quita el carril y deja paso al siguiente fichero de su destino.</summary>
    private void EndLane(Lane lane)
    {
        lock (_engine.Sync) { _lanes.Remove(lane.Done.Task); _active.Remove(lane); }
        lane.Dispose();
        // Un destino escribe un fichero detrás de otro, también si este terminó antes que el anterior
        // (cancelado mientras esperaba): el siguiente espera a los dos. Un driver como MTP no admite
        // dos ficheros abiertos a la vez.
        if (lane.Previous.IsCompleted) lane.Done.TrySetResult();
        else _ = lane.Previous.ContinueWith(_ => lane.Done.TrySetResult(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        Kick();   // este destino tiene sitio otra vez: el lector puede darle lo siguiente
    }

    /// <summary>
    /// Espera su turno para escribir: que el destino termine el fichero anterior. Si se pausa
    /// mientras, suelta el carril.
    /// </summary>
    private static async Task WaitTurnAsync(Lane lane)
    {
        if (lane.Previous.IsCompleted) return;
        var target = lane.Transfer.Target;
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(lane.Token, target.Gate.PausedToken);
        try
        {
            await lane.Previous.WaitAsync(wake.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!lane.Token.IsCancellationRequested)
        {
            lane.Detach();   // pausado esperando su turno
            throw;
        }
    }

    /// <summary>Suelta un bloque de un carril y descuenta la RAM que este destino tenía esperando.</summary>
    private static void Release(Lane lane, Block block)
    {
        lane.Transfer.Target.Work.AddSharedQueued(-block.Length);
        block.Release();
    }

    /// <summary>Un destino dentro de la lectura de un fichero: su cola de bloques y su escritor.</summary>
    private sealed class Lane : IDisposable
    {
        private const int Alive = 0, Detached = 1, Failed = 2;
        private readonly CancellationTokenSource _cts;
        private int _state;

        public Lane(Transfer transfer, CancellationToken engineToken, CancellationToken offline, int boundedCapacity)
        {
            Transfer = transfer;
            EngineToken = engineToken;
            // Si el dispositivo se da por desconectado, se corta también la escritura que espera.
            _cts = CancellationTokenSource.CreateLinkedTokenSource(transfer.Cts.Token, engineToken, offline);
            // El lector puede seguir mirando el carril (en la lista que copió) cuando su escritor ya lo
            // cerró: el token se guarda, así leerlo nunca choca con el CTS ya liberado.
            Token = _cts.Token;
            // Bounded: cola acotada al fichero (el lector espera al lento). Throughput: sin tope.
            Bounded = boundedCapacity > 0;
            Channel = Bounded
                ? System.Threading.Channels.Channel.CreateBounded<Block>(new BoundedChannelOptions(boundedCapacity)
                {
                    SingleReader = true,
                    SingleWriter = true,
                    FullMode = BoundedChannelFullMode.Wait,
                })
                : System.Threading.Channels.Channel.CreateUnbounded<Block>(new UnboundedChannelOptions
                {
                    SingleReader = true,
                    SingleWriter = true,
                });
        }

        public volatile string Stage = "creado";

        /// <summary>El fichero anterior de este destino: este empieza a escribir cuando aquel termina.</summary>
        public Task Previous { get; set; } = Task.CompletedTask;

        /// <summary>Se completa cuando este carril y los anteriores de su destino terminan, pase lo que pase (para encadenar el siguiente).</summary>
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Transfer Transfer { get; }
        public CancellationToken EngineToken { get; }
        public Channel<Block> Channel { get; }
        /// <summary>La cola está acotada (Bounded): el lector espera a que este destino tenga sitio.</summary>
        public bool Bounded { get; }
        public ITargetPart? Writer { get; set; }
        public Task Task { get; set; } = Task.CompletedTask;
        public Exception? Failure { get; private set; }
        public CancellationToken Token { get; }

        public bool IsAlive => Volatile.Read(ref _state) == Alive && !_cts.IsCancellationRequested;
        public bool IsDetached => Volatile.Read(ref _state) == Detached;

        public void Detach()
        {
            if (Interlocked.CompareExchange(ref _state, Detached, Alive) == Alive) CancelLane();
        }

        public void Fail(Exception e)
        {
            if (Interlocked.CompareExchange(ref _state, Failed, Alive) != Alive) return;
            Failure = e;
            CancelLane();
        }

        private void CancelLane()
        {
            try { _cts.Cancel(); }
            catch (ObjectDisposedException)
            {
                // El carril ya terminó y su escritor lo cerró: no queda nada que cortar.
            }
        }

        public void MarkFailedIfAlive(Exception e)
        {
            if (Interlocked.CompareExchange(ref _state, Failed, Alive) == Alive && e is not OperationCanceledException)
                Failure = e;
        }

        public void Dispose() => _cts.Dispose();
    }
}
