using System.Collections.Concurrent;
using Xpress.Engine.Copy;
using Xpress.Engine.Server.Shared;

namespace Xpress.Engine.Server.Modules.Copy.Shared;

/// <summary>Las copias que se pidieron, por su id. Las terminadas se quedan: se puede preguntar cómo acabaron.</summary>
internal sealed class RunningCopies(CopyErrors errors)
{
    private readonly ConcurrentDictionary<long, (CopyJob Copy, IReadOnlyList<string> Moving)> _copies = [];

    /// <summary>Lo que se está yendo de donde está: se quita cuando sus destinos lo tienen.</summary>
    public IReadOnlyList<string> Moving => [.. _copies.Values.Where(c => !c.Copy.Completion.IsCompleted).SelectMany(c => c.Moving).Distinct()];

    /// <param name="moving">Los orígenes que quita cuando sus destinos los tienen; sin ellos, solo copia.</param>
    public void Add(CopyJob copy, IReadOnlyList<string>? moving = null) => _copies[copy.Id.Value] = (copy, moving ?? []);

    public Result<CopyJob> Find(long id) => _copies.TryGetValue(id, out var found) ? found.Copy : errors.CopyNotFound;

    /// <summary>Lo que se le añada también se moverá.</summary>
    public bool Moves(long id) => _copies.TryGetValue(id, out var found) && found.Moving.Count > 0;

    /// <summary>Se le añadieron rutas: si mueve, también se van.</summary>
    public void Added(long id, IReadOnlyList<string> paths)
    {
        if (_copies.TryGetValue(id, out var found) && found.Moving.Count > 0)
        {
            _copies[id] = (found.Copy, [.. found.Moving, .. paths]);
        }
    }
}
