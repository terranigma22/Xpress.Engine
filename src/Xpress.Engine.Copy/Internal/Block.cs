namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Un trozo leído del origen, compartido por referencia entre varios destinos.
/// El contador se fija ANTES de entregarlo; el último que lo suelta lo devuelve al pool.
/// </summary>
internal sealed class Block
{
    private readonly byte[] _buffer;
    private readonly RamBudget _budget;
    private readonly long _reserved;
    private int _refs;

    private Block(byte[] buffer, int length, long offset, RamBudget budget, long reserved)
    {
        _buffer = buffer;
        Length = length;
        Offset = offset;
        _budget = budget;
        _reserved = reserved;
    }

    public int Length { get; }
    public long Offset { get; }
    public ReadOnlyMemory<byte> Data => _buffer.AsMemory(0, Length);

    /// <summary>Alquila un buffer ya reservado en el presupuesto y lo rellena desde el origen.</summary>
    /// <remarks>
    /// Quien llama debe haber reservado <c>budget.Pool.CapacityFor(size)</c> bytes (el tamaño real
    /// del búfer), no <paramref name="size"/>: aquí se devuelve esa misma capacidad al presupuesto.
    /// </remarks>
    public static async ValueTask<Block> ReadAsync(
        Microsoft.Win32.SafeHandles.SafeFileHandle source, long offset, int size, RamBudget budget, CancellationToken ct)
    {
        var buffer = budget.Pool.Rent(size);
        try
        {
            var read = await RandomAccess.ReadAsync(source, buffer.AsMemory(0, size), offset, ct).ConfigureAwait(false);
            if (read <= 0)
                throw new IOException("El origen es más corto de lo esperado: ¿cambió durante la copia?");
            return new Block(buffer, read, offset, budget, buffer.Length);
        }
        catch
        {
            budget.Pool.Return(buffer);
            budget.Return(buffer.Length);
            throw;
        }
    }

    /// <summary>Cuántos destinos deben escribirlo. Se llama antes de publicarlo.</summary>
    public void SetReferences(int count)
    {
        if (count < 1) throw new ArgumentOutOfRangeException(nameof(count));
        Volatile.Write(ref _refs, count);
    }

    public void Release()
    {
        var left = Interlocked.Decrement(ref _refs);
        if (left == 0)
        {
            _budget.Pool.Return(_buffer);
            _budget.Return(_reserved);
        }
        else if (left < 0)
        {
            throw new InvalidOperationException("Un bloque se liberó más veces de las debidas.");
        }
    }
}
