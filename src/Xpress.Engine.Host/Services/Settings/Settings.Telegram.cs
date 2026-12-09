using System.Text.RegularExpressions;

namespace Xpress.Engine.Host.Services;

// Telegram (ver Telegram/TelegramNotifier.cs): apagado por defecto; cada 15 s. El token del bot no va
// en settings.json (ese fichero sale en el .zip del registro): va solo en «telegram-token», al lado.
public sealed partial class Settings
{
    public const int TelegramIntervalDefault = 15;
    public const int TelegramIntervalMin = 5;
    public const int TelegramIntervalMax = 300;

    public bool TelegramEnabled { get; set; }
    public string TelegramChat { get; set; } = "";
    public string TelegramBot { get; set; } = "";
    public int TelegramInterval { get; set; } = TelegramIntervalDefault;

    private static string TelegramTokenPath => Path.Combine(DataDir, "telegram-token");

    /// <summary>Lo que hay ahora (copia: se puede leer desde otro hilo).</summary>
    public (bool Enabled, string Chat, string Bot, int Interval) Telegram()
    {
        lock (_sync) return (TelegramEnabled, TelegramChat, TelegramBot,
            Math.Clamp(TelegramInterval, TelegramIntervalMin, TelegramIntervalMax));
    }

    /// <summary>El token guardado, o null si no hay.</summary>
    public string? TelegramToken()
    {
        lock (_sync)
        {
            try
            {
                return File.Exists(TelegramTokenPath) && File.ReadAllText(TelegramTokenPath).Trim() is { Length: > 0 } token ? token : null;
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
    public string? SetTelegram(bool? enabled, string? chat, int? interval, string? token, string? bot)
    {
        var normalized = chat is null ? null : NormalizeChat(chat);
        if (chat is not null && normalized is null)
            return "El canal se escribe como @nombre (o el número del chat, que empieza por -100).";
        if (interval is < TelegramIntervalMin or > TelegramIntervalMax)
            return $"Cada cuánto publicar: entre {TelegramIntervalMin} y {TelegramIntervalMax} segundos.";
        var clearing = token is not null && token.Trim().Length == 0;

        lock (_sync)
        {
            // Encender necesita bot y canal: los que vienen ahora o los que ya había.
            var hasToken = token is null ? File.Exists(TelegramTokenPath) : !clearing;
            if (enabled == true && (!hasToken || (normalized ?? TelegramChat).Length == 0))
                return "Para encenderlo hacen falta el token del bot y el canal.";

            if (clearing)
            {
                File.Delete(TelegramTokenPath);
                TelegramBot = "";
                TelegramEnabled = false;
            }
            else if (token is not null)
            {
                try
                {
                    WriteSecret(TelegramTokenPath, token.Trim());
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return $"No se pudo guardar el token: {e.Message}";
                }
                TelegramBot = bot ?? "";
            }
            if (normalized is not null) TelegramChat = normalized;
            if (interval is { } i) TelegramInterval = i;
            if (enabled is { } on && !clearing) TelegramEnabled = on;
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

    // Solo el usuario lo puede leer: dentro va el bot entero.
    private static void WriteSecret(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temp, path, overwrite: true);
    }

    [GeneratedRegex(@"^-?\d{5,20}$")]
    private static partial Regex ChatId();

    [GeneratedRegex(@"^(https?://)?(www\.)?t(elegram)?\.me/", RegexOptions.IgnoreCase)]
    private static partial Regex TmeLink();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]{3,31}$")]
    private static partial Regex Username();
}
