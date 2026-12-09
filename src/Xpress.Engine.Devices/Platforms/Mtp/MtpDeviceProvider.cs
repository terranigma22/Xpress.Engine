using Xpress.Engine.Copy;
using Xpress.Engine.Devices.Platforms.Mtp;

namespace Xpress.Engine.Devices;

/// <summary>
/// Teléfonos y tabletas conectados por MTP (Windows, con WPD). Un <see cref="DeviceInfo"/> por
/// almacenamiento: tipo <see cref="DeviceKind.Phone"/>, raíz <c>mtp://&lt;serie&gt;/&lt;almacenamiento&gt;/</c>,
/// espacio e identidad (<c>mtp-serial</c>, <c>storage</c>, <c>pnp</c>).
/// <para>
/// La raíz no es una carpeta: como destino se usa con su driver (<see cref="DriverFor"/>). Un
/// teléfono bloqueado o en «Solo cargar» no tiene almacenamientos, así que no sale.
/// </para>
/// <para>
/// <see cref="List"/> nunca espera al teléfono: se pregunta en segundo plano y la lista da lo último
/// que se supo, como <see cref="NetworkShareProvider"/>.
/// </para>
/// </summary>
public sealed class MtpDeviceProvider : IDeviceProvider
{
    private readonly IWpd _wpd;
    private readonly IMtpConnector? _connector;
    private readonly Dictionary<string, MtpTargetDriver> _drivers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MtpPhone> _phones = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _sync = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private bool _running;
    private DateTime _nextUtc;
    private string? _listError;

    internal MtpDeviceProvider(IWpd wpd, IMtpConnector? connector = null)
    {
        _wpd = wpd;
        _connector = connector;
    }

    /// <summary>El de este sistema, o null si no hay (por ahora, solo Windows).</summary>
    public static MtpDeviceProvider? ForSystem() =>
        OperatingSystem.IsWindows() ? ForWindows() : null;

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static MtpDeviceProvider ForWindows()
    {
        var wpd = new WindowsWpd();
        return new MtpDeviceProvider(wpd, wpd);
    }

    /// <summary>
    /// El driver para usar como destino el almacenamiento de esa raíz (<c>mtp://…</c>), o null si la
    /// raíz no es de un teléfono. Siempre el mismo por raíz; los almacenamientos de un mismo teléfono
    /// comparten el cable (una operación a la vez). Vale aunque el teléfono no esté ahora: entonces
    /// el destino sale desconectado y se engancha al volver.
    /// </summary>
    public ITargetDriver? DriverFor(string root)
    {
        if (_connector is null || !root.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)) return null;
        var parts = root[Scheme.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        lock (_sync)
        {
            if (_drivers.TryGetValue(root, out var known)) return known;
            if (!_phones.TryGetValue(parts[0], out var phone))
                _phones[parts[0]] = phone = new MtpPhone(_connector) { Watchdog = Watchdog, HungPause = HungPause };
            var driver = new MtpTargetDriver(root, phone, () => Locate(root));
            _drivers[root] = driver;
            return driver;
        }
    }

    /// <summary>Dónde está ahora ese almacenamiento, según la última lista; null si no sale.</summary>
    internal MtpLocation? Locate(string root)
    {
        lock (_sync)
            foreach (var entry in _entries.Values)
                if (entry.Locations.TryGetValue(root, out var where)) return where;
        return null;
    }

    private const string Scheme = "mtp://";

    /// <summary>Lo que puede tardar una operación con el teléfono antes de darla por colgada y cancelarla. Por defecto, 60 s.</summary>
    public TimeSpan Watchdog { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Tras colgarse, cuánto se da el teléfono por desconectado. Por defecto, 10 s.</summary>
    public TimeSpan HungPause { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Cada cuánto se mira qué dispositivos hay conectados. Por defecto, 2 s.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Cada cuánto se vuelve a leer el espacio de un teléfono que ya se leyó. Por defecto, 15 s.</summary>
    public TimeSpan InfoInterval { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Cada cuánto se vuelve a mirar un teléfono sin almacenamientos (bloqueado o en «Solo cargar»)
    /// o que falló al leerse. Por defecto, 3 s.
    /// </summary>
    public TimeSpan RetryInterval { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// No se pudo leer un dispositivo (o la lista entera, con nombre «WPD»). Se avisa una vez por
    /// error distinto, no en cada vuelta. Se lanza desde el hilo de fondo, sin candados.
    /// </summary>
    public event Action<string, Exception>? ReadFailed;

    public IReadOnlyList<DeviceInfo> List()
    {
        lock (_sync)
        {
            var now = DateTime.UtcNow;
            if (!_running && now >= _nextUtc)
            {
                _running = true;
                // Sin esperarla: lo que se lea sale en la siguiente lista. Refresh nunca lanza.
                _ = Task.Run(() =>
                {
                    try { Refresh(); }
                    finally
                    {
                        lock (_sync) { _running = false; _nextUtc = DateTime.UtcNow + Interval; }
                    }
                });
            }
            return _entries.Values.SelectMany(e => e.Devices).ToList();
        }
    }

    /// <summary>
    /// Una vuelta completa, en el hilo que llama (los tests la usan directamente). Nunca dos a la vez:
    /// una lectura vieja que terminara tarde pisaría a una más nueva.
    /// </summary>
    internal void Refresh()
    {
        lock (_refreshing) RefreshOnce();
    }

    private readonly Lock _refreshing = new();

    private void RefreshOnce()
    {
        IReadOnlyList<string> ids;
        try { ids = _wpd.Devices(); }
        catch (Exception e)   // sin WPD no hay teléfonos; se avisa una vez y se sigue probando
        {
            Report("WPD", ref _listError, e);
            return;
        }
        _listError = null;

        var now = DateTime.UtcNow;
        List<string> due;
        lock (_sync)
        {
            foreach (var gone in _entries.Keys.Where(k => !ids.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList())
                _entries.Remove(gone);
            foreach (var id in ids)
                if (!_entries.ContainsKey(id)) _entries[id] = new Entry();
            due = ids.Where(id => now >= _entries[id].NextUtc).ToList();
        }

        foreach (var id in due)
        {
            // Un teléfono con driver se lee por su mismo candado: abrirlo mientras sube un fichero
            // le quita el turno (MTP hace una cosa a la vez: «ocupado», 0x800700AA). Si está
            // copiando, no se le pregunta: vale lo último que se supo.
            MtpPhone? phone;
            lock (_sync) phone = _entries.TryGetValue(id, out var known) && known.PhoneKey is { } key ? _phones.GetValueOrDefault(key) : null;
            MtpPhone.Lease? lease = null;
            if (phone is not null && (lease = phone.TryEnter(id)) is null)
            {
                lock (_sync) if (_entries.TryGetValue(id, out var busy)) busy.NextUtc = DateTime.UtcNow + RetryInterval;
                continue;
            }

            WpdDevice? read = null;
            Exception? error = null;
            try { read = _wpd.Read(id); }
            catch (Exception e)   // un teléfono que no responde no frena a los demás: se reintenta
            {
                error = e;
            }
            finally { lease?.Dispose(); }

            Entry? entry;
            lock (_sync)
            {
                if (!_entries.TryGetValue(id, out entry)) continue;   // se quitó mientras se leía
                // Un fallo al leer no es «se fue»: sigue en la lista de WPD, así que vale lo último
                // bueno. Solo una lectura buena sin almacenamientos (bloqueado, «Solo cargar») lo quita.
                if (read is not null)
                {
                    entry.Devices = Describe(id, read);
                    entry.Locations = Locations(id, read);
                    entry.PhoneKey ??= PhoneKey(id, read);
                }
                entry.NextUtc = DateTime.UtcNow + (error is not null || entry.Devices.Count == 0 ? RetryInterval : InfoInterval);
            }
            if (error is null) entry.Error = null;
            else Report(id, ref entry.Error, error);
        }
    }

    private void Report(string name, ref string? last, Exception e)
    {
        if (last == e.Message) return;
        last = e.Message;
        ReadFailed?.Invoke(name, e);
    }

    /// <summary>Un dispositivo por almacenamiento; nada si no es MTP o no enseña almacenamientos.</summary>
    internal static IReadOnlyList<DeviceInfo> Describe(string pnpId, WpdDevice device)
    {
        if (device.Protocol is null || !device.Protocol.StartsWith("MTP", StringComparison.OrdinalIgnoreCase)) return [];
        var name = Clean(device.FriendlyName) ?? Clean(device.Model) ?? "Celular";
        var model = string.Join(' ', new[] { Clean(device.Manufacturer), Clean(device.Model) }.OfType<string>());
        var serial = Clean(device.Serial);
        var result = new List<DeviceInfo>();
        foreach (var storage in device.Storages)
        {
            if (storage.Capacity <= 0) continue;   // sin medio (ranura SD vacía)
            var storageKey = StorageKey(storage);
            var description = Clean(storage.Description);
            result.Add(new DeviceInfo(
                Id: $"mtp:{pnpId}|{storageKey}",
                Root: RootFor(pnpId, device, storage),
                Label: description is null ? name : $"{name} · {description}",
                Kind: DeviceKind.Phone,
                Bus: DeviceBus.Usb,
                IsRemovable: true,
                IsSystem: false,
                FileSystem: "MTP",
                TotalBytes: storage.Capacity,
                FreeBytes: Math.Clamp(storage.Free, 0, storage.Capacity),
                Model: model.Length == 0 ? null : model,
                Identity: DeviceIdentity.Of(("mtp-serial", serial), ("storage", storageKey), ("pnp", pnpId))));
        }
        return result;
    }

    /// <summary>Raíz → teléfono y almacenamiento, de los mismos almacenamientos que salen en la lista.</summary>
    internal static Dictionary<string, MtpLocation> Locations(string pnpId, WpdDevice device)
    {
        var result = new Dictionary<string, MtpLocation>(StringComparer.OrdinalIgnoreCase);
        if (device.Protocol is null || !device.Protocol.StartsWith("MTP", StringComparison.OrdinalIgnoreCase)) return result;
        foreach (var storage in device.Storages.Where(s => s.Capacity > 0))
            result[RootFor(pnpId, device, storage)] = new MtpLocation(pnpId, storage.ObjectId, Math.Clamp(storage.Free, 0, storage.Capacity));
        return result;
    }

    private static string StorageKey(WpdStorage storage) => Clean(storage.PersistentId) ?? storage.ObjectId;

    private static string RootFor(string pnpId, WpdDevice device, WpdStorage storage) =>
        $"{Scheme}{PhoneKey(pnpId, device)}/{Uri.EscapeDataString(StorageKey(storage))}/";

    /// <summary>La clave del teléfono en sus raíces (y en <see cref="DriverFor"/>): su serie, o su id PnP.</summary>
    private static string PhoneKey(string pnpId, WpdDevice device) => Uri.EscapeDataString(Clean(device.Serial) ?? pnpId);

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private sealed class Entry
    {
        public IReadOnlyList<DeviceInfo> Devices = [];
        public Dictionary<string, MtpLocation> Locations = [];
        /// <summary>La clave de su teléfono (para leerlo por el candado de su driver), en cuanto se sabe.</summary>
        public string? PhoneKey;
        public DateTime NextUtc;
        public string? Error;
    }
}
