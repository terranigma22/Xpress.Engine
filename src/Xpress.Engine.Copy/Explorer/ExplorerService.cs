using static Xpress.Engine.Copy.Internal.ExplorerPaths;

namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// El explorador de los destinos: la memoria de cada dispositivo (<see cref="DeviceIndex"/>), las
/// carpetas vigiladas y las operaciones de mirar, buscar, crear, renombrar y borrar. Nunca toca lo
/// que se está copiando ni la raíz del dispositivo, ni sale de ella.
/// <para>Su candado es una hoja: dentro de él no se coge ningún otro. Por eso se puede pedir el
/// índice de un destino también con el candado del núcleo cogido.</para>
/// </summary>
internal sealed partial class ExplorerService(
    IExplorerHost host, EngineOptions options, IClock clock, IEngineIo io, Texts texts, CancellationToken shutdown)
{
    private readonly Lock _sync = new();
    // La memoria de cada destino (se crea al explorarlo) y las carpetas que se miran en él.
    private readonly Dictionary<Target, DeviceIndex> _indexes = [];
    private readonly Dictionary<Target, List<FolderWatch>> _watches = [];

    /// <summary>La memoria del destino si ya existe; no la crea. Se puede llamar con cualquier candado.</summary>
    public DeviceIndex? IndexOf(Target target)
    {
        lock (_sync) return _indexes.GetValueOrDefault(target);
    }

    /// <summary>
    /// La memoria del explorador de ese destino (se crea al explorarlo). Null si está desactivada.
    /// Si el dispositivo volvió en otra ruta, se empieza de cero.
    /// </summary>
    public DeviceIndex? IndexFor(Target target)
    {
        // De momento, el índice solo sabe recorrer carpetas de este equipo.
        if (!options.ExplorerCache || !target.Driver.Capabilities.FileSystem) return null;
        DeviceIndex? old = null;
        DeviceIndex? result;
        lock (_sync)
        {
            var depth = target.IndexDepth;
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.Root));
            var current = _indexes.GetValueOrDefault(target);
            if (depth == IndexDepth.Off)
            {
                old = current;
                _indexes.Remove(target);
                result = null;
            }
            else if (current is not null && Planner.PathComparer.Equals(current.Root, root) && current.Depth == depth)
            {
                result = current;
            }
            else
            {
                old = current;
                result = BuildIndex(target, root, depth);
                _indexes[target] = result;
            }
        }
        // Fuera del candado: el lector de fondo del índice viejo se para sin bloquear a nadie.
        old?.Dispose();
        return result;
    }

    /// <summary>
    /// Con <see cref="EngineOptions.RecordOutsideDeletes"/>: cada destino conectado mantiene su índice
    /// (solo hasta la profundidad configurada) para saber qué hay. No se vigila el volumen entero:
    /// solo las carpetas que el explorador está mirando tienen watcher (<see cref="Watch"/>), y lo
    /// demás se nota al releer. Así el indexado nunca compite con la copia. Lo llama la reconexión
    /// cada segundo.
    /// </summary>
    public void WatchDevices(ISet<Target> alive)
    {
        if (!options.ExplorerCache) return;
        foreach (var target in host.TargetsSnapshot())
        {
            if (!target.IsConnected || !alive.Contains(target))
            {
                // Desconectado: se suelta el lector de fondo y lo que sabía (puede volver en otra ruta).
                Drop(target)?.Dispose();
                continue;
            }
            IndexFor(target)?.Prime();
        }
    }

    /// <summary>
    /// Cambia la profundidad de indexado de un destino en caliente: se suelta el índice viejo y se
    /// empieza otro con la nueva. No toca el trabajo ni la E/S de la copia.
    /// </summary>
    public void SetIndexDepth(Target target, IndexDepth depth)
    {
        if (!host.IsRegistered(target)) return;
        DeviceIndex? old;
        lock (_sync)
        {
            if (target.IndexDepth == depth) return;
            target.IndexDepth = depth;
            old = _indexes.GetValueOrDefault(target);
            _indexes.Remove(target);
        }
        old?.Dispose();
        if (depth != IndexDepth.Off && target.IsConnected) IndexFor(target)?.Prime();
    }

    /// <summary>Al cerrar el engine: se para el lector de fondo de cada índice; no queda nada abierto.</summary>
    public void DisposeAll()
    {
        List<DeviceIndex> indexes;
        lock (_sync)
        {
            indexes = [.. _indexes.Values];
            _indexes.Clear();
        }
        foreach (var index in indexes) index.Dispose();
    }

    private DeviceIndex? Drop(Target target)
    {
        lock (_sync) return _indexes.Remove(target, out var index) ? index : null;
    }

    /// <summary>
    /// Empieza a vigilar una carpeta del dispositivo (sin sus subcarpetas). Hay que liberarla al
    /// dejar de mirarla.
    /// </summary>
    public FolderWatch Watch(Target target, string folder)
    {
        EnsureConnected(target, texts);
        var dir = Resolve(target, folder, allowRoot: true, texts);
        // Sin carpeta de este equipo no hay nada que vigilar: quien la muestra la relee de vez en cuando.
        var browser = BrowserOf(target);
        var exists = browser is null ? Directory.Exists(dir) : browser.Entry(DriverPath(target, dir)) is { IsFolder: true } || DriverPath(target, dir).Length == 0;
        if (!exists) throw texts.Error(m => new DirectoryNotFoundException(m), MessageCode.FolderGone);
        var rel = RelativeFolder(Path.GetFullPath(target.Root), dir);
        var index = IndexFor(target);
        var watch = new FolderWatch(rel, dir, options.WatchFolders && browser is null,
            onChange: name => index?.OutsideChange(rel, name),
            onDispose: w => { lock (_sync) _watches.GetValueOrDefault(target)?.Remove(w); });
        lock (_sync)
        {
            if (!_watches.TryGetValue(target, out var list)) _watches[target] = list = [];
            list.Add(watch);
        }
        return watch;
    }

    /// <summary>Bajo el candado propio: crea la memoria del explorador y la engancha a sus eventos.</summary>
    private DeviceIndex BuildIndex(Target target, string root, IndexDepth depth)
    {
        var index = new DeviceIndex(clock, root, depth, options.ExplorerCacheMaxFolders,
            connected: () => target.IsConnected && target.RootExists,
            busy: () => host.IsWriting(target),
            ownLive: full => host.HasLiveAt(target, full),
            texts,
            shutdown);
        // Lo que cambia en una carpeta se avisa a quien la mira (y a las que la contienen, por su tamaño).
        index.FolderChanged += folder =>
        {
            lock (_sync)
                foreach (var w in _watches.GetValueOrDefault(target) ?? [])
                    if (Planner.PathComparer.Equals(w.Folder, folder)) w.Bump();
        };
        if (options.RecordOutsideDeletes)
            index.DeletedOutside += gone =>
            {
                // Un aviso tardío puede referirse a una ruta que el engine ya volvió a copiar: lo que
                // vuelve a estar en el disco no se olvida. Se mira sin candados (es disco).
                var root = target.Root;
                var back = gone.Where(g => File.Exists(Path.Combine(root, g.Rel))).Select(g => g.Rel).ToHashSet(Planner.PathComparer);
                host.DeletedOutside(target, gone, back);
            };
        if (options.RecordOutsideCopies)
        {
            index.MinOutsideCopy = options.OutsideCopyMinBytes;
            index.CopiedOutside += arrived => host.CopiedOutside(target, arrived);
        }
        return index;
    }
}
