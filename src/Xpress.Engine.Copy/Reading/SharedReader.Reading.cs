using System.Threading.Channels;

namespace Xpress.Engine.Copy.Internal;

/// <summary>Leer un fichero una vez y publicar cada trozo a todos sus destinos.</summary>
internal sealed partial class SharedReader
{
    private async Task CopyFileAsync(List<Transfer> batch, ReaderHelper? helper, int slot, CancellationToken ct)
    {
        var volume = helper?.Volume ?? Volume;
        _engine.Readers.ReadStarted(volume);
        try { await CopyFileCoreAsync(batch, helper, slot, ct).ConfigureAwait(false); }
        finally { _engine.Readers.ReadEnded(volume); }
    }

    private async Task CopyFileCoreAsync(List<Transfer> batch, ReaderHelper? helper, int slot, CancellationToken ct)
    {
        // Los pequeños que su destino copia entero: cada uno a su carril, y el lector ni los lee.
        if (batch.Exists(t => t.Direct))
        {
            foreach (var t in batch.Where(t => t.Direct)) StartDirect(t, ct);
            batch = batch.FindAll(t => !t.Direct);
            if (batch.Count == 0) return;
        }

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
                if (file.Length != original.Length) throw new ReasonIOException(ReasonCode.SourceChanged);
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
                foreach (var t in batch) _engine.Requeue(t, ReasonCode.HelperMismatch);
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
                // Cada destino escribe sus ficheros en orden: este empieza cuando el anterior termina.
                lane.Previous = t.Target.Work.EnqueueWrite(lane.Done.Task);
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

    /// <summary>
    /// Un pequeño que su destino copia entero (<see cref="Transfer.Direct"/>): un carril sin bloques.
    /// Solo se elige cuando el destino no escribe nada (ver <see cref="PickNextFile"/>), así que no
    /// espera a nadie: el destino copia sus pequeños de uno en uno y en orden, como en la suite.
    /// </summary>
    private void StartDirect(Transfer t, CancellationToken ct)
    {
        CancellationToken offline;
        lock (_engine.Sync) offline = t.Target.Offline.Token;
        var lane = new Lane(t, ct, offline, 0);
        lock (_engine.Sync)
        {
            lane.Previous = t.Target.Work.EnqueueWrite(lane.Done.Task);
            _lanes.Add(lane.Done.Task);
            _active.Add(lane);
        }
        lane.Task = CopyDirectAsync(lane);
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
                while (live.Any(l => l.IsAlive && l.Transfer.Target.Work.SharedQueued + size > _engine.Memory.SharedRamWithExtraOf(l.Transfer.Target)))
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
            lane.Transfer.Target.Work.AddSharedQueued(block.Length);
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
}
