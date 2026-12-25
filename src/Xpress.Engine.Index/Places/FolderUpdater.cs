using Xpress.Engine.Index.Names;
using Xpress.Engine.Index.Reading;

namespace Xpress.Engine.Index.Places;

/// <summary>Pone al día unas carpetas del índice: las lee otra vez y cambia solo lo que ya no es igual.</summary>
internal sealed class FolderUpdater(IFolderReader reader, TreeReader trees, IndexOptions options)
{
    /// <param name="root">El sitio.</param>
    /// <param name="folders">Las que cambiaron, desde el sitio. De una que no se conoce se mira la más cercana que sí.</param>
    /// <returns>Si algo no estaba igual.</returns>
    public async Task<bool> UpdateAsync(NameStore store, string root, IReadOnlyCollection<string> folders, CancellationToken cancel)
    {
        var isChanged = false;
        Dictionary<int, List<int>> children;
        lock (store.Sync)
        {
            children = store.ChildrenOf(Find(store, folders));
        }

        foreach (var (folder, before) in children.OrderBy(c => c.Key))
        {
            string path;
            lock (store.Sync)
            {
                if (folder != NameStore.Root && !store.IsHere(folder))
                {
                    continue;   // se fue con la que la llevaba dentro
                }

                path = folder == NameStore.Root ? root : Path.Combine(root, store.PathOf(folder));
            }
            await options.WaitQuiet(path, cancel).ConfigureAwait(false);
            var now = new NameBatch();
            try
            {
                reader.Read(path, now);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }   // ya no está: lo dirá la que la lleva dentro
            var (isOther, added) = Apply(store, folder, before, now);
            isChanged |= isOther;
            foreach (var (id, name) in added)
            {
                await ReadNewAsync(store, Path.Combine(path, name), id, cancel).ConfigureAwait(false);
            }
        }

        return isChanged;
    }

    private async Task ReadNewAsync(NameStore store, string folder, int id, CancellationToken cancel)
    {
        try
        {
            await trees.ReadAsync(store, folder, id, cancel).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // ya se fue, o no deja: se queda sin nada
    }

    /// <summary>Cambia lo que hay en una carpeta; devuelve si algo no estaba igual, y las carpetas nuevas, que hay que leer.</summary>
    private static (bool IsChanged, List<(int Id, string Name)> Added) Apply(NameStore store, int folder, List<int> before, NameBatch now)
    {
        lock (store.Sync)
        {
            var known = before.ToDictionary(id => (Convert.ToHexString(store.Name(id)), store.KindOf(id) == EntryKind.Folder));
            var (added, isChanged) = (new NameBatch(), false);
            foreach (var item in now.Items)
            {
                if (known.Remove((Convert.ToHexString(now.Name(item)), item.Kind == EntryKind.Folder), out var id))
                {
                    isChanged |= store.Change(id, item.Bytes, item.Modified);
                }
                else
                {
                    added.Add(now.Name(item), item.Kind == EntryKind.Folder, item.Bytes, item.Modified);
                }
            }
            isChanged |= known.Count > 0 || added.Items.Count > 0;
            store.Remove(known.Values);
            var first = store.Add(folder, added);
            return (isChanged, [.. added.Items.Index().Where(i => i.Item.Kind == EntryKind.Folder).Select(i => (first + i.Index, added.Text(i.Item)))]);
        }
    }

    /// <summary>
    /// Qué son esas rutas en el índice, bajando un nivel en cada pasada. Los nombres se comparan doblados: el sistema puede avisar de una letra con
    /// tilde escrita de otra forma que en el disco. Si valen dos, se miran las dos.
    /// </summary>
    private static HashSet<int> Find(NameStore store, IReadOnlyCollection<string> folders)
    {
        var found = new HashSet<int>();
        var looking = folders.Select(f => (At: NameStore.Root, Left: f.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Select(NameFold.Of).ToArray())).ToList();
        while (looking.Count > 0)
        {
            foreach (var (at, _) in looking.Where(l => l.Left.Length == 0))
            {
                found.Add(at);
            }

            looking.RemoveAll(l => l.Left.Length == 0);
            var children = store.ChildrenOf(looking.Select(l => l.At));
            var names = children.ToDictionary(c => c.Key, c => c.Value.Where(id => store.KindOf(id) == EntryKind.Folder)
                .ToLookup(id => System.Text.Encoding.UTF8.GetString(store.Folded(id))));
            var deeper = new List<(int, string[])>();
            foreach (var (at, left) in looking)
            {
                var next = names[at][left[0]].ToList();
                if (next.Count == 0)
                {
                    found.Add(at);
                }

                deeper.AddRange(next.Select(id => (id, left[1..])));
            }
            looking = deeper;
        }
        return found;
    }
}
