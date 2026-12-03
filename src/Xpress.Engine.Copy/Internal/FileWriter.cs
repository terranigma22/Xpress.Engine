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
        if (!Directory.Exists(transfer.Target.Root))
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
        if (_aligned is null) return RandomAccess.WriteAsync(_handle, data, offset, ct);
        if (offset % Unbuffered.Alignment != 0)
            throw new InvalidOperationException($"Escritura sin caché en una posición no alineada ({offset}).");
        return RandomAccess.WriteAsync(_handle, _aligned.Fill(data.Span), offset, ct);
    }

    /// <summary>Cierra, verifica, pone la fecha original y renombra al nombre final.</summary>
    public void Complete(Transfer transfer)
    {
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

    /// <summary>Cierra y borra el parcial. Nunca lanza.</summary>
    public void Abort()
    {
        Close();
        try { File.Delete(_partial); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // El dispositivo pudo desaparecer: el .xpart nunca se confunde con un fichero completo.
        }
    }

    private void Close()
    {
        if (_closed) return;
        _closed = true;
        _handle.Dispose();
    }
}
