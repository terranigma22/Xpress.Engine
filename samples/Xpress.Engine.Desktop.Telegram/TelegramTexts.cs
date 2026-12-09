using System.Globalization;
using System.Text;

namespace Xpress.Engine.Desktop.Telegram;

/// <summary>
/// Los textos del canal. Salen de <see cref="LiveTarget"/>, con el nombre del dispositivo sin rutas
/// y los números; nunca el nombre del fichero que se está copiando.
/// </summary>
internal static class TelegramTexts
{
    private static readonly IFormatProvider Es = CultureInfo.GetCultureInfo("es");

    /// <summary>Copiando o en cola: el mensaje que se va editando. Pausado o desconectado no se publica.</summary>
    public static bool IsActive(LiveTarget t) =>
        (t.State is "copy" or "queued") && t.FilesTotal > 0;

    /// <summary>Terminado (bien, con errores) o cancelado.</summary>
    public static bool IsFinished(LiveTarget t) => t.State is "done" or "errors" or "cancelled";

    /// <summary>Desconectado con todo entregado: cuenta como terminado para no avisar dos veces al volver.</summary>
    public static bool IsDoneOff(LiveTarget t) => t.State == "off" && t.FilesTotal > 0 && t.FilesDone >= t.FilesTotal;

    public static string Progress(LiveTarget t)
    {
        var text = new StringBuilder();
        text.Append(Icon(t.Kind)).Append(' ').AppendLine(t.Name);
        text.AppendLine(t.State switch
        {
            "copy" => $"⏳ Copiando · {Percent(t.Percent)}",
            "queued" => $"🕓 En cola · {Percent(t.Percent)}",
            _ => Percent(t.Percent),
        });
        text.AppendLine(Counts(t));
        if (t.State == "copy" && t.Speed > 0)
            text.AppendLine(t.EtaSeconds is { } eta ? $"{Speed(t.Speed)} · quedan {Eta(eta)}" : Speed(t.Speed));
        return text.ToString().TrimEnd();
    }

    /// <summary>El aviso nuevo (este sí suena) de que el dispositivo acabó.</summary>
    public static string Finished(LiveTarget t) =>
        $"✅ {t.Name} terminó: {Files(t.FilesDone)}, {FormatSize.Size(t.BytesDone)}.";

    public const string Test = "✅ Xpress está conectado a este canal. Aquí se publicará cómo va la copia de cada dispositivo.";

    private static string Counts(LiveTarget t) =>
        $"{t.FilesDone.ToString("N0", Es)} de {Files(t.FilesTotal)} · {FormatSize.Size(t.BytesDone)} de {FormatSize.Size(t.BytesTotal)}";

    private static string Files(int n) => n == 1 ? "1 fichero" : $"{n.ToString("N0", Es)} ficheros";

    private static string Percent(double p) => $"{Math.Floor(p).ToString("0", Es)} %";

    private static string Speed(double bytesPerSecond) => $"{FormatSize.Size((long)bytesPerSecond)}/s";

    internal static string Eta(int seconds) => seconds switch
    {
        < 60 => "menos de 1 min",
        < 3600 => $"~{(seconds + 59) / 60} min",
        _ => $"~{seconds / 3600} h {seconds % 3600 / 60} min",
    };

    private static string Icon(string? kind) => kind switch
    {
        "cell" => "📱",
        "memory" => "💾",
        "network" => "🌐",
        _ => "💽",
    };
}

/// <summary>Los tamaños como en el resto de la app (1,5 GB…).</summary>
internal static class FormatSize
{
    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.#} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };
}
