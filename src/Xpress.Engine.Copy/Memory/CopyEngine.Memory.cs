using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>Ajustes de memoria de la fachada: delegan en <see cref="MemoryManager"/>.</summary>
public sealed partial class CopyEngine
{
    /// <summary>La memoria del engine: presupuestos, topes por destino y reserva del sistema.</summary>
    internal MemoryManager Memory { get; }

    // Los presupuestos de los destinos aislados vivos, leídos con el candado del núcleo.
    private IReadOnlyList<RamBudget> IsolatedBudgets()
    {
        lock (Sync) return [.. _state.Targets.Select(t => t.IsolatedBudget).OfType<RamBudget>()];
    }

    /// <summary>RAM compartida efectiva (la configurada al crear el engine, o la automática).</summary>
    public long SharedRam => Memory.Shared.Capacity;

    /// <summary>
    /// Nivel de memoria con el que se creó el engine (ver <see cref="EngineOptions.Preset"/>). Un
    /// preset se resuelve para este equipo y no deja valores sueltos a medias.
    /// </summary>
    public MemoryPreset Preset => Memory.Preset;

    /// <summary>
    /// Valores de memoria del engine. Con Básico o Intermedio, ya vienen recortados a la RAM del
    /// equipo; con Avanzado, reflejan lo que se pidió al crear el engine. El techo del perfil es el
    /// objetivo: el efectivo es <see cref="SharedRam"/> hasta que se cree otro engine.
    /// </summary>
    public MemoryProfile Profile => Memory.Profile;

    /// <summary>
    /// Aplica un perfil de memoria. Los topes por dispositivo y la reserva cambian al momento; el
    /// techo compartido solo cambia al crear otro engine. Devuelve <c>true</c> si el techo cambia y
    /// hace falta reiniciar. Con un preset, el engine lo vuelve a resolver para este equipo.
    /// </summary>
    public bool ApplyMemory(MemoryProfile profile) => Memory.Apply(profile);

    /// <summary>«Limitar RAM» (ver <see cref="EngineOptions.LimitRam"/>). Se puede cambiar en marcha.</summary>
    public bool LimitRam
    {
        get => Memory.LimitRam;
        set => Memory.LimitRam = value;
    }

    /// <summary>
    /// Qué hace el lector con un destino lento a mitad de fichero (ver <see cref="EngineOptions.MemoryMode"/>).
    /// Se puede cambiar en marcha; afecta a los ficheros que empiecen después.
    /// </summary>
    public MemoryMode MemoryMode
    {
        get => Memory.Mode;
        set => Memory.Mode = value;
    }

    /// <summary>«RAM por proceso» (ver <see cref="EngineOptions.ProcessRam"/>). Se puede cambiar en marcha.</summary>
    public long ProcessRam
    {
        get => Memory.ProcessRam;
        set => Memory.ProcessRam = value;
    }

    /// <summary>«RAM extra por proceso» (ver <see cref="EngineOptions.ExtraRam"/>). Se puede cambiar en marcha.</summary>
    public long ExtraRam
    {
        get => Memory.ExtraRam;
        set => Memory.ExtraRam = value;
    }

    /// <summary>«RAM libre» (ver <see cref="EngineOptions.KeepFreeRam"/>). Se puede cambiar en marcha.</summary>
    public long KeepFreeRam
    {
        get => Memory.KeepFreeRam;
        set => Memory.KeepFreeRam = value;
    }
}
