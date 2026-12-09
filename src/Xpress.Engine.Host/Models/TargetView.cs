namespace Xpress.Engine.Host.Models;

/// <summary>Un destino en la foto (<c>/api/snapshot</c>). El orden de las propiedades es el del JSON.</summary>
public sealed class TargetView
{
    public int Id { get; init; }
    public required string Root { get; init; }
    /// <summary>Lo que se enseña: el alias si lo tiene; si no, el nombre del dispositivo.</summary>
    public required string Name { get; init; }
    /// <summary>El alias (Target.Alias), o null.</summary>
    public string? Alias { get; init; }
    /// <summary>El nombre del dispositivo, con alias o sin él.</summary>
    public required string DeviceName { get; init; }
    /// <summary>isolated o shared.</summary>
    public required string Mode { get; init; }
    /// <summary>off, cancelled, paused, copy, queued, errors, done o idle.</summary>
    public required string State { get; init; }
    public bool IsPaused { get; init; }
    public bool IsConnected { get; init; }
    public int WorkCount { get; init; }
    public object? Deleting { get; init; }
    public object? Index { get; init; }
    public int Priority { get; init; }
    public long BytesDone { get; init; }
    public long BytesTotal { get; init; }
    public double Percent { get; init; }
    public int FilesDone { get; init; }
    public int FilesTotal { get; init; }
    public int FilesFailed { get; init; }
    /// <summary>La lista «No caben»: no cuenta en Files*/Bytes*.</summary>
    public int FilesNoRoom { get; init; }
    public long BytesNoRoom { get; init; }
    /// <summary>Lo que aún falta por escribir en el dispositivo.</summary>
    public long BytesRemaining { get; init; }
    /// <summary>
    /// El libre de ahora según el engine: medido con el destino quieto y, entre muestras, esa medida
    /// menos lo escrito. No baila mientras copia; null si el dispositivo no dice su libre.
    /// </summary>
    public long? FreeBytes { get; init; }
    /// <summary>El libre que le quedará al terminar su trabajo; null si el dispositivo no dice su libre.</summary>
    public long? FreeAfter { get; init; }
    public int FilesSkipped { get; init; }
    public int FilesRecopied { get; init; }
    public bool Unbuffered { get; init; }
    public int FilesRecopying { get; init; }
    public int FilesCancelled { get; init; }
    public int FilesCancelledRecent { get; init; }
    public long ProgressDone { get; init; }
    public long ProgressTotal { get; init; }
    public int ElapsedSeconds { get; init; }
    public object? Device { get; init; }
    public double Speed { get; init; }
    public double CurrentSpeed { get; init; }
    public long RamInUse { get; init; }
    public long RamLimit { get; init; }
    public int? EtaSeconds { get; init; }
    public CurrentFile? Current { get; init; }
    public int Queued { get; init; }
}

/// <summary>El fichero que se escribe ahora en un destino: su nombre (sin carpeta) y cuánto lleva.</summary>
public sealed record CurrentFile(string Name, double Percent);
