namespace Xpress.Engine.Copy;

/// <summary>
/// Dónde se guarda el diario de la sesión, para continuar tras un apagón
/// (<see cref="CopyEngine.Restore"/>). Se puede sustituir con
/// <see cref="EngineServices.JournalStore"/>. El engine lo llama fuera de la copia, como mucho una
/// vez por <c>JournalDelay</c>, y si lanza <see cref="IOException"/> lo reintenta más tarde.
/// </summary>
public interface IJournalStore
{
    /// <summary>Guarda el diario, sustituyendo al anterior. Debe ser atómico: o el nuevo, o el anterior entero.</summary>
    void Save(JournalSession session);

    /// <summary>No queda nada pendiente: borra el diario.</summary>
    void Clear();
}

/// <summary>La pieza de serie: un fichero JSON (<see cref="EngineOptions.JournalPath"/>).</summary>
public sealed class FileJournalStore(string path) : IJournalStore
{
    /// <summary>La ruta del fichero del diario.</summary>
    public string Path { get; } = path;

    public void Save(JournalSession session) => session.Write(Path);

    public void Clear() => File.Delete(Path);
}
