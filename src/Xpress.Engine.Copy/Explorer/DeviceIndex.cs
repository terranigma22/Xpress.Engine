namespace Xpress.Engine.Copy.Internal;

/// <summary>Una entrada leída del disco (sin el estado del engine, que se calcula al vuelo).</summary>
internal sealed record DiskEntry(string Name, bool IsFolder, long Length, DateTime LastWriteUtc);

/// <summary>
/// Memoria del explorador para un destino: lo leído de cada carpeta, para mostrar lo visitado al
/// instante y saber cuántos elementos y cuánto ocupa una carpeta antes de entrar. Un solo lector de
/// fondo por dispositivo, que va de carpeta en carpeta y espera entre una y otra mientras el destino
/// escribe, para no quitarle velocidad a la copia. Lo que hace el propio engine (entregar, borrar,
/// renombrar, crear carpetas) lo actualiza sin leer el disco.
/// </summary>
internal sealed partial class DeviceIndex
{
    private sealed class Folder
    {
        public required List<DiskEntry> Entries;
        public DateTime ReadUtc;
        public bool Stale;
    }

    private enum Priority { Revalidate, Prefetch, Crawl }

    private static readonly EnumerationOptions Enumeration = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    /// <summary>Una carpeta leída hace menos de esto no se vuelve a leer al visitarla.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(3);

    /// <summary>Espera entre carpetas mientras el destino está escribiendo.</summary>
    internal static TimeSpan BusyPause { get; set; } = TimeSpan.FromMilliseconds(100);

    private readonly Lock _sync = new();
    private readonly Dictionary<string, Folder> _folders = new(Planner.PathComparer);
    private readonly LinkedList<(string Rel, Priority Priority)> _queue = new();
    private readonly HashSet<string> _queued = new(Planner.PathComparer);
    private readonly SemaphoreSlim _signal = new(0);
    private readonly string _root;
    private readonly IndexDepth _depth;
    private readonly int _maxDepth;
    private readonly int _maxFolders;
    private readonly Func<bool> _connected;
    private readonly Func<bool> _busy;
    private readonly Func<string, bool> _ownLive;
    private readonly CancellationTokenSource _cts;
    private readonly CancellationToken _ct;
    private Task? _worker;
    private bool _crawlStarted;
    private bool _reading;
    private long _diskReads;
    /// <summary>Lo que acaba de escribir el propio engine: el sistema lo avisará como un cambio más.</summary>
    private readonly Dictionary<string, DateTime> _ownWrites = new(Planner.PathComparer);
    private static readonly TimeSpan OwnWriteWindow = TimeSpan.FromSeconds(10);
    /// <summary>Lo que el engine va a borrar o mover: si se nota que falta antes de saberlo, no es «de fuera».</summary>
    private readonly HashSet<string> _expected = new(Planner.PathComparer);
    /// <summary>Carpetas que aparecieron desde fuera: al leerlas, todo lo de dentro es nuevo.</summary>
    private readonly HashSet<string> _fresh = new(Planner.PathComparer);
    /// <summary>Ficheros nuevos desde fuera que aún pueden estar copiándose: tamaño y desde cuándo no cambia.</summary>
    private readonly Dictionary<string, (long Length, DateTime Since)> _arriving = new(Planner.PathComparer);
    private Task? _settler;
    /// <summary>Un fichero nuevo desde fuera cuenta como copiado cuando lleva esto sin crecer.</summary>
    internal static TimeSpan SettleTime { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Lo copiado desde fuera más pequeño que esto no se avisa (miniaturas, cachés del teléfono...).</summary>
    public long MinOutsideCopy { get; set; }

    /// <summary>Lecturas de carpetas hechas en el disco (para los tests).</summary>
    public long DiskReads => Interlocked.Read(ref _diskReads);

    /// <summary>Cambió lo que se sabe de esa carpeta (ruta dentro del destino). Fuera del candado.</summary>
    public event Action<string>? FolderChanged;

    /// <summary>
    /// Ficheros que estaban y ya no están, sin que los borrara el engine (Finder, el teléfono…): ruta
    /// dentro del destino y tamaño. Fuera del candado. Un renombrado en la misma carpeta no cuenta.
    /// </summary>
    public event Action<IReadOnlyList<(string Rel, long Length)>>? DeletedOutside;

    private readonly IClock _clock;

    private readonly Texts _texts;

    /// <summary>
    /// Ficheros nuevos que no escribió el engine (copiados desde el Finder, el teléfono…), cuando ya
    /// dejaron de crecer: ruta dentro del destino y tamaño. Fuera del candado. Si no se avisa, no hay evento.
    /// </summary>
    public event Action<IReadOnlyList<(string Rel, long Length)>>? CopiedOutside;

    /// <param name="root">Raíz del destino.</param>
    /// <param name="depth">Hasta dónde se recorre de fondo. Off no llega aquí: sin índice.</param>
    /// <param name="clock">La hora del engine.</param>
    /// <param name="maxFolders">Tope de carpetas recordadas; al pasarse se olvidan las más viejas.</param>
    /// <param name="connected">¿El dispositivo está conectado?</param>
    /// <param name="busy">¿El destino está escribiendo? (entonces el lector de fondo va despacio)</param>
    /// <param name="ownLive">¿Esa ruta completa (o algo dentro) la está escribiendo ahora el engine?</param>
    /// <param name="texts">Los textos de los errores.</param>
    /// <param name="ct">Cierre del engine.</param>
    public DeviceIndex(IClock clock, string root, IndexDepth depth, int maxFolders, Func<bool> connected, Func<bool> busy, Func<string, bool> ownLive, Texts texts, CancellationToken ct)
    {
        _clock = clock;
        _texts = texts;
        _ownLive = ownLive;
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _depth = depth;
        _maxDepth = depth.MaxFolderDepth();
        _maxFolders = Math.Max(1, maxFolders);
        _connected = connected;
        _busy = busy;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _ct = _cts.Token;
    }

    /// <summary>Raíz del destino que se indexa (si el dispositivo vuelve en otra ruta, se empieza de cero).</summary>
    public string Root => _root;

    /// <summary>Profundidad configurada para este índice.</summary>
    public IndexDepth Depth => _depth;

    /// <summary>Cómo va el recorrido de fondo (carpetas recordadas y las que faltan).</summary>
    public IndexInfo State
    {
        get
        {
            lock (_sync)
            {
                var pending = _queue.Count + (_reading ? 1 : 0);
                return new IndexInfo(_depth, _folders.Count, pending, pending == 0,
                    Interlocked.Read(ref _diskReads));
            }
        }
    }

    /// <summary>Suelta el lector de fondo y los avisos. Lo que ya se sabe se descarta.</summary>
    public void Dispose()
    {
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        _cts.Dispose();
    }

    private string Full(string rel) => rel.Length == 0 ? _root : Path.Combine(_root, rel);

    private static string ParentOf(string rel) => Path.GetDirectoryName(rel) ?? "";

    // ───────── lector de fondo ─────────

    /// <summary>Empieza a conocer el dispositivo sin que nadie lo explore: la raíz y, si se configuró, sus niveles.</summary>
    public void Prime()
    {
        Enqueue("", Priority.Prefetch);
        if (_maxDepth > 0) StartCrawl();
    }

    private void StartCrawl()
    {
        lock (_sync)
        {
            if (_crawlStarted) return;
            _crawlStarted = true;
        }
        Enqueue("", Priority.Crawl);
    }

    private void Enqueue(string rel, Priority priority)
    {
        lock (_sync)
        {
            if (_queued.Contains(rel))
            {
                // Lo que pide el usuario adelanta a lo de fondo.
                if (priority == Priority.Crawl) return;
                var node = _queue.First;
                while (node is not null && !Planner.PathComparer.Equals(node.Value.Rel, rel)) node = node.Next;
                if (node is null || node.Value.Priority <= priority) return;
                _queue.Remove(node);
            }
            else if (priority == Priority.Crawl && _folders.ContainsKey(rel)) return;
            // Adelantar una carpeta que ya se conoce al día no sirve: sería leer el disco por nada.
            else if (priority == Priority.Prefetch && _folders.TryGetValue(rel, out var known) && !known.Stale) return;
            _queued.Add(rel);
            var at = _queue.First;
            while (at is not null && at.Value.Priority <= priority) at = at.Next;
            if (at is null) _queue.AddLast((rel, priority)); else _queue.AddBefore(at, (rel, priority));
            _worker ??= Task.Run(WorkAsync);
        }
        _signal.Release();
    }

    private async Task WorkAsync()
    {
        try
        {
            while (!_ct.IsCancellationRequested)
            {
                await _signal.WaitAsync(_ct).ConfigureAwait(false);
                (string Rel, Priority Priority) next;
                lock (_sync)
                {
                    if (_queue.First is null) continue;
                    next = _queue.First.Value;
                    _queue.RemoveFirst();
                    _queued.Remove(next.Rel);
                    // Se adelantaba, pero mientras esperaba ya la leyó alguien (una visita): no hace falta.
                    if (next.Priority == Priority.Prefetch && _folders.TryGetValue(next.Rel, out var known) && !known.Stale) continue;
                }
                // Desconectado: lo de fondo se deja; al volver, la próxima visita lo pide otra vez.
                if (!_connected())
                {
                    lock (_sync) { _queue.Clear(); _queued.Clear(); _crawlStarted = false; }
                    continue;
                }
                // Mientras el destino escribe, el lector de fondo va despacio para no quitarle velocidad.
                if (_busy()) await Task.Delay(BusyPause, _ct).ConfigureAwait(false);
                lock (_sync) _reading = true;
                try { Read(next.Rel); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* ya no está o no se puede leer */ }
                finally { lock (_sync) _reading = false; }
            }
        }
        catch (OperationCanceledException) { /* cierre del engine */ }
    }
}
