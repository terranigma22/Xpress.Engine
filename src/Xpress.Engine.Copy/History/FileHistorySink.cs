using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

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

    private async Task RunAsync()
    {
        while (await _queue.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            try
            {
                while (_queue.Reader.TryRead(out var e)) Append(e);
                _file?.Flush(flushToDisk: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Sin disco para el historial no se para la copia: se vuelve a abrir en la próxima línea.
                _file?.Dispose();
                _file = null;
            }
        }
        _file?.Dispose();
    }

    private void Append(HistoryEntry entry)
    {
        var day = DateOnly.FromDateTime(entry.At.ToLocalTime());
        if (_file is null || day != _day)
        {
            _file?.Flush(flushToDisk: true);
            _file?.Dispose();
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
