using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>Modos de estructura de destino, los mismos del Copier de la suite.</summary>
public enum StructureMode
{
    /// <summary>«Estructura»: el camino completo desde la raíz del volumen de origen.</summary>
    Preserve,
    /// <summary>«Carpetas»: lo tirado con su organización; un fichero suelto conserva su carpeta.</summary>
    KeepFolder,
    /// <summary>«Ficheros»: todo suelto en la raíz del destino.</summary>
    OnlyFiles,
    /// <summary>«Carpeta personalizada»: como Carpetas, dentro de una carpeta con nombre propio.</summary>
    CustomFolder,
    /// <summary>«Sin estructura»: como Carpetas si se tiró una carpeta; suelto si se tiró un fichero.</summary>
    NoStructure,
    /// <summary>«Carpeta superior»: como Carpetas, con la carpeta que contenía a lo tirado por encima.</summary>
    TopFolder,
    /// <summary>
    /// Dentro de una carpeta del destino, como si se soltara en ella en un explorador: un fichero
    /// queda suelto en esa carpeta y una carpeta queda dentro con lo suyo.
    /// </summary>
    Inside,
}

/// <summary>
/// Dónde queda en el destino lo que se tira. El engine no sabe de dispositivos: el cliente elige la
/// estructura de cada destino (por ejemplo, una por categoría, como el Copier).
/// </summary>
public sealed record Structure
{
    public Structure(StructureMode mode, string? folder = null)
    {
        if (mode == StructureMode.CustomFolder && string.IsNullOrWhiteSpace(folder))
            throw Texts.Current.Error(m => new ArgumentException(m, nameof(folder)), MessageCode.CustomFolderNeedsName);
        Mode = mode;
        // Inside admite la raíz del destino (carpeta vacía): soltar en la raíz, como en un explorador.
        Folder = mode is StructureMode.CustomFolder or StructureMode.Inside ? CheckFolder(folder ?? "", nameof(folder)) : null;
    }

    /// <summary>Una carpeta dentro del destino: relativa, sin «..» ni nombres inválidos. Vacía es la raíz.</summary>
    private static string CheckFolder(string folder, string param)
    {
        folder = folder.Trim();
        if (folder.Length > 0 && Path.IsPathRooted(folder))
            throw Texts.Current.Error(m => new ArgumentException(m, param), MessageCode.InvalidFolderName, folder);
        folder = folder.TrimEnd('/', '\\');
        if (folder.Length == 0) return "";
        if (Path.IsPathRooted(folder)
            || folder.Split('/', '\\').Any(p => p is ".." or "." or "" || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw Texts.Current.Error(m => new ArgumentException(m, param), MessageCode.InvalidFolderName, folder);
        return folder.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
    }

    public StructureMode Mode { get; }

    /// <summary>Solo con <see cref="StructureMode.CustomFolder"/> e <see cref="StructureMode.Inside"/>: la carpeta (puede tener subcarpetas).</summary>
    public string? Folder { get; }

    /// <summary>
    /// Carpeta del destino dentro de la que se aplica la estructura (vacía: la raíz). Para soltar en
    /// una carpeta del explorador manteniendo la estructura configurada: ver <see cref="Within"/>.
    /// </summary>
    public string Base { get; private init; } = "";

    /// <summary>
    /// La misma estructura, aplicada dentro de una carpeta del destino. Con <c>""</c>, en la raíz.
    /// </summary>
    public Structure Within(string folder) => this with { Base = CheckFolder(folder, nameof(folder)) };

    public static Structure Preserve { get; } = new(StructureMode.Preserve);
    public static Structure KeepFolder { get; } = new(StructureMode.KeepFolder);
    public static Structure OnlyFiles { get; } = new(StructureMode.OnlyFiles);
    public static Structure NoStructure { get; } = new(StructureMode.NoStructure);
    public static Structure TopFolder { get; } = new(StructureMode.TopFolder);
    public static Structure Custom(string folder) => new(StructureMode.CustomFolder, folder);
    /// <summary>
    /// Soltar dentro de una carpeta del destino (ruta dentro de él), como en un explorador: un fichero
    /// queda suelto y una carpeta, con lo suyo. Con <c>""</c>, en la raíz.
    /// </summary>
    public static Structure Inside(string folder) => new(StructureMode.Inside, folder);

    public override string ToString()
    {
        var text = Folder is null ? Mode.ToString() : $"{Mode}({Folder})";
        return Base.Length == 0 ? text : $"{text} en {Base}";
    }
}

/// <summary>Opciones de un trabajo de copia.</summary>
/// <summary>Qué hace una tirada en cada destino.</summary>
public enum CopyMode
{
    /// <summary>Copia lo tirado; no borra nada.</summary>
    Copy,
    /// <summary>
    /// «Eliminar diferencias»: borra del destino lo que no está en lo tirado, sin copiar nada. Solo
    /// dentro de la carpeta que cada carpeta tirada ocupa en el destino.
    /// </summary>
    Differences,
    /// <summary>«Espejo»: borra lo que sobra y copia lo que falta o cambió. El destino queda igual que lo tirado.</summary>
    Mirror,
    /// <summary>
    /// «Sincronización»: como Espejo, pero un fichero con el mismo nombre y tamaño que está en otro
    /// sitio se mueve a su sitio en vez de copiarse otra vez.
    /// </summary>
    Sync,
}

public sealed record CopyOptions
{
    /// <summary>
    /// Copiar (por defecto) o dejar el destino igual que lo tirado (<see cref="CopyMode"/>). Los
    /// modos que borran solo tocan la carpeta de cada carpeta tirada; si esa carpeta sería la raíz del
    /// dispositivo (estructura «Ficheros», o tirar una unidad entera), ese destino se rechaza. Para
    /// ver antes lo que se hará: <see cref="CopyEngine.PlanSync"/>.
    /// </summary>
    public CopyMode Mode { get; init; } = CopyMode.Copy;

    /// <summary>
    /// Estructura de destino por defecto: «Sin estructura» (una carpeta tirada mantiene su carpeta;
    /// un fichero tirado queda suelto), lo más natural si el cliente no elige.
    /// </summary>
    public Structure Structure { get; init; } = Structure.NoStructure;

    /// <summary>
    /// Estructura de cada destino, si el cliente quiere una distinta por destino (por ejemplo, según
    /// sea un disco, una memoria o un celular). Si devuelve null se usa <see cref="Structure"/>.
    /// </summary>
    public Func<Target, Structure?>? StructureOf { get; init; }

    /// <summary>
    /// Fuerza «Ficheros» en esta tirada, sea cual sea la estructura (el clic derecho del Copier).
    /// Con Carpeta personalizada se respeta la carpeta: los ficheros quedan sueltos dentro de ella.
    /// </summary>
    public bool OnlyFiles { get; init; }

    /// <summary>Omite ficheros que ya están en el destino con el mismo tamaño y fecha.</summary>
    public bool SkipIdentical { get; init; } = true;

    /// <summary>Diferencia de fecha tolerada al comparar idénticos. Por defecto ±100 s, como Xpress.</summary>
    public TimeSpan IdenticalTolerance { get; init; } = TimeSpan.FromSeconds(100);

    /// <summary>Reintentos por fichero tras un error. Por defecto 2.</summary>
    public int Retries { get; init; } = 2;

    /// <summary>
    /// Espera antes de cada reintento (el último valor se repite). Por defecto 1 s y 3 s, para
    /// aguantar cortes breves, como una memoria USB que se reinicia.
    /// </summary>
    public IReadOnlyList<TimeSpan> RetryDelays { get; init; } = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];

    /// <summary>
    /// Mover en vez de copiar: el origen se quita cuando todos los destinos lo tienen (ver
    /// <see cref="MoveOptions"/>). Por defecto null: se copia. Solo con <see cref="CopyMode.Copy"/>.
    /// </summary>
    public MoveOptions? Move { get; init; }
}
