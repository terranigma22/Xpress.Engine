using System.Threading.Channels;

namespace Xpress.Copy.Internal;

/// <summary>
/// El único lector de un <see cref="Source"/>. Lee cada fichero una vez y reparte cada trozo, por
/// referencia, a todos los destinos compartidos que lo necesitan.
/// </summary>
internal sealed class SharedReader
{
    private readonly CopyEngine _engine;
    private readonly SemaphoreSlim _signal = new(0);

    public SharedReader(CopyEngine engine, Source source)
    {
        _engine = engine;
        Source = source;
    }

    public Source Source { get; }

    /// <summary>Pendientes de este lector. Bajo <see cref="CopyEngine.Sync"/>.</summary>
    public List<Transfer> Pending { get; } = [];

    public Task Loop { get; private set; } = Task.CompletedTask;

    public void Start(CancellationToken ct) => Loop = RunAsync(ct);

    public void Kick()
    {
        if (_signal.CurrentCount == 0) _signal.Release();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        await Task.Yield();
        while (!ct.IsCancellationRequested)
        {
            List<Transfer> batch;
            lock (_engine.Sync) batch = PickNextFile();

            if (batch.Count == 0)
            {
                try { await _signal.WaitAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                continue;
            }

            await CopyFileAsync(batch, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Elige el próximo fichero: el del destino con más prioridad, luego el que va a más destinos,
    /// luego el más antiguo. Se lleva todas sus transferencias a destinos no pausados.
    /// </summary>
    private List<Transfer> PickNextFile()
    {
        var group = Pending
            .Where(t => !t.Target.IsPaused)
            .GroupBy(t => t.File.FullPath, StringComparer.Ordinal)
            .OrderByDescending(g => g.Max(t => t.Target.Priority))
            .ThenByDescending(g => g.Count())
            .ThenBy(g => g.Min(t => t.Id))
            .FirstOrDefault();
        if (group is null) return [];

        var batch = group.ToList();
        foreach (var t in batch)
        {
            Pending.Remove(t);
            _engine.MarkRunning(t);
        }
        return batch;
    }

    private async Task CopyFileAsync(List<Transfer> batch, CancellationToken ct)
    {
        var file = batch[0].File;
        Microsoft.Win32.SafeHandles.SafeFileHandle source;
        try
        {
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
            var lane = new Lane(t, Capacity(t), ct);
            try
            {
                lane.Writer = FileWriter.Open(t);
                _engine.OnStarted(t);
                lane.Task = WriteLaneAsync(lane);
                lanes.Add(lane);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                lane.Dispose();
                _engine.OnAttemptFailed(t, e);
            }
        }

        try
        {
            await ReadAndPublishAsync(source, file, lanes, ct).ConfigureAwait(false);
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
            foreach (var lane in lanes) lane.Channel.Writer.TryComplete();
            await Task.WhenAll(lanes.Select(l => l.Task)).ConfigureAwait(false);
            foreach (var lane in lanes)
            {
                lane.DrainAndRelease();
                lane.Dispose();
            }
            source.Dispose();
        }
    }

    private async Task ReadAndPublishAsync(
        Microsoft.Win32.SafeHandles.SafeFileHandle source, SourceFile file, List<Lane> lanes, CancellationToken ct)
    {
        long offset = 0;
        while (offset < file.Length)
        {
            var live = lanes.Where(l => l.IsAlive).ToList();
            if (live.Count == 0) return;

            var size = (int)Math.Min(Source.Chunk, file.Length - offset);
            await _engine.WaitForFreeRamAsync(ct).ConfigureAwait(false);
            if (!await RentAsync(size, live, ct).ConfigureAwait(false)) continue;

            var block = await Block.ReadAsync(source, offset, size, _engine.SharedBudget, ct).ConfigureAwait(false);

            live = lanes.Where(l => l.IsAlive).ToList();
            if (live.Count == 0)
            {
                block.SetReferences(1);
                block.Release();
                return;
            }

            // El contador se fija ANTES de entregar el bloque a nadie.
            block.SetReferences(live.Count);
            foreach (var lane in live)
                await PublishAsync(lane, block, ct).ConfigureAwait(false);

            offset += block.Length;
        }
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
            await _engine.SharedBudget.RentAsync(size, wake.Token).ConfigureAwait(false);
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
    /// Entrega el bloque a un carril. Si la cola del destino está llena, espera (comportamiento
    /// Wait), salvo que el destino esté pausado: entonces se suelta para no frenar a los demás.
    /// </summary>
    private static async Task PublishAsync(Lane lane, Block block, CancellationToken ct)
    {
        while (true)
        {
            if (!lane.IsAlive) { block.Release(); return; }
            if (lane.Channel.Writer.TryWrite(block)) return;
            if (lane.Transfer.Target.IsPaused) { lane.Detach(); block.Release(); return; }

            using var wake = CancellationTokenSource.CreateLinkedTokenSource(
                ct, lane.Token, lane.Transfer.Target.Gate.PausedToken);
            try
            {
                if (!await lane.Channel.Writer.WaitToWriteAsync(wake.Token).ConfigureAwait(false))
                {
                    block.Release();
                    return;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Se pausó el destino o se canceló el carril: se vuelve a evaluar arriba.
            }
        }
    }

    private async Task WriteLaneAsync(Lane lane)
    {
        var t = lane.Transfer;
        try
        {
            await foreach (var block in lane.Channel.Reader.ReadAllAsync(lane.Token).ConfigureAwait(false))
            {
                try
                {
                    await t.Target.Gate.WaitAsync(lane.Token).ConfigureAwait(false);
                    await lane.Writer!.WriteAsync(block.Data, block.Offset, lane.Token).ConfigureAwait(false);
                    _engine.OnProgress(t, block.Length);
                }
                finally
                {
                    block.Release();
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
            lane.Channel.Writer.TryComplete();
            lane.DrainAndRelease();
            lane.Writer?.Abort();

            if (lane.IsDetached) _engine.Requeue(t, "Destino pausado: se copiará entero al continuar.");
            else if (t.Cts.IsCancellationRequested || lane.EngineToken.IsCancellationRequested) _engine.OnCancelled(t);
            else _engine.OnAttemptFailed(t, lane.Failure ?? e);
        }
    }

    private int Capacity(Transfer t)
    {
        var maxLag = ((SharedRead)t.Target.Config.Read).MaxLag;
        return (int)Math.Max(1, maxLag / Source.Chunk);
    }

    /// <summary>Un destino dentro de la lectura de un fichero: su cola de bloques y su escritor.</summary>
    private sealed class Lane : IDisposable
    {
        private const int Alive = 0, Detached = 1, Failed = 2;
        private readonly CancellationTokenSource _cts;
        private int _state;

        public Lane(Transfer transfer, int capacity, CancellationToken engineToken)
        {
            Transfer = transfer;
            EngineToken = engineToken;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(transfer.Cts.Token, engineToken);
            Channel = System.Threading.Channels.Channel.CreateBounded<Block>(new BoundedChannelOptions(capacity)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait,
            });
        }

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

        public void DrainAndRelease()
        {
            while (Channel.Reader.TryRead(out var block)) block.Release();
        }

        public void Dispose() => _cts.Dispose();
    }
}
