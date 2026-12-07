using Xpress.Engine.Server.Hosting;
using Preset = Xpress.Engine.Copy.MemoryPreset;

namespace Xpress.Engine.Server.Services;

// Ajustes de memoria: niveles (presets), techo compartido y reparto.
public sealed partial class Settings
{
    // «Limitar uso de la RAM por proceso», como el Copier: desactivado por defecto.
    public bool LimitRam { get; set; }
    // Memoria, como el Copier: RAM por proceso (256–4096 MB), extra (0–1024 MB) y libre (0–8 GB).
    public int ProcessRamMb { get; set; } = 512;
    public int ExtraRamMb { get; set; } = 256;
    public int FreeRamGb { get; set; } = 1;
    // Techo del reparto compartido: uno solo para todos los destinos (suma). 0 = automático:
    // RAM total del sistema menos FreeRamGb. Un valor manual manda y puede llegar a la RAM del
    // equipo (sin el antiguo tope de 4 GB). Se fija al crear el engine: cambiarlo requiere reiniciar.
    // `Bounded` (Copier) por defecto; `Throughput` deja adelantar a los rápidos.
    public int SharedRamMb { get; set; } = 0;
    public string MemoryMode { get; set; } = "bounded";
    // El nivel lo define el engine (MemoryPresets); aquí solo se guarda su nombre. Básico es el
    // valor por defecto y, como Intermedio, fuerza sus valores: no puede quedar nada oculto distinto.
    public string MemoryPreset { get; set; } = "basic";

    /// <summary>RAM del equipo que usa el engine para resolver los presets.</summary>
    private static long MachineRam()
    {
        var total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return total > 0 ? total : 4L * 1024 * 1024 * 1024;
    }

    /// <summary>
    /// Deja los ajustes en un preset. Básico e Intermedio aplican los valores que da el engine para
    /// este equipo; Avanzado no cambia nada y deja mandar a los valores finos.
    /// </summary>
    private bool ApplyPreset(Preset preset)
    {
        var before = (MemoryPreset, SharedRamMb, MemoryMode, ProcessRamMb, ExtraRamMb, FreeRamGb, LimitRam);
        MemoryPreset = MemoryPresets.Name(preset);
        var profile = MemoryPresets.For(preset, MachineRam());
        if (profile is not null)
        {
            SharedRamMb = (int)(profile.SharedRam / (1024 * 1024));
            MemoryMode = profile.Mode == Xpress.Engine.Copy.MemoryMode.Bounded ? "bounded" : "throughput";
            ProcessRamMb = (int)(profile.ProcessRam / (1024 * 1024));
            ExtraRamMb = (int)(profile.ExtraRam / (1024 * 1024));
            FreeRamGb = (int)(profile.KeepFreeRam / (1024 * 1024 * 1024));
            LimitRam = profile.LimitRam;
        }
        return before != (MemoryPreset, SharedRamMb, MemoryMode, ProcessRamMb, ExtraRamMb, FreeRamGb, LimitRam);
    }

    /// <summary>Modo de memoria del motor a partir del ajuste guardado. Desconocido ⇒ Bounded.</summary>
    public static Xpress.Engine.Copy.MemoryMode ToMemoryMode(string? mode) =>
        mode == "throughput" ? Xpress.Engine.Copy.MemoryMode.Throughput : Xpress.Engine.Copy.MemoryMode.Bounded;

    /// <summary>
    /// Techo compartido efectivo en bytes. <c>0</c> es automático: la RAM total que ve el runtime
    /// menos la reserva del sistema. No se reserva de golpe; solo acota lo que puede llegar a usarse.
    /// </summary>
    public long SharedRamBytes()
    {
        const long mb = 1024 * 1024;
        if (SharedRamMb > 0) return SharedRamMb * mb;
        var total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        if (total <= 0) total = 1024 * mb;
        return Math.Max(7 * mb, total - FreeRamGb * 1024L * mb);
    }

    /// <summary>Mayor techo manual admitido: la RAM del equipo (con un mínimo de 4 GB).</summary>
    public static int MaxSharedRamMb
    {
        get
        {
            var total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            var mb = total > 0 ? total / (1024 * 1024) : 4096;
            return (int)Math.Clamp(mb, 4096, 1_048_576);
        }
    }

    /// <summary>
    /// Catálogo de niveles que el engine resuelve para este equipo. El cliente solo pinta lo que
    /// llega aquí; no repite techos ni topes. <paramref name="engine"/> sirve para avisar de que el
    /// techo guardado aún no está aplicado porque cambia al reiniciar.
    /// </summary>
    private object MemoryCatalog(CopyEngine? engine)
    {
        var total = MachineRam();
        var current = MemoryPresets.Parse(MemoryPreset);
        var currentProfile = current == Preset.Advanced
            ? new MemoryProfile(current, ToMemoryMode(MemoryMode), SharedRamBytes(),
                ProcessRamMb * 1024L * 1024, ExtraRamMb * 1024L * 1024, FreeRamGb * 1024L * 1024 * 1024, LimitRam)
            : MemoryPresets.For(current, total)!;

        return new
        {
            preset = MemoryPresets.Name(current),
            recommended = MemoryPresets.Name(MemoryPresets.Recommend(total)),
            systemRamTotal = total,
            restartRequired = engine is not null && engine.SharedRam != currentProfile.SharedRam,
            presets = MemoryPresets.All.Select(preset =>
            {
                var profile = MemoryPresets.For(preset, total);
                return new
                {
                    id = MemoryPresets.Name(preset),
                    label = MemoryPresets.Label(preset, ServerCulture.Spanish),
                    targetPcRamGb = preset switch
                    {
                        Preset.Basic => MemoryPresets.BasicPcRamGb,
                        Preset.Balanced => MemoryPresets.BalancedPcRamGb,
                        _ => 0,
                    },
                    nominalSharedRamMb = preset switch
                    {
                        Preset.Basic => (int)(MemoryPresets.BasicSharedRam / (1024 * 1024)),
                        Preset.Balanced => (int)(MemoryPresets.BalancedSharedRam / (1024 * 1024)),
                        _ => 0,
                    },
                    // Avanzado no impone valores: el cliente enseña los actuales y deja editarlos.
                    mode = profile is null ? null
                        : profile.Mode == Xpress.Engine.Copy.MemoryMode.Bounded ? "bounded" : "throughput",
                    sharedRamMb = profile is null ? (int?)null : (int)(profile.SharedRam / (1024 * 1024)),
                    processRamMb = profile is null ? (int?)null : (int)(profile.ProcessRam / (1024 * 1024)),
                    extraRamMb = profile is null ? (int?)null : (int)(profile.ExtraRam / (1024 * 1024)),
                    freeRamGb = profile is null ? (int?)null : (int)(profile.KeepFreeRam / (1024 * 1024 * 1024)),
                    limitRam = profile?.LimitRam,
                };
            }).ToList(),
        };
    }

    /// <summary>Lleva al engine las opciones de memoria que se pueden cambiar en caliente.</summary>
    public void ApplyTo(CopyEngine engine)
    {
        lock (_sync)
        {
            var preset = MemoryPresets.Parse(MemoryPreset);
            var profile = preset == Preset.Advanced
                ? new MemoryProfile(preset, ToMemoryMode(MemoryMode), SharedRamBytes(),
                    ProcessRamMb * 1024L * 1024, ExtraRamMb * 1024L * 1024, FreeRamGb * 1024L * 1024 * 1024, LimitRam)
                : MemoryPresets.For(preset, MachineRam())!;
            engine.ApplyMemory(profile);
        }
    }
}
