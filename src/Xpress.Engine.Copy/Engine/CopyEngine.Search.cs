using System.Text;
using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>Buscar por nombre dentro de un destino, con el estado de cada fichero para el engine.</summary>
public sealed partial class CopyEngine
{
    private static readonly EnumerationOptions SearchEnumeration = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        RecurseSubdirectories = true,
    };

    internal SearchResult Search(Target target, string query, string folder, int limit, CancellationToken ct)
    {
        EnsureConnected(target);
        var words = Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) throw new ArgumentException("Falta qué buscar.");
        limit = Math.Clamp(limit, 1, 5000);
        var dir = ExplorerPath(target, folder, allowRoot: true);
        var prefix = WithSeparator(dir);
        var root = Path.GetFullPath(target.Root);
        bool Matches(string name)
        {
            var folded = Fold(name);
            foreach (var w in words) if (!folded.Contains(w, StringComparison.Ordinal)) return false;
            return true;
        }

        List<(string Path, EntryState State, double Progress, long Length)> live;
        HashSet<string> failed, delivered;
        lock (Sync)
        {
            live = [.. _transfers.Values
                .Where(t => t.Target == target && !t.IsTerminal && t.DestinationPath.StartsWith(prefix, PathCase))
                .Select(t => (t.DestinationPath,
                    t.Writing ? EntryState.Copying : EntryState.Queued,
                    t.Writing && t.File.Length > 0 ? Math.Clamp((double)t.BytesWritten / t.File.Length, 0, 1) : 0,
                    t.File.Length))];
            failed = target.Failed.Where(t => t.DestinationPath.StartsWith(prefix, PathCase))
                .Select(t => t.DestinationPath).ToHashSet(Planner.PathComparer);
            delivered = target.Deliveries.Paths.ToHashSet(Planner.PathComparer);
        }
        var liveByPath = new Dictionary<string, (EntryState State, double Progress, long Length)>(Planner.PathComparer);
        foreach (var l in live) liveByPath[l.Path] = (l.State, l.Progress, l.Length);

        string Rel(string full) => Path.GetRelativePath(root, full);
        var found = new Dictionary<string, BrowseEntry>(Planner.PathComparer);
        var truncated = false;

        if (Directory.Exists(dir))
        {
            foreach (var item in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", SearchEnumeration))
            {
                ct.ThrowIfCancellationRequested();
                var name = item.Name;
                if (!Matches(name)) continue;
                if (found.Count >= limit) { truncated = true; break; }
                var full = item.FullName;
                if (item is DirectoryInfo)
                {
                    found[full] = new BrowseEntry(name, Rel(full), true, 0, item.LastWriteTimeUtc, EntryState.None, 0, 0, 0);
                    continue;
                }
                if (Planner.PathComparer.Equals(name, SessionMarker.FileName)) continue;
                long length;
                try { length = ((FileInfo)item).Length; }
                catch (IOException) { continue; }
                if (full.EndsWith(FileWriter.PartialExtension, PathCase))
                {
                    if (live.Any(l => full.StartsWith(l.Path + ".", PathCase))) continue;
                    found[full] = new BrowseEntry(name, Rel(full), false, length, item.LastWriteTimeUtc, EntryState.Partial, 0, 0, 0);
                    continue;
                }
                var (state, progress) = liveByPath.TryGetValue(full, out var l2) ? (l2.State, l2.Progress)
                    : failed.Contains(full) ? (EntryState.Failed, 0d)
                    : delivered.Contains(Rel(full)) ? (EntryState.Delivered, 0d)
                    : (EntryState.None, 0d);
                found[full] = new BrowseEntry(name, Rel(full), false, length, item.LastWriteTimeUtc, state, progress, 0, 0);
            }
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
