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

        internal LinkedListNode<SourceEntry>? Node;
    }

    private readonly LinkedList<Transfer> _order = new();
    private readonly Dictionary<Transfer, LinkedListNode<Transfer>> _nodes = new(ReferenceEqualityComparer.Instance);
    private readonly LinkedList<SourceEntry> _entries = new();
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

    /// <summary>Los ficheros de origen, en el orden en que llegó el primero de cada uno.</summary>
    public IEnumerable<SourceEntry> Entries => _entries;

    public void Add(Transfer t)
    {
        if (_nodes.ContainsKey(t)) return;
        _nodes[t] = _order.AddLast(t);
        var path = t.File.FullPath;
        if (!_bySource.TryGetValue(path, out var entry))
        {
            entry = new SourceEntry(path, t.File.Length);
            entry.Node = _entries.AddLast(entry);
            _bySource[path] = entry;
            Bytes += entry.Length;
        }
        entry.Transfers.Add(t);
        _entryOf[t] = entry;
    }

    public bool Remove(Transfer t)
    {
        if (!_nodes.Remove(t, out var node)) return false;
        _order.Remove(node);
        var entry = _entryOf[t];
        _entryOf.Remove(t);
        entry.Transfers.Remove(t);
        if (entry.Transfers.Count == 0)
        {
            _entries.Remove(entry.Node!);
            _bySource.Remove(entry.Path);
            Bytes -= entry.Length;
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
