using System.Threading.Channels;

namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Lector temporal de un volumen de origen. Nace con el primer fichero de ese volumen y muere al
/// quedarse sin trabajo. Lee cada fichero una vez y reparte cada trozo, por referencia, a todos los
/// destinos compartidos que lo necesitan. Nunca lee dos ficheros a la vez y nunca hay dos lectores
/// vivos para el mismo volumen. No es un dispositivo: es trabajo en curso.
///
/// <para><b>Según <see cref="MemoryMode"/>.</b> En <see cref="MemoryMode.Bounded"/> cada destino
/// tiene una cola acotada por fichero. Si el fichero cabe en la RAM libre y no se limita la RAM, se
/// encola entero y el lector sigue sin esperar; si no, la cola baja a
/// <c>ProcessRam + ExtraRam</c> y el lector espera al destino más lento de ese fichero (como el
/// Copier): la RAM es predecible. En <see cref="MemoryMode.Throughput"/> la cola no tiene tope y el
/// lector no espera a nadie: los rápidos se adelantan y solo limita la RAM compartida.</para>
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
        // Puede haber varios obreros esperando: se despierta a unos cuantos.
        if (_signal.CurrentCount < 4) _signal.Release();
    }

    /// <summary>
    /// Destinos con una lectura en curso de este lector. Un destino nunca recibe dos lecturas a la
    /// vez: escribe sus ficheros de uno en uno, y la segunda retendría RAM esperando su turno mientras
    /// la primera necesita RAM para seguir leyendo. Bajo <see cref="CopyEngine.Sync"/>.
    /// </summary>
    private readonly HashSet<Target> _readingFor = [];
    private int _nextSlot;

    /// <summary>
    /// Mantiene los obreros: <see cref="ReaderStats.Parallel"/> lecturas a la vez del disco del lector
    /// y otras tantas de cada ayudante. Termina cuando no queda nada en cola ni nadie leyendo.
    /// </summary>
    private async Task RunAsync(CancellationToken ct)
    {
        await Task.Yield();
        var workers = new Dictionary<(ReaderHelper? Helper, int Index), Task>();
        while (true)
        {
            List<(ReaderHelper? Helper, int Index)> missing = [];
            foreach (var done in workers.Where(w => w.Value.IsCompleted).Select(w => w.Key).ToList()) workers.Remove(done);
            lock (_engine.Sync)
            {
                // Sin trabajo (o cerrando): el lector desaparece. Se decide bajo el candado, así lo
                // que llegue después de este volumen crea un lector nuevo y nunca hay dos.
                if (ct.IsCancellationRequested || (Pending.Count == 0 && workers.Count == 0))
                {
                    _engine.ReaderFinished(this);
                    break;
                }
                if (Pending.Count > 0)
                {
                    var parallel = Stats.Parallel;
                    foreach (var helper in new ReaderHelper?[] { null }.Concat(Stats.Helpers))
                        for (var i = 0; i < parallel; i++)
                            if (!workers.ContainsKey((helper, i))) missing.Add((helper, i));
                }
            }
            foreach (var key in missing) workers[key] = WorkAsync(key.Helper, key.Index, ct);

            // Hasta que un obrero acabe o pase un momento (por si cambian los ajustes o llega trabajo).
            try { await Task.WhenAny(Task.WhenAny(workers.Values), Task.Delay(100, ct)).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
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
    /// Un obrero: lee fichero tras fichero, del disco del lector (<paramref name="helper"/> null) o de
    /// un ayudante. Se va cuando no hay cola, sobra (se bajó cuántos lee a la vez) o quitan su ayudante.
    /// </summary>
    private async Task WorkAsync(ReaderHelper? helper, int index, CancellationToken ct)
    {
        await Task.Yield();
        var slot = Interlocked.Increment(ref _nextSlot);
        while (true)
        {
            if (helper is not null) LearnHelper(helper);
            List<Transfer> batch;
            lock (_engine.Sync)
            {
                if (ct.IsCancellationRequested || Pending.Count == 0 || index >= Stats.Parallel
                    || (helper is not null && !Stats.Helpers.Contains(helper)))
                    return;
                // Pausado: no empieza ningún fichero nuevo (lo que ya lee termina).
                var paused = Stats.Paused;
                var waitingForRoom = false;
                batch = paused ? [] : PickNextFile(helper, extra: helper is not null || index > 0, out waitingForRoom);
                foreach (var t in batch) _readingFor.Add(t.Target);
                // Si otro obrero lee, el lector está leyendo: no se dice que espera.
                if (batch.Count == 0 && helper is null && index == 0 && !Stats.IsReading && paused)
                {
                    _step = "lector en pausa";
                    Stats.State = ReaderState.Paused;
                }
                else if (batch.Count == 0 && helper is null && index == 0 && !Stats.IsReading)
                {
                    _step = waitingForRoom ? "esperando a que un destino escriba lo que tiene" : "esperando a destinos pausados";
                    Stats.State = waitingForRoom ? ReaderState.WaitingWriters
                        : Pending.Any(t => t.Target.CanWork) ? ReaderState.WaitingWriters : ReaderState.WaitingPaused;
                }
            }

            if (batch.Count == 0)
            {
                // Hay trabajo, pero el lector o sus destinos están pausados, ya tienen ocupada su RAM o
                // ya los atiende otro obrero: se espera a que alguien avise (con un tope, por si nadie avisa).
                try { await _signal.WaitAsync(TimeSpan.FromMilliseconds(50), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { continue; }
                // Quien nos despertó puede tener un candado: seguimos en otro hilo.
                await Task.Yield();
                continue;
            }

            _step = $"leyendo {Path.GetFileName(batch[0].File.FullPath)}";
            try { await CopyFileAsync(batch, helper, slot, ct).ConfigureAwait(false); }
            finally
            {
                lock (_engine.Sync) foreach (var t in batch) _readingFor.Remove(t.Target);
                Kick();
            }
        }
    }

    /// <summary>
    /// Mira (fuera del candado) si el ayudante tiene los ficheros en cola que aún no se sabe: misma
    /// ruta bajo su carpeta y mismo tamaño. Solo lee los que tiene.
    /// </summary>
    private void LearnHelper(ReaderHelper helper)
    {
        List<(string Path, long Length)> unknown;
        lock (_engine.Sync)
            unknown = [.. Pending.Where(t => !helper.Has.ContainsKey(t.File.FullPath))
                .Select(t => (t.File.FullPath, t.File.Length)).Distinct().Take(64)];
        if (unknown.Count == 0) return;
        var found = new List<(string, FileInfo?)>(unknown.Count);
        foreach (var (path, length) in unknown)
        {
            FileInfo? info = null;
            try
            {
                if (helper.Map(path) is { } mapped && new FileInfo(mapped) is { Exists: true } f && f.Length == length) info = f;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            found.Add((path, info));
        }
        lock (_engine.Sync) foreach (var (path, info) in found) helper.Has[path] = info;
    }

    /// <summary>
    /// Elige el próximo fichero: lo pedido primero, luego el del destino con más prioridad, luego el que va a más destinos,
    /// luego el más antiguo. Solo cuenta para destinos no pausados y que tienen sitio en su RAM
    /// compartida; los demás lo recibirán después (el fichero se vuelve a leer para ellos).
    /// </summary>
    /// <param name="helper">El ayudante que va a leer, o null si lee el disco del lector.</param>
    /// <param name="extra">
    /// Es una lectura de más (un ayudante o la segunda, tercera… a la vez): solo entra para destinos
    /// desatendidos, que no tienen nada en RAM esperando a escribirse. Si todos están atendidos, leer
    /// doble no sirve de nada.
    /// </param>
    /// <param name="waitingForRoom">No hay nada porque los destinos ya tienen ocupada su RAM.</param>
    private List<Transfer> PickNextFile(ReaderHelper? helper, bool extra, out bool waitingForRoom)
    {
        // Un ayudante solo lee lo que tiene; nadie lee para un destino que ya recibe otra lectura.
        var ready = Pending.Where(t => t.Target.CanWork && !_readingFor.Contains(t.Target)
            && (!extra || t.Target.SharedQueued == 0)
            && (helper is null || helper.Has.GetValueOrDefault(t.File.FullPath) is not null)).ToList();
        // Como GetFileToRead del Copier: abre una lectura quien está por debajo de su RAM por proceso;
        // se suman a ella los demás destinos del fichero que estén dentro del margen extra.
        var hasRoom = ready.Where(t => t.Target.SharedQueued < _engine.Memory.SharedRamOf(t.Target)).ToList();
        waitingForRoom = ready.Count > 0 && hasRoom.Count == 0;
        var leaders = hasRoom.Select(t => t.File.FullPath).ToHashSet(StringComparer.Ordinal);
        var groups = ready
            .Where(t => leaders.Contains(t.File.FullPath) && t.Target.SharedQueued < _engine.Memory.SharedRamWithExtraOf(t.Target))
            .GroupBy(t => t.File.FullPath, StringComparer.Ordinal)
            .ToList();
        var group = groups.Count == 0 ? null : PickGroup(groups, ready);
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

    /// <summary>Pregunta a la estrategia de prioridad qué fichero se lee (ver <see cref="IPriorityStrategy"/>).</summary>
    private IGrouping<string, Transfer> PickGroup(List<IGrouping<string, Transfer>> groups, List<Transfer> ready)
    {
        var candidates = groups.Select(g =>
        {
            var first = g.Where(t => t.First).Select(t => t.FirstOrder).DefaultIfEmpty(long.MaxValue).Min();
            return new ReadCandidate(
                g.Key,
                g.First().File.Length,
                [.. g.Select(t => t.Target)],
                AllTargetsReady: g.Count() == ready.Count(t => t.File.FullPath == g.Key),
                CopyFirst: g.Any(t => t.First),
                FirstOrder: first,
                Arrival: g.Min(t => t.Id));
        }).ToList();
        var picked = _engine.PriorityStrategy.Pick(candidates);
        var at = candidates.IndexOf(picked);
        return at >= 0 ? groups[at] : throw new InvalidOperationException("La estrategia de prioridad devolvió un candidato que no estaba en la lista.");
    }

    private async Task CopyFileAsync(List<Transfer> batch, ReaderHelper? helper, int slot, CancellationToken ct)
    {
        var volume = helper?.Volume ?? Volume;
        _engine.Readers.ReadStarted(volume);
        try { await CopyFileCoreAsync(batch, helper, slot, ct).ConfigureAwait(false); }
        finally { _engine.Readers.ReadEnded(volume); }
    }

    private async Task CopyFileCoreAsync(List<Transfer> batch, ReaderHelper? helper, int slot, CancellationToken ct)
    {
        SourceFile file;
        Microsoft.Win32.SafeHandles.SafeFileHandle source;
        try
        {
            if (helper is null)
            {
                // Se relee tamaño y fecha: copiamos el fichero tal como está ahora, no como se planificó.
                file = _engine.RefreshSource(batch[0]);
                foreach (var t in batch.Skip(1)) _engine.RefreshSource(t);
            }
            else
            {
                // Del ayudante: su copia del fichero, que debe medir lo mismo. El disco del lector no se toca.
                var original = batch[0].File;
                file = Planner.Refresh(original with { FullPath = helper.Map(original.FullPath) ?? throw new FileNotFoundException(original.FullPath) });
                if (file.Length != original.Length) throw new IOException(Errors.SourceChanged);
            }
            _engine.Io.OnRead(file.FullPath);
            source = File.OpenHandle(file.FullPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (helper is not null)
            {
                // El ayudante ya no lo tiene (o es distinto): lo lee el lector, sin gastar un intento.
                lock (_engine.Sync) helper.Has[batch[0].File.FullPath] = null;
                foreach (var t in batch) _engine.Requeue(t, "El ayudante no lo tiene igual: lo lee el lector.");
                return;
            }
            foreach (var t in batch) _engine.OnAttemptFailed(t, e);
            return;
        }

        var lanes = new List<Lane>(batch.Count);
        foreach (var t in batch)
        {
            CancellationToken offline;
            lock (_engine.Sync) offline = t.Target.Offline.Token;
            // En Bounded, la cola de este destino se acota al fichero; en Throughput, sin tope.
            var lane = new Lane(t, ct, offline, _engine.Memory.LaneCapacityChunks(file, t.Target));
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

        Stats.StartFile(file.FullPath, file.Length, batch.Select(t => t.Target.Id), slot, helper);
        var fullyRead = false;
        try
        {
            fullyRead = await ReadAndPublishAsync(source, file, lanes, slot, ct).ConfigureAwait(false);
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
            Stats.EndFile(fullyRead, slot);
            foreach (var lane in lanes) lane.Channel.Writer.TryComplete();
        }
    }

    /// <summary>Lee el fichero y lo reparte. Devuelve si se leyó entero.</summary>
    private async Task<bool> ReadAndPublishAsync(
        Microsoft.Win32.SafeHandles.SafeFileHandle source, SourceFile file, List<Lane> lanes, int slot, CancellationToken ct)
    {
        long offset = 0;
        while (offset < file.Length)
        {
            var live = lanes.Where(l => l.IsAlive).ToList();
            if (live.Count == 0) return false;

            var size = (int)Math.Min(Chunk, file.Length - offset);
            await _engine.Memory.WaitForFreeRamAsync(ct, Stats).ConfigureAwait(false);
            if (_engine.Memory.LimitRam)
            {
                // «Limitar RAM»: ningún destino pasa de su tope ni a mitad de fichero.
                while (live.Any(l => l.IsAlive && l.Transfer.Target.SharedQueued + size > _engine.Memory.SharedRamWithExtraOf(l.Transfer.Target)))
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

            await _engine.Io.BeforeReadAsync(file.FullPath, size).ConfigureAwait(false);
            var block = await Block.ReadAsync(source, offset, size, _engine.Memory.Shared, ct).ConfigureAwait(false);
            Stats.Read(block.Length, slot);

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
                await PublishAsync(lane, block).ConfigureAwait(false);
            }

            offset += block.Length;
        }

        // Antes de dar los carriles por buenos: si el origen cambió mientras se leía, este intento no vale.
        Planner.EnsureUnchanged(file);
        return true;
    }

    /// <summary>
    /// Reserva RAM compartida por el tamaño real del búfer. Si mientras espera se pausa un destino
    /// de este fichero, lo suelta (libera sus bloques) y devuelve false para recalcular.
    /// </summary>
    private async Task<bool> RentAsync(int size, List<Lane> live, CancellationToken ct)
    {
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(
            [ct, .. live.Select(l => l.Token), .. live.Select(l => l.Transfer.Target.Gate.PausedToken)]);
        try
        {
            await Stats.WaitAsync(
                _engine.Memory.Shared.RentAsync(_engine.Memory.Shared.CapacityFor(size), wake.Token),
                ReaderState.WaitingWriters).ConfigureAwait(false);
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
    /// Entrega el bloque a un carril. En <see cref="MemoryMode.Bounded"/> espera a que el destino
    /// tenga sitio (cola acotada por fichero); en <see cref="MemoryMode.Throughput"/> no espera.
    /// Si el carril ya no está (pausa, cancelación, fallo), el bloque se suelta.
    /// </summary>
    private static async Task PublishAsync(Lane lane, Block block)
    {
        if (!lane.IsAlive)
        {
            block.Release();
            return;
        }
        try
        {
            if (lane.Bounded)
                await lane.Channel.Writer.WriteAsync(block, lane.Token).ConfigureAwait(false);
            else if (!lane.Channel.Writer.TryWrite(block))
            {
                block.Release();
                return;
            }
            lane.Transfer.Target.AddSharedQueued(block.Length);
        }
        catch (ChannelClosedException)
        {
            // El carril terminó o falló mientras esperaba sitio.
            block.Release();
        }
        catch (Exception) when (!lane.IsAlive || lane.Token.IsCancellationRequested)
        {
            // Pausa, desconexión o cierre mientras esperaba sitio: el bloque no se entrega.
            block.Release();
        }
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

            _engine.Markers.Ensure(t.Target);   // marca de sesión antes de escribir nada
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

        /// <summary>El fichero anterior de este destino: se escribe después de él.</summary>
        public Task Previous { get; set; } = Task.CompletedTask;

        /// <summary>Se completa cuando este carril termina, pase lo que pase (para encadenar el siguiente).</summary>
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Transfer Transfer { get; }
        public CancellationToken EngineToken { get; }
        public Channel<Block> Channel { get; }
        /// <summary>La cola está acotada (Bounded): el lector espera a que este destino tenga sitio.</summary>
        public bool Bounded { get; }
        public FileWriter? Writer { get; set; }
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
