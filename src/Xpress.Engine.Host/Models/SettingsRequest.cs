namespace Xpress.Engine.Host.Models;

/// <summary>Lo que se puede cambiar de los ajustes (lo que no venga, no se toca).</summary>
public sealed record SettingsRequest(
    string? DiskStructure,
    string? MemoryStructure,
    string? CellStructure,
    string? CustomFolder,
    bool? AddDateToCustomFolder,
    bool? UnbufferedInternal,
    bool? UnbufferedNetwork,
    bool? UnbufferedExternal,
    bool? UnbufferedMemory,
    bool? LimitRam,
    int? ProcessRamMb,
    int? ExtraRamMb,
    int? FreeRamGb,
    int? SharedRamMb,
    string? MemoryMode,
    string? MemoryPreset,
    string? IndexDisk,
    string? IndexMemory,
    string? IndexCell,
    bool? ExplorerStructureDisk = null,
    bool? ExplorerStructureMemory = null,
    bool? ExplorerStructureCell = null,
    string? MoveRemoval = null);
