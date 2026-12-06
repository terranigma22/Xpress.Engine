using System.Collections.Concurrent;

namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Búferes de bloque de un presupuesto de RAM (<see cref="RamBudget.Pool"/>). Sustituye a
/// <c>ArrayPool.Shared</c>, que se quedaba con los arrays de 7 MB (por núcleo) y no los soltaba: tras
/// copiar varios GB el proceso seguía ocupándolos.
/// <para>Se guardan por clases de tamaño (potencia de dos hasta el trozo): se reutilizan también los
/// finales de fichero y los ficheros pequeños, así no se genera basura LOH por fichero. El
/// presupuesto reserva el tamaño real del búfer (<see cref="CapacityFor"/>), no solo los bytes
/// leídos, para que una cola de ficheros pequeños no multiplique la memoria real.</para>
/// <para>En reposo, <see cref="Clear"/> lo suelta todo.</para>
/// </summary>
internal sealed class BlockPool
{
    private readonly int _chunk;
    private readonly ConcurrentDictionary<int, ConcurrentBag<byte[]>> _free = new();

    public BlockPool(long chunk)
    {
        if (chunk <= 0 || chunk > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(chunk));
        _chunk = (int)chunk;
    }

    /// <summary>Se usó desde el último <see cref="Clear"/>: hay memoria que devolver al sistema.</summary>
    public bool Used => Volatile.Read(ref _used) != 0;
    private int _used;

    /// <summary>Búferes libres guardados (de cualquier clase).</summary>
    public int Retained => _free.Values.Sum(b => b.Count);

    /// <summary>Bytes que ocupan los búferes libres guardados.</summary>
    public long RetainedBytes => _free.Sum(e => (long)e.Key * e.Value.Count);

    /// <summary>Búferes de tamaño trozo completo creados desde el último <see cref="Clear"/> (para tests).</summary>
    public int Allocated => Volatile.Read(ref _allocated);
    private int _allocated;

    /// <summary>
    /// Tamaño del búfer que se usará para <paramref name="size"/> bytes: la potencia de dos
    /// siguiente, sin pasar del trozo. Los que no caben en el trozo se alquilan a su tamaño.
    /// </summary>
    public int CapacityFor(int size)
    {
        if (size <= 0) return 1;
        if (size >= _chunk) return size;
        var capacity = 1;
        while (capacity < size) capacity <<= 1;
        return Math.Min(capacity, _chunk);
    }

    public byte[] Rent(int size)
    {
        Volatile.Write(ref _used, 1);
        var capacity = CapacityFor(size);
        if (capacity <= _chunk && _free.TryGetValue(capacity, out var bag) && bag.TryTake(out var buffer))
            return buffer;
        if (capacity == _chunk) Interlocked.Increment(ref _allocated);
        return GC.AllocateUninitializedArray<byte>(capacity);
    }

    public void Return(byte[] buffer)
    {
        // Lo que no cabe en el trozo no se guarda (no debería existir: el lector nunca pide más).
        if (buffer.Length <= 0 || buffer.Length > _chunk) return;
        // Vuelve a haber memoria guardada: el reposo (o el siguiente mantenimiento) debe soltarla,
        // aunque el pool se hubiera vaciado mientras este búfer aún se estaba usando.
        Volatile.Write(ref _used, 1);
        _free.GetOrAdd(buffer.Length, _ => []).Add(buffer);
    }

    public void Clear()
    {
        Volatile.Write(ref _used, 0);
        Volatile.Write(ref _allocated, 0);
        foreach (var bag in _free.Values) bag.Clear();
        _free.Clear();
    }

    /// <summary>
    /// Devuelve al sistema la memoria ya soltada. Los arrays grandes solo se liberan con una
    /// recolección completa, que en reposo no llega sola (equivale al FullFlushMemory del Copier).
    /// </summary>
    public static void ReleaseToSystem() =>
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
}
