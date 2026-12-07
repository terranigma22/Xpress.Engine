namespace Xpress.Engine.Copy.Internal;

/// <summary>Una copia viva vista desde el explorador.</summary>
internal readonly record struct LiveEntry(string Path, EntryState State, double Progress, long Length);

/// <summary>Lo que el engine sabe de una carpeta de un destino: copias vivas, fallos y entregados.</summary>
internal sealed record ExplorerView(List<LiveEntry> Live, HashSet<string> Failed, HashSet<string> Delivered);

/// <summary>
/// Lo que <see cref="ExplorerService"/> necesita del núcleo. Cada método coge el candado del núcleo
/// él mismo; el explorador nunca lo llama con su propio candado cogido.
/// </summary>
internal interface IExplorerHost
{
    /// <summary>Los destinos registrados ahora (copia).</summary>
    IReadOnlyList<Target> TargetsSnapshot();

    /// <summary>Si el destino sigue registrado.</summary>
    bool IsRegistered(Target target);

    /// <summary>Copias vivas, fallos (bajo <paramref name="prefix"/>) y rutas entregadas del destino.</summary>
    ExplorerView ViewUnder(Target target, string prefix);

    /// <summary>Hay trabajo vivo en esa ruta (o dentro, si es carpeta, o es su <c>.xpart</c>).</summary>
    bool IsBusy(Target target, string full);

    /// <summary>El destino está escribiendo algún fichero.</summary>
    bool IsWriting(Target target);

    /// <summary>Hay una copia viva hacia esa ruta o dentro de ella.</summary>
    bool HasLiveAt(Target target, string full);

    /// <summary>
    /// Hace un borrado en el destino: se niega sin hacer nada si algo de <paramref name="items"/> está
    /// vivo, y mientras dura el planificador no decide nada para ese destino.
    /// </summary>
    T WhileDeleting<T>(Target target, IReadOnlyList<string> items, Func<T> work);

    /// <summary>La app borró esto: deja de contar, va al historial y se avisa.</summary>
    void Deleted(Target target, IReadOnlyList<(string Rel, long Length)> deleted);

    /// <summary>Alguien de fuera borró esto (salvo lo que está en <paramref name="back"/>, que volvió).</summary>
    void DeletedOutside(Target target, IReadOnlyList<(string Rel, long Length)> gone, ISet<string> back);

    /// <summary>Alguien de fuera copió esto al destino: va al historial.</summary>
    void CopiedOutside(Target target, IReadOnlyList<(string Rel, long Length)> arrived);

    /// <summary>Lo entregado bajo <paramref name="oldRel"/> pasa a <paramref name="newRel"/>.</summary>
    void Renamed(Target target, string oldRel, string newRel);
}
