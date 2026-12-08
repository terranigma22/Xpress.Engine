using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// El explorador sobre la carpeta: el engine no lo usa con este driver (lee el disco directamente,
/// con su memoria y su vigilancia), pero sirve a quien expone la carpeta a otro equipo.
/// </summary>
public sealed partial class FileSystemTargetDriver
{
    private static readonly EnumerationOptions Visible = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    private static readonly EnumerationOptions All = new() { IgnoreInaccessible = true, AttributesToSkip = 0 };

    public IReadOnlyList<TargetEntry>? List(string folder, bool recursive = false, bool hidden = false)
    {
        var dir = Inside(folder, allowRoot: true);
        if (!Directory.Exists(dir)) return null;
        var options = hidden ? All : Visible;
        options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = options.AttributesToSkip,
            RecurseSubdirectories = recursive,
        };
        var root = Path.GetFullPath(Root);
        var entries = new List<TargetEntry>();
        foreach (var item in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", options))
        {
            var rel = Path.GetRelativePath(root, item.FullName).Replace(Path.DirectorySeparatorChar, '/');
            if (rel == SessionMarker.FileName) continue;
            var isHidden = (item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
            try
            {
                entries.Add(item is DirectoryInfo
                    ? new TargetEntry(rel, true, 0, item.LastWriteTimeUtc, isHidden)
                    : new TargetEntry(rel, false, ((FileInfo)item).Length, item.LastWriteTimeUtc, isHidden));
            }
            catch (IOException) { /* desapareció mientras se leía */ }
        }
        return entries;
    }

    public TargetEntry? Entry(string path)
    {
        var full = Inside(path, allowRoot: true);
        var rel = Path.GetRelativePath(Path.GetFullPath(Root), full).Replace(Path.DirectorySeparatorChar, '/');
        if (Directory.Exists(full))
        {
            var d = new DirectoryInfo(full);
            return new TargetEntry(rel == "." ? "" : rel, true, 0, d.LastWriteTimeUtc, (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0);
        }
        var f = new FileInfo(full);
        return f.Exists ? new TargetEntry(rel, false, f.Length, f.LastWriteTimeUtc, (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) : null;
    }

    public (long Free, long Total)? Space()
    {
        try
        {
            DriveInfo? best = null;
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady) continue;
                var mount = drive.RootDirectory.FullName;
                if (!Root.StartsWith(mount, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) continue;
                if (best is null || mount.Length > best.RootDirectory.FullName.Length) best = drive;
            }
            return best is null ? null : (best.AvailableFreeSpace, best.TotalSize);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void CreateFolder(string path) => Directory.CreateDirectory(Inside(path, allowRoot: false));

    public void Move(string from, string to)
    {
        var source = Inside(from, allowRoot: false);
        var target = Inside(to, allowRoot: false);
        if (Directory.Exists(source)) Directory.Move(source, target);
        else File.Move(source, target);
    }

    public void Delete(string path)
    {
        var full = Inside(path, allowRoot: false);
        if (Directory.Exists(full))
        {
            Directory.Delete(full, recursive: true);
            return;
        }
        var info = new FileInfo(full);
        if (!info.Exists) return;   // ya no está: es lo que se quería
        if (info.IsReadOnly) info.IsReadOnly = false;
        info.Delete();
    }

    // Dentro de la raíz, nunca fuera; la raíz misma solo para mirar.
    private string Inside(string path, bool allowRoot)
    {
        var parts = (path ?? "").Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (Path.IsPathRooted(path ?? "")) throw Texts.Current.Error(m => new ArgumentException(m), MessageCode.PathOutsideDevice);
        if (parts.Any(p => p is "." or "..")) throw Texts.Current.Error(m => new ArgumentException(m), MessageCode.InvalidPath);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root));
        var full = Path.GetFullPath(Path.Combine([root, .. parts]));
        if (parts.Length == 0)
            return allowRoot ? root : throw Texts.Current.Error(m => new InvalidOperationException(m), MessageCode.RootUntouchable);
        return full;
    }
}
