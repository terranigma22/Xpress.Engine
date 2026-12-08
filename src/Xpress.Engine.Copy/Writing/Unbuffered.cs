using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Escritura sin la caché de disco del sistema (<see cref="WriteMode.Unbuffered"/>), como hace el
/// Copier con los discos. Cada sistema tiene su forma de abrir el fichero; las escrituras van
/// alineadas a <see cref="Alignment"/> desde un búfer propio alineado y fijado en memoria.
/// </summary>
internal static partial class Unbuffered
{
    /// <summary>Alineación de posición, longitud y memoria. 4096 cubre los sectores de 512 B y 4 KB.</summary>
    public const int Alignment = 4096;

    private const FileOptions WindowsNoBuffering = (FileOptions)0x20000000;   // FILE_FLAG_NO_BUFFERING

    public static long RoundUp(long value) => (value + Alignment - 1) / Alignment * Alignment;

    /// <summary>Abre (crea o trunca) el fichero para escribir sin caché.</summary>
    public static SafeFileHandle Open(string path, long length)
    {
        // El tamaño se fija con SetLength, como el Copier (ver FileSystemTargetDriver): nunca preasignación.
        if (OperatingSystem.IsWindows())
            return WithLength(File.OpenHandle(path, FileMode.Create, FileAccess.Write, FileShare.None,
                FileOptions.Asynchronous | WindowsNoBuffering), RoundUp(length));

        if (OperatingSystem.IsLinux())
        {
            var fd = open(path, O_WRONLY | O_CREAT | O_TRUNC | ODirect, 0b110_100_100);   // 0644
            if (fd < 0) throw new ReasonIOException(ReasonCode.UnbufferedOpenFailed, path, Marshal.GetLastPInvokeError());
            return WithLength(new SafeFileHandle(fd, ownsHandle: true), RoundUp(length));
        }

        // macOS: F_NOCACHE. No exige alineación, pero se escribe igual de alineado.
        var handle = WithLength(File.OpenHandle(path, FileMode.Create, FileAccess.Write, FileShare.None,
            FileOptions.Asynchronous), RoundUp(length));
        if (OperatingSystem.IsMacOS() && fcntl((int)handle.DangerousGetHandle(), FNoCache, 1) < 0)
        {
            handle.Dispose();
            throw new ReasonIOException(ReasonCode.UnbufferedSetupFailed, path, Marshal.GetLastPInvokeError());
        }
        return handle;
    }

    private static SafeFileHandle WithLength(SafeFileHandle handle, long length)
    {
        // Fuera de Windows no se fija (ver FileSystemTargetDriver.SetsLengthFirst): el fichero crece al escribir.
        if (!FileSystemTargetDriver.SetsLengthFirst) return handle;
        try
        {
            RandomAccess.SetLength(handle, length);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Recorta al tamaño real lo que se escribió rellenado hasta la alineación.</summary>
    public static void Trim(string path, long length)
    {
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.None);
        RandomAccess.SetLength(handle, length);
    }

    // ───────── Linux ─────────
    private const int O_WRONLY = 0x1, O_CREAT = 0x40, O_TRUNC = 0x200;
    // O_DIRECT depende de la arquitectura.
    private static int ODirect => RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.Arm ? 0x10000 : 0x4000;

    [LibraryImport("libc", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int open(string path, int flags, int mode);

    // ───────── macOS ─────────
    private const int FNoCache = 48;   // F_NOCACHE

    [LibraryImport("libc", SetLastError = true)]
    private static partial int fcntl(int fd, int cmd, int arg);
}

/// <summary>
/// Búfer alineado y fijado en memoria para escribir sin caché: los bloques del lector (de un pool,
/// sin alineación garantizada) se copian aquí antes de escribir. Uno por fichero, reutilizado.
/// </summary>
internal sealed class AlignedBuffer
{
    private byte[] _array = [];
    private int _start;

    /// <summary>Copia <paramref name="data"/>, la rellena con ceros hasta la alineación y devuelve lo que hay que escribir.</summary>
    public unsafe ReadOnlyMemory<byte> Fill(ReadOnlySpan<byte> data)
    {
        var length = (int)Unbuffered.RoundUp(data.Length);
        if (_array.Length - _start < length)
        {
            // Fijado (no se mueve) y con margen para empezar en una dirección alineada.
            _array = GC.AllocateUninitializedArray<byte>(length + Unbuffered.Alignment, pinned: true);
            fixed (byte* p = _array)
                _start = (int)((Unbuffered.Alignment - (nint)p % Unbuffered.Alignment) % Unbuffered.Alignment);
        }
        var target = _array.AsSpan(_start, length);
        data.CopyTo(target);
        target[data.Length..].Clear();
        return _array.AsMemory(_start, length);
    }
}
