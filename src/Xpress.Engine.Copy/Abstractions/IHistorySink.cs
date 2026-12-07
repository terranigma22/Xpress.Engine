namespace Xpress.Engine.Copy;

/// <summary>
/// Dónde va cada línea del historial del día (copiado, fallido, borrado, movido…). Se puede
/// sustituir con <see cref="EngineServices.HistorySink"/>, por ejemplo para guardarlo en una base de
/// datos. El engine lo llama en mitad de la copia: <see cref="Write"/> debe volver al instante
/// (encolar y escribir en otro hilo) y no lanzar.
/// </summary>
public interface IHistorySink
{
    /// <summary>Anota una línea. Debe volver al instante.</summary>
    void Write(HistoryEntry entry);
}
