namespace Xpress.Engine.Copy;

/// <summary>
/// Nivel de memoria con el que se crea el engine. El engine resuelve el preset para la RAM del
/// equipo; ningún cliente tiene que repetir los números.
/// </summary>
public enum MemoryPreset
{
    /// <summary>
    /// PC de ~4 GB. Acotada (como el Copier): 2 GB de techo, 512 MB duros por dispositivo, sin
    /// extra y con 1 GB siempre libre para el sistema. La opción más predecible.
    /// </summary>
    Basic,

    /// <summary>
    /// PC de ~8 GB. Con adelantamiento: 4 GB de techo, 512 MB + 512 MB extra por dispositivo y
    /// 1 GB libre. Los destinos rápidos pueden adelantar al lento sin pasar del techo.
    /// </summary>
    Balanced,

    /// <summary>
    /// Sin preset: mandan los valores explícitos de <see cref="EngineOptions"/>. Para equipos con
    /// más de 8 GB, o para quien quiere elegir cada tope.
    /// </summary>
    Advanced,
}

/// <summary>
/// Valores de memoria efectivos de un engine. Es lo que el preset resuelve para este equipo: el
/// techo ya viene recortado a la RAM disponible y todos los campos son concretos.
/// </summary>
public sealed record MemoryProfile(
    MemoryPreset Preset,
    MemoryMode Mode,
    long SharedRam,
    long ProcessRam,
    long ExtraRam,
    long KeepFreeRam,
    bool LimitRam);

/// <summary>
/// Los tres niveles de memoria y sus valores. Viven en el engine para que cualquier cliente (la app
/// de escritorio, la API, los tests) reciba el mismo reparto; el cliente solo pinta lo que le dan.
/// </summary>
public static class MemoryPresets
{
    /// <summary>Techo de toda la copia en Básico: 2 GB.</summary>
    public const long BasicSharedRam = 2L * 1024 * 1024 * 1024;

    /// <summary>Techo de toda la copia en Intermedio: 4 GB.</summary>
    public const long BalancedSharedRam = 4L * 1024 * 1024 * 1024;

    /// <summary>RAM por dispositivo, igual en Básico e Intermedio: 512 MB.</summary>
    public const long SharedProcessRam = 512L * 1024 * 1024;

    /// <summary>RAM extra por dispositivo en Intermedio: 512 MB.</summary>
    public const long BalancedExtraRam = 512L * 1024 * 1024;

    /// <summary>RAM que nunca se ocupa, en todos los presets: 1 GB.</summary>
    public const long SharedKeepFreeRam = 1024L * 1024 * 1024;

    /// <summary>PC objetivo de Básico, solo para la recomendación: ~4 GB.</summary>
    public const int BasicPcRamGb = 4;

    /// <summary>PC objetivo de Intermedio, solo para la recomendación: ~8 GB.</summary>
    public const int BalancedPcRamGb = 8;

    /// <summary>Trozo compartido por defecto, el mismo del engine.</summary>
    public const long DefaultSharedChunk = 7L * 1024 * 1024;

    // Hasta 6 GB se recomienda Básico y hasta 10 GB, Intermedio: deja margen a cómo el sistema
    // cuenta la RAM (un equipo de 8 GB no siempre enseña 8 GB exactos).
    private const long BasicMaxPcRam = 6L * 1024 * 1024 * 1024;
    private const long BalancedMaxPcRam = 10L * 1024 * 1024 * 1024;

    /// <summary>Los tres niveles, en el orden en que se muestran.</summary>
    public static IReadOnlyList<MemoryPreset> All { get; } = [MemoryPreset.Basic, MemoryPreset.Balanced, MemoryPreset.Advanced];

    /// <summary>
    /// Valores del preset para un equipo con <paramref name="machineRam"/> bytes. El techo se
    /// recorta a <c>RAM total − reserva</c> y nunca baja del trozo compartido; así un equipo de
    /// 3 GB no intenta reservar 4 GB. <c>Advanced</c> no impone nada y devuelve <c>null</c>.
    /// </summary>
    public static MemoryProfile? For(MemoryPreset preset, long machineRam, long sharedChunk = DefaultSharedChunk)
    {
        if (preset == MemoryPreset.Advanced) return null;

        // Sin dato fiable de RAM, se usa el PC objetivo de Básico (~4 GB), no una cifra enorme.
        var total = machineRam > 0 ? machineRam : BasicPcRamGb * 1024L * 1024 * 1024;
        var ceiling = preset == MemoryPreset.Basic ? BasicSharedRam : BalancedSharedRam;
        var shared = Math.Min(ceiling, Math.Max(1, total - SharedKeepFreeRam));
        shared = Math.Max(Math.Max(1, sharedChunk), shared);

        return preset == MemoryPreset.Basic
            ? new MemoryProfile(MemoryPreset.Basic, MemoryMode.Bounded, shared,
                SharedProcessRam, 0, SharedKeepFreeRam, LimitRam: true)
            : new MemoryProfile(MemoryPreset.Balanced, MemoryMode.Throughput, shared,
                SharedProcessRam, BalancedExtraRam, SharedKeepFreeRam, LimitRam: false);
    }

    /// <summary>
    /// Nivel recomendado según la RAM del equipo: ~4 GB → Básico, ~8 GB → Intermedio y más de
    /// 10 GB → Avanzado. Es solo una recomendación: no cambia nada por detrás.
    /// </summary>
    public static MemoryPreset Recommend(long machineRam)
    {
        if (machineRam <= 0 || machineRam <= BasicMaxPcRam) return MemoryPreset.Basic;
        if (machineRam <= BalancedMaxPcRam) return MemoryPreset.Balanced;
        return MemoryPreset.Advanced;
    }

    /// <summary>Nombre estable del preset para la API y <c>settings.json</c>.</summary>
    public static string Name(MemoryPreset preset) => preset switch
    {
        MemoryPreset.Basic => "basic",
        MemoryPreset.Balanced => "balanced",
        _ => "advanced",
    };

    /// <summary>Nombre legible del preset, en <see cref="System.Globalization.CultureInfo.CurrentUICulture"/>.</summary>
    public static string Label(MemoryPreset preset) => Label(preset, null);

    /// <summary>Nombre legible del preset en un idioma (null: <see cref="System.Globalization.CultureInfo.CurrentUICulture"/>).</summary>
    public static string Label(MemoryPreset preset, System.Globalization.CultureInfo? culture) =>
        (culture is null ? Internal.Texts.Current : new Internal.Texts(culture)).Get(preset switch
        {
            MemoryPreset.Basic => MessageCode.PresetBasic,
            MemoryPreset.Balanced => MessageCode.PresetBalanced,
            _ => MessageCode.PresetAdvanced,
        });

    /// <summary>Lee un nombre de preset. Desconocido o vacío ⇒ Básico, el valor por defecto.</summary>
    public static MemoryPreset Parse(string? name) => TryParse(name, out var preset) ? preset : MemoryPreset.Basic;

    /// <summary>Intenta leer un nombre de preset sin caer en el valor por defecto.</summary>
    public static bool TryParse(string? name, out MemoryPreset preset)
    {
        switch (name)
        {
            case "basic":
                preset = MemoryPreset.Basic;
                return true;
            case "balanced":
                preset = MemoryPreset.Balanced;
                return true;
            case "advanced":
                preset = MemoryPreset.Advanced;
                return true;
            default:
                preset = MemoryPreset.Basic;
                return false;
        }
    }
}
