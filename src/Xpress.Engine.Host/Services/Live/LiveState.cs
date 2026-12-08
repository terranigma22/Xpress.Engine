namespace Xpress.Engine.Host.Services.Live;

/// <summary>Lo que ve el cliente: solo nombres de dispositivo y cómo va; nunca rutas.</summary>
public sealed record LiveState(bool Paused, IReadOnlyList<LiveTarget> Targets, DateTimeOffset Updated);

/// <summary>Un dispositivo en la página en vivo. <c>File</c> solo si el usuario lo permite.
/// <c>Kind</c> es el tipo (memory, cell, external…) para su icono; <c>FilesNoRoom</c>, los que no caben.</summary>
public sealed record LiveTarget(
    int Id, string Name, string? Kind, string State, double Percent,
    int FilesDone, int FilesTotal, int FilesFailed, int FilesNoRoom,
    long BytesDone, long BytesTotal, double Speed, int? EtaSeconds, CurrentFile? File);

internal static class LiveStates
{
    public static LiveState Build(SnapshotBuilder snapshots, DeviceCatalog devices, bool showFiles)
    {
        var (paused, targets) = snapshots.TargetViews();
        return new LiveState(paused, [.. targets.Select(t => new LiveTarget(
            t.Id, SafeName(t.Name), devices.DeviceOf(t.Root)?.Kind, t.State, t.Percent,
            t.FilesDone, t.FilesTotal, t.FilesFailed, t.FilesNoRoom,
            t.BytesDone, t.BytesTotal,
            // La velocidad del momento: la media de la sesión no dice si ahora va o está parado.
            t.State == "copy" ? t.CurrentSpeed : 0,
            t.State is "copy" or "queued" ? t.EtaSeconds : null,
            showFiles && t.Current is { } c ? c with { Name = SafeName(c.Name) } : null))], DateTimeOffset.Now);
    }

    // El nombre del dispositivo nunca lleva la ruta del equipo: si alguno trae barras, solo el final.
    internal static string SafeName(string name)
    {
        var trimmed = name.TrimEnd('/', '\\');
        var cut = trimmed.LastIndexOfAny(['/', '\\']);
        return cut < 0 ? trimmed : trimmed[(cut + 1)..];
    }
}
