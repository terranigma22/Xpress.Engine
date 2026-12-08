using Xpress.Engine.Copy;

namespace Xpress.Engine.Devices;

/// <summary>
/// Lo que decide la app al enganchar dispositivos: cuáles hay, cuáles se activan solos y con qué
/// configuración. <typeparamref name="TDevice"/> es el dispositivo tal como lo ve la app
/// (<see cref="DeviceInfo"/> o el suyo propio, con nombre, tipo elegido a mano, visibilidad…).
/// </summary>
public interface IAttachPolicy<TDevice>
{
    /// <summary>Los dispositivos montados ahora.</summary>
    IReadOnlyList<TDevice> List();

    /// <summary>La raíz montada del dispositivo.</summary>
    string RootOf(TDevice device);

    /// <summary>¿Se activa solo como destino al aparecer?</summary>
    bool ShouldAttach(TDevice device);

    /// <summary>Lo da de alta como destino (<see cref="ICopyEngine.AddTarget"/>) con su configuración.</summary>
    Target Attach(TDevice device);
}

/// <summary>
/// Activa como destino cada dispositivo que aparece, sin que el operador toque nada. Si vuelve uno
/// que se desconectó, registrarlo otra vez deja que el engine lo reenganche a su sesión (marca o
/// identidad). No sabe de ajustes ni de textos: lo que pasa lo cuenta con eventos.
/// </summary>
/// <remarks>
/// Los eventos se lanzan desde el hilo que revisa, sin ningún candado cogido. Una excepción en un
/// manejador corta esa revisión y sale por <see cref="ScanFailed"/>; la siguiente revisión sigue.
/// </remarks>
public sealed class DeviceAttacher<TDevice>(ICopyEngine engine, IAttachPolicy<TDevice> policy)
{
    /// <summary>Cada cuánto se revisa por defecto.</summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(1.5);

    private readonly HashSet<string> _failed = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _present = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Se activó como destino.</summary>
    public event Action<TDevice, Target>? Attached;

    /// <summary>No se pudo activar (E/S o permisos). No se reintenta hasta que se quite y se vuelva a poner.</summary>
    public event Action<TDevice, Exception>? AttachFailed;

    /// <summary>Su carpeta de trabajo se había borrado con el dispositivo montado y se creó otra vez.</summary>
    public event Action<TDevice>? FolderRestored;

    /// <summary>No se pudo recrear su carpeta de trabajo.</summary>
    public event Action<TDevice, Exception>? FolderRestoreFailed;

    /// <summary>Una revisión falló entera (la siguiente se hace igual).</summary>
    public event Action<Exception>? ScanFailed;

    /// <summary>Terminó una revisión, con los dispositivos que había.</summary>
    public event Action<IReadOnlyList<TDevice>>? Scanned;

    /// <summary>Revisa cada <paramref name="interval"/> (por defecto <see cref="DefaultInterval"/>) hasta que se pare.</summary>
    public Task Start(CancellationToken stopping, TimeSpan? interval = null) => Task.Run(async () =>
    {
        var every = interval ?? DefaultInterval;
        while (!stopping.IsCancellationRequested)
        {
            try { Scan(); }
            catch (Exception e) { ScanFailed?.Invoke(e); }
            try { await Task.Delay(every, stopping).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
        }
    });

    /// <summary>Una revisión. No se llama a la vez que <see cref="Start"/>: el bucle ya la hace.</summary>
    public void Scan()
    {
        var devices = policy.List();
        var roots = devices.Select(policy.RootOf).ToList();
        _failed.IntersectWith(roots); // si lo quitan y vuelven a poner, se reintenta
        var previous = _present;
        _present = new HashSet<string>(roots, StringComparer.OrdinalIgnoreCase);
        foreach (var device in devices.Where(d => previous.Contains(policy.RootOf(d))))
            RestoreFolders(device);
        foreach (var device in devices)
        {
            // Si ya tiene un destino conectado, nada; si el que tiene está desconectado (se quitó sin
            // trabajo, así que ya no lleva marca), registrarlo otra vez lo reengancha por identidad.
            var root = policy.RootOf(device);
            if (!policy.ShouldAttach(device) || _failed.Contains(root)
                || DevicePaths.TargetsIn(engine.Targets, root).Any(t => t.IsConnected)) continue;
            Target target;
            try
            {
                target = policy.Attach(device);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _failed.Add(root);
                AttachFailed?.Invoke(device, e);
                continue;
            }
            Attached?.Invoke(device, target);
        }
        Scanned?.Invoke(devices);
    }

    /// <summary>
    /// Alguien borró la carpeta de trabajo con el dispositivo enchufado (sigue montado desde la
    /// revisión anterior, así que es el mismo). El engine no puede saberlo, el cliente sí: se
    /// vuelve a crear la carpeta y, si el engine lo dio por desconectado, se reengancha.
    /// Si el dispositivo se desenchufó de verdad, no se toca: eso lo decide el engine con su marca.
    /// </summary>
    private void RestoreFolders(TDevice device)
    {
        var root = policy.RootOf(device);
        foreach (var target in DevicePaths.TargetsIn(engine.Targets, root))
        {
            if (Directory.Exists(target.Root)) continue;
            try
            {
                if (!Directory.Exists(root)) return; // se acaba de desenchufar
                Directory.CreateDirectory(target.Root);
                if (!target.IsConnected) target.Reconnect();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                FolderRestoreFailed?.Invoke(device, e);
                continue;
            }
            FolderRestored?.Invoke(device);
        }
    }
}

/// <summary>
/// La política más simple, para apps que no tienen la suya: engancha todo lo que no es el disco del
/// sistema ni lo que no es una carpeta (un teléfono por MTP, hasta que haya driver); memorias y teléfonos leen aislados, los discos comparten lector. Por tipo, nunca por tamaño.
/// </summary>
public sealed class DefaultAttachPolicy(ICopyEngine engine, IDeviceProvider provider) : IAttachPolicy<DeviceInfo>
{
    public IReadOnlyList<DeviceInfo> List() => provider.List();

    public string RootOf(DeviceInfo device) => device.Root;

    public bool ShouldAttach(DeviceInfo device) => !device.IsSystem && DevicePaths.IsFolder(device.Root);

    public Target Attach(DeviceInfo device)
    {
        var config = new TargetConfig
        {
            Read = device.Kind is DeviceKind.Memory or DeviceKind.Phone ? Read.Isolated() : Read.Shared(),
        };
        var target = engine.AddTarget(device.Root, config, device.Identity);
        target.Labels = new Dictionary<string, string> { ["name"] = device.Label ?? device.Root };
        return target;
    }
}
