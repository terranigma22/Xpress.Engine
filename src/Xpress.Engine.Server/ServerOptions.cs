namespace Xpress.Engine.Server;

/// <summary>
/// Argumentos del servidor: <c>xpress-engine-server [--port 5199] [--parent pid] [--pipe [nombre]] [--agent-port 5200] [--live-port 5202] [--no-network]</c>.
/// <c>--pipe</c>: escucha tareas de copia de la shell por un named pipe (ver docs/pipe.md).
/// <c>--agent-port</c>: el puerto TLS para la app en otros equipos (por defecto 5200); <c>--live-port</c>: el de la
/// página en vivo para los clientes (por defecto 5202, apagada hasta que el usuario la encienda);
/// <c>--no-network</c> no abre nada a la red (ni una ni otra).
/// </summary>
public sealed record ServerOptions(int Port, int? ParentId, string? PipeName, int? AgentPort = ServerOptions.DefaultAgentPort, int? LivePort = ServerOptions.DefaultLivePort)
{
    public const int DefaultPort = 5199;
    public const int DefaultAgentPort = 5200;
    public const int DefaultLivePort = 5202;

    public static ServerOptions Parse(string[] args)
    {
        var port = DefaultPort;
        int? agentPort = args.Contains("--no-network") ? null : DefaultAgentPort;
        int? livePort = args.Contains("--no-network") ? null : DefaultLivePort;
        int? parent = null;
        string? pipeName = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] != "--pipe") continue;
            pipeName = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)
                ? args[i + 1]
                : DefaultPipeName();
        }
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--port" && int.TryParse(args[i + 1], out var p)) port = p;
            if (args[i] == "--parent" && int.TryParse(args[i + 1], out var pp)) parent = pp;
            if (args[i] == "--agent-port" && int.TryParse(args[i + 1], out var ap) && agentPort is not null) agentPort = ap;
            if (args[i] == "--live-port" && int.TryParse(args[i + 1], out var lp) && livePort is not null) livePort = lp;
        }
        return new ServerOptions(port, parent, pipeName, agentPort, livePort);
    }

    private static string DefaultPipeName() => OperatingSystem.IsWindows()
        ? "Xpress.Engine"
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".xpress", "engine.pipe");
}
