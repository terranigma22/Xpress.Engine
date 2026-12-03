using Microsoft.Win32.SafeHandles;

namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Escribe un fichero de forma segura: todo va a <c>nombre.xpart</c> y solo se renombra al nombre
/// final cuando está completo y verificado. Un fichero con su nombre final siempre está completo.
/// </summary>
internal sealed class FileWriter
{
    public const string PartialExtension = ".xpart";

    private readonly SafeFileHandle _handle;
    private readonly string _partial;
    private readonly string _destination;
    private readonly AlignedBuffer? _aligned;   // solo sin caché
    private bool _closed;
    private long _unflushed;

    /// <summary>
    /// Con búfer, fuera de Windows se vuelca al dispositivo cada tanto. Windows frena solo la
    /// escritura al ritmo del dispositivo (como le pasa al Copier); macOS y Linux aceptan cientos de
    /// MB en su caché al instante y luego tardan al cerrar: el progreso llegaba al 100 % y se quedaba
    /// esperando. Volcando cada 16 MB el progreso es el real y el tiempo total es el mismo.
    /// </summary>
    private static readonly long FlushEvery = OperatingSystem.IsWindows() ? 0 : 16L * 1024 * 1024;

    private FileWriter(SafeFileHandle handle, string partial, string destination, bool unbuffered)
    {
        _handle = handle;
        _partial = partial;
        _destination = destination;
        _aligned = unbuffered ? new AlignedBuffer() : null;
    }

    public static FileWriter Open(Transfer transfer)
    {
        var destination = transfer.DestinationPath;
        // Nunca se crea la raíz del destino: si no existe, el dispositivo no está (desconexión).
        if (!transfer.Target.RootExists)
            throw new DirectoryNotFoundException($"El destino '{transfer.Target.Root}' no está disponible.");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var partial = destination + PartialExtension;

        if (transfer.Target.Config.WriteMode == WriteMode.Unbuffered)
            return new FileWriter(Unbuffered.Open(partial, transfer.File.Length), partial, destination, unbuffered: true);

        var handle = File.OpenHandle(partial, FileMode.Create, FileAccess.Write, FileShare.None,
            FileOptions.Asynchronous, preallocationSize: transfer.File.Length);
        return new FileWriter(handle, partial, destination, unbuffered: false);
    }

    /// <summary>
    /// Escribe un bloque. Sin caché, la posición tiene que estar alineada (los trozos lo están) y
    /// el bloque se copia a un búfer alineado y rellenado hasta la alineación; al final se recorta.
    /// Las escrituras de un mismo fichero van una tras otra (el búfer se reutiliza).
    /// </summary>
    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, long offset, CancellationToken ct)
    {
        if (_aligned is null) return FlushEvery > 0 ? WriteAndFlushAsync(data, offset, ct) : RandomAccess.WriteAsync(_handle, data, offset, ct);
        if (offset % Unbuffered.Alignment != 0)
            throw new InvalidOperationException($"Escritura sin caché en una posición no alineada ({offset}).");
        return RandomAccess.WriteAsync(_handle, _aligned.Fill(data.Span), offset, ct);
    }

    private async ValueTask WriteAndFlushAsync(ReadOnlyMemory<byte> data, long offset, CancellationToken ct)
    {
        await RandomAccess.WriteAsync(_handle, data, offset, ct).ConfigureAwait(false);
        _unflushed += data.Length;
        if (_unflushed >= FlushEvery)
        {
            _unflushed = 0;
            RandomAccess.FlushToDisk(_handle);
        }
    }

    /// <summary>Cierra, verifica, pone la fecha original y renombra al nombre final.</summary>
    public void Complete(Transfer transfer)
    {
        if (_aligned is null && FlushEvery > 0 && _unflushed > 0) RandomAccess.FlushToDisk(_handle);
        Close();
        // Sin caché, el último bloque se escribió rellenado hasta la alineación: se deja en su tamaño real.
        if (_aligned is not null) Unbuffered.Trim(_partial, transfer.File.Length);

        if (transfer.Target.Config.Verify == VerifyMode.Size)
        {
            var length = new FileInfo(_partial).Length;
            if (length != transfer.File.Length)
                throw new IOException(
                    $"Tamaño incorrecto tras copiar: {length} bytes de {transfer.File.Length}.");
        }

        File.SetLastWriteTimeUtc(_partial, transfer.File.LastWriteUtc);
        File.Move(_partial, _destination, overwrite: true);
    }

    /// <summary>Cierra y borra el parcial. Devuelve si se pudo borrar. Nunca lanza.</summary>
    public bool Abort()
    {
        Close();
        try
        {
            File.Delete(_partial);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // El dispositivo pudo desaparecer: el .xpart nunca se confunde con un fichero completo
            // y se borra cuando vuelva.
            return false;
        }
    }

    private void Close()
    {
        if (_closed) return;
        _closed = true;
        try { _handle.Dispose(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Cerrar un fichero de un dispositivo que ya no está puede fallar: el descriptor se suelta igual.
        }
    }
}
