using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// La pieza de serie del historial: un fichero por día (<see cref="DayHistory"/>) en una carpeta.
/// Escribe en segundo plano: el engine nunca espera al disco.
/// </summary>
public sealed class FileHistorySink : IHistorySink, IAsyncDisposable
{
    private readonly string _dir;
    private readonly Channel<HistoryEntry> _queue = Channel.CreateUnbounded<HistoryEntry>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _loop;
    private FileStream? _file;
    private DateOnly _day;

    public FileHistorySink(string dir)
    {
        _dir = dir;
        _loop = Task.Run(RunAsync);
    }

    public void Write(HistoryEntry entry) => _queue.Writer.TryWrite(entry);

    /// <summary>
    /// Cada lote va al sistema en cuanto llega, pero se manda al dispositivo como mucho una vez cada
    /// <see cref="SyncEvery"/>. Volcar el historial en cada lote (en macOS, <c>F_FULLFSYNC</c>, que
    /// vacía la caché del disco entero) frenaba trece veces la copia de ficheros pequeños en el mismo
    /// disco. Un apagón puede perder, como mucho, el último segundo del historial; nunca la copia.
    /// </summary>
    public static readonly TimeSpan SyncEvery = TimeSpan.FromSeconds(1);

    private async Task RunAsync()
    {
        var reader = _queue.Reader;
        var unsynced = false;
        var lastSync = 0L;
        while (true)
        {
            bool more;
            if (unsynced)
            {
                var wait = SyncEvery - Stopwatch.GetElapsedTime(lastSync);
                if (wait <= TimeSpan.Zero)
                {
                    SyncToDevice();
                    unsynced = false;
                    lastSync = Stopwatch.GetTimestamp();
                    continue;
                }
                // Espera a más líneas o a que toque volcar, lo que llegue antes.
                using var due = new CancellationTokenSource(wait);
                try { more = await reader.WaitToReadAsync(due.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { continue; }
            }
            else more = await reader.WaitToReadAsync().ConfigureAwait(false);
            if (!more) break;
            try
            {
                while (reader.TryRead(out var e)) Append(e);
                _file?.Flush(flushToDisk: false);
                unsynced = _file is not null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Sin disco para el historial no se para la copia: se vuelve a abrir en la próxima línea.
                Close();
            }
        }
        if (unsynced) SyncToDevice();
        _file?.Dispose();
    }

    /// <summary>Manda al dispositivo lo escrito, como el engine con sus ficheros (<c>fsync</c>).</summary>
    private void SyncToDevice()
    {
        try
        {
            if (_file is not null) Sync.Flush(_file.SafeFileHandle);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Close();
        }
    }

    private void Close()
    {
        _file?.Dispose();
        _file = null;
    }

    private void Append(HistoryEntry entry)
    {
        var day = DateOnly.FromDateTime(entry.At.ToLocalTime());
        if (_file is null || day != _day)
        {
            if (_file is not null)
            {
                _file.Flush(flushToDisk: false);
                Sync.Flush(_file.SafeFileHandle);
                _file.Dispose();
            }
            Directory.CreateDirectory(_dir);
            var path = DayHistory.PathOf(_dir, day);
            _file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            _day = day;
            // Si un corte dejó la última línea a medias, la nueva empieza en su propia línea.
            if (_file.Length > 0 && LastByte(path) != '\n') _file.Write("\n"u8);
        }
        _file.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(entry, DayHistory.Json) + "\n"));
    }

    private static int LastByte(string path)
    {
        using var read = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        read.Seek(-1, SeekOrigin.End);
        return read.ReadByte();
    }

    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        await _loop.ConfigureAwait(false);
    }
}
