using System.Collections.Concurrent;

namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Búferes de bloque de un presupuesto de RAM (<see cref="RamBudget.Pool"/>). Sustituye a
/// <c>ArrayPool.Shared</c>, que se quedaba con los arrays de 7 MB (por núcleo) y no los soltaba: tras
/// copiar varios GB el proceso seguía ocupándolos.
/// <para>Los bloques de trozo completo se reutilizan siempre: como cada uno se reservó antes en el
/// presupuesto, lo guardado nunca pasa de su capacidad y durante la copia no se genera basura (el
/// Copier, en cambio, llama al GC cada 5 s). Los finales de fichero, de tamaño variable, se dejan al GC.
/// En reposo, <see cref="Clear"/> lo suelta todo.</para>
/// </summary>
internal sealed class BlockPool(long chunk)
{
    private readonly ConcurrentBag<byte[]> _free = [];

    /// <summary>Se usó desde el último <see cref="Clear"/>: hay memoria que devolver al sistema.</summary>
    public bool Used => Volatile.Read(ref _used) != 0;
    private int _used;

    public int Retained => _free.Count;

    /// <summary>Arrays de trozo completo creados desde el último <see cref="Clear"/> (para tests).</summary>
    public int Allocated => Volatile.Read(ref _allocated);
    private int _allocated;

    public byte[] Rent(int size)
    {
        Volatile.Write(ref _used, 1);
        if (size == chunk)
        {
            if (_free.TryTake(out var buffer)) return buffer;
            Interlocked.Increment(ref _allocated);
        }
        return GC.AllocateUninitializedArray<byte>(size);
    }

    public void Return(byte[] buffer)
    {
        if (buffer.Length == chunk) _free.Add(buffer);
    }

    public void Clear()
    {
        Volatile.Write(ref _used, 0);
        Volatile.Write(ref _allocated, 0);
        _free.Clear();
    }

    /// <summary>
    /// Devuelve al sistema la memoria ya soltada. Los arrays grandes solo se liberan con una
    /// recolección completa, que en reposo no llega sola (equivale al FullFlushMemory del Copier).
    /// </summary>
    public static void ReleaseToSystem() =>
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
}
