using Xpress.Engine.Devices.Platforms.Mtp;

namespace Xpress.Engine.Devices.Tests;

/// <summary>
/// Un teléfono por MTP de mentira a nivel de WPD, en memoria, que se porta como uno de verdad:
/// <list type="bullet">
/// <item>una subida declara su tamaño y recibe los datos en orden; el objeto solo aparece al
/// confirmarla con todo lo declarado; <c>Revert</c> lo descarta;</item>
/// <item>renombrar le cambia el id al objeto;</item>
/// <item>una operación a la vez: dos llamadas a la vez es un error del driver;</item>
/// <item>se puede quitar el cable (lo que se subía queda a medias en el teléfono) o colgar (la
/// escritura no vuelve hasta <c>Cancel</c>);</item>
/// <item>no guarda la fecha del origen.</item>
/// </list>
/// </summary>
internal sealed class FakeMtpPhone : IWpd, IMtpConnector
{
    public const string PnpId = @"\\?\usb#vid_04e8&pid_6860#r58n123";
    public const string StorageId = "s10001";
    public const string Root = "mtp://R58N123/%7Bstorage-int%7D/";

    private readonly Lock _sync = new();
    private readonly Dictionary<string, Obj> _objects = new(StringComparer.Ordinal);
    private int _nextId = 1;
    private int _inCall;
    private volatile bool _plugged = true;
    private ManualResetEventSlim? _hang;

    public FakeMtpPhone() => _objects[StorageId] = new Obj(StorageId, "", "Interno", true, []);

    /// <summary>Errores del driver contra las reglas de MTP.</summary>
    public List<string> Violations { get; } = [];

    public int Reverts { get; private set; }

    /// <summary>Veces que se le preguntó por sus datos (la lista) mientras subía un fichero.</summary>
    public int ReadsWhileBusy { get; private set; }

    /// <summary>Cuántas veces más contestará «ocupado» al renombrar (otro programa usándolo).</summary>
    public int BusyRenames { get; set; }

    /// <summary>El «ocupado» de WPD (ERROR_BUSY).</summary>
    public static IOException Busy() => new("Ya se está usando el recurso solicitado. (0x800700AA)", unchecked((int)0x800700AA));
    public int IdChanges { get; private set; }

    /// <summary>Antes de cada escritura (ruta del objeto, bytes ya escritos): para cortar en un momento exacto.</summary>
    public Action<string, long>? BeforeWrite { get; set; }

    /// <summary>Los ficheros completos (sin la marca), por ruta.</summary>
    public Dictionary<string, byte[]> Files
    {
        get
        {
            lock (_sync)
                return _objects.Values.Where(o => !o.IsFolder && o.Name != ".xpress-session" && o.Committed)
                    .ToDictionary(PathOf, o => o.Data.ToArray(), StringComparer.OrdinalIgnoreCase);
        }
    }

    public bool HasMarker
    {
        get { lock (_sync) return _objects.Values.Any(o => o.Name == ".xpress-session" && o.Parent == StorageId); }
    }

    /// <summary>Pone un fichero ya existente en el teléfono.</summary>
    public void Put(string path, byte[] data)
    {
        lock (_sync)
        {
            var parent = StorageId;
            var parts = path.Split('/');
            foreach (var folder in parts[..^1])
                parent = _objects.Values.FirstOrDefault(o => o.Parent == parent && o.Name == folder)?.Id
                    ?? Add(parent, folder, true, []).Id;
            Add(parent, parts[^1], false, data);
        }
    }

    public void Unplug()
    {
        lock (_sync)
        {
            _plugged = false;
            // Lo que se estaba subiendo se queda a medias (hay teléfonos así).
            foreach (var o in _objects.Values.Where(o => o.Upload is not null)) { o.Committed = true; o.Upload = null; }
        }
    }

    public void Plug() => _plugged = true;

    public void Hang()
    {
        lock (_sync) _hang = new ManualResetEventSlim();
    }

    // ───────── IWpd: la lista ─────────

    IReadOnlyList<string> IWpd.Devices() => _plugged ? [PnpId] : [];

    WpdDevice IWpd.Read(string pnpId)
    {
        // Como el Redmi: abrirlo mientras sube un fichero contesta «ocupado».
        lock (_sync)
            if (_objects.Values.Any(o => o.Upload is not null) || _inCall > 0)
            {
                ReadsWhileBusy++;
                throw Busy();
            }
        return new("MTP: 1.00", "R58N123", "samsung", "SM-G991B", "Galaxy S21",
            [new WpdStorage(StorageId, "{storage-int}", "Interno", null, 1L << 40, 1L << 39)]);
    }

    // ───────── IMtpConnector ─────────

    public IMtpSession Open(string pnpId)
    {
        if (!_plugged) throw new IOException("WPD: el dispositivo no está conectado.");
        return new Session(this);
    }

    private Obj Add(string parent, string name, bool folder, byte[] data)
    {
        var o = new Obj("o" + _nextId++, parent, name, folder, data) { Committed = true };
        _objects[o.Id] = o;
        return o;
    }

    private string PathOf(Obj o)
    {
        var parts = new List<string>();
        for (var x = o; x.Id != StorageId; x = _objects[x.Parent]) parts.Insert(0, x.Name);
        return string.Join('/', parts);
    }

    private sealed class Obj(string id, string parent, string name, bool folder, byte[] data)
    {
        public string Id { get; set; } = id;
        public string Parent { get; } = parent;
        public string Name { get; set; } = name;
        public bool IsFolder { get; } = folder;
        public MemoryStream Data { get; } = CopyOf(data);
        public bool Committed { get; set; }
        public Upload? Upload { get; set; }

        private static MemoryStream CopyOf(byte[] bytes)
        {
            var copy = new MemoryStream();
            copy.Write(bytes);
            return copy;
        }
    }

    private sealed class Session(FakeMtpPhone phone) : IMtpSession
    {
        private bool _closed;

        public IReadOnlyList<MtpEntry> Children(string parentId) => Call(() =>
            (IReadOnlyList<MtpEntry>)phone._objects.Values.Where(o => o.Parent == parentId && o.Committed)
                .Select(o => new MtpEntry(o.Id, o.Name, o.IsFolder, o.IsFolder ? 0 : o.Data.Length, DateTime.UtcNow)).ToList());

        public string CreateFolder(string parentId, string name) => Call(() => phone.Add(parentId, name, true, []).Id);

        public IMtpUpload CreateFile(string parentId, string name, long length, DateTime lastWriteUtc) => Call(() =>
        {
            if (phone._objects.Values.Any(o => o.Upload is not null)) phone.Violations.Add($"Dos subidas a la vez: {name}");
            var o = new Obj("o" + phone._nextId++, parentId, name, false, []);
            var upload = new Upload(phone, o, length);
            o.Upload = upload;
            phone._objects[o.Id] = o;
            return (IMtpUpload)upload;
        });

        public void Rename(string objectId, string name) => Call(() =>
        {
            if (phone.BusyRenames > 0)
            {
                phone.BusyRenames--;
                throw Busy();
            }
            var o = phone._objects[objectId];
            phone._objects.Remove(objectId);
            o.Name = name;
            o.Id = "o" + phone._nextId++;   // el teléfono le da otro id
            phone._objects[o.Id] = o;
            phone.IdChanges++;
            return true;
        });

        public void Delete(string objectId) => Call(() =>
        {
            if (!phone._objects.Remove(objectId)) throw new IOException($"WPD: no existe {objectId}.");
            return true;
        });

        public byte[] Read(string objectId, int max) => Call(() => phone._objects[objectId].Data.ToArray().Take(max).ToArray());

        public void Cancel()
        {
            ManualResetEventSlim? hang;
            lock (phone._sync) { hang = phone._hang; phone._hang = null; }
            hang?.Set();
        }

        public void Dispose() => _closed = true;

        private T Call<T>(Func<T> operation)
        {
            if (Interlocked.Increment(ref phone._inCall) > 1) lock (phone._sync) phone.Violations.Add("Dos operaciones a la vez");
            try
            {
                lock (phone._sync)
                {
                    if (_closed) throw new InvalidOperationException("WPD: sesión cerrada.");
                    if (!phone._plugged) throw new IOException("WPD: el dispositivo no está conectado.");
                    return operation();
                }
            }
            finally { Interlocked.Decrement(ref phone._inCall); }
        }
    }

    private sealed class Upload(FakeMtpPhone phone, Obj obj, long declared) : IMtpUpload
    {
        public int OptimalBufferSize => 48 * 1024;

        public void Write(ReadOnlySpan<byte> data)
        {
            phone.BeforeWrite?.Invoke(obj.Name, obj.Data.Length);
            ManualResetEventSlim? hang;
            lock (phone._sync) hang = phone._hang;
            if (hang is not null)
            {
                hang.Wait(TimeSpan.FromSeconds(30));   // colgado hasta que se cancela
                throw new IOException("WPD: operación cancelada.");   // como E_ABORT de WPD
            }
            lock (phone._sync)
            {
                if (!phone._plugged || obj.Upload != this) throw new IOException("WPD: el dispositivo no está conectado.");
                if (obj.Data.Length + data.Length > declared) phone.Violations.Add($"Más datos de los declarados en {obj.Name}");
                obj.Data.Write(data);
            }
        }

        public void Commit()
        {
            lock (phone._sync)
            {
                if (!phone._plugged) throw new IOException("WPD: el dispositivo no está conectado.");
                if (obj.Data.Length != declared) throw new IOException("WPD: tamaño distinto del declarado.");
                obj.Committed = true;
                obj.Upload = null;
            }
        }

        public void Revert()
        {
            lock (phone._sync)
            {
                if (!phone._plugged) throw new IOException("WPD: el dispositivo no está conectado.");
                phone.Reverts++;
                phone._objects.Remove(obj.Id);
                obj.Upload = null;
            }
        }

        public void Dispose() { }
    }
}
