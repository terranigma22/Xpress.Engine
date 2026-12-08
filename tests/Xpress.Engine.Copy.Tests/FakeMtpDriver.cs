namespace Xpress.Engine.Copy.Tests;

/// <summary>
/// Un teléfono por MTP de mentira, en memoria, que se porta como uno de verdad:
/// <list type="bullet">
/// <item>el tamaño se declara al abrir y los datos llegan solo en orden, a continuación de lo escrito
/// (sin escribir en una posición) y sin pasar de lo declarado;</item>
/// <item>el objeto solo aparece al confirmarlo (<c>Commit</c>) con todo lo declarado; cancelar hace
/// <c>Revert</c> y el objeto desaparece;</item>
/// <item>renombrar cambia el id del objeto (el driver lo vuelve a buscar);</item>
/// <item>una sola operación a la vez: dos subidas abiertas a la vez es un error del engine;</item>
/// <item>se puede quitar el cable a mitad (lo que se estaba subiendo queda como <c>.xpart</c> a medias)
/// o colgar (nada vuelve hasta que se cancela, como <c>IPortableDevice.Cancel</c>);</item>
/// <item>no guarda la fecha del origen: pone la de su reloj.</item>
/// </list>
/// Su raíz es una ruta que no existe en el disco: si el engine la abriera por su cuenta, no vería nada.
/// </summary>
internal sealed class FakeMtpDriver : ITargetDriver
{
    private const string MarkerName = ".xpress-session";

    private readonly Lock _sync = new();
    private readonly Dictionary<string, MtpObject> _objects = new(StringComparer.OrdinalIgnoreCase);
    private readonly long _capacity;
    private int _nextId = 1;
    private Upload? _open;
    private TaskCompletionSource _unhung = Done();
    private volatile bool _plugged = true;
    private volatile bool _hung;

    public FakeMtpDriver(long capacity = 1L << 40)
    {
        _capacity = capacity;
        Root = Path.Combine(Path.GetTempPath(), "xpress-mtp-" + Guid.NewGuid().ToString("N")[..8]);
    }

    public string Root { get; }

    public TargetDriverCapabilities Capabilities { get; private set; } = new()
    {
        WritesInChunks = true,
        WritesAtOffset = false,
        Renames = true,
        SetsDate = false,
        Unbuffered = false,
        FileSystem = false,
    };

    /// <summary>Otro teléfono con otras capacidades (uno que no sabe renombrar, por ejemplo).</summary>
    public FakeMtpDriver With(Func<TargetDriverCapabilities, TargetDriverCapabilities> change)
    {
        Capabilities = change(Capabilities);
        return this;
    }

    // ───────── lo que miran las pruebas ─────────

    /// <summary>Errores del engine contra las reglas de MTP (escribir fuera de orden, dos subidas a la vez…).</summary>
    public List<string> Violations { get; } = [];

    /// <summary>Cuántas veces cambió el id de un objeto al renombrarlo.</summary>
    public int IdChanges { get; private set; }

    /// <summary>Cuántas subidas se descartaron con <c>Revert</c>.</summary>
    public int Reverts { get; private set; }

    /// <summary>Se llama al empezar cada escritura (ruta del parcial, bytes ya escritos): para cortar en un momento exacto.</summary>
    public Action<string, long>? BeforeWrite { get; set; }

    /// <summary>Los ficheros completos del teléfono, sin la marca: ruta → contenido.</summary>
    public IReadOnlyDictionary<string, byte[]> Files
    {
        get
        {
            lock (_sync) return _objects.Where(o => o.Key != MarkerName).ToDictionary(o => o.Key, o => o.Value.Data, StringComparer.OrdinalIgnoreCase);
        }
    }

    public bool HasMarker
    {
        get { lock (_sync) return _objects.ContainsKey(MarkerName); }
    }

    /// <summary>Quita el cable: lo que se estaba subiendo falla y su parcial queda a medias en el teléfono.</summary>
    public void Unplug()
    {
        lock (_sync)
        {
            _plugged = false;
            if (_open is { } upload)
            {
                // Hay teléfonos que dejan el objeto a medias: por eso se escribe en .xpart.
                _objects[upload.Path] = new MtpObject(_nextId++, upload.Data.ToArray(), DateTime.UtcNow);
                upload.Lost = true;
                _open = null;
            }
        }
    }

    public void Plug() => _plugged = true;

    /// <summary>El teléfono deja de contestar: las escrituras no vuelven hasta que se cancelan.</summary>
    public void Hang()
    {
        lock (_sync)
        {
            _unhung = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _hung = true;
        }
    }

    public void Unhang()
    {
        TaskCompletionSource wake;
        lock (_sync)
        {
            _hung = false;
            wake = _unhung;
        }
        wake.TrySetResult();   // fuera del candado
    }

    // ───────── ITargetDriver ─────────

    /// <summary>Colgado, no contesta: la sonda espera (el engine la abandona por plazo).</summary>
    public bool RootExists()
    {
        Task wait;
        lock (_sync) wait = _hung ? _unhung.Task : Task.CompletedTask;
        wait.Wait(TimeSpan.FromSeconds(30));
        return _plugged && !_hung;
    }

    public bool Responds() => RootExists();

    public long? FreeSpace()
    {
        lock (_sync) return _capacity - _objects.Values.Sum(o => (long)o.Data.Length);
    }

    public IReadOnlyList<TargetFileStat?> Stat(IReadOnlyList<string> paths)
    {
        EnsurePlugged();
        lock (_sync)
            return [.. paths.Select(p => _objects.TryGetValue(Check(p), out var o) ? new TargetFileStat(o.Data.Length, o.Date) : (TargetFileStat?)null)];
    }

    public ITargetPart OpenPart(TargetPartRequest request, Action<string>? abandoned = null)
    {
        EnsurePlugged();
        var partial = Check(request.Path) + ".xpart";
        lock (_sync)
        {
            if (_open is not null) Violations.Add($"Dos subidas a la vez: {_open.Path} y {partial}");
            _objects.Remove(partial);   // el de un intento anterior se reemplaza
            var upload = new Upload(this, Check(request.Path), partial, request);
            _open = upload;
            return upload;
        }
    }

    public bool DeletePart(string path)
    {
        if (!RootExists()) return false;
        lock (_sync) _objects.Remove(Check(path));
        return true;
    }

    public Guid? ReadMarker()
    {
        if (!RootExists()) return null;
        lock (_sync)
            return _objects.TryGetValue(MarkerName, out var o) && Guid.TryParse(System.Text.Encoding.UTF8.GetString(o.Data), out var id) ? id : null;
    }

    public void WriteMarker(Guid sessionId)
    {
        EnsurePlugged();
        lock (_sync) _objects[MarkerName] = new MtpObject(_nextId++, System.Text.Encoding.UTF8.GetBytes(sessionId.ToString("D")), DateTime.UtcNow);
    }

    public void DeleteMarker()
    {
        EnsurePlugged();
        lock (_sync) _objects.Remove(MarkerName);
    }

    // ───────── por dentro ─────────

    private static TaskCompletionSource Done()
    {
        var done = new TaskCompletionSource();
        done.SetResult();
        return done;
    }

    private void EnsurePlugged()
    {
        if (!_plugged) throw new IOException("MTP: el dispositivo no está conectado.");
    }

    /// <summary>Las rutas llegan relativas y con «/»: nunca absolutas, con «\» ni con «..».</summary>
    private string Check(string path)
    {
        if (Path.IsPathRooted(path) || path.Contains('\\') || path.Split('/').Contains(".."))
            lock (_sync) Violations.Add($"Ruta no válida para el driver: {path}");
        return path;
    }

    private async Task WaitWhileHungAsync(CancellationToken ct)
    {
        Task wait;
        lock (_sync) wait = _hung ? _unhung.Task : Task.CompletedTask;
        // Colgado: no vuelve hasta que se cancela (o el teléfono contesta otra vez).
        await wait.WaitAsync(ct).ConfigureAwait(false);
    }

    private sealed record MtpObject(int Id, byte[] Data, DateTime Date);

    /// <summary>Una subida en curso: <c>SendObjectInfo</c> con el tamaño y después los datos, en orden.</summary>
    private sealed class Upload(FakeMtpDriver device, string final, string partial, TargetPartRequest request) : ITargetPart
    {
        public MemoryStream Data { get; } = new();
        public bool Lost { get; set; }
        private bool _closed;

        public string Path => partial;

        public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, long offset, CancellationToken cancellationToken)
        {
            device.BeforeWrite?.Invoke(partial, Data.Length);
            await device.WaitWhileHungAsync(cancellationToken).ConfigureAwait(false);
            await Task.Yield();   // como un cable: nunca termina en el mismo hilo
            lock (device._sync)
            {
                if (Lost || !device._plugged) throw new IOException("MTP: el dispositivo no está conectado.");
                if (_closed) { device.Violations.Add($"Escritura en una subida cerrada: {partial}"); return; }
                if (offset != Data.Length) device.Violations.Add($"Escritura fuera de orden en {partial}: {offset} tras {Data.Length}");
                if (Data.Length + data.Length > request.Length) device.Violations.Add($"Más datos de los declarados en {partial}");
                Data.Write(data.Span);
            }
        }

        public async ValueTask CompleteAsync(CancellationToken cancellationToken)
        {
            await device.WaitWhileHungAsync(cancellationToken).ConfigureAwait(false);
            lock (device._sync)
            {
                if (Lost || !device._plugged) throw new IOException("MTP: el dispositivo no está conectado.");
                Close();
                if (Data.Length != request.Length)
                {
                    // MTP no confirma un objeto incompleto: se descarta.
                    device.Reverts++;
                    throw EngineErrors.Reason(ReasonCode.WrongSize, Data.Length, request.Length);
                }
                // Commit: el objeto aparece como .xpart, con la fecha del teléfono (o la del origen, si la guarda).
                var id = device._nextId++;
                var date = device.Capabilities.SetsDate ? request.LastWriteUtc : DateTime.UtcNow;
                device._objects[partial] = new MtpObject(id, Data.ToArray(), date);
                // Verify.Size: se lee el tamaño del objeto.
                if (request.Verify == VerifyMode.Size && device._objects[partial].Data.Length != request.Length)
                    throw EngineErrors.Reason(ReasonCode.WrongSize, device._objects[partial].Data.Length, request.Length);
                // Renombrar: el teléfono le da otro id; el driver lo vuelve a buscar por su nombre.
                var renamed = device._objects[partial] with { Id = device._nextId++ };
                device._objects.Remove(partial);
                device._objects[final] = renamed;
                if (renamed.Id != id) device.IdChanges++;
            }
        }

        public ValueTask<bool> AbortAsync()
        {
            lock (device._sync)
            {
                if (Lost || !device._plugged) return ValueTask.FromResult(false);   // se borrará al volver
                if (!_closed) device.Reverts++;   // Revert: el teléfono descarta el objeto
                Close();
                device._objects.Remove(partial);
                return ValueTask.FromResult(true);
            }
        }

        private void Close()
        {
            _closed = true;
            if (ReferenceEquals(device._open, this)) device._open = null;
        }
    }
}
