namespace Xpress.Engine.Copy;

/// <summary>Qué se hace con el origen de un fichero movido cuando ya está en todos sus destinos.</summary>
public enum SourceRemoval
{
    /// <summary>Se borra del todo (por defecto). Multiplataforma.</summary>
    Delete,
    /// <summary>
    /// Va a la papelera del sistema. Necesita una papelera en <see cref="EngineServices.RecycleBin"/>
    /// (es código de cada sistema); sin ella, <see cref="CopyEngine.Copy(IEnumerable{string}, IEnumerable{Target}, CopyOptions?)"/> lanza.
    /// </summary>
    Recycle,
}

/// <summary>
/// Mover en vez de copiar (<see cref="CopyOptions.Move"/>). El origen de cada fichero se quita solo
/// cuando <b>todos</b> sus destinos lo tienen completo y verificado y ninguna otra copia lo va a leer;
/// ante la duda, se queda (<see cref="SourceKept"/>). Un destino en pausa, desconectado o con el
/// fichero fallido hace esperar al origen; uno que se cancela entero (<see cref="Target.Cancel"/>)
/// deja de contar.
/// </summary>
public sealed record MoveOptions
{
    /// <summary>Cómo se quita el origen. Por defecto, <see cref="SourceRemoval.Delete"/>.</summary>
    public SourceRemoval Removal { get; init; } = SourceRemoval.Delete;

    /// <summary>
    /// Quita también las carpetas del origen que quedan vacías, hasta la carpeta tirada incluida.
    /// Solo las que estaban en lo tirado y quedan vacías: nunca otra cosa. Por defecto, sí.
    /// </summary>
    public bool RemoveEmptyFolders { get; init; } = true;
}
