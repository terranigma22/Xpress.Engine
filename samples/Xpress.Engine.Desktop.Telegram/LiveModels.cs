namespace Xpress.Engine.Desktop.Telegram;

/// <summary>Lo que ve el publicador: solo nombres de dispositivo y cómo va; nunca rutas ni ficheros.</summary>
public sealed record LiveState(IReadOnlyList<LiveTarget> Targets);

/// <summary>Un dispositivo, con lo justo para el mensaje (sin el fichero en curso).</summary>
public sealed record LiveTarget(
    int Id, string Name, string? Kind, string State, double Percent,
    int FilesDone, int FilesTotal, int FilesFailed, int FilesNoRoom,
    long BytesDone, long BytesTotal, double Speed, int? EtaSeconds);

internal static class LiveNames
{
    // El nombre del dispositivo nunca lleva la ruta del equipo: si alguno trae barras, solo el final.
    public static string Safe(string name)
    {
        var trimmed = name.TrimEnd('/', '\\');
        var cut = trimmed.LastIndexOfAny(['/', '\\']);
        return cut < 0 ? trimmed : trimmed[(cut + 1)..];
    }
}
