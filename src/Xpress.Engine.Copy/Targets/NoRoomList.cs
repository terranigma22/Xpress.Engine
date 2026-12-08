namespace Xpress.Engine.Copy.Internal;

/// <summary>Un fichero que no cupo en un destino al encolarlo: de dónde viene y dónde iría en él.</summary>
/// <param name="Id">Su id en la lista (el de la transferencia que no se encoló).</param>
/// <param name="File">El origen tal como se tiró.</param>
/// <param name="Relative">Su ruta dentro del destino, ya con su estructura.</param>
internal sealed record NoRoomEntry(long Id, SourceFile File, string Relative);

/// <summary>
/// La lista «No caben» de un destino: lo que no cupo en su espacio libre, en el orden en que llegó. No
/// es un fallo: espera a que el usuario la re-encole, la vacíe o a que haya sitio. Una ruta del
/// destino sale una sola vez. Añadir, quitar y buscar cuestan O(1). Bajo <see cref="CopyEngine.Sync"/>.
/// </summary>
internal sealed class NoRoomList
{
    private readonly LinkedList<NoRoomEntry> _order = new();
    private readonly Dictionary<long, LinkedListNode<NoRoomEntry>> _byId = [];
    private readonly Dictionary<string, LinkedListNode<NoRoomEntry>> _byPath = new(Planner.PathComparer);

    public int Count => _order.Count;

    /// <summary>Lo que suman sus ficheros.</summary>
    public long Bytes { get; private set; }

    /// <summary>En el orden en que llegaron.</summary>
    public IEnumerable<NoRoomEntry> All => _order;

    /// <summary>El primero de la lista, o null si está vacía.</summary>
    public NoRoomEntry? First => _order.First?.Value;

    /// <summary>Añade al final. Si esa ruta ya estaba, la anterior sale: manda la última tirada.</summary>
    public void Add(NoRoomEntry entry)
    {
        RemovePath(entry.Relative);
        var node = _order.AddLast(entry);
        _byId[entry.Id] = node;
        _byPath[entry.Relative] = node;
        Bytes += entry.File.Length;
    }

    /// <summary>Quita la de esa ruta, si está (se acaba de encolar hacia ella). Devuelve si estaba.</summary>
    public bool RemovePath(string relative) =>
        _byPath.TryGetValue(relative, out var node) && Remove(node);

    /// <summary>Quita la de ese id, si está.</summary>
    public NoRoomEntry? Remove(long id) =>
        _byId.TryGetValue(id, out var node) && Remove(node) ? node.Value : null;

    /// <summary>Saca todas, en orden.</summary>
    public List<NoRoomEntry> TakeAll()
    {
        var all = _order.ToList();
        Clear();
        return all;
    }

    public void Clear()
    {
        _order.Clear();
        _byId.Clear();
        _byPath.Clear();
        Bytes = 0;
    }

    private bool Remove(LinkedListNode<NoRoomEntry> node)
    {
        _order.Remove(node);
        _byId.Remove(node.Value.Id);
        _byPath.Remove(node.Value.Relative);
        Bytes -= node.Value.File.Length;
        return true;
    }
}
