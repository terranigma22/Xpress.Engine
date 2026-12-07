namespace Xpress.Engine.Server.Services;

/// <summary>Textos en español para el registro y los resúmenes.</summary>
public static class Format
{
    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.#} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };

    /// <summary>Lo tirado: el nombre si es uno, o cuántos elementos.</summary>
    public static string Describe(IReadOnlyList<string> paths) =>
        paths.Count == 1 ? Path.GetFileName(Path.TrimEndingDirectorySeparator(paths[0])) : $"{paths.Count} elementos";

    public static string KindText(string kind) => kind switch
    {
        "boot" => "disco del sistema",
        "hdd" => "disco interno",
        "external" => "disco externo",
        "network" => "red",
        "memory" => "memoria",
        "cell" => "celular",
        _ => kind,
    };

    public static string StateText(string state) => state switch
    {
        "copy" => "copiando",
        "queued" => "en cola",
        "paused" => "en pausa",
        "off" => "desconectado",
        "done" => "terminado",
        "errors" => "con errores",
        "cancelled" => "cancelado",
        "idle" => "sin trabajo",
        _ => state,
    };
}
