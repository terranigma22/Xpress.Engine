using System.Threading.Channels;

namespace Xpress.Copy.Internal;

/// <summary>
/// Lector y escritor propios de un destino aislado (por ejemplo, una memoria USB). Lee el origen
/// por su cuenta para no frenar nunca al lector compartido. Al pausar, se queda en el mismo byte.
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
        Budget = new RamBudget(_read.MaxRam);
    }

    public RamBudget Budget { get; }

    /// <summary>Pendientes de este destino. Bajo <see cref="CopyEngine.Sync"/>.</summary>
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
            Transfer? next = null;
            lock (_engine.Sync)
            {
                if (!_target.IsPaused && Pending.Count > 0)
                {
                    next = Pending[0];
                    Pending.RemoveAt(0);
                    _engine.MarkRunning(next);
                }
            }

            if (next is null)
            {
                try { await _signal.WaitAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                continue;
            }

            await CopyAsync(next, ct).ConfigureAwait(false);
        }
    }

    private async Task CopyAsync(Transfer t, CancellationToken engineToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(t.Cts.Token, engineToken);
        var token = cts.Token;
        var channel = Channel.CreateBounded<Block>(new BoundedChannelOptions((int)Math.Max(1, _read.MaxRam / _read.Chunk))
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });

        Microsoft.Win32.SafeHandles.SafeFileHandle? source = null;
        FileWriter? writer = null;
        Task writeTask = Task.CompletedTask;
        try
        {
            source = File.OpenHandle(t.File.FullPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous | FileOptions.SequentialScan);
            writer = FileWriter.Open(t);
            _engine.OnStarted(t);

            writeTask = WriteAsync(t, writer, channel.Reader, cts);

            long offset = 0;
            while (offset < t.File.Length)
            {
                await _target.Gate.WaitAsync(token).ConfigureAwait(false);
                var size = (int)Math.Min(_read.Chunk, t.File.Length - offset);
                await _engine.WaitForFreeRamAsync(token).ConfigureAwait(false);
                await Budget.RentAsync(size, token).ConfigureAwait(false);
                var block = await Block.ReadAsync(source, offset, size, Budget, token).ConfigureAwait(false);
                block.SetReferences(1);
                try { await channel.Writer.WriteAsync(block, token).ConfigureAwait(false); }
                catch { block.Release(); throw; }
                offset += block.Length;
            }

            channel.Writer.Complete();
            await writeTask.ConfigureAwait(false);
            writer.Complete(t);
            _engine.OnCompleted(t);
        }
        catch (Exception e)
        {
            channel.Writer.TryComplete();
            await cts.CancelAsync().ConfigureAwait(false);
            Exception? writeFailure = null;
            try { await writeTask.ConfigureAwait(false); }
            catch (Exception we) when (we is not OperationCanceledException) { writeFailure = we; }
            catch (OperationCanceledException) { /* el escritor se detuvo por la cancelación de arriba */ }
            while (channel.Reader.TryRead(out var block)) block.Release();
            writer?.Abort();

            if (t.Cts.IsCancellationRequested || engineToken.IsCancellationRequested) _engine.OnCancelled(t);
            else _engine.OnAttemptFailed(t, writeFailure ?? e);
        }
        finally
        {
            source?.Dispose();
        }
    }

    private async Task WriteAsync(Transfer t, FileWriter writer, ChannelReader<Block> reader, CancellationTokenSource cts)
    {
        try
        {
            await foreach (var block in reader.ReadAllAsync(cts.Token).ConfigureAwait(false))
            {
                try
                {
                    await _target.Gate.WaitAsync(cts.Token).ConfigureAwait(false);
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
