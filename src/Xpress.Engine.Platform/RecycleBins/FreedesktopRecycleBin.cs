using System.Globalization;
using System.Text;
using Xpress.Engine.Copy;

namespace Xpress.Engine.Platform.RecycleBins;

/// <summary>
/// Papelera de Linux según la especificación de freedesktop.org: el elemento va a <c>files/</c> y su
/// ruta original y fecha a <c>info/&lt;nombre&gt;.trashinfo</c>. En el mismo volumen que la carpeta
/// del usuario se usa <c>$XDG_DATA_HOME/Trash</c>; en otro, <c>&lt;raíz&gt;/.Trash-&lt;uid&gt;</c>
/// (un renombrado, nunca una copia entre discos).
/// </summary>
/// <param name="homeTrash">La papelera del usuario. Por defecto, <c>$XDG_DATA_HOME/Trash</c> (o <c>~/.local/share/Trash</c>).</param>
/// <param name="topTrash">La papelera de otro volumen a partir de su raíz. Por defecto, <c>&lt;raíz&gt;/.Trash-&lt;uid&gt;</c>.</param>
internal sealed partial class FreedesktopRecycleBin(string? homeTrash = null, Func<string, string>? topTrash = null) : IRecycleBin
{
    private readonly string _homeTrash = homeTrash ?? DefaultHomeTrash();
    private readonly Func<string, string> _topTrash = topTrash ?? (root => Path.Combine(root, $".Trash-{UserId()}"));

    public void Recycle(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var isDirectory = Directory.Exists(full);
        if (!isDirectory && !File.Exists(full)) throw new FileNotFoundException(null, full);

        var mount = MountOf(full);
        var trash = homeTrash is not null || mount == MountOf(_homeTrash) ? _homeTrash : _topTrash(mount);
        var files = Path.Combine(trash, "files");
        var info = Path.Combine(trash, "info");
        Directory.CreateDirectory(files);
        Directory.CreateDirectory(info);

        // Un nombre libre: se reserva creando su .trashinfo (CreateNew), como pide la especificación.
        var name = Path.GetFileName(full);
        string infoPath;
        string trashed;
        for (var n = 1; ; n++)
        {
            var candidate = n == 1 ? name : $"{Path.GetFileNameWithoutExtension(name)}.{n}{Path.GetExtension(name)}";
            infoPath = Path.Combine(info, candidate + ".trashinfo");
            trashed = Path.Combine(files, candidate);
            if (File.Exists(trashed) || Directory.Exists(trashed)) continue;
            try
            {
                using var stream = new FileStream(infoPath, FileMode.CreateNew, FileAccess.Write);
                var text = $"[Trash Info]\nPath={Escape(full)}\nDeletionDate={DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)}\n";
                stream.Write(Encoding.UTF8.GetBytes(text));
                break;
            }
            catch (IOException) when (File.Exists(infoPath))
            {
                // Otro lo cogió a la vez: el siguiente número.
            }
        }

        try
        {
            if (isDirectory) Directory.Move(full, trashed);
            else File.Move(full, trashed);
        }
        catch
        {
            File.Delete(infoPath);   // no se movió: su ficha sobra
            throw;
        }
    }

    /// <summary>La ruta como URL (RFC 2396), salvo «/».</summary>
    private static string Escape(string path)
    {
        var builder = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(path))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_' or '.' or '~') builder.Append(c);
            else builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return builder.ToString();
    }

    /// <summary>La raíz del montaje que contiene la ruta (el más largo).</summary>
    private static string MountOf(string path)
    {
        var mounts = DriveInfo.GetDrives().Select(d => Path.TrimEndingDirectorySeparator(d.RootDirectory.FullName));
        return mounts.Where(m => m == "/" || path == m || path.StartsWith(m + "/", StringComparison.Ordinal))
            .OrderByDescending(m => m.Length).FirstOrDefault() ?? "/";
    }

    private static string DefaultHomeTrash()
    {
        var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrEmpty(data))
            data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(data, "Trash");
    }

    [System.Runtime.InteropServices.LibraryImport("libc", EntryPoint = "getuid")]
    private static partial uint GetUid();

    private static string UserId() => GetUid().ToString(CultureInfo.InvariantCulture);
}
