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

    /// <summary>
    /// Solo Windows fija el tamaño final al abrir. En macOS (y Linux), fijarlo en exFAT/FAT hace
    /// que el sistema rellene el fichero con ceros antes de escribirlo: todo se escribe dos veces y
    /// una memoria que copia a 33 MB/s se quedaba en 16. Allí el fichero crece al escribir.
    /// </summary>
    internal static readonly bool SetsLengthFirst = OperatingSystem.IsWindows();

    private FileWriter(SafeFileHandle handle, string partial, string destination, bool unbuffered)
    {
        _handle = handle;
        _partial = partial;
        _destination = destination;
        _aligned = unbuffered ? new AlignedBuffer() : null;
    }

    /// <summary>El parcial en el que escribe.</summary>
    public string PartialPath => _partial;

    /// <param name="transfer">El fichero y su destino.</param>
    /// <param name="abandoned">
    /// Si el parcial de siempre no se puede abrir, se le pasa su ruta y se escribe en otro.
    /// </param>
    public static FileWriter Open(Transfer transfer, Action<string>? abandoned = null)
    {
        var destination = transfer.DestinationPath;
        // Nunca se crea la raíz del destino: si no existe, el dispositivo no está (desconexión).
        if (!transfer.Target.RootExists)
            throw new ReasonIOException(ReasonCode.TargetUnavailable, transfer.Target.Root);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var partial = destination + PartialExtension;
        try
        {
            return OpenPartial(transfer, partial, destination);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && Errors.Permanent(e) is null)
        {
            // El parcial de un intento anterior puede haber quedado dañado (el dispositivo se sacó
            // mientras se escribía: «dañado o ilegible») o retenido. Nunca hace falta: se escribe
            // en otro parcial y aquel se borra cuando se pueda.
            if (!File.Exists(partial) && !Directory.Exists(partial)) throw;
            abandoned?.Invoke(partial);
            var other = $"{destination}.{Guid.NewGuid().ToString("N")[..8]}{PartialExtension}";
            return OpenPartial(transfer, other, destination);
        }
    }

    private static FileWriter OpenPartial(Transfer transfer, string partial, string destination)
    {
        if (transfer.Target.WriteMode == WriteMode.Unbuffered)
        {
            try
            {
                return new FileWriter(Unbuffered.Open(partial, transfer.File.Length), partial, destination, unbuffered: true);
            }
            catch (IOException e) when (Errors.UnbufferedRejected(e))
            {
                // El dispositivo no admite escribir sin caché (una carpeta de red, por ejemplo): reintentar
                // no sirve. El cliente decide si lo pasa a «con búfer» (Target.SetWriteMode).
                throw new ReasonIOException(ReasonCode.UnbufferedNotSupported, transfer.Target.Root);
            }
        }

        var handle = File.OpenHandle(partial, FileMode.Create, FileAccess.Write, FileShare.None, FileOptions.Asynchronous);
        if (!SetsLengthFirst) return new FileWriter(handle, partial, destination, unbuffered: false);
        try
        {
            // Windows, como el Copier: el fichero tiene su tamaño final desde el principio
            // (SetLength). La preasignación de .NET reserva espacio más allá del final del fichero
            // y, si se saca una memoria FAT32/exFAT a mitad de copia, deja el fichero «dañado o
            // ilegible» hasta pasar chkdsk. Con el tamaño fijado, el sistema de ficheros queda coherente.
            RandomAccess.SetLength(handle, transfer.File.Length);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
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
            throw Texts.Current.Error(m => new InvalidOperationException(m), MessageCode.UnalignedWrite, offset);
        return WriteAlignedAsync(_aligned.Fill(data.Span), offset, ct);
    }

    private async ValueTask WriteAlignedAsync(ReadOnlyMemory<byte> data, long offset, CancellationToken ct)
    {
        try
        {
            await RandomAccess.WriteAsync(_handle, data, offset, ct).ConfigureAwait(false);
        }
        catch (IOException e) when (Errors.UnbufferedRejected(e))
        {
            // Hay sistemas que aceptan abrir sin caché y rechazan la primera escritura (SMB).
            throw new ReasonIOException(ReasonCode.UnbufferedNotSupported, Path.GetDirectoryName(_partial) ?? _partial);
        }
    }

    private async ValueTask WriteAndFlushAsync(ReadOnlyMemory<byte> data, long offset, CancellationToken ct)
    {
        await RandomAccess.WriteAsync(_handle, data, offset, ct).ConfigureAwait(false);
        _unflushed += data.Length;
        if (_unflushed >= FlushEvery)
        {
            _unflushed = 0;
            Sync.Flush(_handle);
        }
    }

    /// <summary>Cierra, verifica, pone la fecha original y renombra al nombre final.</summary>
    public void Complete(Transfer transfer)
    {
        // Al disco antes de renombrar: un fichero con su nombre final está completo también tras un
        // apagón (con búfer, Windows podía tener aún parte en su caché).
        Sync.Flush(_handle);
        Close();
        // Sin caché, el último bloque se escribió rellenado hasta la alineación: se deja en su tamaño real.
        if (_aligned is not null) Unbuffered.Trim(_partial, transfer.File.Length);

        if (transfer.Target.Config.Verify == VerifyMode.Size)
        {
            var length = new FileInfo(_partial).Length;
            if (length != transfer.File.Length)
                throw new ReasonIOException(ReasonCode.WrongSize, length, transfer.File.Length);
        }

        File.SetLastWriteTimeUtc(_partial, transfer.File.LastWriteUtc);
        File.Move(_partial, _destination, overwrite: true);
    }

    /// <summary>Cierra y borra el parcial. Devuelve si se pudo borrar. Nunca lanza.</summary>
    public bool Abort()
    {
        // Antes de cerrar, el parcial se deja vacío. En Windows se abrió con su tamaño final
        // (SetsLengthFirst): cerrarlo a medias obliga al sistema a rellenar con ceros todo lo que falta
        // (FAT/exFAT) y a volcar la caché, y en una memoria lenta cancelar tardaba minutos. Vacío, no
        // hay nada que rellenar ni que volcar. Es el mismo .xpart que se borra a continuación.
        if (!_closed)
        {
            try { RandomAccess.SetLength(_handle, 0); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                // El dispositivo pudo desaparecer: se cierra y se borra igual (o cuando vuelva).
            }
        }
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
