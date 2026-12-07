namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// La memoria del engine: el presupuesto compartido, los topes por destino, la reserva de RAM libre
/// del sistema y la devolución de búferes que sobran. No tiene candado propio: sus ajustes se leen y
/// escriben enteros, y para ver los presupuestos de los destinos aislados pide la lista al núcleo.
/// </summary>
internal sealed class MemoryManager
{
    // Con la RAM libre por debajo de la reserva, cada cuánto se vuelve a mirar (única espera por sondeo).
    private static readonly TimeSpan FreeRamPoll = TimeSpan.FromMilliseconds(250);

    private readonly EngineOptions _options;
    private readonly EngineTimings _timings;
    private readonly Func<IReadOnlyList<RamBudget>> _isolatedBudgets;
    private readonly Texts _texts;

    private MemoryManager(EngineOptions options, MemoryProfile profile, EngineTimings timings, Func<IReadOnlyList<RamBudget>> isolatedBudgets, Texts texts)
    {
        _options = options;
        _timings = timings;
        _isolatedBudgets = isolatedBudgets;
        _texts = texts;
        Shared = new RamBudget(profile.SharedRam, options.SharedChunk);
        Use(profile);
    }

    /// <summary>
    /// Resuelve la memoria de unas opciones (un preset manda: se resuelve para la RAM del equipo) y
    /// la valida. Lanza <see cref="ArgumentException"/> si es imposible.
    /// </summary>
    /// <param name="options">Las opciones del engine.</param>
    /// <param name="timings">Los tiempos internos (umbral de devolución de RAM).</param>
    /// <param name="isolatedBudgets">Los presupuestos de los destinos aislados vivos (los da el núcleo, con su candado).</param>
    /// <param name="texts">Los textos de los errores.</param>
    public static MemoryManager Create(EngineOptions options, EngineTimings timings, Func<IReadOnlyList<RamBudget>> isolatedBudgets, Texts texts)
    {
        var profile = MemoryPresets.For(options.Preset, MachineRam(), options.SharedChunk)
            ?? new MemoryProfile(
                MemoryPreset.Advanced,
                options.MemoryMode,
                options.SharedRam ?? AutoSharedRam(options.SharedChunk, options.KeepFreeRam),
                options.ProcessRam,
                options.ExtraRam,
                options.KeepFreeRam,
                options.LimitRam);
        var sharedRam = profile.SharedRam;
        if (sharedRam <= 0) throw texts.Error(m => new ArgumentException(m, nameof(options)), MessageCode.SharedRamPositive);
        if (options.SharedChunk <= 0 || options.SharedChunk > int.MaxValue / 2)
            throw texts.Error(m => new ArgumentException(m, nameof(options)), MessageCode.SharedChunkOutOfRange);
        if (options.SharedChunk > sharedRam)
            throw texts.Error(m => new ArgumentException(m, nameof(options)), MessageCode.SharedChunkTooBig, options.SharedChunk, sharedRam);
        if (profile.ProcessRam <= 0) throw texts.Error(m => new ArgumentException(m, nameof(options)), MessageCode.ProcessRamPositive);
        if (profile.ExtraRam < 0) throw texts.Error(m => new ArgumentException(m, nameof(options)), MessageCode.ExtraRamNegative);
        if (profile.KeepFreeRam < 0) throw texts.Error(m => new ArgumentException(m, nameof(options)), MessageCode.KeepFreeRamNegative);
        return new MemoryManager(options, profile, timings, isolatedBudgets, texts);
    }

    /// <summary>El presupuesto del reparto compartido (techo fijo desde que se crea el engine).</summary>
    public RamBudget Shared { get; }

    public MemoryPreset Preset { get; private set; }
    public MemoryProfile Profile { get; private set; } = null!;
    public bool LimitRam { get; set; }
    public MemoryMode Mode { get; set; }
    public long ProcessRam { get; set; }
    public long ExtraRam { get; set; }
    public long KeepFreeRam { get; set; }

    /// <summary>
    /// Aplica un perfil. Los topes por dispositivo y la reserva cambian al momento; el techo
    /// compartido no. Devuelve <c>true</c> si el techo cambiaría y hace falta otro engine.
    /// </summary>
    public bool Apply(MemoryProfile profile)
    {
        if (profile.ProcessRam <= 0)
            throw _texts.Error(m => new ArgumentException(m, nameof(profile)), MessageCode.ProcessRamPositive);
        if (profile.ExtraRam < 0)
            throw _texts.Error(m => new ArgumentException(m, nameof(profile)), MessageCode.ExtraRamNegative);
        if (profile.KeepFreeRam < 0)
            throw _texts.Error(m => new ArgumentException(m, nameof(profile)), MessageCode.KeepFreeRamNegative);

        var effective = MemoryPresets.For(profile.Preset, MachineRam(), _options.SharedChunk) ?? profile;
        Use(effective);
        return effective.SharedRam != Shared.Capacity;
    }

    private void Use(MemoryProfile profile)
    {
        Preset = profile.Preset;
        Profile = profile;
        LimitRam = profile.LimitRam;
        Mode = profile.Mode;
        ProcessRam = profile.ProcessRam;
        ExtraRam = profile.ExtraRam;
        KeepFreeRam = profile.KeepFreeRam;
    }

    // ── Topes por destino ──

    /// <summary>Tope de RAM compartida de un destino: su <c>MaxRam</c> o la RAM por proceso configurada.</summary>
    public long SharedRamOf(Target target) =>
        Math.Max(_options.SharedChunk, (target.Config.Read as SharedRead)?.MaxRam ?? ProcessRam);

    /// <summary>Hasta dónde puede estar un destino para sumarse a una lectura: su RAM por proceso más la extra.</summary>
    public long SharedRamWithExtraOf(Target target) =>
        Math.Max(SharedRamOf(target), SharedRamOf(target) + ExtraRam);

    /// <summary>
    /// Bloques que caben en la cola de un destino para un fichero, según el modo. Devuelve 0 en
    /// <see cref="MemoryMode.Throughput"/> (cola sin tope). En <see cref="MemoryMode.Bounded"/>:
    /// el fichero entero si cabe en la RAM libre y no se limita; si no, ProcessRam + ExtraRam.
    /// Nunca pasa de lo que cabe en el presupuesto compartido.
    /// </summary>
    public int LaneCapacityChunks(SourceFile file, Target target)
    {
        if (Mode != MemoryMode.Bounded) return 0;
        var chunk = _options.SharedChunk;
        var cap = !LimitRam && FitsInFreeRam(file.Length) ? file.Length : SharedRamWithExtraOf(target);
        var budgetChunks = Math.Max(1, Shared.Capacity / chunk);
        var chunks = Math.Max(1, (cap + chunk - 1) / chunk);
        return (int)Math.Min(int.MaxValue, Math.Min(chunks, budgetChunks));
    }

    /// <summary>Si el fichero cabe en la RAM libre que el engine puede ocupar (libre − reserva).</summary>
    private bool FitsInFreeRam(long length)
    {
        if (_options.MemoryProbe?.AvailableBytes() is not long available) return false;
        return length <= Math.Max(0, available - KeepFreeRam);
    }

    // ── Reserva del sistema ──

    /// <summary>
    /// Si el sistema tiene menos RAM libre que <see cref="KeepFreeRam"/> y el engine está ocupando
    /// memoria, espera a que se libere. Única espera por sondeo, a propósito.
    /// </summary>
    public async Task WaitForFreeRamAsync(CancellationToken ct, ReaderStats? stats = null)
    {
        var probe = _options.MemoryProbe;
        if (probe is null) return;
        try
        {
            while (KeepFreeRam > 0 && probe.AvailableBytes() is long available && available < KeepFreeRam && InUse() > 0)
            {
                if (stats is not null) stats.State = ReaderState.WaitingFreeRam;
                await Task.Delay(FreeRamPoll, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            if (stats is { State: ReaderState.WaitingFreeRam }) stats.State = ReaderState.Reading;
        }
    }

    // ── Devolver lo que sobra ──

    /// <summary>Vacía los búferes guardados si se usaron. Devuelve si había algo que soltar.</summary>
    public bool ReleaseIdle()
    {
        List<BlockPool> pools = [Shared.Pool, .. _isolatedBudgets().Select(b => b.Pool)];
        var used = pools.Where(p => p.Used).ToList();
        foreach (var pool in used) pool.Clear();
        return used.Count > 0;
    }

    /// <summary>
    /// Con trabajo en curso: si el pool retiene más de lo que se está usando, se vacía y se
    /// devuelve al sistema. Así la RAM baja cuando un destino termina aunque otro siga copiando.
    /// </summary>
    public void Maintain(long inUse)
    {
        var retained = Retained();
        if (retained <= _timings.MaintainMinRetained || retained <= inUse) return;
        ReleaseIdle();
        BlockPool.ReleaseToSystem();
    }

    /// <summary>Bytes que los pools guardan libres ahora mismo (no es RAM en uso).</summary>
    public long Retained() => Shared.Pool.RetainedBytes + _isolatedBudgets().Sum(b => b.Pool.RetainedBytes);

    /// <summary>RAM que el engine tiene ocupada ahora.</summary>
    public long InUse() => Shared.InUse + _isolatedBudgets().Sum(b => b.InUse);

    // ── RAM del equipo ──

    /// <summary>RAM del equipo que ve el runtime; si no la da, la de un PC de 4 GB.</summary>
    public static long MachineRam()
    {
        var total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return total > 0 ? total : 4L * 1024 * 1024 * 1024;
    }

    /// <summary>
    /// Techo automático: toda la RAM que ve el runtime menos la reserva del sistema. No se reserva
    /// de golpe; solo acota lo que el presupuesto compartido puede llegar a usar.
    /// </summary>
    private static long AutoSharedRam(long chunk, long keepFree) => Math.Max(chunk, MachineRam() - keepFree);
}
