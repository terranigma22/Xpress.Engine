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
    /// Elige el próximo fichero: lo pedido primero, luego el del destino con más prioridad, luego el que va a más destinos,
    /// luego el más antiguo. Solo cuenta para destinos no pausados y que tienen sitio en su RAM
    /// compartida; los demás lo recibirán después (el fichero se vuelve a leer para ellos).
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
        // Un ayudante solo lee lo que tiene; nadie lee para un destino que ya recibe otra lectura.
        var ready = Pending.Where(t => t.Target.CanWork && !_readingFor.Contains(t.Target)
            && (!extra || t.Target.Work.SharedQueued == 0)
            && (helper is null || helper.Has.GetValueOrDefault(t.File.FullPath) is not null)).ToList();
        // Como GetFileToRead del Copier: abre una lectura quien está por debajo de su RAM por proceso;
        // se suman a ella los demás destinos del fichero que estén dentro del margen extra.
        var hasRoom = ready.Where(t => t.Target.Work.SharedQueued < _engine.Memory.SharedRamOf(t.Target)).ToList();
        waitingForRoom = ready.Count > 0 && hasRoom.Count == 0;
        var leaders = hasRoom.Select(t => t.File.FullPath).ToHashSet(StringComparer.Ordinal);
        var groups = ready
            .Where(t => leaders.Contains(t.File.FullPath) && t.Target.Work.SharedQueued < _engine.Memory.SharedRamWithExtraOf(t.Target))
            .GroupBy(t => t.File.FullPath, StringComparer.Ordinal)
            .ToList();
        var group = groups.Count == 0 ? null : PickGroup(groups, ready);
        if (group is null) return [];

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

    /// <summary>Pregunta a la estrategia de prioridad qué fichero se lee (ver <see cref="IPriorityStrategy"/>).</summary>
    private IGrouping<string, Transfer> PickGroup(List<IGrouping<string, Transfer>> groups, List<Transfer> ready)
    {
        var candidates = groups.Select(g =>
        {
            var first = g.Where(t => t.First).Select(t => t.FirstOrder).DefaultIfEmpty(long.MaxValue).Min();
            return new ReadCandidate(
                g.Key,
                g.First().File.Length,
                [.. g.Select(t => t.Target)],
                AllTargetsReady: g.Count() == ready.Count(t => t.File.FullPath == g.Key),
                CopyFirst: g.Any(t => t.First),
                FirstOrder: first,
                Arrival: g.Min(t => t.Id));
        }).ToList();
        var picked = _engine.PriorityStrategy.Pick(candidates);
        var at = candidates.IndexOf(picked);
        return at >= 0 ? groups[at] : throw new InvalidOperationException("La estrategia de prioridad devolvió un candidato que no estaba en la lista.");
    }
}
