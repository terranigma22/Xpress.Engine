using System.Text;
using Xpress.Engine.Host.Services.Live;

namespace Xpress.Engine.Host.Services.Telegram;

/// <summary>
/// Los textos del canal. Salen de <see cref="LiveTarget"/>, lo mismo que ve la página en vivo: el
/// nombre del dispositivo sin rutas, los números y, si se permite, el nombre del fichero.
/// </summary>
internal static class TelegramTexts
{
    private static readonly IFormatProvider Es = Hosting.ServerCulture.Spanish;

    /// <summary>Copiando, en cola, en pausa o desconectado con trabajo: el mensaje que se va editando.</summary>
    public static bool IsActive(LiveTarget t) => t.State is "copy" or "queued" or "paused" or "off" && t.FilesTotal > 0;

    /// <summary>Terminado (bien, con errores) o cancelado.</summary>
    public static bool IsFinished(LiveTarget t) => t.State is "done" or "errors" or "cancelled";

    public static string Progress(LiveTarget t, bool paused)
    {
        var text = new StringBuilder();
        text.Append(Icon(t.Kind)).Append(' ').AppendLine(t.Name);
        var state = paused && t.State is "copy" or "queued" ? "paused" : t.State;
        text.AppendLine(state switch
        {
            "copy" => $"⏳ Copiando · {Percent(t.Percent)}",
            "queued" => $"🕓 En cola · {Percent(t.Percent)}",
            "paused" => $"⏸️ En pausa · {Percent(t.Percent)}",
            "off" => $"🔌 Desconectado · {Percent(t.Percent)} (sigue al volver a conectarlo)",
            _ => Percent(t.Percent),
        });
        text.AppendLine(Counts(t));
        if (state == "copy" && t.Speed > 0)
            text.AppendLine(t.EtaSeconds is { } eta ? $"{Speed(t.Speed)} · quedan {Eta(eta)}" : Speed(t.Speed));
        if (Problems(t) is { } problems) text.AppendLine(problems);
        if (state == "copy" && t.File is { } file) text.Append("📄 ").AppendLine(file.Name);
        return text.ToString().TrimEnd();
    }

    /// <summary>El mensaje que se fue editando, ya cerrado.</summary>
    public static string Final(LiveTarget t)
    {
        var text = new StringBuilder();
        text.Append(Icon(t.Kind)).Append(' ').AppendLine(t.Name);
        text.AppendLine(t.State switch
        {
            "done" => "✅ Terminado",
            "errors" => "⚠️ Terminado con errores",
            _ => "✖️ Cancelado",
        });
        text.AppendLine(Counts(t));
        if (Problems(t) is { } problems) text.AppendLine(problems);
        return text.ToString().TrimEnd();
    }

    /// <summary>El aviso nuevo (este sí suena) de que el dispositivo acabó.</summary>
    /// <param name="took">Lo que tardó desde que se publicó su mensaje; null si no se llegó a ver copiando.</param>
    public static string Finished(LiveTarget t, TimeSpan? took)
    {
        var text = t.State == "cancelled"
            ? $"✖️ Se canceló la copia a {t.Name}: {t.FilesDone.ToString("N0", Es)} de {Files(t.FilesTotal)}."
            : $"{(t.State == "done" ? "✅" : "⚠️")} {t.Name} terminó: {Files(t.FilesDone)}, {Format.Size(t.BytesDone)}{(took is { } d ? $" en {Duration(d)}" : "")}.";
        return Problems(t) is { } problems ? text + "\n" + problems : text;
    }

    public const string Test = "✅ Xpress está conectado a este canal. Aquí se publicará cómo va la copia de cada dispositivo.";

    private static string Counts(LiveTarget t) =>
        $"{t.FilesDone.ToString("N0", Es)} de {Files(t.FilesTotal)} · {Format.Size(t.BytesDone)} de {Format.Size(t.BytesTotal)}";

    private static string? Problems(LiveTarget t)
    {
        var parts = new List<string>();
        if (t.FilesFailed > 0) parts.Add($"{t.FilesFailed.ToString("N0", Es)} con error");
        if (t.FilesNoRoom > 0) parts.Add($"{t.FilesNoRoom.ToString("N0", Es)} no caben");
        return parts.Count == 0 ? null : "⚠️ " + string.Join(" · ", parts);
    }

    private static string Files(int n) => n == 1 ? "1 fichero" : $"{n.ToString("N0", Es)} ficheros";

    private static string Percent(double p) => $"{Math.Floor(p).ToString("0", Es)} %";

    private static string Speed(double bytesPerSecond) => $"{Format.Size((long)bytesPerSecond)}/s";

    internal static string Eta(int seconds) => seconds switch
    {
        < 60 => "menos de 1 min",
        < 3600 => $"~{(seconds + 59) / 60} min",
        _ => $"~{seconds / 3600} h {seconds % 3600 / 60} min",
    };

    internal static string Duration(TimeSpan took) => took.TotalSeconds switch
    {
        < 60 => $"{Math.Max(1, (int)took.TotalSeconds)} s",
        < 3600 => $"{(int)Math.Round(took.TotalMinutes)} min",
        _ => $"{(int)took.TotalHours} h {took.Minutes} min",
    };

    private static string Icon(string? kind) => kind switch
    {
        "cell" => "📱",
        "memory" => "💾",
        "network" => "🌐",
        _ => "💽",
    };
}
