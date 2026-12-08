using System.Text;
using static Xpress.Engine.Copy.Internal.ExplorerPaths;

namespace Xpress.Engine.Copy.Internal;

/// <summary>Mirar y buscar: lo que hay en el dispositivo, con el estado de cada fichero para el engine.</summary>
internal sealed partial class ExplorerService
{
    public FolderListing Browse(Target target, string folder)
    {
        EnsureConnected(target, texts);
        var dir = Resolve(target, folder, allowRoot: true, texts);
        var prefix = WithSeparator(dir);
        var root = Path.GetFullPath(target.Root);

        // Lo que el engine sabe de este destino, copiado bajo su candado; la E/S va fuera.
        var (live, failed, delivered) = host.ViewUnder(target, prefix);
        // Lo que hay en el disco: de la memoria del explorador si se tiene, o leído ahora. Una carpeta
        // que aún no existe se puede abrir si tiene copias en cola dentro.
        var rel = RelativeFolder(root, dir);
        var index = IndexFor(target);
        var browser = BrowserOf(target);
        List<DiskEntry> disk;
        var fromCache = false;
        try
        {
            disk = browser is not null
                ? browser.List(DriverPath(target, dir))?.Where(e => !e.Hidden && !IsMarker(e.Path))
                    .Select(e => new DiskEntry(e.Path[(e.Path.LastIndexOf('/') + 1)..], e.IsFolder, e.Length, e.LastWriteUtc)).ToList()
                  ?? throw texts.Error(m => new DirectoryNotFoundException(m), MessageCode.FolderGone)
                : index is not null ? index.Get(rel, out fromCache)
                : Directory.Exists(dir) ? DeviceIndex.ReadDisk(dir)
                : throw texts.Error(m => new DirectoryNotFoundException(m), MessageCode.FolderGone);
        }
        catch (DirectoryNotFoundException) when (live.Count > 0) { disk = []; }
        var liveByPath = new Dictionary<string, (EntryState State, double Progress, long Length)>(Planner.PathComparer);
        foreach (var l in live) liveByPath[l.Path] = (l.State, l.Progress, l.Length);

        string Rel(string full) => Path.GetRelativePath(root, full);
        var entries = new Dictionary<string, BrowseEntry>(Planner.PathComparer);

        var memo = new Dictionary<string, long?>(Planner.PathComparer);
        foreach (var e in disk)
        {
            var name = e.Name;
            var file = Path.Combine(dir, name);
            if (e.IsFolder)
            {
                var (items, size) = index?.Info(Path.Combine(rel, name), memo) ?? (null, null);
                entries[name] = new BrowseEntry(name, Rel(file), true, 0, e.LastWriteUtc, EntryState.None, 0, 0, 0, items, size);
                continue;
            }
            if (file.EndsWith(PartFiles.Extension, PathCase))
            {
                // El .xpart de una copia viva se ve como su fichero; el que quedó huérfano, aparte.
                if (live.Any(l => file.StartsWith(l.Path + ".", PathCase))) continue;
                entries[name] = new BrowseEntry(name, Rel(file), false, e.Length, e.LastWriteUtc, EntryState.Partial, 0, 0, 0);
                continue;
            }
            var (state, progress) = liveByPath.TryGetValue(file, out var l2) ? (l2.State, l2.Progress)
                : failed.Contains(file) ? (EntryState.Failed, 0d)
                : delivered.Contains(Rel(file)) ? (EntryState.Delivered, 0d)
                : (EntryState.None, 0d);
            entries[name] = new BrowseEntry(name, Rel(file), false, e.Length, e.LastWriteUtc, state, progress, 0, 0);
        }

        // Lo que aún no está en el disco: ficheros en cola aquí, y carpetas que van a aparecer.
        void Count(string path, bool isFailed)
        {
            var rest = path[prefix.Length..];
            var cut = rest.IndexOf(Path.DirectorySeparatorChar);
            if (cut < 0) return;
            var name = rest[..cut];
            var entry = entries.TryGetValue(name, out var e) ? e
                : new BrowseEntry(name, Rel(prefix + name), true, 0, default, EntryState.None, 0, 0, 0);
            entries[name] = isFailed ? entry with { Failed = entry.Failed + 1 } : entry with { Pending = entry.Pending + 1 };
        }
        foreach (var l in live)
        {
            var rest = l.Path[prefix.Length..];
            if (rest.Contains(Path.DirectorySeparatorChar)) Count(l.Path, false);
            else if (!entries.ContainsKey(rest))
                entries[rest] = new BrowseEntry(rest, Rel(l.Path), false, l.Length, default, l.State, l.Progress, 0, 0);
        }
        foreach (var f in failed) Count(f, true);

        long free = -1, total = -1;
        if (browser is not null) (free, total) = browser.Space() ?? (-1, -1);
        else
            try { var drive = new DriveInfo(target.Root); free = drive.AvailableFreeSpace; total = drive.TotalSize; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }

        var ordered = entries.Values
            .OrderByDescending(e => e.IsFolder)
            .ThenBy(e => e.Name, NaturalComparer.Instance)
            .ToList();
        return new FolderListing(rel, ordered, free, total) { FromCache = fromCache };
    }

    private static readonly EnumerationOptions SearchEnumeration = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        RecurseSubdirectories = true,
    };

    public SearchResult Search(Target target, string query, string folder, int limit, CancellationToken ct)
    {
        EnsureConnected(target, texts);
        var words = Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) throw texts.Error(m => new ArgumentException(m), MessageCode.SearchMissing);
        limit = Math.Clamp(limit, 1, 5000);
        var dir = Resolve(target, folder, allowRoot: true, texts);
        var prefix = WithSeparator(dir);
        var root = Path.GetFullPath(target.Root);
        bool Matches(string name)
        {
            var folded = Fold(name);
            foreach (var w in words) if (!folded.Contains(w, StringComparison.Ordinal)) return false;
            return true;
        }

        var (live, failed, delivered) = host.ViewUnder(target, prefix);
        var liveByPath = new Dictionary<string, (EntryState State, double Progress, long Length)>(Planner.PathComparer);
        foreach (var l in live) liveByPath[l.Path] = (l.State, l.Progress, l.Length);

        string Rel(string full) => Path.GetRelativePath(root, full);
        var found = new Dictionary<string, BrowseEntry>(Planner.PathComparer);
        var truncated = false;

        foreach (var item in SearchSource(target, dir))
        {
            ct.ThrowIfCancellationRequested();
            var name = item.Name;
            if (!Matches(name)) continue;
            if (found.Count >= limit) { truncated = true; break; }
            var full = item.Full;
            if (item.IsFolder)
            {
                found[full] = new BrowseEntry(name, Rel(full), true, 0, item.LastWriteUtc, EntryState.None, 0, 0, 0);
                continue;
            }
            if (Planner.PathComparer.Equals(name, SessionMarker.FileName)) continue;
            if (full.EndsWith(PartFiles.Extension, PathCase))
            {
                if (live.Any(l => full.StartsWith(l.Path + ".", PathCase))) continue;
                found[full] = new BrowseEntry(name, Rel(full), false, item.Length, item.LastWriteUtc, EntryState.Partial, 0, 0, 0);
                continue;
            }
            var (state, progress) = liveByPath.TryGetValue(full, out var l2) ? (l2.State, l2.Progress)
                : failed.Contains(full) ? (EntryState.Failed, 0d)
                : delivered.Contains(Rel(full)) ? (EntryState.Delivered, 0d)
                : (EntryState.None, 0d);
            found[full] = new BrowseEntry(name, Rel(full), false, item.Length, item.LastWriteUtc, state, progress, 0, 0);
        }

        // Lo que espera turno y aún no está en el disco también se encuentra.
        foreach (var l in live)
        {
            if (truncated) break;
            var name = Path.GetFileName(l.Path);
            if (found.ContainsKey(l.Path) || !Matches(name)) continue;
            if (found.Count >= limit) { truncated = true; break; }
            found[l.Path] = new BrowseEntry(name, Rel(l.Path), false, l.Length, default, l.State, l.Progress, 0, 0);
        }

        var ordered = found.Values.OrderBy(e => e.Path, NaturalComparer.Instance).ToList();
        return new SearchResult(ordered, truncated);
    }

    /// <summary>Todo lo que hay bajo la carpeta, sin ocultos: del disco, o del driver si no es una carpeta de este equipo.</summary>
    private static IEnumerable<(string Full, string Name, bool IsFolder, long Length, DateTime LastWriteUtc)> SearchSource(Target target, string dir)
    {
        if (BrowserOf(target) is { } browser)
        {
            foreach (var e in browser.List(DriverPath(target, dir), recursive: true) ?? [])
                if (!e.Hidden) yield return (FullOf(target, e.Path), e.Path[(e.Path.LastIndexOf('/') + 1)..], e.IsFolder, e.Length, e.LastWriteUtc);
            yield break;
        }
        if (!Directory.Exists(dir)) yield break;
        foreach (var item in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", SearchEnumeration))
        {
            if (item is DirectoryInfo) { yield return (item.FullName, item.Name, true, 0, item.LastWriteTimeUtc); continue; }
            long length;
            try { length = ((FileInfo)item).Length; }
            catch (IOException) { continue; }   // desapareció mientras se leía
            yield return (item.FullName, item.Name, false, length, item.LastWriteTimeUtc);
        }
    }

    private static bool IsMarker(string driverPath) =>
        Planner.PathComparer.Equals(driverPath[(driverPath.LastIndexOf('/') + 1)..], SessionMarker.FileName);

    /// <summary>
    /// El texto en minúsculas y sin tildes, para comparar como lo haría una persona. A mano (sin
    /// normalizar con ICU) porque el servidor corre con globalización invariante, y quita también
    /// las marcas combinadas: macOS guarda a veces «á» como «a» + tilde.
    /// </summary>
    internal static string Fold(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var raw in text)
        {
            if (raw is >= '̀' and <= 'ͯ') continue;
            var c = char.ToLowerInvariant(raw);
            sb.Append(c switch
            {
                'á' or 'à' or 'ä' or 'â' or 'ã' or 'å' => 'a',
                'é' or 'è' or 'ë' or 'ê' => 'e',
                'í' or 'ì' or 'ï' or 'î' => 'i',
                'ó' or 'ò' or 'ö' or 'ô' or 'õ' => 'o',
                'ú' or 'ù' or 'ü' or 'û' => 'u',
                'ñ' => 'n',
                'ç' => 'c',
                '_' or '.' or '-' => ' ',
                _ => c,
            });
        }
        return sb.ToString();
    }
}
