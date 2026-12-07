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
internal sealed partial class SharedReader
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
    public TransferQueue Pending { get; } = new();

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
}
