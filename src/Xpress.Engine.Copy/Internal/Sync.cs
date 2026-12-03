using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Xpress.Engine.Copy.Internal;

/// <summary>Volcar un fichero al dispositivo.</summary>
internal static partial class Sync
{
    /// <summary>
    /// Manda al dispositivo lo que el sistema tiene en caché de ese fichero. En macOS,
    /// <see cref="RandomAccess.FlushToDisk"/> es <c>F_FULLFSYNC</c>: además obliga al dispositivo a
    /// vaciar su propia caché interna y espera, lo que en un SSD reducía la escritura a la mitad.
    /// Ahí se usa <c>fsync</c>, que deja los datos en el dispositivo sin ese coste.
    /// </summary>
    public static void Flush(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsMacOS())
        {
            RandomAccess.FlushToDisk(handle);
            return;
        }
        if (fsync((int)handle.DangerousGetHandle()) < 0)
            throw new IOException($"No se pudo volcar el fichero al dispositivo (errno {Marshal.GetLastPInvokeError()}).");
    }

    [LibraryImport("libc", SetLastError = true)]
    private static partial int fsync(int fd);
}
