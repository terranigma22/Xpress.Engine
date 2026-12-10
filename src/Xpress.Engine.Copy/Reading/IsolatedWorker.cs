using System.Threading.Channels;

namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Escritor temporal de un destino aislado (por ejemplo, una memoria USB), con su propio lector.
/// Nace cuando al destino le llega trabajo y muere cuando se queda sin él. Lee el origen por su
/// cuenta para no frenar nunca al lector compartido. Al pausar, se queda en el mismo byte.
/// </summary>
internal sealed class IsolatedWorker
{
    private readonly CopyEngine _engine;
    private readonly Target _target;
    private readonly IsolatedRead _read;
    private readonly SemaphoreSlim _signal = new(0);

    public IsolatedWorker(CopyEngine engine, Target target)
    {
        _engine = engine;
        _target = target;
        _read = (IsolatedRead)target.Config.Read;
        Budget = target.IsolatedBudget!;
        Stats = engine.ReaderStatsFor("", target.Id);
    }

    /// <summary>Lo que hace el lector propio de este destino, para la interfaz.</summary>
    public ReaderStats Stats { get; }

    public RamBudget Budget { get; }

    /// <summary>Pendientes de este destino. Bajo <see cref="CopyEngine.Sync"/>.</summary>
    public TransferQueue Pending { get; } = new();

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
            Transfer? next = null;
            lock (_engine.Sync)
            {
                // Sin trabajo (o cerrando): el escritor desaparece hasta que le llegue algo.
                if (ct.IsCancellationRequested || Pending.Count == 0)
                {
                    _engine.IsolatedFinished(_target, this);
                    Stats.State = ReaderState.Idle;
                    return;
                }
                if (_target.CanWork)
                {
                    next = Pending.First;
                    _engine.Dequeue(next);
                    _engine.MarkRunning(next);
                }
            }

            if (next is null)
            {
                // Hay trabajo pero el destino está pausado: se espera a que continúe.
                Stats.State = ReaderState.WaitingPaused;
                try { await _signal.WaitAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { continue; }
                // Quien nos despertó puede tener un candado: seguimos en otro hilo.
                await Task.Yield();
                continue;
            }

            await CopyAsync(next, ct).ConfigureAwait(false);
        }
    }

    private async Task CopyAsync(Transfer t, CancellationToken engineToken)
    {
        CancellationToken offline;
        lock (_engine.Sync) offline = t.Target.Offline.Token;
        // Si el dispositivo se da por desconectado, se corta también la escritura que espera.
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(t.Cts.Token, engineToken, offline);
        var token = cts.Token;
        var channel = Channel.CreateBounded<Block>(new BoundedChannelOptions((int)Math.Max(1, _read.MaxRam / _read.Chunk))
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });

        Microsoft.Win32.SafeHandles.SafeFileHandle? source = null;
        ITargetPart? writer = null;
        Task writeTask = Task.CompletedTask;
        try
        {
            // Se relee tamaño y fecha: copiamos el fichero tal como está ahora, no como se planificó.
            var file = _engine.RefreshSource(t);
            source = File.OpenHandle(file.FullPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous | FileOptions.SequentialScan);
            _engine.Markers.Ensure(t.Target);   // marca de sesión antes de escribir nada
            // Hueco entre ficheros: el anterior ya se cerró y este aún no se abrió. Se mide exacto.
            await _engine.MeasureFreeAtBoundaryAsync(t.Target, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            writer = PartFiles.Open(t, partial => _engine.NoteLeftover(t, partial));
            _engine.OnStarted(t);

            writeTask = WriteAsync(t, writer, channel.Reader, cts);
            Stats.StartFile(file.FullPath, file.Length, [t.Target.Id]);

            long offset = 0;
            while (offset < file.Length)
            {
                await Stats.WaitAsync(new ValueTask(_target.Gate.WaitAsync(token)), ReaderState.WaitingPaused).ConfigureAwait(false);
                var size = (int)Math.Min(_read.Chunk, file.Length - offset);
                await _engine.Memory.WaitForFreeRamAsync(token, Stats).ConfigureAwait(false);
                await Stats.WaitAsync(Budget.RentAsync(Budget.CapacityFor(size), token), ReaderState.WaitingWriters).ConfigureAwait(false);
                var block = await Block.ReadAsync(source, offset, size, Budget, token).ConfigureAwait(false);
                Stats.Read(block.Length);
                block.SetReferences(1);
                try { await Stats.WaitAsync(channel.Writer.WriteAsync(block, token), ReaderState.WaitingWriters).ConfigureAwait(false); }
                catch { block.Release(); throw; }
                offset += block.Length;
            }
            source.Dispose();   // leído: se suelta el origen antes de esperar a que termine de escribirse
            Stats.EndFile(read: true);
            Stats.State = ReaderState.Finished;

            // Si el origen cambió mientras se leía, este intento no vale.
            Planner.EnsureUnchanged(file);
            channel.Writer.Complete();
            await writeTask.ConfigureAwait(false);
            await writer.CompleteAsync(token).ConfigureAwait(false);
            _engine.OnCompleted(t);
        }
        catch (Exception e)
        {
            if (Stats.IsReading) Stats.EndFile(read: false);
            channel.Writer.TryComplete();
            await cts.CancelAsync().ConfigureAwait(false);
            Exception? writeFailure = null;
            try { await writeTask.ConfigureAwait(false); }
            catch (Exception we) when (we is not OperationCanceledException) { writeFailure = we; }
            catch (OperationCanceledException) { /* el escritor se detuvo por la cancelación de arriba */ }
            while (channel.Reader.TryRead(out var block)) block.Release();
            if (writer is not null) _engine.NoteLeftover(t, writer, await writer.AbortAsync().ConfigureAwait(false));

            if (t.IsCancelled || engineToken.IsCancellationRequested) _engine.OnCancelled(t);
            else _engine.OnAttemptFailed(t, writeFailure ?? e);
        }
        finally
        {
            source?.Dispose();
        }
    }

    private async Task WriteAsync(Transfer t, ITargetPart writer, ChannelReader<Block> reader, CancellationTokenSource cts)
    {
        try
        {
            await foreach (var block in reader.ReadAllAsync(cts.Token).ConfigureAwait(false))
            {
                try
                {
                    await _target.Gate.WaitAsync(cts.Token).ConfigureAwait(false);
                    await _engine.Io.BeforeWriteAsync(_target, block.Length).ConfigureAwait(false);
                    await writer.WriteAsync(block.Data, block.Offset, cts.Token).ConfigureAwait(false);
                    _engine.OnProgress(t, block.Length);
                }
                finally
                {
                    block.Release();
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Si falla la escritura, se detiene también la lectura de este fichero.
            await cts.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }
}
