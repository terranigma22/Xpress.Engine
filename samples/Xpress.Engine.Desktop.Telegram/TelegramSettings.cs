using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xpress.Engine.Desktop.Telegram;

/// <summary>
/// Lo que el usuario configuró para el canal. Apagado de fábrica; cada 15 s. El token del bot no va
/// en settings.json: va solo en «telegram-token», al lado, y no se vuelve a enseñar.
/// </summary>
public sealed partial class TelegramSettings
{
    public const int IntervalDefault = 15;
    public const int IntervalMin = 5;
    public const int IntervalMax = 300;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly Lock _sync = new();
    private readonly string _file;
    private readonly string _token;

    private TelegramSettings(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        _file = Path.Combine(dataDir, "settings.json");
        _token = Path.Combine(dataDir, "telegram-token");
        if (!File.Exists(_file)) return;
        try
        {
            if (JsonSerializer.Deserialize<Stored>(File.ReadAllText(_file), Json) is { } saved)
            {
                Enabled = saved.Enabled;
                Chat = saved.Chat ?? "";
                Bot = saved.Bot ?? "";
                Interval = Math.Clamp(saved.Interval, IntervalMin, IntervalMax);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // Sin ajustes legibles se empieza apagado.
        }
    }

    public static TelegramSettings Load(string dataDir) => new(dataDir);

    public bool Enabled { get; private set; }

    public string Chat { get; private set; } = "";

    public string Bot { get; private set; } = "";

    public int Interval { get; private set; } = IntervalDefault;

    /// <summary>Lo que hay ahora (copia: se puede leer desde otro hilo).</summary>
    public (bool Enabled, string Chat, string Bot, int Interval) Snapshot()
    {
        lock (_sync) return (Enabled, Chat, Bot, Interval);
    }

    /// <summary>El token guardado, o null si no hay.</summary>
    public string? Token()
    {
        lock (_sync)
        {
            try
            {
                return File.Exists(_token) && File.ReadAllText(_token).Trim() is { Length: > 0 } token ? token : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Cambia lo que venga y lo guarda. <paramref name="token"/> vacío lo borra (y apaga). Devuelve el
    /// error en español, o null.
    /// </summary>
    public string? Set(bool? enabled, string? chat, int? interval, string? token, string? bot)
    {
        var normalized = chat is null ? null : NormalizeChat(chat);
        if (chat is not null && normalized is null)
            return "El canal se escribe como @nombre (o el número del chat, que empieza por -100).";
        if (interval is < IntervalMin or > IntervalMax)
            return $"Cada cuánto publicar: entre {IntervalMin} y {IntervalMax} segundos.";
        var clearing = token is not null && token.Trim().Length == 0;

        lock (_sync)
        {
            // Encender necesita bot y canal: los que vienen ahora o los que ya había.
            var hasToken = token is null ? File.Exists(_token) : !clearing;
            if (enabled == true && (!hasToken || (normalized ?? Chat).Length == 0))
                return "Para encenderlo hacen falta el token del bot y el canal.";

            if (clearing)
            {
                File.Delete(_token);
                Bot = "";
                Enabled = false;
            }
            else if (token is not null)
            {
                try
                {
                    WriteSecret(_token, token.Trim());
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return $"No se pudo guardar el token: {e.Message}";
                }
                Bot = bot ?? "";
            }
            if (normalized is not null) Chat = normalized;
            if (interval is { } i) Interval = i;
            if (enabled is { } on && !clearing) Enabled = on;
            Save();
        }
        return null;
    }

    /// <summary>
    /// «@canal», «canal», «t.me/canal» o «https://t.me/canal» → «@canal»; un número de chat
    /// (-100…) se queda igual; vacío, vacío. Lo demás, null.
    /// </summary>
    internal static string? NormalizeChat(string chat)
    {
        var c = chat.Trim();
        if (c.Length == 0) return "";
        if (ChatId().IsMatch(c)) return c;
        c = TmeLink().Replace(c, "");
        if (c.StartsWith('@')) c = c[1..];
        return Username().IsMatch(c) ? "@" + c : null;
    }

    private void Save()
    {
        try
        {
            var temp = _file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new Stored(Enabled, Chat, Bot, Interval), Json));
            File.Move(temp, _file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Si no se puede guardar, los ajustes siguen valiendo mientras la app esté abierta.
        }
    }

    // Solo el usuario lo puede leer: dentro va el bot entero.
    private static void WriteSecret(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temp, path, overwrite: true);
    }

    private sealed record Stored(bool Enabled, string? Chat, string? Bot, int Interval);

    [GeneratedRegex(@"^-?\d{5,20}$")]
    private static partial Regex ChatId();

    [GeneratedRegex(@"^(https?://)?(www\.)?t(elegram)?\.me/", RegexOptions.IgnoreCase)]
    private static partial Regex TmeLink();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]{3,31}$")]
    private static partial Regex Username();
}
