using Microsoft.Win32.SafeHandles;
using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// El driver de serie: el destino es una carpeta del sistema de ficheros (un disco, una memoria, una
/// carpeta de red). Es lo que usa <see cref="CopyEngine.AddTarget(string, TargetConfig?, DeviceIdentity?)"/>.
/// Sabe hacer todo (<see cref="TargetDriverCapabilities.FileSystemDefaults"/>).
/// </summary>
public sealed partial class FileSystemTargetDriver : ITargetDriver, ITargetBrowser
{
    /// <summary>
    /// Solo Windows fija el tamaño final al abrir. En macOS (y Linux), fijarlo en exFAT/FAT hace
    /// que el sistema rellene el fichero con ceros antes de escribirlo: todo se escribe dos veces y
    /// una memoria que copia a 33 MB/s se quedaba en 16. Allí el fichero crece al escribir.
    /// </summary>
    internal static readonly bool SetsLengthFirst = OperatingSystem.IsWindows();

    /// <param name="root">La carpeta del destino, ruta absoluta y ya normalizada.</param>
    public FileSystemTargetDriver(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = root;
    }

    public string Root { get; }

    public TargetDriverCapabilities Capabilities => TargetDriverCapabilities.FileSystemDefaults;

    public bool RootExists() => Directory.Exists(Root);

    public bool Responds()
    {
        if (!RootExists()) return false;
        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(Root).GetEnumerator();
            entries.MoveNext();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e is UnauthorizedAccessException;   // sin permiso para listar, pero está
        }
    }

    /// <summary>Espacio libre del volumen que contiene la raíz, o null si no se sabe.</summary>
    public long? FreeSpace()
    {
        try
        {
            DriveInfo? best = null;
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (!drive.IsReady) continue;
                var mount = drive.RootDirectory.FullName;
                if (!Root.StartsWith(mount, OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) continue;
                if (best is null || mount.Length > best.RootDirectory.FullName.Length) best = drive;
            }
            return best?.AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public IReadOnlyList<TargetFileStat?> Stat(IReadOnlyList<string> paths)
    {
        var result = new TargetFileStat?[paths.Count];
        for (var i = 0; i < paths.Count; i++)
        {
            var info = new FileInfo(Full(paths[i]));
            result[i] = info.Exists ? new TargetFileStat(info.Length, info.LastWriteTimeUtc) : null;
        }
        return result;
    }

    public ITargetPart OpenPart(TargetPartRequest request, Action<string>? abandoned = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var destination = Full(request.Path);
        // La raíz ya existe (el engine lo comprueba antes): esto solo crea las subcarpetas, y cada una
        // una vez: con miles de ficheros pequeños en la misma carpeta, mirarla cada vez era otra
        // operación de disco por fichero.
        var folder = Path.GetDirectoryName(destination)!;
        EnsureFolder(folder);
        var partial = destination + PartFiles.Extension;
        try
        {
            try { return OpenPartial(request, partial, destination); }
            catch (DirectoryNotFoundException)
            {
                // La carpeta se borró desde fuera después de crearla: se vuelve a crear.
                _folders.TryRemove(folder, out _);
                EnsureFolder(folder);
                return OpenPartial(request, partial, destination);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && Errors.Permanent(e) is null)
        {
            // El parcial de un intento anterior puede haber quedado dañado (el dispositivo se sacó
            // mientras se escribía: «dañado o ilegible») o retenido. Nunca hace falta: se escribe
            // en otro parcial y aquel se borra cuando se pueda.
            if (!File.Exists(partial) && !Directory.Exists(partial)) throw;
            abandoned?.Invoke(Relative(partial));
            var other = $"{destination}.{Guid.NewGuid().ToString("N")[..8]}{PartFiles.Extension}";
            return OpenPartial(request, other, destination);
        }
    }

    /// <summary>
    /// Los pequeños, como la suite: el sistema copia el fichero entero al parcial (en Windows,
    /// <c>CopyFileEx</c>, que ya deja la fecha del origen). Sin trozos, sin RAM del engine y sin
    /// asegurar en el disco: en discos mecánicos, eso era lo que más costaba por fichero.
    /// </summary>
    public ValueTask<ITargetPart> CopyPartAsync(TargetPartRequest request, string sourcePath, Action<string>? abandoned, CancellationToken cancellationToken) =>
        ValueTask.FromResult(CopyPart(request, sourcePath, abandoned));

    private ITargetPart CopyPart(TargetPartRequest request, string sourcePath, Action<string>? abandoned)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(sourcePath);
        var destination = Full(request.Path);
        var folder = Path.GetDirectoryName(destination)!;
        EnsureFolder(folder);
        var partial = destination + PartFiles.Extension;
        try
        {
            try { return CopyPartial(request, sourcePath, partial, destination); }
            catch (DirectoryNotFoundException) when (File.Exists(sourcePath))
            {
                // La carpeta se borró desde fuera después de crearla: se vuelve a crear.
                _folders.TryRemove(folder, out _);
                EnsureFolder(folder);
                return CopyPartial(request, sourcePath, partial, destination);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && Errors.Permanent(e) is null
            && (File.Exists(partial) || Directory.Exists(partial)) && File.Exists(sourcePath))
        {
            // Un parcial de antes dañado o retenido: se copia a otro y aquel se borra cuando se pueda.
            abandoned?.Invoke(Relative(partial));
            var other = $"{destination}.{Guid.NewGuid().ToString("N")[..8]}{PartFiles.Extension}";
            return CopyPartial(request, sourcePath, other, destination);
        }
    }

    private FileSystemCopy CopyPartial(TargetPartRequest request, string source, string partial, string destination)
    {
        File.Copy(source, partial, overwrite: true);
        return new FileSystemCopy(Relative(partial), partial, destination, request);
    }

    public bool DeletePart(string path)
    {
        try
        {
            File.Delete(Full(path));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;   // se queda: nunca parece completo
        }
    }

    public Guid? ReadMarker() => SessionMarker.Read(Root);

    public void WriteMarker(Guid sessionId) => SessionMarker.Write(Root, sessionId);

    public void DeleteMarker() => SessionMarker.Delete(Root);

    private string Full(string path) => Path.GetFullPath(Path.Combine(Root, path));

    // Las carpetas ya creadas (o que ya estaban) en este destino.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _folders = new(StringComparer.Ordinal);

    private void EnsureFolder(string folder)
    {
        if (_folders.ContainsKey(folder)) return;
        Directory.CreateDirectory(folder);
        _folders.TryAdd(folder, 0);
    }

    private string Relative(string full) => PartFiles.Normalize(Path.GetRelativePath(Root, full));

    private FileSystemPart OpenPartial(TargetPartRequest request, string partial, string destination)
    {
        if (request.WriteMode == WriteMode.Unbuffered)
        {
            try
            {
                return new FileSystemPart(Unbuffered.Open(partial, request.Length), Relative(partial), partial, destination, request, unbuffered: true);
            }
            catch (IOException e) when (Errors.UnbufferedRejected(e))
            {
                // El dispositivo no admite escribir sin caché (una carpeta de red, por ejemplo): reintentar
                // no sirve. El cliente decide si lo pasa a «con búfer» (Target.SetWriteMode).
                throw new ReasonIOException(ReasonCode.UnbufferedNotSupported, Root);
            }
        }

        var handle = File.OpenHandle(partial, FileMode.Create, FileAccess.Write, FileShare.None, FileOptions.Asynchronous);
        if (!SetsLengthFirst) return new FileSystemPart(handle, Relative(partial), partial, destination, request, unbuffered: false);
        try
        {
            // Windows, como el Copier: el fichero tiene su tamaño final desde el principio
            // (SetLength). La preasignación de .NET reserva espacio más allá del final del fichero
            // y, si se saca una memoria FAT32/exFAT a mitad de copia, deja el fichero «dañado o
            // ilegible» hasta pasar chkdsk. Con el tamaño fijado, el sistema de ficheros queda coherente.
            RandomAccess.SetLength(handle, request.Length);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
        return new FileSystemPart(handle, Relative(partial), partial, destination, request, unbuffered: false);
    }
}

/// <summary>
/// Un fichero que se escribe de forma segura en el sistema de ficheros: todo va a <c>nombre.xpart</c>
/// y solo se renombra al nombre final cuando está completo y verificado.
/// </summary>
internal sealed class FileSystemPart : ITargetPart
{
    private readonly SafeFileHandle _handle;
    private readonly string _partial;
    private readonly string _destination;
    private readonly TargetPartRequest _request;
    private readonly AlignedBuffer? _aligned;   // solo sin caché
    private bool _closed;
    private bool _sealed;
    private long _unflushed;

    /// <summary>
    /// Con búfer, fuera de Windows se vuelca al dispositivo cada tanto. Windows frena solo la
    /// escritura al ritmo del dispositivo (como le pasa al Copier); macOS y Linux aceptan cientos de
    /// MB en su caché al instante y luego tardan al cerrar: el progreso llegaba al 100 % y se quedaba
    /// esperando. Volcando cada 16 MB el progreso es el real y el tiempo total es el mismo.
    /// </summary>
    private static readonly long FlushEvery = OperatingSystem.IsWindows() ? 0 : 16L * 1024 * 1024;

    public FileSystemPart(SafeFileHandle handle, string relative, string partial, string destination, TargetPartRequest request, bool unbuffered)
    {
        _handle = handle;
        Path = relative;
        _partial = partial;
        _destination = destination;
        _request = request;
        _aligned = unbuffered ? new AlignedBuffer() : null;
    }

    public string Path { get; }

    /// <summary>
    /// Escribe un bloque. Sin caché, la posición tiene que estar alineada (los trozos lo están) y
    /// el bloque se copia a un búfer alineado y rellenado hasta la alineación; al final se recorta.
    /// Las escrituras de un mismo fichero van una tras otra (el búfer se reutiliza).
    /// </summary>
    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, long offset, CancellationToken cancellationToken)
    {
        if (_aligned is null) return FlushEvery > 0 ? WriteAndFlushAsync(data, offset, cancellationToken) : RandomAccess.WriteAsync(_handle, data, offset, cancellationToken);
        if (offset % Unbuffered.Alignment != 0)
            throw Texts.Current.Error(m => new InvalidOperationException(m), MessageCode.UnalignedWrite, offset);
        return WriteAlignedAsync(_aligned.Fill(data.Span), offset, cancellationToken);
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
            throw new ReasonIOException(ReasonCode.UnbufferedNotSupported, System.IO.Path.GetDirectoryName(_partial) ?? _partial);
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

    /// <summary>
    /// Todo menos renombrar: verifica, pone la fecha original, lo asegura en el disco y cierra. Síncrono,
    /// como siempre. Con búfer, el tamaño y la fecha van por el fichero abierto: sin volver a abrirlo.
    /// </summary>
    private void Seal()
    {
        if (_sealed) return;
        if (_aligned is null)
        {
            if (_request.Verify == VerifyMode.Size) CheckLength(RandomAccess.GetLength(_handle));
            File.SetLastWriteTimeUtc(_handle, _request.LastWriteUtc);
            // Al disco antes de renombrar: un fichero con su nombre final está completo también tras un
            // apagón (con búfer, Windows podía tener aún parte en su caché).
            Sync.Flush(_handle);
            Close();
        }
        else
        {
            Sync.Flush(_handle);
            Close();
            // Sin caché, el último bloque se escribió rellenado hasta la alineación: se deja en su tamaño
            // real (eso vuelve a abrirlo, así que la fecha va después).
            Unbuffered.Trim(_partial, _request.Length);
            if (_request.Verify == VerifyMode.Size) CheckLength(new FileInfo(_partial).Length);
            File.SetLastWriteTimeUtc(_partial, _request.LastWriteUtc);
        }
        _sealed = true;
    }

    private void CheckLength(long length)
    {
        if (length != _request.Length) throw new ReasonIOException(ReasonCode.WrongSize, length, _request.Length);
    }

    /// <summary>Lo deja listo (<see cref="Seal"/>) y renombra al nombre final.</summary>
    public ValueTask CompleteAsync(CancellationToken cancellationToken)
    {
        Seal();
        File.Move(_partial, _destination, overwrite: true);
        return ValueTask.CompletedTask;
    }

    /// <summary>Cierra y borra el parcial. Devuelve si se pudo borrar. Nunca lanza.</summary>
    public ValueTask<bool> AbortAsync()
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
            return ValueTask.FromResult(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // El dispositivo pudo desaparecer: el .xpart nunca se confunde con un fichero completo
            // y se borra cuando vuelva.
            return ValueTask.FromResult(false);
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

/// <summary>
/// Un fichero pequeño ya copiado entero a su parcial (<see cref="FileSystemTargetDriver.CopyPart"/>):
/// completar es comprobar el tamaño, poner la fecha donde el sistema no la copia y renombrar.
/// </summary>
internal sealed class FileSystemCopy(string relative, string partial, string destination, TargetPartRequest request) : ITargetPart
{
    public string Path { get; } = relative;

    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, long offset, CancellationToken cancellationToken) =>
        throw new NotSupportedException();   // ya está copiado entero

    public ValueTask CompleteAsync(CancellationToken cancellationToken)
    {
        if (request.Verify == VerifyMode.Size)
        {
            var length = new FileInfo(partial).Length;
            if (length != request.Length) throw new ReasonIOException(ReasonCode.WrongSize, length, request.Length);
        }
        // CopyFileEx ya deja la fecha del origen; fuera de Windows, no siempre.
        if (!OperatingSystem.IsWindows()) File.SetLastWriteTimeUtc(partial, request.LastWriteUtc);
        File.Move(partial, destination, overwrite: true);
        return ValueTask.CompletedTask;
    }

    public ValueTask<bool> AbortAsync()
    {
        try
        {
            File.Delete(partial);
            return ValueTask.FromResult(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // El dispositivo pudo desaparecer: el .xpart nunca se confunde con un fichero completo.
            return ValueTask.FromResult(false);
        }
    }
}
