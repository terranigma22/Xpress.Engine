using System.Threading.Channels;

namespace Xpress.Engine.Copy.Internal;

/// <summary>Qué fichero se lee ahora: ayudantes, el siguiente fichero y el grupo de destinos que lo esperan.</summary>
internal sealed partial class SharedReader
{
    /// <summary>
    /// Mira (fuera del candado) si el ayudante tiene los ficheros en cola que aún no se sabe: misma
    /// ruta bajo su carpeta y mismo tamaño. Solo lee los que tiene.
    /// </summary>
    private void LearnHelper(ReaderHelper helper)
    {
        List<(string Path, long Length)> unknown;
        lock (_engine.Sync)
            unknown = [.. Pending.Where(t => !helper.Has.ContainsKey(t.File.FullPath))
                .Select(t => (t.File.FullPath, t.File.Length)).Distinct().Take(64)];
        if (unknown.Count == 0) return;
        var found = new List<(string, FileInfo?)>(unknown.Count);
        foreach (var (path, length) in unknown)
        {
            FileInfo? info = null;
            try
            {
                if (helper.Map(path) is { } mapped && new FileInfo(mapped) is { Exists: true } f && f.Length == length) info = f;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            found.Add((path, info));
        }
        lock (_engine.Sync) foreach (var (path, info) in found) helper.Has[path] = info;
    }

    /// <summary>
    /// Elige el próximo fichero: lo pedido primero, luego el del destino con más prioridad, luego el que entra
    /// en todos sus destinos, luego el que va a más destinos, luego el más antiguo. Solo cuenta para destinos
    /// no pausados y que tienen sitio en su RAM compartida; los demás lo recibirán después (el fichero se
    /// vuelve a leer para ellos). Como el Copier: la cola ya está agrupada por fichero de origen y se recorre
    /// una vez, sin reagrupar ni ordenar nada (con miles de ficheros, eso tenía el candado cogido segundos).
    /// </summary>
    /// <param name="helper">El ayudante que va a leer, o null si lee el disco del lector.</param>
    /// <param name="extra">
    /// Es una lectura de más (un ayudante o la segunda, tercera… a la vez): solo entra para destinos
    /// desatendidos, que no tienen nada en RAM esperando a escribirse. Si todos están atendidos, leer
    /// doble no sirve de nada.
    /// </param>
    /// <param name="waitingForRoom">No hay nada porque los destinos ya tienen ocupada su RAM.</param>
    private List<Transfer> PickNextFile(ReaderHelper? helper, bool extra, out bool waitingForRoom)
    {
        var memory = _engine.Memory;
        // Un ayudante solo lee lo que tiene; nadie lee para un destino que ya recibe otra lectura.
        // Un pequeño que su destino copia entero (Direct) no pasa por el lector ni ocupa RAM: entra
        // cuando su destino no escribe nada (uno tras otro, como en la suite), y nunca por un ayudante.
        bool Ready(Transfer t) => t.Target.CanWork && !_readingFor.Contains(t.Target)
            && (t.Direct
                ? helper is null && t.Target.Work.SharedTail.IsCompleted
                : (!extra || t.Target.Work.SharedQueued == 0)
                  && (helper is null || helper.Has.GetValueOrDefault(t.File.FullPath) is not null));

        // Como GetFileToRead del Copier: abre una lectura quien está por debajo de su RAM por proceso;
        // se suman a ella los demás destinos del fichero que estén dentro del margen extra.
        // Devuelve si alguno está listo y si alguno tiene sitio; deja en group los que entran.
        (bool Ready, bool Room) Collect(TransferQueue.SourceEntry entry, List<Transfer> group, out bool allReady)
        {
            group.Clear();
            int ready = 0;
            var room = false;
            foreach (var t in entry.Transfers)
            {
                if (!Ready(t)) continue;
                ready++;
                if (t.Direct)
                {
                    room = true;
                    group.Add(t);
                    continue;
                }
                var queued = t.Target.Work.SharedQueued;
                if (queued < memory.SharedRamOf(t.Target)) room = true;
                if (queued < memory.SharedRamWithExtraOf(t.Target)) group.Add(t);
            }
            allReady = group.Count == ready;
            return (ready > 0, room);
        }

        var strategy = _engine.PriorityStrategy;
        var standard = ReferenceEquals(strategy, XpressPriority.Instance);
        List<(TransferQueue.SourceEntry Entry, ReadCandidate Candidate)>? candidates = standard ? null : [];
        TransferQueue.SourceEntry? best = null;
        var bestKey = default(PickKey);
        var group = new List<Transfer>();
        var anyReady = false;
        var anyRoom = false;
        // Lo mejor que podría sacar cualquier fichero: con eso se corta en cuanto uno lo alcanza, sin
        // recorrer el resto. Las entradas van por llegada, así que las de detrás solo empatan o pierden.
        var ceiling = standard ? Ceiling() : null;
        // Ningún destino puede recibir nada (todos copian sus pequeños o están llenos): no se recorre la
        // cola. Con decenas de miles de pequeños, recorrerla en cada vuelta costaba más que copiarlos.
        if (ceiling is { Targets: 0 })
        {
            waitingForRoom = false;
            return [];
        }
        foreach (var entry in Pending.Entries)
        {
            var (ready, room) = Collect(entry, group, out var allReady);
            anyReady |= ready;
            anyRoom |= room;
            if (!room || group.Count == 0) continue;
            var key = PickKey.Of(group, allReady, entry.Peak);
            if (standard)
            {
                if (best is null || key.IsBetterThan(bestKey)) (best, bestKey) = (entry, key);
                if (ceiling is { } c && ReferenceEquals(best, entry) && key.Arrival == entry.MinId
                    && key.AllReady && key.Priority >= c.Priority && key.Targets >= c.Targets) break;
            }
            else
            {
                candidates!.Add((entry, new ReadCandidate(entry.Path, group[0].File.Length, [.. group.Select(t => t.Target)],
                    allReady, key.CopyFirst, key.FirstOrder, key.Arrival)));
            }
        }
        waitingForRoom = anyReady && !anyRoom;

        if (!standard && candidates!.Count > 0)
        {
            var picked = strategy.Pick([.. candidates.Select(c => c.Candidate)]);
            var at = candidates.FindIndex(c => ReferenceEquals(c.Candidate, picked));
            if (at < 0) throw _engine.Texts.Error(m => new InvalidOperationException(m), MessageCode.PriorityStrategyInvalid);
            best = candidates[at].Entry;
        }
        if (best is null) return [];
        Collect(best, group, out _);

        // Un destino recibe como mucho una transferencia por lectura: escribe sus ficheros de uno en
        // uno, así que una segunda del mismo fichero (otra carpeta del mismo destino) se quedaría
        // esperando su turno con la RAM ocupada mientras la primera espera más bloques. Se lee después.
        var batch = group.GroupBy(t => t.Target).Select(g => g.MinBy(t => t.Id)!).ToList();
        foreach (var t in batch)
        {
            _engine.Dequeue(t);
            _engine.MarkRunning(t);
        }
        return batch;
    }

    /// <summary>
    /// Lo más alto que puede tener un fichero de esta cola ahora: la prioridad mayor de sus destinos y
    /// cuántas transferencias puede juntar (una por destino listo, o la del fichero que más tiene si
    /// alguno va dos veces al mismo destino). Null si hay pedidos primero: ahí se mira todo. Un fichero
    /// que llega a esto con su llegada más antigua gana a todos los de detrás (llegaron después).
    /// Bajo Sync; cuesta lo que el número de destinos.
    /// </summary>
    private (int Priority, int Targets)? Ceiling()
    {
        if (Pending.HasFirsts) return null;
        var priority = int.MinValue;
        var targets = 0;
        foreach (var target in Pending.Targets)
        {
            priority = Math.Max(priority, target.Priority);
            // Un destino sin sitio ni con el margen no entra en ningún grupo; tampoco uno que copia un
            // pequeño y solo tiene pequeños de copia directa en esta cola (esperan a que acabe).
            if (target.CanWork && !_readingFor.Contains(target)
                && target.Work.SharedQueued < _engine.Memory.SharedRamWithExtraOf(target)
                && (target.Work.SharedTail.IsCompleted || !Pending.OnlyDirect(target))) targets++;
        }
        if (Pending.HasRepeats) targets = Math.Max(targets, Pending.MaxPerFile);
        // Un pequeño de copia directa cuenta los destinos que llegó a tener (PickKey.Of).
        if (Pending.HasDirect) targets = Math.Max(targets, Pending.MaxPeak);
        return (priority, targets);
    }

    /// <summary>
    /// El orden de <see cref="XpressPriority"/> para un fichero, sin armar la lista de candidatos: lo
    /// pedido primero (en el orden en que se pidió), la prioridad del destino, que entren todos sus
    /// destinos, cuántos destinos y la llegada. Dos ficheros nunca empatan: la llegada es única.
    /// </summary>
    private readonly record struct PickKey(bool CopyFirst, long FirstOrder, int Priority, bool AllReady, int Targets, long Arrival)
    {
        /// <param name="group">Las transferencias que entran en esta lectura.</param>
        /// <param name="allReady">Entran todos los destinos listos del fichero.</param>
        /// <param name="peak">Los destinos que llegó a tener el fichero (<see cref="TransferQueue.SourceEntry.Peak"/>).</param>
        public static PickKey Of(List<Transfer> group, bool allReady, int peak)
        {
            // Copia directa: no hay lectura compartida que aprovechar y cada destino va a su ritmo.
            // Cuenta a cuántos destinos iba el fichero, no cuántos le quedan, y no espera a que entren
            // todos: así cada destino recibe sus ficheros en el mismo orden que los demás.
            var direct = group.TrueForAll(t => t.Direct);
            var first = false;
            var firstOrder = long.MaxValue;
            var priority = int.MinValue;
            var arrival = long.MaxValue;
            foreach (var t in group)
            {
                if (t.First) { first = true; firstOrder = Math.Min(firstOrder, t.FirstOrder); }
                priority = Math.Max(priority, t.Target.Priority);
                arrival = Math.Min(arrival, t.Id);
            }
            return direct
                ? new PickKey(first, firstOrder, priority, true, Math.Max(group.Count, peak), arrival)
                : new PickKey(first, firstOrder, priority, allReady, group.Count, arrival);
        }

        public bool IsBetterThan(PickKey other)
        {
            if (CopyFirst != other.CopyFirst) return CopyFirst;
            if (FirstOrder != other.FirstOrder) return FirstOrder < other.FirstOrder;
            if (Priority != other.Priority) return Priority > other.Priority;
            if (AllReady != other.AllReady) return AllReady;
            if (Targets != other.Targets) return Targets > other.Targets;
            return Arrival < other.Arrival;
        }
    }
}
