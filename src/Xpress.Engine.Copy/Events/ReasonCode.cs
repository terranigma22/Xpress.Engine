namespace Xpress.Engine.Copy;

/// <summary>
/// Código estable de la razón de un evento (<see cref="FileSkipped"/>, <see cref="FileRetrying"/>,
/// <see cref="FileFailed"/>, <see cref="FileRequeued"/>, <see cref="ItemFailed"/>). El texto
/// (<c>Reason</c>) sale ya traducido al idioma de <see cref="EngineOptions.Culture"/>; el código
/// sirve para que el cliente decida o traduzca por su cuenta. Los valores solo crecen.
/// </summary>
public enum ReasonCode
{
    /// <summary>Error del sistema sin código propio: la razón es su mensaje, tal cual.</summary>
    Other = 0,
    SourceMissing,
    SourceChanged,
    SourceTruncated,
    SourceGone,
    EmptyFile,
    SameFile,
    AlreadyQueued,
    MovedInPlace,
    AlreadyThere,
    NotEnoughSpace,
    DiskFull,
    FileTooLarge,
    PathTooLong,
    InvalidName,
    TargetPaused,
    HelperMismatch,
    TargetDisconnected,
    RetryFailed,
    DeviceFailed,
    TargetUnavailable,
    WrongSize,
    FlushFailed,
    UnbufferedOpenFailed,
    UnbufferedSetupFailed,
    SourceIncomplete,
    TargetNotConnected,
    TargetUnreadable,
    RootScope,
    MoveFailed,
    DeleteFailed,
    NoLongerExists,
}
