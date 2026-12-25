using Xpress.Engine.Server.Modules.Copy;
using Xpress.Engine.Server.Modules.Copy.Shared.Devices;
using Xpress.Engine.Server.Shared;

namespace Xpress.Engine.Server;

/// <summary>Con qué arranca el servidor.</summary>
/// <param name="Port">Dónde escucha, solo en este equipo. 0: uno libre.</param>
/// <param name="DataFolder">Dónde guarda lo suyo cada módulo.</param>
/// <param name="Devices">De dónde salen los dispositivos.</param>
/// <param name="Pipe">Por dónde pide copias la shell; null, no puede.</param>
/// <param name="ToolsFolder">Dónde están FFmpeg y ffprobe; null, junto al programa o los del sistema.</param>
/// <param name="ParentId">La app que lo arrancó: si muere de golpe, el servidor se cierra.</param>
/// <param name="Key">La clave que hay que traer para que conteste; null, no hace falta.</param>
/// <param name="HasTables">Alguien con permisos de administrador entrega las tablas de los discos NTFS del índice.</param>
internal sealed record ServerOptions(int Port, string DataFolder, DeviceSource Devices, string? Pipe = null, int? ParentId = null, string? ToolsFolder = null, string? Key = null, bool HasTables = false)
{
    /// <summary>La carpeta de datos de siempre.</summary>
    private static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Xpress Engine");

    private static string DefaultPipe => OperatingSystem.IsWindows() ? "Xpress.Engine"
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".xpress", "engine.pipe");

    public CopyModuleOptions ForCopy => new(Path.Combine(DataFolder, "copy"), Devices, Pipe, SlowIo.FromEnvironment());

    public string IndexFolder => Path.Combine(DataFolder, "index");

    public string ConvertFolder => Path.Combine(DataFolder, "convert");

    /// <summary><c>[--port 5199] [--data carpeta] [--parent pid] [--pipe [nombre]] [--ffmpeg carpeta] [--ntfs-tables]</c></summary>
    public static ServerOptions Parse(string[] args)
    {
        return new ServerOptions(
            Number("--port") ?? 5199,
            After("--data") ?? DefaultFolder,
            DeviceSource.System,
            args.Contains("--pipe") ? After("--pipe") ?? DefaultPipe : null,
            Number("--parent"),
            After("--ffmpeg"),
            AccessKey.FromEnvironment(),
            args.Contains("--ntfs-tables"));

        int? Number(string name) => int.TryParse(After(name), out var number) ? number : null;

        string? After(string name) =>
            Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length && !args[at + 1].StartsWith("--", StringComparison.Ordinal) ? args[at + 1] : null;
    }
}
