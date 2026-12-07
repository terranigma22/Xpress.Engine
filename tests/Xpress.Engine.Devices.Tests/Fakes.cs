using Xpress.Engine.Copy;

namespace Xpress.Engine.Devices.Tests;

/// <summary>Carpeta temporal real que se borra al terminar el test.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "xdevices-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* el SO puede tenerla aún abierta; es temporal */ }
    }
}

/// <summary>Proveedor de dispositivos falso: lista lo que el test le ponga.</summary>
internal sealed class FakeProvider : IDeviceProvider
{
    public List<DeviceInfo> Devices { get; } = [];

    public IReadOnlyList<DeviceInfo> List() => [.. Devices];

    public static DeviceInfo Device(string root, DeviceKind kind, string? label = null, bool isSystem = false) =>
        new(root, root, label, kind, DeviceBus.Usb, kind == DeviceKind.Memory, isSystem, "APFS",
            100L * 1024 * 1024 * 1024, 50L * 1024 * 1024 * 1024, null, DeviceIdentity.Empty);
}
