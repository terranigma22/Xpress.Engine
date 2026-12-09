namespace Xpress.Engine.Devices.Platforms.Mtp;

/// <summary>
/// Un teléfono, es decir, un cable: su conexión abierta y el candado que hace que nunca haya dos
/// operaciones a la vez (MTP solo sabe hacer una). Lo comparten sus almacenamientos (interno y
/// tarjeta SD son dos destinos, pero un solo teléfono).
/// <para>
/// Una subida tiene el candado desde que se abre hasta que se confirma o se descarta: lo demás
/// (mirar qué hay, la marca) espera a que termine el fichero en curso, nunca lo corta.
/// </para>
/// <para>
/// Ante cualquier error la conexión se cierra y se vuelve a abrir en la siguiente operación, con
/// los ids olvidados: después de un error no se sabe en qué estado quedó. Si una operación no
/// vuelve en <see cref="Watchdog"/>, se cancela (<c>IPortableDevice.Cancel</c>) y el teléfono se da
/// por desconectado un momento (<see cref="Hung"/>), así el engine no gasta reintentos.
/// </para>
/// <para>
/// Tras un error se mira en el momento si el teléfono sigue ahí (se vuelve a abrir). Si no, «no está»
/// (<see cref="Present"/>) hasta que se pueda abrir otra vez: la lista de teléfonos tarda en
/// enterarse y, mientras, el engine gastaría reintentos por un cable quitado.
/// </para>
/// </summary>
internal sealed class MtpPhone(IMtpConnector connector)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _sync = new();
    private IMtpSession? _session;
    private string? _pnpId;
    private long _hungUntilTicks;
    private volatile bool _gone;

    // Solo con el candado: ids de carpetas por ruta y lo que hay en cada carpeta ya mirada.
    private readonly Dictionary<string, string> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, MtpEntry>> _listings = new(StringComparer.Ordinal);

    /// <summary>Lo que puede tardar una operación antes de darla por colgada. Por defecto, 60 s.</summary>
    public TimeSpan Watchdog { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Tras colgarse, cuánto se da por desconectado. Por defecto, 10 s.</summary>
    public TimeSpan HungPause { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>¿Se colgó hace poco? Entonces «no está».</summary>
    public bool Hung => DateTime.UtcNow.Ticks < Interlocked.Read(ref _hungUntilTicks);

    /// <summary>El último error al cancelar una operación colgada (para el diagnóstico).</summary>
    public Exception? LastCancelError { get; private set; }

    /// <summary>Coge el teléfono, esperando a que termine lo que esté haciendo.</summary>
    public async ValueTask<Lease> EnterAsync(string pnpId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Lease(this, pnpId);
    }

    /// <summary>Lo mismo, sin esperar más de <paramref name="timeout"/> (las sondas).</summary>
    public Lease Enter(string pnpId, TimeSpan timeout)
    {
        if (!_gate.Wait(timeout)) throw new IOException("MTP: el teléfono está ocupado.");
        return new Lease(this, pnpId);
    }

    /// <summary>«Ocupado» de WPD (ERROR_BUSY, 0x800700AA): otro está usando el teléfono ahora.</summary>
    internal static bool IsBusy(Exception e) => e.HResult == unchecked((int)0x800700AA) || e.InnerException is { } inner && IsBusy(inner);

    private const int BusyAttempts = 5;
    private static readonly TimeSpan BusyPause = TimeSpan.FromMilliseconds(250);

    /// <summary>Lo coge solo si está libre ahora mismo; si no, null (está copiando).</summary>
    public Lease? TryEnter(string pnpId) => _gate.Wait(0) ? new Lease(this, pnpId) : null;

    /// <summary>El teléfono cogido: solo quien lo tiene habla con él, y lo suelta una vez.</summary>
    public sealed class Lease : IDisposable
    {
        private readonly MtpPhone _phone;
        private readonly string _pnpId;
        private int _released;

        internal Lease(MtpPhone phone, string pnpId)
        {
            _phone = phone;
            _pnpId = pnpId;
        }

        /// <summary>
        /// Hace una operación que se puede repetir (mirar, crear carpeta, abrir subida, renombrar,
        /// borrar, leer). Si el teléfono contesta «ocupado» (otro programa lo está usando), espera un
        /// poco y la repite unas veces antes de darla por fallida.
        /// </summary>
        public T Run<T>(Func<IMtpSession, T> operation)
        {
            for (var attempt = 1; ; attempt++)
            {
                try { return Once(operation); }
                catch (Exception e) when (IsBusy(e) && attempt < BusyAttempts)
                {
                    Thread.Sleep(BusyPause * attempt);   // breve: el otro suelta el teléfono enseguida
                }
            }
        }

        public void Run(Action<IMtpSession> operation) => Run(s => { operation(s); return true; });

        /// <summary>
        /// Hace una operación una sola vez, con plazo: las de una subida en curso (escribir, confirmar,
        /// descartar), que no se pueden repetir. Si falla, la conexión se cierra y se reabre la próxima vez.
        /// </summary>
        public T Once<T>(Func<IMtpSession, T> operation)
        {
            var session = _phone.Session(_pnpId);
            using var watch = new Timer(_ => _phone.OnHang(session), null, _phone.Watchdog, Timeout.InfiniteTimeSpan);
            try { return operation(session); }
            catch (Exception e) when (IsBusy(e))
            {
                throw;   // ocupado no es un fallo de la conexión: se queda abierta
            }
            catch (OperationCanceledException e)
            {
                // Cancel (teléfono colgado) no es cancelar la copia: es un fallo del teléfono.
                _phone.Drop();
                _phone.CheckStillThere(_pnpId);
                throw new IOException("MTP: el teléfono no respondió y se canceló la operación.", e);
            }
            catch
            {
                _phone.Drop();
                _phone.CheckStillThere(_pnpId);
                throw;
            }
        }

        public void Once(Action<IMtpSession> operation) => Once(s => { operation(s); return true; });

        /// <summary>Lo que hay en una carpeta, por nombre (de la caché si ya se miró).</summary>
        public Dictionary<string, MtpEntry> List(string folderId)
        {
            if (_phone._listings.TryGetValue(folderId, out var known)) return known;
            var entries = Run(s => s.Children(folderId));
            var byName = new Dictionary<string, MtpEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries) byName.TryAdd(entry.Name, entry);
            _phone._listings[folderId] = byName;
            return byName;
        }

        /// <summary>La carpeta ya cambió (se subió, borró o renombró algo): se volverá a mirar.</summary>
        public void Forget(string folderId) => _phone._listings.Remove(folderId);

        /// <summary>
        /// El id de una carpeta (ruta relativa con «/», vacía para la raíz del almacenamiento), o null si
        /// no está. Con <paramref name="create"/>, crea las que falten; la raíz nunca.
        /// </summary>
        public string? Folder(string storageId, string path, bool create)
        {
            if (path.Length == 0) return storageId;
            var key = storageId + "/" + path;
            if (_phone._folders.TryGetValue(key, out var cached)) return cached;
            var current = storageId;
            var walked = "";
            foreach (var part in path.Split('/'))
            {
                walked = walked.Length == 0 ? part : walked + "/" + part;
                var walkedKey = storageId + "/" + walked;
                if (_phone._folders.TryGetValue(walkedKey, out var id)) { current = id; continue; }
                var entries = List(current);
                if (entries.TryGetValue(part, out var entry))
                {
                    if (!entry.IsFolder) throw new IOException($"MTP: «{walked}» es un fichero, no una carpeta.");
                    id = entry.Id;
                }
                else if (!create) return null;
                else
                {
                    var parent = current;
                    id = Run(s => s.CreateFolder(parent, part));
                    Forget(parent);
                }
                _phone._folders[walkedKey] = id;
                current = id;
            }
            return current;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) _phone._gate.Release();
        }
    }

    /// <summary>
    /// ¿Está? Solo pregunta al teléfono tras un error que lo dejó en duda: entonces intenta abrirlo,
    /// esperando como mucho <paramref name="wait"/> a que suelte lo que esté haciendo.
    /// </summary>
    public bool Present(string pnpId, TimeSpan wait)
    {
        if (!_gone) return true;
        if (!_gate.Wait(wait)) return false;
        try
        {
            Drop();
            CheckStillThere(pnpId);
            return !_gone;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Con el candado cogido: vuelve a abrir el teléfono; si no se puede, no está.</summary>
    private void CheckStillThere(string pnpId)
    {
        try
        {
            Session(pnpId);
            _gone = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            _gone = true;
        }
    }

    private IMtpSession Session(string pnpId)
    {
        // Mismo teléfono en otro puerto (u otra conexión): se abre de nuevo.
        if (_session is not null && !string.Equals(_pnpId, pnpId, StringComparison.OrdinalIgnoreCase)) Drop();
        if (_session is { } open) return open;
        var session = connector.Open(pnpId);
        lock (_sync) _session = session;
        _pnpId = pnpId;
        return session;
    }

    /// <summary>Cierra la conexión y olvida los ids (solo con el candado cogido).</summary>
    private void Drop()
    {
        IMtpSession? session;
        lock (_sync)
        {
            session = _session;
            _session = null;
        }
        _pnpId = null;
        _folders.Clear();
        _listings.Clear();
        if (session is null) return;
        // Si ya no está, cerrar lanza: da igual, queda cerrada.
        try { session.Dispose(); }
        catch (Exception e) when (e is IOException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            LastCancelError = e;
        }
    }

    /// <summary>Una operación no vuelve: se suelta y el teléfono pasa a «no está» un momento.</summary>
    private void OnHang(IMtpSession session)
    {
        Interlocked.Exchange(ref _hungUntilTicks, (DateTime.UtcNow + HungPause).Ticks);
        try { session.Cancel(); }
        catch (Exception e)   // desde un temporizador: nunca puede escapar
        {
            LastCancelError = e;
        }
    }
}
