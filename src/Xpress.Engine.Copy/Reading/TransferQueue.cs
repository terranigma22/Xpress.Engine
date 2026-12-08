using System.Collections;

namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// La cola de un lector (o del escritor de un destino aislado), en orden de llegada y agrupada por
/// fichero de origen, como la del Copier: una entrada por origen con las transferencias de sus
/// destinos. Añadir y quitar cuestan O(1) (más los destinos de ese fichero); elegir recorre las
/// entradas una vez, nunca la cola entera por cada una. Bajo <see cref="CopyEngine.Sync"/>.
/// </summary>
internal sealed class TransferQueue : IReadOnlyCollection<Transfer>
{
    /// <summary>Un fichero de origen en cola, con sus transferencias (una por destino y carpeta).</summary>
    internal sealed class SourceEntry(string path, long length)
    {
        public string Path { get; } = path;

        /// <summary>El tamaño al encolarlo (lo que suma a lo pendiente del lector).</summary>
        public long Length { get; } = length;

        /// <summary>En el orden en que llegaron.</summary>
        public List<Transfer> Transfers { get; } = [];

        /// <summary>La llegada más antigua de sus transferencias (su sitio en <see cref="Entries"/>).</summary>
        public long MinId { get; set; } = long.MaxValue;

        /// <summary>Desempate fijo entre dos entradas con la misma llegada.</summary>
        public long Seq { get; init; }

        /// <summary>
        /// Cuántos destinos llegó a tener a la vez. Con la copia directa cada destino va a su ritmo y
        /// sus transferencias salen por separado: este número no baja, para que el orden no cambie.
        /// </summary>
        public int Peak { get; set; }
    }

    // Las entradas por su llegada más antigua: un reintento vuelve a su sitio, no al final.
    private sealed class ByArrival : IComparer<SourceEntry>
    {
        public static readonly ByArrival Instance = new();
        public int Compare(SourceEntry? x, SourceEntry? y) =>
            x!.MinId != y!.MinId ? x.MinId.CompareTo(y.MinId) : x.Seq.CompareTo(y.Seq);
    }

    private readonly LinkedList<Transfer> _order = new();
    private readonly Dictionary<Transfer, LinkedListNode<Transfer>> _nodes = new(ReferenceEqualityComparer.Instance);
    private readonly SortedSet<SourceEntry> _entries = new(ByArrival.Instance);
    private long _seq;
    // Para saber cuándo ningún fichero de más atrás puede ganar al elegir (SharedReader.PickNextFile):
    // las pedidas primero, cuántas transferencias tiene cada destino, las que van a un destino que ya
    // tenía otra del mismo fichero y cuántas entradas hay de cada tamaño.
    private readonly HashSet<Transfer> _firsts = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Target, int> _perTarget = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Target, int> _directPerTarget = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Transfer> _repeats = new(ReferenceEqualityComparer.Instance);
    private readonly SortedDictionary<int, int> _sizes = new();
    private readonly Dictionary<string, SourceEntry> _bySource = new(StringComparer.Ordinal);
    private readonly Dictionary<Transfer, SourceEntry> _entryOf = new(ReferenceEqualityComparer.Instance);

    /// <summary>Transferencias en cola.</summary>
    public int Count => _order.Count;

    /// <summary>Ficheros de origen distintos en cola (cada uno una vez, aunque vaya a varios destinos).</summary>
    public int Files => _entries.Count;

    /// <summary>Lo que suman los ficheros de origen distintos en cola.</summary>
    public long Bytes { get; private set; }

    /// <summary>La primera en llegar (o la pedida primero, en un aislado). La cola no puede estar vacía.</summary>
    public Transfer First => _order.First!.Value;

    /// <summary>Los ficheros de origen, por la llegada más antigua de cada uno.</summary>
    public IEnumerable<SourceEntry> Entries => _entries;

    /// <summary>Hay alguna pedida primero.</summary>
    public bool HasFirsts => _firsts.Count > 0;

    /// <summary>Los destinos con algo en esta cola.</summary>
    public IEnumerable<Target> Targets => _perTarget.Keys;

    /// <summary>Todo lo de <paramref name="target"/> en esta cola se copia entero por el destino (<see cref="Transfer.Direct"/>).</summary>
    public bool OnlyDirect(Target target) =>
        _directPerTarget.GetValueOrDefault(target) == _perTarget.GetValueOrDefault(target);

    /// <summary>Algún fichero va dos veces al mismo destino (a dos carpetas).</summary>
    public bool HasRepeats => _repeats.Count > 0;

    /// <summary>Hay pequeños de copia directa en cola.</summary>
    public bool HasDirect => _directPerTarget.Count > 0;

    /// <summary>El mayor <see cref="SourceEntry.Peak"/> desde que la cola estuvo vacía (cota, no exacto).</summary>
    public int MaxPeak { get; private set; }

    /// <summary>Las transferencias del fichero que más tiene.</summary>
    public int MaxPerFile => _sizes.Count == 0 ? 0 : _sizes.Keys.Last();

    /// <summary>Se pidió primero una que está en esta cola (si no está, no hace nada).</summary>
    public void MarkFirst(Transfer t)
    {
        if (_nodes.ContainsKey(t)) _firsts.Add(t);
    }

    private void Resize(int from, int to)
    {
        if (from > 0 && _sizes.TryGetValue(from, out var n)) { if (n <= 1) _sizes.Remove(from); else _sizes[from] = n - 1; }
        if (to > 0) _sizes[to] = _sizes.GetValueOrDefault(to) + 1;
    }

    public void Add(Transfer t)
    {
        if (_nodes.ContainsKey(t)) return;
        _nodes[t] = _order.AddLast(t);
        var path = t.File.FullPath;
        if (!_bySource.TryGetValue(path, out var entry))
        {
            entry = new SourceEntry(path, t.File.Length) { Seq = ++_seq, MinId = t.Id };
            _entries.Add(entry);
            _bySource[path] = entry;
            Bytes += entry.Length;
        }
        else if (t.Id < entry.MinId)
        {
            _entries.Remove(entry);
            entry.MinId = t.Id;
            _entries.Add(entry);
        }
        if (entry.Transfers.Exists(x => ReferenceEquals(x.Target, t.Target))) _repeats.Add(t);
        entry.Transfers.Add(t);
        entry.Peak = Math.Max(entry.Peak, entry.Transfers.Count);
        MaxPeak = Math.Max(MaxPeak, entry.Peak);
        Resize(entry.Transfers.Count - 1, entry.Transfers.Count);
        _entryOf[t] = entry;
        if (t.First) _firsts.Add(t);
        _perTarget[t.Target] = _perTarget.GetValueOrDefault(t.Target) + 1;
        // Se decide al encolar y no cambia hasta que sale: así las cuentas siempre cuadran.
        t.Direct = PartFiles.IsDirect(t);
        if (t.Direct) _directPerTarget[t.Target] = _directPerTarget.GetValueOrDefault(t.Target) + 1;
    }

    public bool Remove(Transfer t)
    {
        if (!_nodes.Remove(t, out var node)) return false;
        _order.Remove(node);
        if (_order.Count == 0) MaxPeak = 0;
        var entry = _entryOf[t];
        _entryOf.Remove(t);
        _firsts.Remove(t);
        _repeats.Remove(t);   // si queda otra al mismo destino, se cuenta de más: solo elige más despacio
        if (_perTarget[t.Target] <= 1) _perTarget.Remove(t.Target); else _perTarget[t.Target]--;
        if (t.Direct) { if (_directPerTarget[t.Target] <= 1) _directPerTarget.Remove(t.Target); else _directPerTarget[t.Target]--; }
        entry.Transfers.Remove(t);
        Resize(entry.Transfers.Count + 1, entry.Transfers.Count);
        if (entry.Transfers.Count == 0)
        {
            _entries.Remove(entry);
            _bySource.Remove(entry.Path);
            Bytes -= entry.Length;
        }
        else if (t.Id == entry.MinId)
        {
            _entries.Remove(entry);
            entry.MinId = entry.Transfers.Min(x => x.Id);
            _entries.Add(entry);
        }
        return true;
    }

    /// <summary>Pasa delante de todo lo que no se pidió primero (detrás de lo pedido antes).</summary>
    public void MoveAfterFirsts(Transfer t)
    {
        if (!_nodes.TryGetValue(t, out var node)) return;
        _order.Remove(node);
        var at = _order.First;
        while (at is not null && at.Value.First) at = at.Next;
        if (at is null) _order.AddLast(node);
        else _order.AddBefore(at, node);
    }

    /// <summary>El sitio de cada transferencia en la cola, de una pasada (para la lista de trabajo).</summary>
    public Dictionary<Transfer, int> Positions()
    {
        var positions = new Dictionary<Transfer, int>(_order.Count, ReferenceEqualityComparer.Instance);
        var i = 0;
        foreach (var t in _order) positions[t] = i++;
        return positions;
    }

    public IEnumerator<Transfer> GetEnumerator() => _order.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
