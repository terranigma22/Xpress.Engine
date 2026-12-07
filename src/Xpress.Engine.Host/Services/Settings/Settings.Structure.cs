namespace Xpress.Engine.Server.Services;

// Estructura de carpetas y modo de escritura según la categoría del dispositivo.
public sealed partial class Settings
{
    /// <summary>
    /// Estructura de un dispositivo según su categoría (como IsDisk/IsMemory/IsCell del Copier):
    /// memorias y celulares tienen la suya; el resto (arranque, internos, externos, red) es «Discos y red».
    /// </summary>
    public Structure StructureFor(string? kind)
    {
        lock (_sync)
        {
            var mode = kind switch
            {
                "memory" => MemoryStructure,
                "cell" => CellStructure,
                _ => DiskStructure,
            };
            return mode switch
            {
                "preserve" => Structure.Preserve,
                "keepFolder" => Structure.KeepFolder,
                "onlyFiles" => Structure.OnlyFiles,
                "customFolder" => Structure.Custom(CustomFolderName()),
                "topFolder" => Structure.TopFolder,
                _ => Structure.NoStructure,
            };
        }
    }

    /// <summary>
    /// Estructura al soltar en el explorador, en <paramref name="folder"/> (vacía: la raíz). Por
    /// defecto como un explorador; si la categoría lo pide, su estructura dentro de esa carpeta.
    /// </summary>
    public Structure ExplorerStructureFor(string? kind, string? folder)
    {
        bool keeps;
        lock (_sync)
            keeps = kind switch
            {
                "memory" => ExplorerStructureMemory,
                "cell" => ExplorerStructureCell,
                _ => ExplorerStructureDisk,
            };
        return keeps ? StructureFor(kind).Within(folder ?? "") : Structure.Inside(folder ?? "");
    }

    /// <summary>Modo de escritura de un dispositivo según su tipo y la configuración.</summary>
    public WriteMode WriteModeFor(string kind)
    {
        lock (_sync)
        {
            var unbuffered = kind switch
            {
                "boot" or "hdd" => UnbufferedInternal,
                "network" => UnbufferedNetwork,
                "external" => UnbufferedExternal,
                _ => UnbufferedMemory,   // memorias y celulares
            };
            return unbuffered ? WriteMode.Unbuffered : WriteMode.Buffered;
        }
    }

    /// <summary>La carpeta personalizada, con la fecha si está activado (como GetCustomFolder del Copier).</summary>
    private string CustomFolderName() =>
        AddDateToCustomFolder ? $"{CustomFolder} ({DateTime.Now:dd-MM-yyyy})" : CustomFolder;
}
