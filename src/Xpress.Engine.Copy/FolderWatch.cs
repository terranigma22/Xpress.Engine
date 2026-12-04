namespace Xpress.Engine.Copy;

/// <summary>
/// Vigila una carpeta de un destino (sin sus subcarpetas) y cuenta los cambios: quien la muestra
/// solo la vuelve a leer cuando <see cref="Version"/> sube. Funciona en Windows, macOS y Linux
/// (FileSystemWatcher). Si el sistema no puede vigilarla (carpeta de red, búfer lleno, dispositivo
/// que se va), <see cref="IsWatching"/> pasa a false y hay que volver a leerla de vez en cuando.
/// </summary>
public sealed class FolderWatch : IDisposable
{
    private readonly FileSystemWatcher? _watcher;
    private long _version;
    private volatile bool _watching;
    private readonly Action<string>? _onChange;
    private readonly Action<FolderWatch>? _onDispose;

    /// <summary>Ruta de la carpeta dentro del destino ("" es la raíz).</summary>
    public string Folder { get; }

    /// <summary>Sube con cada cambio en la carpeta (ficheros o carpetas que aparecen, cambian, se renombran o se borran).</summary>
    public long Version => Interlocked.Read(ref _version);

    /// <summary>El sistema la está vigilando. False: los cambios de fuera no se avisan.</summary>
    public bool IsWatching => _watching;

    internal FolderWatch(string folder, string fullPath, bool watch, Action<string>? onChange = null, Action<FolderWatch>? onDispose = null)
    {
        Folder = folder;
        _onChange = onChange;
        _onDispose = onDispose;
        if (!watch) return;   // EngineOptions.WatchFolders desactivado
        try
        {
            _watcher = new FileSystemWatcher(fullPath)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
            };
            _watcher.Created += (_, e) => Touch(e.Name);
            _watcher.Changed += (_, e) => Touch(e.Name);
            _watcher.Deleted += (_, e) => Touch(e.Name);
            _watcher.Renamed += (_, e) =>
            {
                if (Counts(e.OldName)) Outside(e.OldName!);
                if (Counts(e.Name)) Outside(e.Name!);
            };
            // Si deja de vigilar, se avisa una vez más para que se vuelva a leer.
            _watcher.Error += (_, _) => { _watching = false; Interlocked.Increment(ref _version); };
            _watcher.EnableRaisingEvents = true;
            _watching = true;
        }
        catch (Exception e) when (e is IOException or ArgumentException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            _watcher?.Dispose();
            _watcher = null;
        }
    }

    private void Touch(string? name)
    {
        if (Counts(name)) Outside(name!);
    }

    /// <summary>
    /// Un cambio en la carpeta. Si no lo hizo el propio engine (eso ya lo sabe sin leer el disco),
    /// lo que se recordaba de ella deja de valer.
    /// </summary>
    private void Outside(string name)
    {
        _onChange?.Invoke(Path.GetFileName(name));
        Interlocked.Increment(ref _version);
    }

    /// <summary>Lo que se sabe de la carpeta cambió (lo leyó el lector de fondo o lo hizo el engine).</summary>
    internal void Bump() => Interlocked.Increment(ref _version);

    /// <summary>
    /// Los .xpart (su progreso ya lo da el engine), la marca de sesión y lo oculto (como los «._» de
    /// macOS) no son cambios que se vean en la carpeta.
    /// </summary>
    private static bool Counts(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        name = Path.GetFileName(name);
        return !name.StartsWith('.')
            && !name.EndsWith(Internal.FileWriter.PartialExtension, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(name, Internal.SessionMarker.FileName, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        _watching = false;
        _watcher?.Dispose();
        _onDispose?.Invoke(this);
    }
}
