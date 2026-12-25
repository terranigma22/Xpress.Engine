using System.IO.Enumeration;
using System.Text;
using Xpress.Engine.Index.Names;
using Xpress.Engine.Index.Platforms.MacOS;

namespace Xpress.Engine.Index.Reading;

/// <summary>Lee lo que hay en una carpeta, sin entrar en las de dentro.</summary>
internal interface IFolderReader
{
    /// <summary>El más rápido de este sistema.</summary>
    public static IFolderReader ForThisSystem => OperatingSystem.IsMacOS() ? new MacFolderReader() : new FolderReader();

    /// <summary>Añade a <paramref name="found"/> lo que hay. Si no se puede leer, lanza <see cref="IOException"/> o <see cref="UnauthorizedAccessException"/>.</summary>
    public void Read(string folder, NameBatch found);
}

/// <summary>La de cualquier sistema. En Windows trae nombre, tamaño y fecha de una vez.</summary>
internal sealed class FolderReader : IFolderReader
{
    /// <summary>Lo que más ocupa un nombre en cualquier sistema de ficheros, en UTF-8.</summary>
    private const int _longestName = 1024;

    private static readonly EnumerationOptions _everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    public void Read(string folder, NameBatch found)
    {
        foreach (var _ in new FileSystemEnumerable<bool>(folder, (ref FileSystemEntry entry) => Add(ref entry, found), _everything))
        { }
    }

    private static bool Add(ref FileSystemEntry entry, NameBatch found)
    {
        var attributes = entry.Attributes;
        if (OperatingSystem.IsWindows() ? Skipped.IsMarked(attributes, entry.IsDirectory) : entry.IsDirectory && Skipped.IsLink(attributes))
        {
            return false;
        }

        Span<byte> buffer = stackalloc byte[_longestName];
        if (!Encoding.UTF8.TryGetBytes(entry.FileName, buffer, out var length) || Skipped.IsName(buffer[..length]))
        {
            return false;
        }

        found.Add(buffer[..length], entry.IsDirectory, entry.IsDirectory ? 0 : entry.Length, entry.LastWriteTimeUtc.UtcTicks);
        return true;
    }
}
