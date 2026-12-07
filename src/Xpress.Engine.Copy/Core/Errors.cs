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

    /// <summary>El código si el error es definitivo; null si merece reintento.</summary>
    public static ReasonCode? Permanent(Exception error)
    {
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
