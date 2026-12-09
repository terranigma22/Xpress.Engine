using System.Text;
using Xpress.Engine.Copy;
using Xpress.Engine.Devices.Platforms.Mtp;

namespace Xpress.Engine.Devices;

/// <summary>
/// Un almacenamiento de un teléfono por MTP como destino (<see cref="ITargetDriver"/>). Escribe cada
/// fichero a trozos en su <c>.xpart</c> con el tamaño declarado, lo confirma, comprueba su tamaño y
/// solo entonces lo renombra a su nombre final. Cancelar descarta la subida y borra lo que quede.
/// <para>
/// Se pide con <see cref="MtpDeviceProvider.DriverFor"/>. Si el teléfono no sale en la lista (cable
/// quitado, bloqueado o en «Solo cargar»), <see cref="RootExists"/> es false y el destino pasa a
/// desconectado sin gastar reintentos.
/// </para>
/// </summary>
public sealed class MtpTargetDriver : ITargetDriver
{
    private const string MarkerName = ".xpress-session";
    private const string PartSuffix = ".xpart";

    private readonly MtpPhone _phone;
    private readonly Func<MtpLocation?> _locate;

    internal MtpTargetDriver(string root, MtpPhone phone, Func<MtpLocation?> locate)
    {
        Root = root;
        _phone = phone;
        _locate = locate;
    }

    /// <summary><c>mtp://&lt;serie&gt;/&lt;almacenamiento&gt;/</c>: la clave del destino, nunca una carpeta.</summary>
    public string Root { get; }

    /// <summary>A trozos, en orden, con parcial y renombrado. No guarda la fecha en todos los teléfonos.</summary>
    public TargetDriverCapabilities Capabilities { get; } = new()
    {
        WritesInChunks = true,
        WritesAtOffset = false,
        Renames = true,
        SetsDate = false,
        Unbuffered = false,
        FileSystem = false,
    };

    /// <summary>Lo que espera una sonda (la marca, qué hay) a que termine el fichero en curso. Por defecto, 30 s.</summary>
    public TimeSpan ProbeWait { get; init; } = TimeSpan.FromSeconds(30);

    // La lista de teléfonos se lee en segundo plano: preguntar aquí nunca espera al teléfono.
    // Tras un error, además, se comprueba en el momento que se puede abrir (MtpPhone.Present).
    public bool RootExists() => _locate() is { } where && !_phone.Hung && _phone.Present(where.PnpId, TimeSpan.FromSeconds(1));

    public bool Responds() => RootExists();

    public long? FreeSpace() => _locate()?.Free;

    public IReadOnlyList<TargetFileStat?> Stat(IReadOnlyList<string> paths)
    {
        var where = Need();
        var result = new TargetFileStat?[paths.Count];
        using var lease = _phone.Enter(where.PnpId, ProbeWait);
        foreach (var group in Enumerable.Range(0, paths.Count).GroupBy(i => Split(paths[i]).Folder))
        {
            var folder = lease.Folder(where.StorageId, group.Key, create: false);
            if (folder is null) continue;   // la carpeta no está: ninguno de sus ficheros
            var entries = lease.List(folder);
            foreach (var i in group)
                if (entries.TryGetValue(Split(paths[i]).Name, out var entry) && !entry.IsFolder)
                    result[i] = new TargetFileStat(entry.Length, entry.LastWriteUtc ?? DateTime.MinValue);
        }
        return result;
    }

    public ITargetPart OpenPart(TargetPartRequest request, Action<string>? abandoned = null)
    {
        var where = Need();
        // Espera lo que haga falta: el teléfono puede estar subiendo un fichero grande a otro almacenamiento.
        var lease = _phone.Enter(where.PnpId, Timeout.InfiniteTimeSpan);
        try
        {
            var (folderPath, name) = Split(request.Path);
            var folder = lease.Folder(where.StorageId, folderPath, create: true)!;
            var partName = name + PartSuffix;
            // El parcial de un intento anterior se reemplaza.
            if (lease.List(folder).TryGetValue(partName, out var old)) lease.Run(s => s.Delete(old.Id));
            lease.Forget(folder);
            var upload = lease.Run(s => s.CreateFile(folder, partName, request.Length, request.LastWriteUtc));
            return new Part(lease, upload, request, folder, folderPath, name);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    public bool DeletePart(string path)
    {
        var where = _locate();
        if (where is null || !RootExists()) return false;
        try
        {
            using var lease = _phone.Enter(where.PnpId, ProbeWait);
            var (folderPath, name) = Split(path);
            var folder = lease.Folder(where.StorageId, folderPath, create: false);
            if (folder is null || !lease.List(folder).TryGetValue(name, out var entry)) return true;
            lease.Run(s => s.Delete(entry.Id));
            lease.Forget(folder);
            return true;
        }
        catch (Exception e) when (IsDeviceError(e))
        {
            return false;   // se volverá a intentar cuando vuelva
        }
    }

    public Guid? ReadMarker()
    {
        var where = _locate();
        if (where is null || !RootExists()) return null;
        try
        {
            using var lease = _phone.Enter(where.PnpId, ProbeWait);
            if (!lease.List(where.StorageId).TryGetValue(MarkerName, out var entry) || entry.IsFolder) return null;
            var bytes = lease.Run(s => s.Read(entry.Id, 256));
            return Guid.TryParse(Encoding.UTF8.GetString(bytes).Trim(), out var id) ? id : null;
        }
        catch (Exception e) when (IsDeviceError(e))
        {
            return null;   // sin marca legible
        }
    }

    public void WriteMarker(Guid sessionId)
    {
        var where = Need();
        using var lease = _phone.Enter(where.PnpId, ProbeWait);
        var root = where.StorageId;
        if (lease.List(root).TryGetValue(MarkerName, out var old)) lease.Run(s => s.Delete(old.Id));
        lease.Forget(root);
        var data = Encoding.UTF8.GetBytes(sessionId.ToString("D"));
        lease.Run(s =>
        {
            using var upload = s.CreateFile(root, MarkerName, data.Length, DateTime.UtcNow);
            upload.Write(data);
            upload.Commit();
        });
    }

    public void DeleteMarker()
    {
        var where = Need();
        using var lease = _phone.Enter(where.PnpId, ProbeWait);
        if (!lease.List(where.StorageId).TryGetValue(MarkerName, out var old)) return;
        lease.Run(s => s.Delete(old.Id));
        lease.Forget(where.StorageId);
    }

    private MtpLocation Need() =>
        _locate() is { } where && !_phone.Hung && _phone.Present(where.PnpId, ProbeWait) ? where : throw EngineErrors.Reason(ReasonCode.TargetUnavailable, Root);

    /// <summary>«a/b/c.mp4» → («a/b», «c.mp4»).</summary>
    private static (string Folder, string Name) Split(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? ("", path) : (path[..slash], path[(slash + 1)..]);
    }

    private static bool IsDeviceError(Exception e) =>
        e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidOperationException;

    /// <summary>Una subida abierta: tiene el teléfono cogido hasta que se completa o se aborta.</summary>
    private sealed class Part(MtpPhone.Lease lease, IMtpUpload upload, TargetPartRequest request, string folder, string folderPath, string name) : ITargetPart
    {
        private long _written;
        private bool _committed;
        private bool _uploadOpen = true;

        public string Path => (folderPath.Length == 0 ? name : folderPath + "/" + name) + PartSuffix;

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, long offset, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_uploadOpen) throw new InvalidOperationException("MTP: la subida ya está cerrada.");
            // MTP solo escribe a continuación: el engine nunca deja huecos.
            if (offset != _written) throw new InvalidOperationException($"MTP: escritura en {offset} tras {_written} bytes.");
            if (_written + data.Length > request.Length) throw EngineErrors.Reason(ReasonCode.WrongSize, _written + data.Length, request.Length);
            var slice = upload.OptimalBufferSize > 0 ? upload.OptimalBufferSize : data.Length;
            for (var done = 0; done < data.Length; done += slice)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var piece = data.Slice(done, Math.Min(slice, data.Length - done));
                lease.Once(_ => upload.Write(piece.Span));
            }
            _written += data.Length;
            return ValueTask.CompletedTask;
        }

        public ValueTask CompleteAsync(CancellationToken cancellationToken)
        {
            try
            {
                if (_written != request.Length)
                {
                    // MTP no confirma un objeto incompleto: se descarta.
                    lease.Once(_ => upload.Revert());
                    throw EngineErrors.Reason(ReasonCode.WrongSize, _written, request.Length);
                }
                lease.Once(_ => upload.Commit());
                _committed = true;
                CloseUpload();
                lease.Forget(folder);
                var entries = lease.List(folder);
                if (!entries.TryGetValue(name + PartSuffix, out var part))
                    throw new IOException($"MTP: el teléfono no guardó «{name}{PartSuffix}».");
                // Verify.Size: el tamaño que dice el teléfono del objeto ya confirmado.
                if (request.Verify == VerifyMode.Size && part.Length != request.Length)
                {
                    lease.Run(s => s.Delete(part.Id));
                    lease.Forget(folder);
                    throw EngineErrors.Reason(ReasonCode.WrongSize, part.Length, request.Length);
                }
                // MTP no reemplaza al renombrar: se quita el de antes justo antes.
                if (entries.TryGetValue(name, out var previous) && !previous.IsFolder) lease.Run(s => s.Delete(previous.Id));
                lease.Run(s => s.Rename(part.Id, name));
                lease.Forget(folder);
                return ValueTask.CompletedTask;
            }
            finally
            {
                CloseUpload();
                lease.Dispose();
            }
        }

        public ValueTask<bool> AbortAsync()
        {
            try
            {
                if (!_committed && _uploadOpen) lease.Once(_ => upload.Revert());   // el teléfono descarta el objeto
                CloseUpload();
                // Hay teléfonos que dejan algo pese a Revert, o ya se confirmó: se borra.
                lease.Forget(folder);
                if (lease.List(folder).TryGetValue(name + PartSuffix, out var left)) lease.Run(s => s.Delete(left.Id));
                lease.Forget(folder);
                return ValueTask.FromResult(true);
            }
            catch (Exception e) when (IsDeviceError(e))
            {
                return ValueTask.FromResult(false);   // el engine lo borra cuando vuelva
            }
            finally
            {
                CloseUpload();
                lease.Dispose();
            }
        }

        private void CloseUpload()
        {
            if (!_uploadOpen) return;
            _uploadOpen = false;
            upload.Dispose();
        }
    }
}

/// <summary>Dónde está ahora un almacenamiento: el teléfono (PnP), el id del almacenamiento y su espacio libre.</summary>
internal sealed record MtpLocation(string PnpId, string StorageId, long Free);
