namespace Xpress.Engine.Desktop.Telegram;

/// <summary>
/// Argumentos del publicador de Telegram de la demo:
/// <c>xpress-copy-telegram [--port 5201] [--engine http://127.0.0.1:5199/] [--data-dir ruta] [--parent pid]</c>.
/// La app de Tauri lo arranca junto al servidor del engine y lo cierra al salir.
/// </summary>
public sealed class TelegramHostOptions
{
    public const int DefaultPort = 5201;

    /// <summary>Dónde escucha esta app (solo 127.0.0.1). 0 pide un puerto libre (pruebas).</summary>
    public int Port { get; init; } = DefaultPort;

    /// <summary>El servidor del engine del que se lee <c>/api/snapshot</c>.</summary>
    public Uri EngineBase { get; init; } = new("http://127.0.0.1:5199/");

    /// <summary>La Bot API de Telegram (otra, para pruebas).</summary>
    public Uri ApiBase { get; init; } = new("https://api.telegram.org/");

    /// <summary>Cuánto se espera una respuesta de Telegram.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Llamadas por minuto como mucho, entre todos los dispositivos.</summary>
    public int CallsPerMinute { get; init; } = 18;

    /// <summary>Dónde viven settings.json y el token. La app pasa su carpeta de datos.</summary>
    public string DataDir { get; init; } = DefaultDataDir();

    /// <summary>Si la app que nos lanzó desaparece, el proceso se cierra solo.</summary>
    public int? ParentId { get; init; }

    public static TelegramHostOptions Parse(string[] args)
    {
        var options = new TelegramHostOptions();
        for (var i = 0; i < args.Length - 1; i++)
        {
            switch (args[i])
            {
                case "--port" when int.TryParse(args[i + 1], out var port) && port is >= 0 and <= 65535:
                    options = Copy(options, port: port);
                    break;
                case "--engine" when Uri.TryCreate(args[i + 1], UriKind.Absolute, out var engine):
                    options = Copy(options, engine: AsBase(engine.AbsoluteUri));
                    break;
                case "--data-dir" when args[i + 1].Length > 0:
                    options = Copy(options, dataDir: Path.GetFullPath(args[i + 1]));
                    break;
                case "--parent" when int.TryParse(args[i + 1], out var parent):
                    options = Copy(options, parentId: parent);
                    break;
            }
        }
        return options;
    }

    private static TelegramHostOptions Copy(
        TelegramHostOptions from, int? port = null, Uri? engine = null, string? dataDir = null, int? parentId = null) => new()
    {
        Port = port ?? from.Port,
        EngineBase = engine ?? from.EngineBase,
        ApiBase = from.ApiBase,
        Timeout = from.Timeout,
        CallsPerMinute = from.CallsPerMinute,
        DataDir = dataDir ?? from.DataDir,
        ParentId = parentId ?? from.ParentId,
    };

    // Concatenado a «api/snapshot»: siempre con barra final.
    private static Uri AsBase(string value) => new(value.TrimEnd('/') + "/", UriKind.Absolute);

    private static string DefaultDataDir()
    {
        var root = OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
            : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(root, "Xpress Copy", "telegram");
    }
}
