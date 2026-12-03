using System.Threading.Channels;

namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Lector temporal de un volumen de origen. Nace con el primer fichero de ese volumen y muere al
/// quedarse sin trabajo. Lee cada fichero una vez y reparte cada trozo, por referencia, a todos los
/// destinos compartidos que lo necesitan. Nunca lee dos ficheros a la vez y nunca hay dos lectores
/// vivos para el mismo volumen. No es un dispositivo: es trabajo en curso.
///
/// <para><b>No espera a los escritores.</b> En cuanto un fichero está leído pasa al siguiente: cada
/// destino escribe su cola de ficheros a su ritmo, uno tras otro (<see cref="Target.SharedTail"/>).
/// Solo lo frena la RAM compartida. Y si un destino ya tiene ocupada su parte de RAM, el siguiente
/// fichero se lee para los demás y a él le llega después: un destino lento nunca frena a los
/// rápidos (como el Copier, que divide y reencola).</para>
/// </summary>
internal sealed class SharedReader
{
    private readonly CopyEngine _engine;
    private readonly SemaphoreSlim _signal = new(0);

    public SharedReader(CopyEngine engine, string volume)
    {
        _engine = engine;
        Volume = volume;
        Stats = engine.ReaderStatsFor(volume, null);
    }

    public string Volume { get; }

    /// <summary>Lo que hace este lector, para la interfaz.</summary>
    public ReaderStats Stats { get; }

    private long Chunk => _engine.Options.SharedChunk;

    /// <summary>En qué paso está el lector (para diagnóstico).</summary>
    public string DebugState
    {
        get
        {
            // Se llama con CopyEngine.Sync ya cogido.
            return $"paso={_step} escritores=[{string.Join("; ", _active.Select(l => $"T{l.Transfer.Id} {Path.GetFileName(l.Transfer.File.FullPath)} {l.Stage} prev={(l.Previous.IsCompleted ? "ok" : "esperando")}"))}]";
        }
    }
    private readonly HashSet<Lane> _active = [];
    private volatile string _step = "inicio";

    /// <summary>Pendientes de este lector. Bajo <see cref="CopyEngine.Sync"/>.</summary>
    public List<Transfer> Pending { get; } = [];

    /// <summary>Escritores de este lector que aún no han terminado. Bajo <see cref="CopyEngine.Sync"/>.</summary>
    private readonly HashSet<Task> _lanes = [];

    public Task Loop { get; private set; } = Task.CompletedTask;

    public void Start(CancellationToken ct) => Loop = RunAsync(ct);

    public void Kick()
    {
        if (_signal.CurrentCount == 0) _signal.Release();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        await Task.Yield();
        while (true)
        {
            List<Transfer> batch;
            lock (_engine.Sync)
            {
                // Sin trabajo (o cerrando): el lector desaparece. Se decide bajo el candado, así lo
                // que llegue después de este volumen crea un lector nuevo y nunca hay dos.
                if (ct.IsCancellationRequested || Pending.Count == 0)
                {
                    _engine.ReaderFinished(this);
                    break;
                }
                batch = PickNextFile(out var waitingForRoom);
                if (batch.Count == 0 && waitingForRoom)
                {
                    _step = "esperando a que un destino escriba lo que tiene";
                    Stats.State = ReaderState.WaitingWriters;
                }
                else if (batch.Count == 0)
                {
                    _step = "esperando a destinos pausados";
                    Stats.State = ReaderState.WaitingPaused;
                }
            }

            if (batch.Count == 0)
            {
                // Hay trabajo, pero sus destinos están pausados o ya tienen ocupada su RAM: se espera
                // a que alguien continúe o escriba (con un tope, por si nadie avisa).
                try { await _signal.WaitAsync(TimeSpan.FromMilliseconds(50), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { continue; }
                // Quien nos despertó puede tener un candado: seguimos en otro hilo.
                await Task.Yield();
                continue;
            }

            _step = $"leyendo {Path.GetFileName(batch[0].File.FullPath)}";
            await CopyFileAsync(batch, ct).ConfigureAwait(false);
        }

        // El lector ya no tiene nada que leer; sus escritores pueden seguir escribiendo. El cierre
        // del engine espera a este Loop, así que se espera aquí a que terminen.
        while (true)
        {
            Task[] lanes;
            lock (_engine.Sync) lanes = [.. _lanes];
            if (lanes.Length == 0)
            {
                Stats.State = ReaderState.Idle;
                return;
            }
            _step = $"esperando a {lanes.Length} escritores";
            Stats.State = ReaderState.Finished;
            await Task.WhenAll(lanes).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Elige el próximo fichero: el del destino con más prioridad, luego el que va a más destinos,
    /// luego el más antiguo. Solo cuenta para destinos no pausados y que tienen sitio en su RAM
    /// compartida; los demás lo recibirán después (el fichero se vuelve a leer para ellos).
    /// </summary>
    private List<Transfer> PickNextFile(out bool waitingForRoom)
    {
        var ready = Pending.Where(t => t.Target.CanWork).ToList();
        // Como GetFileToRead del Copier: abre una lectura quien está por debajo de su RAM por proceso;
        // se suman a ella los demás destinos del fichero que estén dentro del margen extra.
        var hasRoom = ready.Where(t => t.Target.SharedQueued < _engine.SharedRamOf(t.Target)).ToList();
        waitingForRoom = ready.Count > 0 && hasRoom.Count == 0;
        var leaders = hasRoom.Select(t => t.File.FullPath).ToHashSet(StringComparer.Ordinal);
        var group = ready
            .Where(t => leaders.Contains(t.File.FullPath) && t.Target.SharedQueued < _engine.SharedRamWithExtraOf(t.Target))
            .GroupBy(t => t.File.FullPath, StringComparer.Ordinal)
            .OrderByDescending(g => g.Max(t => t.Target.Priority))
            .ThenByDescending(g => g.Count() == ready.Count(t => t.File.FullPath == g.Key))   // entran todos sus destinos
            .ThenByDescending(g => g.Count())
            .ThenBy(g => g.Min(t => t.Id))
            .FirstOrDefault();
        if (group is null) return [];

        // Un destino recibe como mucho una transferencia por lectura: escribe sus ficheros de uno en
        // uno, así que una segunda del mismo fichero (otra carpeta del mismo destino) se quedaría
        // esperando su turno con la RAM ocupada mientras la primera espera más bloques. Se lee después.
        var batch = group.GroupBy(t => t.Target).Select(g => g.MinBy(t => t.Id)!).ToList();
        foreach (var t in batch)
        {
            _engine.Dequeue(t);
            _engine.MarkRunning(t);
        }
        return batch;
    }

    private async Task CopyFileAsync(List<Transfer> batch, CancellationToken ct)
    {
        _engine.ReadStarted(Volume);
        try { await CopyFileCoreAsync(batch, ct).ConfigureAwait(false); }
        finally { _engine.ReadEnded(Volume); }
    }

    private async Task CopyFileCoreAsync(List<Transfer> batch, CancellationToken ct)
    {
        SourceFile file;
        Microsoft.Win32.SafeHandles.SafeFileHandle source;
        try
        {
            // Se relee tamaño y fecha: copiamos el fichero tal como está ahora, no como se planificó.
            file = _engine.RefreshSource(batch[0]);
            _engine.TestOnRead?.Invoke(file.FullPath);
            foreach (var t in batch.Skip(1)) _engine.RefreshSource(t);
            source = File.OpenHandle(file.FullPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            foreach (var t in batch) _engine.OnAttemptFailed(t, e);
            return;
        }

        var lanes = new List<Lane>(batch.Count);
        foreach (var t in batch)
        {
            CancellationToken offline;
            lock (_engine.Sync) offline = t.Target.Offline.Token;
            var lane = new Lane(t, ct, offline);
            lock (_engine.Sync)
            {
                // Cada destino escribe sus ficheros de uno en uno y en orden: este espera al anterior.
                lane.Previous = t.Target.SharedTail;
                t.Target.SharedTail = lane.Done.Task;
                _lanes.Add(lane.Done.Task);
                _active.Add(lane);
            }
            lane.Task = WriteLaneAsync(lane);
            lanes.Add(lane);
        }

        Stats.StartFile(Volume, file.FullPath, file.Length, batch.Select(t => t.Target.Id));
        var fullyRead = false;
        try
        {
            fullyRead = await ReadAndPublishAsync(source, file, lanes, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // El engine se está cerrando: cada carril termina como cancelado.
        }
        catch (Exception e)
        {
            // Falló la lectura del origen: falla el intento en todos los destinos de este fichero.
            foreach (var lane in lanes) lane.Fail(e);
        }
        finally
        {
            // Leído (o fallido): el origen se suelta ya y el lector pasa al siguiente fichero, sin
            // esperar a que los destinos terminen de escribir este: cada uno va a su ritmo.
            source.Dispose();
            Stats.EndFile(fullyRead);
            foreach (var lane in lanes) lane.Channel.Writer.TryComplete();
        }
    }

    /// <summary>Lee el fichero y lo reparte. Devuelve si se leyó entero.</summary>
    private async Task<bool> ReadAndPublishAsync(
        Microsoft.Win32.SafeHandles.SafeFileHandle source, SourceFile file, List<Lane> lanes, CancellationToken ct)
    {
        long offset = 0;
        while (offset < file.Length)
        {
            var live = lanes.Where(l => l.IsAlive).ToList();
            if (live.Count == 0) return false;

            var size = (int)Math.Min(Chunk, file.Length - offset);
            await _engine.WaitForFreeRamAsync(ct, Stats).ConfigureAwait(false);
            if (_engine.LimitRam)
            {
                // «Limitar RAM»: ningún destino pasa de su tope ni a mitad de fichero.
                while (live.Any(l => l.IsAlive && l.Transfer.Target.SharedQueued + size > _engine.SharedRamWithExtraOf(l.Transfer.Target)))
                {
                    _step = $"limitando RAM offset={offset}";
                    Stats.State = ReaderState.WaitingWriters;
                    foreach (var lane in live.Where(l => l.Transfer.Target.IsPaused)) lane.Detach();
                    try { await _signal.WaitAsync(TimeSpan.FromMilliseconds(20), ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                }
                Stats.State = ReaderState.Reading;
                live = lanes.Where(l => l.IsAlive).ToList();
                if (live.Count == 0) return false;
            }
            _step = $"reservando RAM offset={offset}";
            if (!await RentAsync(size, live, ct).ConfigureAwait(false)) continue;

            var block = await Block.ReadAsync(source, offset, size, _engine.SharedBudget, ct).ConfigureAwait(false);
            Stats.Read(block.Length);

            live = lanes.Where(l => l.IsAlive).ToList();
            if (live.Count == 0)
            {
                block.SetReferences(1);
                block.Release();
                return false;
            }

            // El contador se fija ANTES de entregar el bloque a nadie.
            block.SetReferences(live.Count);
            foreach (var lane in live)
            {
                _step = $"publicando offset={offset} a T{lane.Transfer.Id}";
                await PublishAsync(lane, block, ct).ConfigureAwait(false);
            }

            offset += block.Length;
        }

        // Antes de dar los carriles por buenos: si el origen cambió mientras se leía, este intento no vale.
        Planner.EnsureUnchanged(file);
        return true;
    }

    /// <summary>
    /// Reserva RAM compartida. Si mientras espera se pausa un destino de este fichero, lo suelta
    /// (libera sus bloques) y devuelve false para recalcular.
    /// </summary>
    private async Task<bool> RentAsync(int size, List<Lane> live, CancellationToken ct)
    {
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(
            [ct, .. live.Select(l => l.Token), .. live.Select(l => l.Transfer.Target.Gate.PausedToken)]);
        try
        {
            await Stats.WaitAsync(_engine.SharedBudget.RentAsync(size, wake.Token), ReaderState.WaitingWriters).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            foreach (var lane in live.Where(l => l.Transfer.Target.IsPaused))
                lane.Detach();
            return false;
        }
    }

    /// <summary>
    /// Entrega el bloque a un carril. La cola del destino no tiene tope: lo que la limita es la RAM
    /// compartida, así el lector nunca espera a un destino concreto. Si el carril ya no está (pausa,
    /// cancelación), el bloque se suelta.
    /// </summary>
    private static Task PublishAsync(Lane lane, Block block, CancellationToken ct)
    {
        _ = ct;
        if (lane.IsAlive && lane.Channel.Writer.TryWrite(block))
            lane.Transfer.Target.AddSharedQueued(block.Length);
        else
            block.Release();
        return Task.CompletedTask;
    }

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
            lane.Stage = "escribiendo";

            _engine.EnsureMarker(t.Target);   // marca de sesión antes de escribir nada
            lane.Writer = FileWriter.Open(t, partial => _engine.NoteLeftover(t, partial));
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
                    if (_engine.TestBeforeWrite is { } slow) await slow(t.Target, block.Length).ConfigureAwait(false);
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
            lane.Writer!.Complete(t);
            _engine.OnCompleted(t);
        }
        catch (Exception e)
        {
            lane.MarkFailedIfAlive(e);
            // Primero se cierra la cola (lo que el lector publique después se suelta allí) y luego se vacía.
            lane.Channel.Writer.TryComplete();
            while (lane.Channel.Reader.TryRead(out var block)) Release(lane, block);
            if (lane.Writer is { } writer) _engine.NoteLeftover(t, writer, writer.Abort());

            if (lane.IsDetached) _engine.Requeue(t, "Destino pausado: se copiará entero al continuar.");
            else if (t.IsCancelled || lane.EngineToken.IsCancellationRequested) _engine.OnCancelled(t);
            else _engine.OnAttemptFailed(t, lane.Failure ?? e);
        }
        finally
        {
            lock (_engine.Sync) { _lanes.Remove(lane.Done.Task); _active.Remove(lane); }
            lane.Dispose();
            lane.Done.TrySetResult();
            Kick();   // este destino tiene sitio otra vez: el lector puede darle lo siguiente
        }
    }

    /// <summary>Espera a que el destino termine su fichero anterior. Si se pausa mientras, suelta el carril.</summary>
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
        lane.Transfer.Target.AddSharedQueued(-block.Length);
        block.Release();
    }

    /// <summary>Un destino dentro de la lectura de un fichero: su cola de bloques y su escritor.</summary>
    private sealed class Lane : IDisposable
    {
        private const int Alive = 0, Detached = 1, Failed = 2;
        private readonly CancellationTokenSource _cts;
        private int _state;

        public Lane(Transfer transfer, CancellationToken engineToken, CancellationToken offline)
        {
            Transfer = transfer;
            EngineToken = engineToken;
            // Si el dispositivo se da por desconectado, se corta también la escritura que espera.
            _cts = CancellationTokenSource.CreateLinkedTokenSource(transfer.Cts.Token, engineToken, offline);
            // Sin tope propio: la RAM compartida y el tope por destino limitan lo que espera aquí.
            Channel = System.Threading.Channels.Channel.CreateUnbounded<Block>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = true,
            });
        }

        public volatile string Stage = "creado";

        /// <summary>El fichero anterior de este destino: se escribe después de él.</summary>
        public Task Previous { get; set; } = Task.CompletedTask;

        /// <summary>Se completa cuando este carril termina, pase lo que pase (para encadenar el siguiente).</summary>
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Transfer Transfer { get; }
        public CancellationToken EngineToken { get; }
        public Channel<Block> Channel { get; }
        public FileWriter? Writer { get; set; }
        public Task Task { get; set; } = Task.CompletedTask;
        public Exception? Failure { get; private set; }
        public CancellationToken Token => _cts.Token;

        public bool IsAlive => Volatile.Read(ref _state) == Alive && !_cts.IsCancellationRequested;
        public bool IsDetached => Volatile.Read(ref _state) == Detached;

        public void Detach()
        {
            if (Interlocked.CompareExchange(ref _state, Detached, Alive) == Alive) _cts.Cancel();
        }

        public void Fail(Exception e)
        {
            if (Interlocked.CompareExchange(ref _state, Failed, Alive) != Alive) return;
            Failure = e;
            _cts.Cancel();
        }

        public void MarkFailedIfAlive(Exception e)
        {
            if (Interlocked.CompareExchange(ref _state, Failed, Alive) == Alive && e is not OperationCanceledException)
                Failure = e;
        }

        public void Dispose() => _cts.Dispose();
    }
}
