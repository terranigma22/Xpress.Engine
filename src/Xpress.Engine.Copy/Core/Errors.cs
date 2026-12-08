namespace Xpress.Engine.Copy.Internal;

/// <summary>
/// Clasifica errores de E/S. Los "definitivos" fallan sin reintentar: repetir la copia escribiría
/// GB que van a fallar igual. Se decide por el código de error, nunca por el tipo de dispositivo.
/// </summary>
internal static class Errors
{
    // Windows (HResult = 0x8007xxxx con el código Win32 en los 16 bits bajos).
    private const int ErrorHandleDiskFull = 39;   // ERROR_HANDLE_DISK_FULL
    private const int ErrorDiskFull = 112;        // ERROR_DISK_FULL
    private const int ErrorInvalidName = 123;     // ERROR_INVALID_NAME
    private const int ErrorFileTooLarge = 223;    // ERROR_FILE_TOO_LARGE

    // Unix (.NET pone el errno en HResult). ENOSPC y EFBIG valen lo mismo en Linux y macOS.
    private const int Efbig = 27;
    private const int Enospc = 28;

    // Red, Windows: la ruta de red no está, el recurso se borró, el servidor no responde…
    private static readonly HashSet<int> WindowsNetwork =
    [
        51,     // ERROR_REM_NOT_LIST
        53,     // ERROR_BAD_NETPATH
        59,     // ERROR_UNEXP_NET_ERR
        64,     // ERROR_NETNAME_DELETED
        67,     // ERROR_BAD_NET_NAME
        121,    // ERROR_SEM_TIMEOUT
        1231,   // ERROR_NETWORK_UNREACHABLE
        1236,   // ERROR_CONNECTION_ABORTED
        2250,   // ERROR_NOT_CONNECTED
    ];

    // Red, Unix: los errno cambian entre Linux y macOS.
    private static readonly HashSet<int> LinuxNetwork = [100, 101, 102, 104, 110, 112, 113, 116];   // ENETDOWN, ENETUNREACH, ENETRESET, ECONNRESET, ETIMEDOUT, EHOSTDOWN, EHOSTUNREACH, ESTALE
    private static readonly HashSet<int> MacNetwork = [50, 51, 52, 54, 60, 64, 65, 70];             // los mismos en macOS

    private const int ErrorInvalidParameter = 87;   // Windows: FILE_FLAG_NO_BUFFERING rechazado
    private const int Einval = 22;                  // Linux: O_DIRECT rechazado

    /// <summary>
    /// El error dice que el camino al dispositivo se cortó (red caída, servidor que no responde,
    /// recurso que desaparece). No es culpa del fichero: no se gasta un intento por él.
    /// </summary>
    public static bool Disconnected(Exception error)
    {
        if (error is ReasonIOException { Code: ReasonCode.SourceUnavailable }) return true;
        if (error is not IOException io || error is ReasonIOException) return false;
        var code = io.HResult;
        if (OperatingSystem.IsWindows())
            return (uint)code >> 16 == 0x8007 && WindowsNetwork.Contains(code & 0xFFFF);
        return OperatingSystem.IsMacOS() ? MacNetwork.Contains(code) : LinuxNetwork.Contains(code);
    }

    /// <summary>
    /// El sistema rechaza la escritura sin caché en ese dispositivo (un recurso SMB, un sistema de
    /// ficheros sin O_DIRECT). Solo tiene sentido con un fichero abierto sin caché.
    /// </summary>
    public static bool UnbufferedRejected(Exception error)
    {
        if (error is not IOException io || error is ReasonIOException) return false;
        var code = io.HResult;
        if (OperatingSystem.IsWindows()) return (uint)code >> 16 == 0x8007 && (code & 0xFFFF) == ErrorInvalidParameter;
        return OperatingSystem.IsLinux() && code == Einval;
    }

    /// <summary>El código si el error es definitivo; null si merece reintento.</summary>
    public static ReasonCode? Permanent(Exception error)
    {
        if (error is ReasonIOException { Code: ReasonCode.UnbufferedNotSupported })
            return ReasonCode.UnbufferedNotSupported;
        if (error is PathTooLongException)
            return ReasonCode.PathTooLong;
        if (error is not IOException io)
            return null;

        var code = io.HResult;
        if (OperatingSystem.IsWindows())
        {
            if ((uint)code >> 16 != 0x8007) return null;
            return (code & 0xFFFF) switch
            {
                ErrorDiskFull or ErrorHandleDiskFull => ReasonCode.DiskFull,
                ErrorFileTooLarge => ReasonCode.FileTooLarge,
                ErrorInvalidName => ReasonCode.InvalidName,
                _ => null,
            };
        }

        return code switch
        {
            Enospc => ReasonCode.DiskFull,
            Efbig => ReasonCode.FileTooLarge,
            _ => null,
        };
    }
}
