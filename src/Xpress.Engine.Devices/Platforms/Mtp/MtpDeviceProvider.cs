using Xpress.Engine.Copy;
using Xpress.Engine.Devices.Platforms.Mtp;

namespace Xpress.Engine.Devices;

/// <summary>
/// Teléfonos y tabletas conectados por MTP (Windows, con WPD). Un <see cref="DeviceInfo"/> por
/// almacenamiento: tipo <see cref="DeviceKind.Phone"/>, raíz <c>mtp://&lt;serie&gt;/&lt;almacenamiento&gt;/</c>,
/// espacio e identidad (<c>mtp-serial</c>, <c>storage</c>, <c>pnp</c>).
/// <para>
/// La raíz no es una carpeta: hasta que haya un driver de MTP no se puede usar como destino
/// (<see cref="DevicePaths.IsFolder"/>). Un teléfono bloqueado o en «Solo cargar» no tiene
/// almacenamientos, así que no sale.
/// </para>
/// <para>
/// <see cref="List"/> nunca espera al teléfono: se pregunta en segundo plano y la lista da lo último
/// que se supo, como <see cref="NetworkShareProvider"/>.
/// </para>
/// </summary>
public sealed class MtpDeviceProvider : IDeviceProvider
{
    private readonly IWpd _wpd;
    private readonly Lock _sync = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private bool _running;
    private DateTime _nextUtc;
    private string? _listError;

    internal MtpDeviceProvider(IWpd wpd) => _wpd = wpd;

    /// <summary>El de este sistema, o null si no hay (por ahora, solo Windows).</summary>
    public static MtpDeviceProvider? ForSystem() =>
        OperatingSystem.IsWindows() ? new MtpDeviceProvider(new WindowsWpd()) : null;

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

    /// <summary>Una vuelta completa, en el hilo que llama (los tests la usan directamente).</summary>
    internal void Refresh()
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
            IReadOnlyList<DeviceInfo> devices;
            Exception? error = null;
            try { devices = Describe(id, _wpd.Read(id)); }
            catch (Exception e)   // un teléfono que no responde no frena a los demás: se reintenta
            {
                devices = [];
                error = e;
            }
            Entry? entry;
            lock (_sync)
            {
                if (!_entries.TryGetValue(id, out entry)) continue;   // se quitó mientras se leía
                entry.Devices = devices;
                entry.NextUtc = DateTime.UtcNow + (devices.Count == 0 ? RetryInterval : InfoInterval);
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
            var storageKey = Clean(storage.PersistentId) ?? storage.ObjectId;
            var description = Clean(storage.Description);
            result.Add(new DeviceInfo(
                Id: $"mtp:{pnpId}|{storageKey}",
                Root: $"mtp://{Uri.EscapeDataString(serial ?? pnpId)}/{Uri.EscapeDataString(storageKey)}/",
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

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private sealed class Entry
    {
        public IReadOnlyList<DeviceInfo> Devices = [];
        public DateTime NextUtc;
        public string? Error;
    }
}
