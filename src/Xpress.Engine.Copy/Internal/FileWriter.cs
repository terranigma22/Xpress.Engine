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
    private bool _closed;

    private FileWriter(SafeFileHandle handle, string partial, string destination)
    {
        _handle = handle;
        _partial = partial;
        _destination = destination;
    }

    public static FileWriter Open(Transfer transfer)
    {
        var destination = transfer.DestinationPath;
        // Nunca se crea la raíz del destino: si no existe, el dispositivo no está (desconexión).
        if (!Directory.Exists(transfer.Target.Root))
            throw new DirectoryNotFoundException($"El destino '{transfer.Target.Root}' no está disponible.");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var partial = destination + PartialExtension;

        var options = FileOptions.Asynchronous;
        if (transfer.Target.Config.WriteMode == WriteMode.WriteThrough)
            options |= FileOptions.WriteThrough;

        var handle = File.OpenHandle(partial, FileMode.Create, FileAccess.Write, FileShare.None, options,
            preallocationSize: transfer.File.Length);
        return new FileWriter(handle, partial, destination);
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, long offset, CancellationToken ct) =>
        RandomAccess.WriteAsync(_handle, data, offset, ct);

    /// <summary>Cierra, verifica, pone la fecha original y renombra al nombre final.</summary>
    public void Complete(Transfer transfer)
    {
        Close();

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
