using static Xpress.Engine.Copy.Internal.ExplorerPaths;

namespace Xpress.Engine.Copy.Internal;

/// <summary>Cambiar el dispositivo desde el explorador: carpeta nueva, renombrar, borrar y quitar tirando.</summary>
internal sealed partial class ExplorerService
{
    public string CreateFolder(Target target, string folder, string name)
    {
        EnsureConnected(target, texts);
        var dir = Resolve(target, folder, allowRoot: true, texts);
        var full = Path.Combine(dir, ValidName(name, texts));
        if (BrowserOf(target) is { } browser)
        {
            if (browser.Entry(DriverPath(target, full)) is not null) throw texts.Error(m => new IOException(m), MessageCode.AlreadyExists, name.Trim());
            browser.CreateFolder(DriverPath(target, full));
            return Path.GetRelativePath(Path.GetFullPath(target.Root), full);
        }
        if (Directory.Exists(full) || File.Exists(full)) throw texts.Error(m => new IOException(m), MessageCode.AlreadyExists, name.Trim());
        Directory.CreateDirectory(full);
        var created = Path.GetRelativePath(Path.GetFullPath(target.Root), full);
        IndexFor(target)?.FolderCreated(created);
        return created;
    }

    public string Rename(Target target, string path, string newName)
    {
        EnsureConnected(target, texts);
        var full = Resolve(target, path, allowRoot: false, texts);
        var to = Path.Combine(Path.GetDirectoryName(full)!, ValidName(newName, texts));
        ThrowIfBusy(target, full);
        if (BrowserOf(target) is { } browser) return RenameWith(browser, target, full, to, newName);
        var isFolder = Directory.Exists(full);
        if (!isFolder && !File.Exists(full)) throw texts.Error(m => new FileNotFoundException(m), ReasonCode.NoLongerExists);
        var onlyCase = Planner.PathComparer.Equals(full, to);
        if (!onlyCase && (Directory.Exists(to) || File.Exists(to))) throw texts.Error(m => new IOException(m), MessageCode.AlreadyExists, newName.Trim());

        var root = Path.GetFullPath(target.Root);
        var oldRel = Path.GetRelativePath(root, full);
        var newRel = Path.GetRelativePath(root, to);
        var index = IndexFor(target);
        index?.Expect(oldRel);
        index?.Expect(newRel);
        try
        {
            if (isFolder) Directory.Move(full, to);
            else File.Move(full, to);
            index?.Renamed(oldRel, newRel);
        }
        finally { index?.Done(oldRel); index?.Done(newRel); }

        // Lo entregado sigue siendo lo entregado, con su ruta nueva.
        host.Renamed(target, oldRel, newRel);
        return newRel;
    }

    public DeleteResult Delete(Target target, IEnumerable<string> paths, IProgress<DeleteProgress>? progress = null)
    {
        EnsureConnected(target, texts);
        var root = Path.GetFullPath(target.Root);
        var items = paths.Select(p => Resolve(target, p, allowRoot: false, texts)).Distinct(Planner.PathComparer).ToList();
        if (BrowserOf(target) is { } browser)
            return host.WhileDeleting(target, items, () => DeleteWith(browser, target, root, items, progress));
        return host.WhileDeleting(target, items, () => DeleteCore(target, root, items, progress));
    }

    private string RenameWith(ITargetBrowser browser, Target target, string full, string to, string newName)
    {
        if (browser.Entry(DriverPath(target, full)) is null) throw texts.Error(m => new FileNotFoundException(m), ReasonCode.NoLongerExists);
        if (!Planner.PathComparer.Equals(full, to) && browser.Entry(DriverPath(target, to)) is not null)
            throw texts.Error(m => new IOException(m), MessageCode.AlreadyExists, newName.Trim());
        browser.Move(DriverPath(target, full), DriverPath(target, to));
        var root = Path.GetFullPath(target.Root);
        var (oldRel, newRel) = (Path.GetRelativePath(root, full), Path.GetRelativePath(root, to));
        host.Renamed(target, oldRel, newRel);   // lo entregado sigue siendo lo entregado, con su ruta nueva
        return newRel;
    }

    /// <summary>Como <see cref="DeleteCore"/>, pero con el driver: fichero a fichero, y luego cada carpeta.</summary>
    private DeleteResult DeleteWith(ITargetBrowser browser, Target target, string root, List<string> items, IProgress<DeleteProgress>? progress)
    {
        var deleted = new List<(string Rel, long Length)>();
        var failed = new List<(string Path, string Reason)>();
        // Primero lo que hay (todo lo de dentro de cada carpeta, también lo oculto): así se sabe el total.
        var found = items.Select(full => (Full: full, Entry: browser.Entry(DriverPath(target, full)))).ToList();
        var filesOf = found.ToDictionary(f => f.Full,
            f => f.Entry is { IsFolder: true } ? (browser.List(DriverPath(target, f.Full), recursive: true, hidden: true) ?? []).Where(e => !e.IsFolder).ToList() : [],
            Planner.PathComparer);
        var total = filesOf.Values.Sum(f => f.Count) + found.Count(f => f.Entry is not { IsFolder: true });
        var done = 0;
        long freed = 0;
        progress?.Report(new DeleteProgress(0, total, 0));
        void DeleteFile(TargetEntry file)
        {
            var rel = Path.GetRelativePath(root, FullOf(target, file.Path));
            try
            {
                io.OnDelete(FullOf(target, file.Path));
                browser.Delete(file.Path);
                deleted.Add((rel, file.Length));
                freed += file.Length;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed.Add((rel, texts.Reason(ReasonCode.DeleteFailed, e.Message).Text));
            }
            progress?.Report(new DeleteProgress(++done, total, freed));
        }
        foreach (var (full, entry) in found)
        {
            var rel = Path.GetRelativePath(root, full);
            if (entry is null)
            {
                failed.Add((rel, texts.Reason(ReasonCode.NoLongerExists).Text));
                progress?.Report(new DeleteProgress(++done, total, freed));
            }
            else if (!entry.IsFolder) DeleteFile(entry);
            else
            {
                var before = failed.Count;
                foreach (var file in filesOf[full]) DeleteFile(file);
                if (failed.Count > before) continue;   // la carpeta se queda con lo que no se pudo borrar
                try { browser.Delete(entry.Path); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    failed.Add((rel, texts.Reason(ReasonCode.DeleteFailed, e.Message).Text));
                }
            }
        }

        // Ya no está en el dispositivo: deja de contar, y una tirada nueva lo vuelve a copiar.
        host.Deleted(target, deleted);
        return new DeleteResult(deleted.Count, deleted.Sum(d => d.Length), failed);
    }

    private DeleteResult DeleteCore(Target target, string root, List<string> items, IProgress<DeleteProgress>? progress)
    {
        // Lo que se va a borrar no es «borrado fuera de la app» aunque se note antes de terminar.
        var expecting = IndexFor(target);
        foreach (var full in items) expecting?.Expect(Path.GetRelativePath(root, full));

        var deleted = new List<(string Full, long Length)>();
        var failed = new List<(string Path, string Reason)>();
        // Primero lo que hay (todo lo de dentro de cada carpeta, también lo oculto): así se sabe el total.
        var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        var filesOf = items.ToDictionary(full => full,
            full => Directory.Exists(full) ? Directory.EnumerateFiles(full, "*", all).ToList() : [], Planner.PathComparer);
        var total = filesOf.Values.Sum(f => f.Count) + items.Count(f => !Directory.Exists(f));
        var done = 0;
        long freed = 0;
        progress?.Report(new DeleteProgress(0, total, 0));
        void DeleteFile(string file)
        {
            try
            {
                io.OnDelete(file);
                var info = new FileInfo(file);
                // Ya no está: otro lo borró entre contar y borrar. En macOS, en discos FAT/exFAT, al borrar
                // un fichero el sistema borra con él su «._fichero» (AppleDouble). No es un fallo.
                if (!info.Exists) { progress?.Report(new DeleteProgress(++done, total, freed)); return; }
                var length = info.Length;
                if (info.IsReadOnly) info.IsReadOnly = false;
                info.Delete();
                deleted.Add((file, length));
                freed += length;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                // Desapareció justo ahora (mismo caso): tampoco es un fallo.
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed.Add((Path.GetRelativePath(root, file), texts.Reason(ReasonCode.DeleteFailed, e.Message).Text));
            }
            progress?.Report(new DeleteProgress(++done, total, freed));
        }
        foreach (var full in items)
        {
            if (Directory.Exists(full))
            {
                // Todo lo de dentro, también lo oculto: es la carpeta lo que se borra.
                var before = failed.Count;
                foreach (var file in filesOf[full]) DeleteFile(file);
                if (failed.Count > before) continue;   // la carpeta se queda con lo que no se pudo borrar
                try { Directory.Delete(full, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    failed.Add((Path.GetRelativePath(root, full), texts.Reason(ReasonCode.DeleteFailed, e.Message).Text));
                }
            }
            else if (File.Exists(full)) DeleteFile(full);
            else
            {
                failed.Add((Path.GetRelativePath(root, full), texts.Reason(ReasonCode.NoLongerExists).Text));
                progress?.Report(new DeleteProgress(++done, total, freed));
            }
        }

        // La memoria del explorador olvida lo borrado (lo que no se pudo borrar se relee al visitarlo).
        if (IndexFor(target) is { } index)
            foreach (var full in items)
            {
                var rel = Path.GetRelativePath(root, full);
                if (!Directory.Exists(full) && !File.Exists(full)) index.Removed(rel);
                else index.MarkStale(Path.GetDirectoryName(rel) ?? "");
                index.Done(rel);
            }

        // Ya no está en el dispositivo: deja de contar, y una tirada nueva lo vuelve a copiar.
        host.Deleted(target, [.. deleted.Select(d => (Path.GetRelativePath(root, d.Full), d.Length))]);
        return new DeleteResult(deleted.Count, deleted.Sum(d => d.Length), failed);
    }

    public DeleteResult RemoveDropped(Target target, RemovalPlan plan, IProgress<DeleteProgress>? progress)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.TargetId != target.Id || !Planner.PathComparer.Equals(Path.GetFullPath(plan.Root), Path.GetFullPath(target.Root)))
            throw texts.Error(m => new ArgumentException(m, nameof(plan)), MessageCode.PlanOtherTarget);
        if (plan.Refused is not null) throw new InvalidOperationException(plan.Refused);
        EnsureConnected(target, texts);
        var root = Path.GetFullPath(target.Root);
        var items = plan.Remove.Select(f => Resolve(target, f.Path, allowRoot: false, texts)).Distinct(Planner.PathComparer).ToList();
        return host.WhileDeleting(target, items, () =>
        {
            var result = DeleteCore(target, root, items, progress);
            RemoveEmptyFolders(target, root, plan.Folders);
            return result;
        });
    }

    /// <summary>
    /// Quita las carpetas que se quedaron vacías. Vacía es sin nada más que ficheros ocultos o de
    /// sistema (.DS_Store, Thumbs.db, desktop.ini, los «._» de macOS), que tampoco se copian.
    /// Nunca la raíz, nunca una carpeta con algo dentro ni una en la que se esté copiando.
    /// </summary>
    private void RemoveEmptyFolders(Target target, string root, IReadOnlyList<string> folders)
    {
        var index = IndexFor(target);
        foreach (var relative in folders)
        {
            string full;
            try { full = Resolve(target, relative, allowRoot: false, texts); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { continue; }   // no es una carpeta que se pueda tocar
            if (!Directory.Exists(full)) continue;
            if (host.IsBusy(target, full)) continue;
            try
            {
                if (Directory.EnumerateDirectories(full).Any()) continue;
                var junk = Directory.EnumerateFiles(full).ToList();
                if (junk.Any(f => (File.GetAttributes(f) & (FileAttributes.Hidden | FileAttributes.System)) == 0
                    && !Path.GetFileName(f).StartsWith('.'))) continue;
                foreach (var file in junk)
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
                Directory.Delete(full);
                var rel = Path.GetRelativePath(root, full);
                index?.Removed(rel);
                index?.MarkStale(Path.GetDirectoryName(rel) ?? "");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Se queda la carpeta: no es lo que se tiró, y un fallo aquí no tumba lo ya quitado.
                index?.MarkStale(Path.GetRelativePath(root, full));
            }
        }
    }

    /// <summary>Se niega si hay trabajo vivo en esa ruta (o dentro, si es carpeta).</summary>
    private void ThrowIfBusy(Target target, string full)
    {
        if (host.IsBusy(target, full)) throw texts.Error(m => new InvalidOperationException(m), MessageCode.BeingCopied, Path.GetFileName(full));
    }
}
