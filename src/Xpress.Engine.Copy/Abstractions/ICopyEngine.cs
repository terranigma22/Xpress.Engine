namespace Xpress.Engine.Copy;

/// <summary>
/// La fachada del motor de copia como interfaz: para que una app dependa de ella (y la simule en
/// sus pruebas) en lugar de la clase. La implementa <see cref="CopyEngine"/>.
/// </summary>
public interface ICopyEngine : IAsyncDisposable
{
    // ── Configuración y memoria ──

    /// <summary>Las opciones con las que se creó.</summary>
    EngineOptions Options { get; }

    /// <summary>El preset de memoria en uso.</summary>
    MemoryPreset Preset { get; }

    /// <summary>Los valores de memoria efectivos.</summary>
    MemoryProfile Profile { get; }

    /// <summary>Techo de RAM del reparto compartido.</summary>
    long SharedRam { get; }

    /// <summary>Modo de memoria (acotado o con adelantamiento). Se cambia en caliente.</summary>
    MemoryMode MemoryMode { get; set; }

    /// <summary>Lo que un destino compartido puede tener leído sin escribir.</summary>
    long ProcessRam { get; set; }

    /// <summary>El margen por encima de <see cref="ProcessRam"/>.</summary>
    long ExtraRam { get; set; }

    /// <summary>RAM que siempre se deja libre al sistema.</summary>
    long KeepFreeRam { get; set; }

    /// <summary><see cref="ProcessRam"/> + <see cref="ExtraRam"/> es un tope duro.</summary>
    bool LimitRam { get; set; }

    /// <summary>Aplica un perfil de memoria entero. False si no se pudo.</summary>
    bool ApplyMemory(MemoryProfile profile);

    // ── Eventos y estado ──

    /// <summary>Eventos del engine hasta que se cierra.</summary>
    IAsyncEnumerable<CopyEvent> Events { get; }

    /// <summary>Eventos hasta que se cancela <paramref name="ct"/>.</summary>
    IAsyncEnumerable<CopyEvent> SubscribeEvents(CancellationToken ct = default);

    /// <summary>Una foto del estado para la interfaz.</summary>
    EngineSnapshot GetSnapshot();

    /// <summary>Los destinos registrados.</summary>
    IReadOnlyList<Target> Targets { get; }

    // ── Destinos y copias ──

    /// <summary>Registra un destino (o devuelve el que reconoce).</summary>
    Target AddTarget(string root, TargetConfig? config = null, DeviceIdentity? identity = null);

    /// <summary>Copia una ruta a unas carpetas destino, con todo por defecto.</summary>
    CopyJob Copy(string path, IEnumerable<string> to, CopyOptions? options = null);

    /// <summary>Copia unas rutas a unos destinos.</summary>
    CopyJob Copy(IEnumerable<string> paths, IEnumerable<Target> to, CopyOptions? options = null);

    /// <summary>Copia a otros destinos lo entregado a uno («Clonar lista»).</summary>
    CopyJob Clone(Target from, IEnumerable<Target> to, CopyOptions? options = null);

    /// <summary>Calcula qué haría una sincronización, sin tocar nada.</summary>
    IReadOnlyList<SyncPlan> PlanSync(IEnumerable<string> paths, IEnumerable<Target> to, CopyOptions options);

    /// <summary>Calcula qué quitaría «quitar tirando», sin tocar nada.</summary>
    IReadOnlyList<RemovalPlan> PlanRemoval(IEnumerable<string> paths, IEnumerable<Target> from, CopyOptions options);

    // ── Pausa ──

    /// <summary>Pausa general.</summary>
    bool IsPaused { get; }

    /// <summary>Pausa todo el trabajo.</summary>
    void Pause();

    /// <summary>Continúa lo que pausó <see cref="Pause"/>.</summary>
    void Resume();

    // ── Lectores ──

    /// <summary>Pausa un lector compartido.</summary>
    bool PauseReader(string volume);

    /// <summary>Continúa un lector compartido.</summary>
    bool ResumeReader(string volume);

    /// <summary>Cancela lo que espera a un lector. Devuelve cuántos ficheros.</summary>
    int CancelReader(string volume);

    /// <summary>Cuántas lecturas a la vez hace un lector.</summary>
    int SetReaderParallel(string volume, int parallel);

    /// <summary>Cambia de dónde lee un lector (otro origen con el mismo contenido).</summary>
    SourceSwitchResult SwitchSource(string volume, string toFolder);

    /// <summary>Añade un ayudante que lee lo mismo desde otra carpeta.</summary>
    ReaderHelperResult AddReaderHelper(string volume, string folder);

    /// <summary>Quita un ayudante.</summary>
    bool RemoveReaderHelper(string volume, string folder);

    // ── Diario ──

    /// <summary>Lo necesario para continuar la sesión, o null si no queda nada.</summary>
    JournalSession? GetJournal();

    /// <summary>Continúa una sesión de un diario.</summary>
    CopyJob? Restore(JournalSession session, CopyOptions? options = null);
}
