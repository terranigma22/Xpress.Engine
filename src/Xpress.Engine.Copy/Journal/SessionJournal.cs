namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Guarda el diario de la sesión cuando algo cambia, como mucho una vez por
/// <see cref="EngineTimings.JournalDelay"/>, y una última vez al cerrar. Nunca lanza: el diario no
/// puede parar la copia. Tiene su propio candado; dentro de él pide la foto al núcleo (orden:
/// diario → núcleo, nunca al revés).
/// </summary>
internal sealed class SessionJournal(IJournalStore? store, IClock clock, EngineTimings timings, Func<JournalSession?> snapshot)
{
    private readonly Lock _sync = new();
    private volatile bool _dirty;
    private volatile bool _closed;
    private DateTime _writtenUtc = DateTime.MinValue;

    /// <summary>Algo del diario cambió: se guardará en el próximo margen. Se puede llamar con cualquier candado.</summary>
    public void MarkDirty() => _dirty = true;

    /// <summary>Guarda si hay cambios y ya pasó el margen desde la última vez.</summary>
    public void SaveIfDue()
    {
        if (_dirty && clock.UtcNow - _writtenUtc >= timings.JournalDelay) Save();
    }

    /// <summary>
    /// Escribe el diario (o lo borra si no queda nada). Con <paramref name="closing"/>, es la última
    /// vez: después ya no se escribe.
    /// </summary>
    public void Save(bool closing = false)
    {
        if (store is null) return;
        lock (_sync)
        {
            if (_closed) return;
            if (closing) _closed = true;
            _dirty = false;
            _writtenUtc = clock.UtcNow;
            try
            {
                var journal = snapshot();
                if (journal is null) store.Clear();
                else store.Save(journal);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _dirty = true;   // se intenta de nuevo en el próximo margen
            }
        }
    }
}
