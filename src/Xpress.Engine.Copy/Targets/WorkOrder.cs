namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// El sitio de cada fichero en la lista de trabajo de un destino. Lo fija el encolado (el orden de
/// llegada) y solo lo cambia el usuario al mover un fichero a mano: copiarse, terminar, fallar o
/// quedarse sin sitio cambia su estado, nunca su sitio. Va por ruta, así que un reintento, una recopia
/// o un «No caben» re-encolado vuelven a su sitio de siempre. Bajo <c>CopyEngine.Sync</c>.
/// </summary>
internal sealed class WorkOrder
{
    private readonly Dictionary<string, Slot> _slots = new(Planner.PathComparer);

    /// <summary>Un sitio: la posición y, entre los movidos al mismo sitio, el orden en que se movieron.</summary>
    internal readonly record struct Slot(long Position, long Moved) : IComparable<Slot>
    {
        public int CompareTo(Slot other) => Position != other.Position ? Position.CompareTo(other.Position) : Moved.CompareTo(other.Moved);
    }

    /// <summary>Llega a la cola: su sitio es el de llegada, salvo que esa ruta ya tuviera uno.</summary>
    public void Enqueued(string relative, long arrival) => _slots.TryAdd(relative, new Slot(arrival, 0));

    /// <summary>Su sitio; sin él (lo entregado en una sesión anterior), <paramref name="fallback"/>.</summary>
    public Slot Of(string relative, long fallback) => _slots.TryGetValue(relative, out var slot) ? slot : new Slot(fallback, 0);

    /// <summary>
    /// El usuario lo movió delante del fichero de la posición <paramref name="before"/>; los movidos
    /// al mismo sitio quedan en el orden en que se movieron (<paramref name="order"/>, creciente).
    /// </summary>
    public void MoveBefore(string relative, long before, long order) => _slots[relative] = new Slot(before, order - long.MaxValue);

    /// <summary>Se renombró una ruta (explorador o sincronización): conserva su sitio.</summary>
    public void Move(string from, string to)
    {
        if (_slots.Remove(from, out var slot)) _slots[to] = slot;
    }

    /// <summary>Se renombró una carpeta: todo lo de dentro conserva su sitio.</summary>
    public void RenamePrefix(string from, string to, StringComparison pathCase)
    {
        var prefix = from + Path.DirectorySeparatorChar;
        foreach (var key in _slots.Keys.Where(k => k.StartsWith(prefix, pathCase)).ToList())
        {
            _slots.Remove(key, out var slot);
            _slots[to + key[from.Length..]] = slot;
        }
    }
}
