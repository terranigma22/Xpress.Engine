namespace Xpress.Engine.Server.Services;

/// <summary>
/// Carpetas que el explorador está mirando: se vigilan con el sistema para volver a leerlas solo si
/// cambian. Se dejan de vigilar cuando nadie las pide en 30 s.
/// </summary>
public sealed class FolderWatches
{
    private static readonly TimeSpan Unused = TimeSpan.FromSeconds(30);

    private readonly Lock _sync = new();
    private readonly Dictionary<string, (FolderWatch Watch, DateTime Seen)> _watches = [];

    /// <summary>La vigilancia de esa carpeta; con <paramref name="create"/>, la empieza si no la hay.</summary>
    public FolderWatch? Of(Target t, string path, bool create)
    {
        var key = $"{t.Id}|{path}";
        lock (_sync)
        {
            foreach (var old in _watches.Where(w => DateTime.UtcNow - w.Value.Seen > Unused).ToList())
            {
                old.Value.Watch.Dispose();
                _watches.Remove(old.Key);
            }
            if (_watches.TryGetValue(key, out var found))
            {
                _watches[key] = (found.Watch, DateTime.UtcNow);
                return found.Watch;
            }
            if (!create) return null;
            try
            {
                var watch = t.Watch(path);
                _watches[key] = (watch, DateTime.UtcNow);
                return watch;
            }
            catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
