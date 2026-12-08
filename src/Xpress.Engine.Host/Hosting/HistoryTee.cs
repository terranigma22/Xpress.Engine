namespace Xpress.Engine.Host.Hosting;

/// <summary>
/// El historial va a los dos sitios: al fichero del día, que lee «Hoy», y a la pieza del
/// desarrollador (una base de datos, por ejemplo). Así cambiar el historial no rompe «Hoy».
/// </summary>
internal sealed class HistoryTee(FileHistorySink file, IHistorySink other) : IHistorySink
{
    public void Write(HistoryEntry entry)
    {
        file.Write(entry);
        other.Write(entry);
    }
}

/// <summary>
/// El fichero del día cuando el desarrollador pone su propio historial: lo crea y lo cierra el
/// contenedor (el engine no cierra un historial que no es suyo).
/// </summary>
internal sealed class HistoryFile : IAsyncDisposable
{
    private FileHistorySink? _file;

    public IHistorySink With(IHistorySink theirs) => new HistoryTee(_file ??= new FileHistorySink(ServerPaths.HistoryDir), theirs);

    public ValueTask DisposeAsync() => _file?.DisposeAsync() ?? ValueTask.CompletedTask;
}
