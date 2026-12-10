namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Los lectores compartidos vivos (uno por volumen de origen, y temporal), sus estadísticas de
/// sesión y el recuento de lecturas a la vez por volumen. Es parte del núcleo: todo se toca bajo su
/// candado (los métodos que lo cogen solos lo dicen).
/// </summary>
internal sealed class ReaderRegistry(Lock coreSync, Func<string, SharedReader> create, int speedSamples = 3)
{
    private readonly Dictionary<string, SharedReader> _readers = new(Planner.PathComparer);
    private readonly Dictionary<string, ReaderStats> _stats = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _activeReads = new(Planner.PathComparer);
    private readonly Dictionary<string, int> _maxReads = new(Planner.PathComparer);

    /// <summary>Los lectores vivos. Bajo el candado.</summary>
    public IReadOnlyCollection<SharedReader> Live => _readers.Values;

    /// <summary>Cuántos lectores hay vivos. Bajo el candado.</summary>
    public int Count => _readers.Count;

    /// <summary>Las estadísticas de todos los lectores de la sesión. Bajo el candado.</summary>
    public IReadOnlyCollection<ReaderStats> AllStats => _stats.Values;

    /// <summary>El lector del volumen, si está vivo. Bajo el candado.</summary>
    public SharedReader? Find(string volume) => _readers.GetValueOrDefault(volume);

    /// <summary>
    /// El lector del volumen; si no hay, lo crea (y quien lo pide lo arranca). Bajo el candado.
    /// </summary>
    public SharedReader GetOrCreate(string volume, out bool created)
    {
        created = !_readers.TryGetValue(volume, out var reader);
        if (created) _readers[volume] = reader = create(volume);
        return reader!;
    }

    /// <summary>
    /// Un lector se queda sin trabajo: desaparece, si sigue siendo el de su volumen. Bajo el
    /// candado. Devuelve si se quitó.
    /// </summary>
    public bool Retire(SharedReader reader)
    {
        if (!_readers.TryGetValue(reader.Volume, out var current) || !ReferenceEquals(current, reader)) return false;
        _readers.Remove(reader.Volume);
        return true;
    }

    /// <summary>Las estadísticas de un lector (las mismas toda la sesión). Coge el candado solo.</summary>
    public ReaderStats StatsFor(string volume, int? targetId)
    {
        lock (coreSync)
        {
            var key = targetId is { } id ? $"#{id}" : volume;
            if (!_stats.TryGetValue(key, out var stats)) _stats[key] = stats = new ReaderStats(volume, targetId, speedSamples);
            return stats;
        }
    }

    /// <summary>Empieza una lectura en el volumen. Coge el candado solo.</summary>
    public void ReadStarted(string volume)
    {
        lock (coreSync)
        {
            var now = _activeReads.GetValueOrDefault(volume) + 1;
            _activeReads[volume] = now;
            if (now > _maxReads.GetValueOrDefault(volume)) _maxReads[volume] = now;
        }
    }

    /// <summary>Termina una lectura en el volumen. Coge el candado solo.</summary>
    public void ReadEnded(string volume)
    {
        lock (coreSync) _activeReads[volume] = _activeReads[volume] - 1;
    }

    /// <summary>Máximo de lecturas a la vez observado por volumen. Coge el candado solo.</summary>
    public IReadOnlyDictionary<string, int> MaxReadsByVolume()
    {
        lock (coreSync) return new Dictionary<string, int>(_maxReads, Planner.PathComparer);
    }
}
