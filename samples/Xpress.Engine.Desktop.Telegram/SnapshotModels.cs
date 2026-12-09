namespace Xpress.Engine.Desktop.Telegram;

// La parte de /api/snapshot que necesita el publicador. Lo demás se ignora, y en particular
// «current» (el fichero en curso): por aquí no entra ningún nombre de fichero.

public sealed record SnapshotState(IReadOnlyList<SnapshotTarget> Targets);

public sealed record SnapshotTarget(
    int Id, string Name, string State, double Percent,
    int FilesDone, int FilesTotal, int FilesFailed, int FilesNoRoom,
    long BytesDone, long BytesTotal, double CurrentSpeed, int? EtaSeconds,
    SnapshotDevice? Device);

public sealed record SnapshotDevice(string? Kind);
