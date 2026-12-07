using System.Text.Json;
using Xpress.Engine.Copy;
using Preset = Xpress.Engine.Copy.MemoryPreset;

namespace Xpress.Engine.Server;

/// <summary>Lo que se puede cambiar de los ajustes (lo que no venga, no se toca).</summary>
public sealed record SettingsRequest(
    string? DiskStructure,
    string? MemoryStructure,
    string? CellStructure,
    string? CustomFolder,
    bool? AddDateToCustomFolder,
    bool? UnbufferedInternal,
    bool? UnbufferedNetwork,
    bool? UnbufferedExternal,
    bool? UnbufferedMemory,
    bool? LimitRam,
    int? ProcessRamMb,
    int? ExtraRamMb,
    int? FreeRamGb,
    int? SharedRamMb,
    string? MemoryMode,
    string? MemoryPreset,
    string? IndexDisk,
    string? IndexMemory,
    string? IndexCell,
    bool? ExplorerStructureDisk = null,
    bool? ExplorerStructureMemory = null,
    bool? ExplorerStructureCell = null);

/// <summary>
/// Ajustes de la app, guardados en disco. La estructura va por categoría de dispositivo, como en el
/// Copier: Discos y red, Memorias y Celulares, cada una con su modo.
/// </summary>
public sealed class Settings
{
    public static readonly string[] Modes = ["preserve", "keepFolder", "onlyFiles", "customFolder", "noStructure", "topFolder"];

    /// <summary>Modos de indexado del explorador: no, solo la raíz, dos niveles o todo.</summary>
    public static readonly string[] IndexModes = ["off", "root", "two", "full"];

    /// <summary>Cómo reparte la memoria el lector compartido: acotada (Copier) o con adelantamiento.</summary>
    public static readonly string[] MemoryModes = ["bounded", "throughput"];

    private readonly Lock _sync = new();

    // Por defecto, como el Copier: discos con Estructura, memorias con Carpetas, celulares con Carpeta personalizada.
    public string DiskStructure { get; set; } = "preserve";
    public string MemoryStructure { get; set; } = "keepFolder";
    public string CellStructure { get; set; } = "customFolder";
    public string CustomFolder { get; set; } = "Xpress_Copy";

    // Soltar en el explorador: por defecto como un explorador (un fichero es un fichero, una carpeta
    // es una carpeta). Activado por categoría, se usa su estructura dentro de la carpeta abierta.
    public bool ExplorerStructureDisk { get; set; }
    public bool ExplorerStructureMemory { get; set; }
    public bool ExplorerStructureCell { get; set; }
    public bool AddDateToCustomFolder { get; set; }

    // Escritura sin búfer por tipo de dispositivo. Por defecto, como el Copier: sin búfer en los
    // discos internos (y el de arranque) y en los de red; con búfer en externos, memorias y celulares.
    public bool UnbufferedInternal { get; set; } = true;
    public bool UnbufferedNetwork { get; set; } = true;
    public bool UnbufferedExternal { get; set; }
    public bool UnbufferedMemory { get; set; }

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

    // Indexado por categoría, como la estructura: por defecto solo la raíz (el primer nivel visible).
    // Recorrer todo el dispositivo es una decisión manual.
    public string IndexDisk { get; set; } = "root";
    public string IndexMemory { get; set; } = "root";
    public string IndexCell { get; set; } = "root";

    // Profundidad elegida a mano por dispositivo (Id del volumen); sin entrada, la de su categoría.
    public Dictionary<string, string> IndexDepths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static IndexDepth ToIndexDepth(string? mode) => mode switch
    {
        "off" => IndexDepth.Off,
        "two" => IndexDepth.Two,
        "full" => IndexDepth.Full,
        _ => IndexDepth.Root,
    };

    private static string NormalizeIndex(string? mode) => mode is not null && IndexModes.Contains(mode) ? mode : "root";

    // Profundidad de la categoría, sin mirar la elegida a mano para el dispositivo.
    private string CategoryMode(string kind) => kind switch
    {
        "memory" => IndexMemory,
        "cell" => IndexCell,
        _ => IndexDisk,
    };

    /// <summary>Profundidad efectiva de un dispositivo: la suya si se eligió a mano; si no, la de su categoría.</summary>
    public IndexDepth IndexDepthFor(string id, string kind)
    {
        lock (_sync)
        {
            if (IndexDepths.TryGetValue(id, out var custom)) return ToIndexDepth(custom);
            return ToIndexDepth(CategoryMode(kind));
        }
    }

    /// <summary>Profundidad de la categoría del dispositivo, ignorando la elegida a mano para él.</summary>
    public IndexDepth CategoryDepthFor(string kind)
    {
        lock (_sync) return ToIndexDepth(CategoryMode(kind));
    }

    /// <summary>
    /// Fija la profundidad de esos dispositivos. <paramref name="mode"/> null quita el override y
    /// vuelve a la de su categoría. Si coincide con la de la categoría, tampoco se guarda.
    /// </summary>
    public void SetIndexDepth(IEnumerable<(string Id, string Kind)> devices, string? mode)
    {
        lock (_sync)
        {
            var wanted = mode is null ? null : NormalizeIndex(mode);
            foreach (var (id, kind) in devices)
            {
                var category = NormalizeIndex(CategoryMode(kind));
                if (wanted is null || wanted == category) IndexDepths.Remove(id);
                else IndexDepths[id] = wanted;
            }
            Save();
        }
    }

    // Tipo elegido a mano (clic derecho), por Id del volumen, como CustomDeviceType del Copier.
    public Dictionary<string, string> CustomKinds { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Visible o no (como «Ocultar» del Copier), por Id del volumen. Sin entrada: visible, salvo el del equipo.
    public Dictionary<string, bool> Visibility { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool VisibleFor(string id, bool isSystem)
    {
        lock (_sync) return Visibility.TryGetValue(id, out var visible) ? visible : !isSystem;
    }

    /// <summary>Muestra u oculta dispositivos (se recuerda al volver a conectarlos).</summary>
    public void SetVisible(IEnumerable<(string Id, bool IsSystem)> devices, bool visible)
    {
        lock (_sync)
        {
            foreach (var (id, isSystem) in devices)
                if (visible == !isSystem) Visibility.Remove(id); else Visibility[id] = visible;
            Save();
        }
    }

    // Se puede borrar desde el explorador, por Id del volumen. Sin entrada: sí, salvo en el del equipo.
    public Dictionary<string, bool> DeleteAllowed { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool CanDeleteFor(string id, bool isSystem)
    {
        lock (_sync) return DeleteAllowed.TryGetValue(id, out var allowed) ? allowed : !isSystem;
    }

    /// <summary>Deja o no borrar desde el explorador en esos dispositivos (se recuerda).</summary>
    public void SetCanDelete(IEnumerable<(string Id, bool IsSystem)> devices, bool allowed)
    {
        lock (_sync)
        {
            foreach (var (id, isSystem) in devices)
                if (allowed == !isSystem) DeleteAllowed.Remove(id); else DeleteAllowed[id] = allowed;
            Save();
        }
    }

    public string? KindFor(string id)
    {
        lock (_sync) return CustomKinds.TryGetValue(id, out var kind) ? kind : null;
    }

    /// <summary>Fija el tipo de un dispositivo; null vuelve al detectado.</summary>
    public void SetKind(string id, string? kind)
    {
        lock (_sync)
        {
            if (kind is null) CustomKinds.Remove(id); else CustomKinds[id] = kind;
            Save();
        }
    }

    // XPRESS_ENGINE_SETTINGS permite usar otro fichero (pruebas con un servidor aparte).
    private static string FilePath => Environment.GetEnvironmentVariable("XPRESS_ENGINE_SETTINGS") is { Length: > 0 } custom
        ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Xpress Copy", "settings.json");

    /// <summary>Carpeta de datos de la app (ajustes, diario de la sesión y sesiones guardadas).</summary>
    public static string DataDir => Path.GetDirectoryName(Path.GetFullPath(FilePath))!;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new Settings();
                // La carpeta por defecto era «Xpress_Suite»: quien la tenía sin cambiar pasa a la nueva.
                if (loaded.CustomFolder == "Xpress_Suite") loaded.CustomFolder = "Xpress_Copy";
                // El nivel lo define el engine: un nombre roto cae en Básico y el preset manda.
                if (!MemoryPresets.TryParse(loaded.MemoryPreset, out _))
                    loaded.MemoryPreset = MemoryPresets.Name(Preset.Basic);
                if (loaded.ApplyPreset(MemoryPresets.Parse(loaded.MemoryPreset)))
                    loaded.Save();
                return loaded;
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // Un fichero de ajustes roto no impide arrancar: se usan los de fábrica.
        }
        return new Settings();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Si no se puede guardar, los ajustes siguen valiendo mientras la app esté abierta.
        }
    }

    public object View(CopyEngine? engine = null)
    {
        lock (_sync)
            return new
            {
                DiskStructure, MemoryStructure, CellStructure, CustomFolder, AddDateToCustomFolder, CustomFolderToday = CustomFolderName(),
                UnbufferedInternal, UnbufferedNetwork, UnbufferedExternal, UnbufferedMemory, LimitRam, ProcessRamMb, ExtraRamMb, FreeRamGb,
                SharedRamMb, MemoryMode, MemoryPreset,
                // Los tres niveles y su reparto para este equipo los da el engine, no el cliente.
                memory = MemoryCatalog(engine),
                IndexDisk, IndexMemory, IndexCell,
                ExplorerStructureDisk, ExplorerStructureMemory, ExplorerStructureCell,
            };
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
                    label = MemoryPresets.Label(preset),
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

    /// <summary>Aplica un cambio. Devuelve el error (en español) o null si todo fue bien.</summary>
    public string? Apply(SettingsRequest r)
    {
        foreach (var mode in new[] { r.DiskStructure, r.MemoryStructure, r.CellStructure })
            if (mode is not null && !Modes.Contains(mode)) return $"Estructura desconocida: {mode}";
        foreach (var mode in new[] { r.IndexDisk, r.IndexMemory, r.IndexCell })
            if (mode is not null && !IndexModes.Contains(mode)) return $"Modo de indexado desconocido: {mode}";
        if (r.MemoryMode is not null && !MemoryModes.Contains(r.MemoryMode))
            return $"Modo de memoria desconocido: {r.MemoryMode}";
        if (r.MemoryPreset is not null && !MemoryPresets.TryParse(r.MemoryPreset, out _))
            return $"Nivel de memoria desconocido: {r.MemoryPreset}";
        if (r.CustomFolder is { } custom)
        {
            try { _ = Structure.Custom(custom); }
            catch (ArgumentException) { return "Ese nombre de carpeta personalizada no es válido."; }
        }

        lock (_sync)
        {
            if (r.DiskStructure is not null) DiskStructure = r.DiskStructure;
            if (r.MemoryStructure is not null) MemoryStructure = r.MemoryStructure;
            if (r.CellStructure is not null) CellStructure = r.CellStructure;
            if (r.CustomFolder is not null) CustomFolder = r.CustomFolder.Trim();
            if (r.AddDateToCustomFolder is { } date) AddDateToCustomFolder = date;
            if (r.UnbufferedInternal is { } ui) UnbufferedInternal = ui;
            if (r.UnbufferedNetwork is { } un) UnbufferedNetwork = un;
            if (r.UnbufferedExternal is { } ue) UnbufferedExternal = ue;
            if (r.UnbufferedMemory is { } um) UnbufferedMemory = um;
            if (r.LimitRam is { } lr) LimitRam = lr;
            if (r.ProcessRamMb is { } pm) ProcessRamMb = Math.Clamp(pm, 256, 4096);
            if (r.ExtraRamMb is { } em) ExtraRamMb = Math.Clamp(em, 0, 1024);
            if (r.FreeRamGb is { } fg) FreeRamGb = Math.Clamp(fg, 0, 8);
            if (r.SharedRamMb is { } sr) SharedRamMb = Math.Clamp(sr, 0, MaxSharedRamMb);
            if (r.MemoryMode is not null) MemoryMode = r.MemoryMode;
            if (r.MemoryPreset is not null) MemoryPreset = r.MemoryPreset;
            if (r.IndexDisk is not null) IndexDisk = NormalizeIndex(r.IndexDisk);
            if (r.IndexMemory is not null) IndexMemory = NormalizeIndex(r.IndexMemory);
            if (r.IndexCell is not null) IndexCell = NormalizeIndex(r.IndexCell);
            if (r.ExplorerStructureDisk is { } ed) ExplorerStructureDisk = ed;
            if (r.ExplorerStructureMemory is { } em2) ExplorerStructureMemory = em2;
            if (r.ExplorerStructureCell is { } ec) ExplorerStructureCell = ec;
            // El preset manda: Básico e Intermedio aplican lo que resuelve el engine para este equipo.
            ApplyPreset(MemoryPresets.Parse(MemoryPreset));
            Save();
        }
        return null;
    }

    /// <summary>
    /// Estructura de un dispositivo según su categoría (como IsDisk/IsMemory/IsCell del Copier):
    /// memorias y celulares tienen la suya; el resto (arranque, internos, externos, red) es «Discos y red».
    /// </summary>
    public Structure StructureFor(string? kind)
    {
        lock (_sync)
        {
            var mode = kind switch
            {
                "memory" => MemoryStructure,
                "cell" => CellStructure,
                _ => DiskStructure,
            };
            return mode switch
            {
                "preserve" => Structure.Preserve,
                "keepFolder" => Structure.KeepFolder,
                "onlyFiles" => Structure.OnlyFiles,
                "customFolder" => Structure.Custom(CustomFolderName()),
                "topFolder" => Structure.TopFolder,
                _ => Structure.NoStructure,
            };
        }
    }

    /// <summary>
    /// Estructura al soltar en el explorador, en <paramref name="folder"/> (vacía: la raíz). Por
    /// defecto como un explorador; si la categoría lo pide, su estructura dentro de esa carpeta.
    /// </summary>
    public Structure ExplorerStructureFor(string? kind, string? folder)
    {
        bool keeps;
        lock (_sync)
            keeps = kind switch
            {
                "memory" => ExplorerStructureMemory,
                "cell" => ExplorerStructureCell,
                _ => ExplorerStructureDisk,
            };
        return keeps ? StructureFor(kind).Within(folder ?? "") : Structure.Inside(folder ?? "");
    }

    /// <summary>Modo de escritura de un dispositivo según su tipo y la configuración.</summary>
    public WriteMode WriteModeFor(string kind)
    {
        lock (_sync)
        {
            var unbuffered = kind switch
            {
                "boot" or "hdd" => UnbufferedInternal,
                "network" => UnbufferedNetwork,
                "external" => UnbufferedExternal,
                _ => UnbufferedMemory,   // memorias y celulares
            };
            return unbuffered ? WriteMode.Unbuffered : WriteMode.Buffered;
        }
    }

    /// <summary>La carpeta personalizada, con la fecha si está activado (como GetCustomFolder del Copier).</summary>
    private string CustomFolderName() =>
        AddDateToCustomFolder ? $"{CustomFolder} ({DateTime.Now:dd-MM-yyyy})" : CustomFolder;
}
