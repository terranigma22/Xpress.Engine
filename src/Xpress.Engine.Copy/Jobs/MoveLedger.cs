namespace Xpress.Engine.Copy.Internal;

/// <summary>Un destino de un origen que se mueve: su transferencia (o ya entregado, si viene del diario).</summary>
/// <param name="session">La sesión del destino (la clave).</param>
/// <param name="target">El destino, o null si viene del diario y ese destino ya no está en el engine (terminó).</param>
/// <param name="root">Su raíz, para comprobarlo en disco si no hay destino.</param>
/// <param name="relative">Ruta dentro del destino.</param>
/// <param name="transfer">Su transferencia, o null si ya estaba entregado.</param>
/// <param name="done">Entregado antes (diario).</param>
internal sealed class MoveLeg(Guid session, Target? target, string root, string relative, Transfer? transfer, bool done)
{
    public Guid Session { get; } = session;
    public Target? Target { get; } = target;
    /// <summary>La raíz del destino (la actual, si vuelve con otra).</summary>
    public string Root => Target?.Root ?? root;
    /// <summary>Dónde está el fichero entregado.</summary>
    public string Destination => Path.GetFullPath(Path.Combine(Root, Relative));
    /// <summary>Ruta dentro del destino (sigue valiendo si el dispositivo vuelve con otra raíz).</summary>
    public string Relative { get; set; } = relative;
    public Transfer? Transfer { get; set; } = transfer;
    /// <summary>Entregado antes (diario): no hay transferencia que mirar.</summary>
    public bool Done { get; set; } = done;
}

/// <summary>Un origen que se mueve: a qué destinos va y qué se sabía de él al leerlo.</summary>
internal sealed class MoveEntry(string source, SourceFile read, CopyJob job, MoveOptions options)
{
    public string Source { get; set; } = source;
    /// <summary>Tamaño y fecha del origen cuando se tiró: si cambia, no se quita.</summary>
    public SourceFile Read { get; set; } = read;
    public CopyJob Job { get; } = job;
    public MoveOptions Options { get; } = options;
    /// <summary>Por sesión de destino.</summary>
    public Dictionary<Guid, MoveLeg> Legs { get; } = [];
    /// <summary>Otras copias hacia el mismo fichero de destino (omitido como «ya en cola»): se esperan.</summary>
    public List<Transfer> Waits { get; } = [];
    /// <summary>Sesiones de destinos cancelados enteros: dejan de contar.</summary>
    public HashSet<Guid> Dropped { get; } = [];
    /// <summary>Ya se decidió (se está quitando, se quitó o se queda).</summary>
    public bool Closed { get; set; }
}

/// <summary>Lo que toca hacer con un origen que se mueve.</summary>
internal abstract record MoveDecision
{
    public sealed record Wait : MoveDecision;
    public sealed record Keep(ReasonCode Code) : MoveDecision;
    /// <summary>Se puede quitar, tras comprobar en disco estos destinos.</summary>
    public sealed record Remove(IReadOnlyList<string> Destinations) : MoveDecision;

    public static readonly Wait Waiting = new();
}

/// <summary>
/// Los orígenes que se mueven y cuándo se pueden quitar. Un origen se quita solo cuando todos sus
/// destinos (salvo los cancelados enteros) lo tienen completo y nadie más lo va a leer
/// (<see cref="EngineState.SourceUsers"/>). Que un lector ya lo leyera no cuenta: un destino aislado
/// lo lee a su hora, y lo que manda es quién terminó de escribirlo y verificarlo.
/// Todo bajo el candado del núcleo; aquí no se toca el disco.
/// </summary>
internal sealed class MoveLedger(EngineState state)
{
    private readonly Dictionary<string, MoveEntry> _entries = new(Planner.PathComparer);
    private readonly Dictionary<Transfer, List<MoveEntry>> _waiting = [];
    private readonly HashSet<string> _removed = new(Planner.PathComparer);

    /// <summary>Orígenes que se están moviendo, sin decidir todavía.</summary>
    public IEnumerable<MoveEntry> Open => _entries.Values.Where(e => !e.Closed);

    /// <summary>¿Este origen ya se movió en la sesión?</summary>
    public bool WasMoved(string path) => _removed.Contains(path);

    /// <summary>El apunte de un origen (uno por ruta: dos tiradas que mueven lo mismo lo comparten).</summary>
    public MoveEntry EntryFor(SourceFile file, CopyJob job, MoveOptions options)
    {
        if (_entries.TryGetValue(file.FullPath, out var entry) && !entry.Closed) return entry;
        entry = new MoveEntry(file.FullPath, file, job, options);
        _entries[file.FullPath] = entry;
        _removed.Remove(file.FullPath);   // vuelve a existir y se mueve otra vez
        return entry;
    }

    /// <summary>Apunta un destino de un origen. <paramref name="waitFor"/>: la copia que ya va hacia ahí.</summary>
    public void AddLeg(MoveEntry entry, Guid session, Target? target, string root, string relative, Transfer? transfer, bool done = false, Transfer? waitFor = null)
    {
        entry.Legs[session] = new MoveLeg(session, target, root, relative, transfer, done);
        entry.Dropped.Remove(session);
        if (waitFor is null) return;
        entry.Waits.Add(waitFor);
        if (!_waiting.TryGetValue(waitFor, out var list)) _waiting[waitFor] = list = [];
        list.Add(entry);
    }

    /// <summary>Los apuntes que pueden cambiar porque <paramref name="t"/> cambió.</summary>
    public IReadOnlyList<MoveEntry> Affected(Transfer t)
    {
        var list = new List<MoveEntry>();
        if (_entries.TryGetValue(t.File.FullPath, out var entry) && !entry.Closed) list.Add(entry);
        if (_waiting.Remove(t, out var waits)) list.AddRange(waits.Where(e => !e.Closed && !list.Contains(e)));
        return list;
    }

    /// <summary>Un destino se canceló entero: deja de contar en todo lo que se mueve.</summary>
    public IReadOnlyList<MoveEntry> Drop(Target target)
    {
        var list = Open.Where(e => e.Legs.ContainsKey(target.SessionId)).ToList();
        foreach (var e in list) e.Dropped.Add(target.SessionId);
        return list;
    }

    /// <summary>El origen cambió de sitio (se cambió de lector): el apunte lo sigue.</summary>
    public void Repoint(string from, SourceFile to)
    {
        if (!_entries.Remove(from, out var entry)) return;
        entry.Source = to.FullPath;
        entry.Read = to;
        _entries[to.FullPath] = entry;
    }

    public MoveDecision Decide(MoveEntry entry)
    {
        if (entry.Closed) return MoveDecision.Waiting;
        var counted = 0;
        foreach (var leg in entry.Legs.Values)
        {
            if (entry.Dropped.Contains(leg.Session)) continue;
            counted++;
            if (leg.Done) continue;
            if (leg.Transfer is not { } t) return new MoveDecision.Keep(ReasonCode.MoveIncomplete);   // no se puede seguir
            switch (t.State)
            {
                case TransferState.Completed:
                    continue;
                case TransferState.Cancelled:
                    return new MoveDecision.Keep(ReasonCode.MoveCancelled);
                case TransferState.Skipped when t.SkipCode is ReasonCode.AlreadyThere or ReasonCode.AlreadyQueued:
                    continue;   // ya está, o va hacia ahí otra copia (se espera abajo y se comprueba en disco)
                case TransferState.Skipped:
                    return new MoveDecision.Keep(ReasonCode.MoveIncomplete);
                default:
                    return MoveDecision.Waiting;   // en cola, copiándose, en pausa, desconectado o fallido (se puede reintentar)
            }
        }
        if (counted == 0) return new MoveDecision.Keep(ReasonCode.MoveIncomplete);
        if (entry.Waits.Any(w => !w.IsTerminal)) return MoveDecision.Waiting;
        // Nadie más lo va a leer (otra tirada, un reintento), salvo destinos que ya no cuentan.
        if (state.SourceUsers.TryGetValue(entry.Source, out var users) && users.Any(u => !entry.Dropped.Contains(u.Target.SessionId)))
            return MoveDecision.Waiting;
        return new MoveDecision.Remove([.. entry.Legs.Values.Where(l => !entry.Dropped.Contains(l.Session)).Select(l => l.Destination)]);
    }

    /// <summary>Se quitó el origen: un intento posterior de leerlo falla como «ya se movió».</summary>
    public void Removed(MoveEntry entry)
    {
        entry.Closed = true;
        _entries.Remove(entry.Source);
        _removed.Add(entry.Source);
    }

    /// <summary>Se queda: el apunte se olvida.</summary>
    public void Kept(MoveEntry entry)
    {
        entry.Closed = true;
        if (_entries.TryGetValue(entry.Source, out var e) && ReferenceEquals(e, entry)) _entries.Remove(entry.Source);
    }
}
