using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// Mover: el origen de cada fichero se quita cuando todos sus destinos lo tienen completo y nadie
/// más lo va a leer (<see cref="MoveLedger"/>). Se decide bajo el candado; se comprueba en disco y se
/// quita fuera, en segundo plano.
/// </summary>
public sealed partial class CopyEngine
{
    /// <summary>Valida las opciones de mover al llamar a <c>Copy</c>: lo imposible falla ya, con un error claro.</summary>
    private void ValidateMove(CopyOptions options)
    {
        if (options.Move is not { } move) return;
        if (options.Mode != CopyMode.Copy)
            throw Texts.Error(m => new ArgumentException(m, nameof(options)), MessageCode.MoveOnlyCopy);
        if (move.Removal == SourceRemoval.Recycle && _recycleBin is null)
            throw Texts.Error(m => new ArgumentException(m, nameof(options)), MessageCode.MoveNeedsRecycleBin);
    }

    /// <summary>Apunta un destino de un fichero que se mueve. Bajo <see cref="Sync"/>.</summary>
    private void NoteMoveLeg(CopyJob job, SourceFile file, Transfer t, string relative, Transfer? waitFor, HashSet<MoveEntry> touched)
    {
        var entry = _moves.EntryFor(file, job, job.Options.Move!);
        job.MoveSources.Add(file.FullPath);
        _moves.AddLeg(entry, t.Target.SessionId, t.Target, t.Target.Root, relative, t, waitFor: waitFor);
        touched.Add(entry);
    }

    /// <summary>
    /// <paramref name="t"/> terminó, o dejó de leer su origen: lo que se mueve y dependía de ella se
    /// vuelve a mirar. Bajo <see cref="Sync"/>.
    /// </summary>
    private void Finished(Transfer t)
    {
        _state.Release(t);
        foreach (var entry in _moves.Affected(t)) EvaluateMove(entry);
    }

    /// <summary>Decide qué se hace con un origen que se mueve. Bajo <see cref="Sync"/>.</summary>
    private void EvaluateMove(MoveEntry entry)
    {
        switch (_moves.Decide(entry))
        {
            case MoveDecision.Keep keep:
                KeepSource(entry, Texts.Reason(keep.Code));
                break;
            case MoveDecision.Remove remove:
                entry.Closed = true;
                entry.Job.Removing++;   // el trabajo no termina hasta saber si se quitó
                _background.Track(RemoveSourceAsync(entry, remove.Destinations));
                break;
        }
    }

    /// <summary>El origen se queda. Bajo <see cref="Sync"/>.</summary>
    private void KeepSource(MoveEntry entry, Reason why)
    {
        _moves.Kept(entry);
        _hub.Publish(new SourceKept(entry.Job.Id, entry.Source, why.Text) { Code = why.Code });
    }

    /// <summary>
    /// Comprueba en disco que el origen no cambió y que cada destino lo tiene completo (su nombre
    /// final, su tamaño y su fecha), y lo quita. Ante cualquier duda, se queda. Nunca lanza.
    /// </summary>
    private async Task RemoveSourceAsync(MoveEntry entry, IReadOnlyList<string> destinations)
    {
        await Task.Yield();
        var recycle = entry.Options.Removal == SourceRemoval.Recycle;
        var keep = Check(entry, destinations);
        if (keep is null)
        {
            // Justo antes de quitarlo: que nadie haya empezado a leerlo mientras se comprobaba el disco.
            lock (Sync)
            {
                entry.Closed = false;
                if (_moves.Decide(entry) is not MoveDecision.Remove)
                {
                    entry.Job.Removing--;
                    EvaluateMove(entry);   // espera (se mirará otra vez) o se queda
                    entry.Job.TryFinish(_hub);
                    return;
                }
                entry.Closed = true;
            }
            keep = Remove(entry.Source, recycle);
            if (keep is null && entry.Options.RemoveEmptyFolders) RemoveEmptyFolders(entry, recycle);
        }

        lock (Sync)
        {
            entry.Job.Removing--;
            if (keep is { } why) KeepSource(entry, why);
            else
            {
                _moves.Removed(entry);
                entry.Job.SourcesRemoved++;
                _hub.Publish(new SourceRemoved(entry.Job.Id, entry.Source, recycle));
            }
            entry.Job.TryFinish(_hub);
        }
    }

    /// <summary>Null si se puede quitar; si no, por qué se queda. E/S fuera del candado.</summary>
    private Reason? Check(MoveEntry entry, IReadOnlyList<string> destinations)
    {
        try
        {
            var info = new FileInfo(entry.Source);
            if (!info.Exists) return Texts.Reason(ReasonCode.SourceMissing);
            var fresh = new SourceFile(info.FullName, info.Length, info.LastWriteTimeUtc, entry.Read.VolumeRoot, entry.Read.DropFolder);
            if (fresh.Length != entry.Read.Length || (fresh.LastWriteUtc - entry.Read.LastWriteUtc).Duration() > TimeSpan.FromSeconds(2))
                return Texts.Reason(ReasonCode.SourceChangedBeforeRemoval);
            return destinations.All(d => IsComplete(fresh, d)) ? null : Texts.Reason(ReasonCode.MoveIncomplete);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Texts.Reason(ReasonCode.MoveIncomplete);
        }
    }

    /// <summary>Quita un fichero o una carpeta vacía. Null si se pudo; si no, por qué.</summary>
    private Reason? Remove(string path, bool recycle)
    {
        try
        {
            if (recycle) _recycleBin!.Recycle(path);
            else if (Directory.Exists(path)) Directory.Delete(path, recursive: false);
            else File.Delete(path);
            return null;
        }
        // La papelera es del cliente: cualquier error suyo deja el origen donde estaba.
        catch (Exception e) when (recycle || e is IOException or UnauthorizedAccessException)
        {
            return Texts.Reason(ReasonCode.RemoveFailed, e.Message);
        }
    }

    /// <summary>
    /// Quita las carpetas del origen que quedaron vacías, de abajo arriba, hasta la carpeta tirada
    /// incluida. Nunca la raíz de un volumen, nunca una carpeta con algo dentro. Fuera del candado.
    /// </summary>
    private void RemoveEmptyFolders(MoveEntry entry, bool recycle)
    {
        if (entry.Read.DropFolder is not { } drop) return;   // se tiró un fichero suelto: su carpeta no es nuestra
        var top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(drop));
        var dir = Path.GetDirectoryName(entry.Source);
        while (dir is not null && (Planner.PathComparer.Equals(dir, top) || dir.StartsWith(top + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
        {
            if (Planner.PathComparer.Equals(Path.TrimEndingDirectorySeparator(dir), Path.TrimEndingDirectorySeparator(entry.Read.VolumeRoot))
                || Path.GetPathRoot(dir) is { } root && Planner.PathComparer.Equals(Path.TrimEndingDirectorySeparator(root), dir))
                return;
            try
            {
                if (!Directory.Exists(dir) || Directory.EnumerateFileSystemEntries(dir).Any()) return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return;   // no se puede mirar: se queda
            }
            if (Remove(dir, recycle) is not null) return;   // otro fichero acaba de llegar, o no se puede: se queda
            dir = Path.GetDirectoryName(dir);
        }
    }
}
