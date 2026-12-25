using System.Text;

namespace Xpress.Engine.Index.Names;

/// <summary>
/// Los nombres de un sitio, en muy poca memoria: cada uno es un número que dice en qué carpeta está, y sus letras van seguidas en dos bloques, tal
/// cual y dobladas (<see cref="NameFold"/>). Una entrada va siempre detrás de su carpeta: con una pasada se sabe todo lo que cuelga de algo. Nada se
/// reescribe: lo que se va se marca y lo nuevo entra al final.
/// </summary>
/// <remarks>Quien lo lee o lo cambia coge antes <see cref="Sync"/>.</remarks>
internal sealed class NameStore
{
    /// <summary>La carpeta del propio sitio.</summary>
    public const int Root = -1;

    private const int _start = 1024;

    public Lock Sync { get; } = new();

    public int Count { get; private set; }

    public int Gone { get; private set; }

    public int Folders { get; private set; }

    public int Files => Count - Gone - Folders;

    public long Bytes { get; private set; }

    internal int[] Parents = new int[_start];
    internal int[] NameAt = new int[_start + 1];
    internal int[] FoldedAt = new int[_start + 1];
    internal long[] Lengths = new long[_start];
    internal long[] Times = new long[_start];
    internal byte[] Kinds = new byte[_start];
    internal byte[] Names = new byte[_start * 16];
    internal byte[] FoldedNames = new byte[_start * 16];

    private const byte _goneMark = 0x80;

    public bool IsHere(int id) => (Kinds[id] & _goneMark) == 0;

    public EntryKind KindOf(int id) => (EntryKind)(Kinds[id] & ~_goneMark);

    public ReadOnlySpan<byte> Name(int id) => Names.AsSpan(NameAt[id], NameAt[id + 1] - NameAt[id]);

    /// <summary>Sin el cero que separa cada nombre del siguiente.</summary>
    public ReadOnlySpan<byte> Folded(int id) => FoldedNames.AsSpan(FoldedAt[id], FoldedAt[id + 1] - FoldedAt[id] - 1);

    /// <summary>Su ruta dentro del sitio.</summary>
    public string PathOf(int id)
    {
        var parts = new Stack<string>();
        for (var at = id; at != Root; at = Parents[at])
        {
            parts.Push(Encoding.UTF8.GetString(Name(at)));
        }

        return Path.Combine([.. parts]);
    }

    /// <summary>Añade lo leído de una carpeta y devuelve el número del primero; los demás van detrás, en su orden.</summary>
    public int Add(int parent, NameBatch batch)
    {
        var first = Count;
        Grow(batch.Items.Count, batch.NamesLength);
        foreach (var item in batch.Items)
        {
            Append(parent, batch.Name(item), batch.Folded(item), (byte)item.Kind, item.Bytes, item.Modified);
        }

        return first;
    }

    private void Append(int parent, ReadOnlySpan<byte> name, ReadOnlySpan<byte> folded, byte kind, long bytes, long modified)
    {
        var id = Count++;
        (Parents[id], Kinds[id], Lengths[id], Times[id]) = (parent, kind, bytes, modified);
        name.CopyTo(Names.AsSpan(NameAt[id]));
        folded.CopyTo(FoldedNames.AsSpan(FoldedAt[id]));
        FoldedNames[FoldedAt[id] + folded.Length] = 0;   // así ninguna palabra casa entre dos nombres
        NameAt[id + 1] = NameAt[id] + name.Length;
        FoldedAt[id + 1] = FoldedAt[id] + folded.Length + 1;
        CountIn(id, 1);
    }

    /// <returns>Si no estaba igual.</returns>
    public bool Change(int id, long bytes, long modified)
    {
        if (Lengths[id] == bytes && Times[id] == modified)
        {
            return false;
        }

        Bytes += bytes - Lengths[id];
        (Lengths[id], Times[id]) = (bytes, modified);
        return true;
    }

    /// <summary>Quita unas entradas y todo lo que cuelga de ellas.</summary>
    public void Remove(IReadOnlyCollection<int> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        foreach (var id in ids)
        {
            Take(id);
        }

        for (var id = ids.Min() + 1; id < Count; id++)
        {
            if (Parents[id] != Root && !IsHere(Parents[id]))
            {
                Take(id);
            }
        }
    }

    private void Take(int id)
    {
        if (!IsHere(id))
        {
            return;
        }

        CountIn(id, -1);
        Kinds[id] |= _goneMark;
        Gone++;
    }

    private void CountIn(int id, int sign)
    {
        Bytes += sign * Lengths[id];
        if (KindOf(id) == EntryKind.Folder)
        {
            Folders += sign;
        }
    }

    /// <summary>Lo que hay en unas carpetas, con una sola pasada.</summary>
    public Dictionary<int, List<int>> ChildrenOf(IEnumerable<int> folders)
    {
        var children = folders.Distinct().ToDictionary(f => f, _ => new List<int>());
        for (var id = 0; id < Count; id++)
        {
            if (IsHere(id) && children.TryGetValue(Parents[id], out var inside))
            {
                inside.Add(id);
            }
        }

        return children;
    }

    /// <summary>Lo que se cargó de un fichero ya está en sus bloques: solo falta contarlo.</summary>
    internal void Loaded(int count)
    {
        Count = count;
        for (var id = 0; id < count; id++)
        {
            if (IsHere(id))
            {
                CountIn(id, 1);
            }
            else
            {
                Gone++;
            }
        }
    }

    private void Grow(int entries, int letters)
    {
        if (Count + entries > Parents.Length)
        {
            var size = Math.Max(Count + entries, Parents.Length * 2);
            Array.Resize(ref Parents, size);
            Array.Resize(ref NameAt, size + 1);
            Array.Resize(ref FoldedAt, size + 1);
            Array.Resize(ref Lengths, size);
            Array.Resize(ref Times, size);
            Array.Resize(ref Kinds, size);
        }
        var folded = FoldedAt[Count] + letters + entries;
        if (NameAt[Count] + letters > Names.Length)
        {
            Array.Resize(ref Names, Math.Max(NameAt[Count] + letters, Names.Length * 2));
        }

        if (folded > FoldedNames.Length)
        {
            Array.Resize(ref FoldedNames, Math.Max(folded, FoldedNames.Length * 2));
        }
    }
}
