using System.Globalization;

namespace Xpress.Engine.Convert.Planning;

/// <summary>Lo que se prepara antes en la carpeta del trabajo, ya con su nombre dentro de ella.</summary>
/// <param name="Burned">El texto que se pega en la imagen.</param>
/// <param name="Kept">Los subtítulos sueltos que van como pistas, en UTF-8.</param>
internal sealed record PreparedFiles(string? Burned, IReadOnlyDictionary<SubtitleTrack, string> Kept)
{
    public static PreparedFiles None { get; } = new(null, new Dictionary<SubtitleTrack, string>());
}

/// <summary>La orden entera para FFmpeg. Va dato a dato, sin comillas: un nombre raro no la rompe.</summary>
internal static class CommandBuilder
{
    /// <summary>Un vídeo con un trozo roto se convierte entero, saltándolo.</summary>
    private static readonly string[] _tolerant = ["-fflags", "+genpts+discardcorrupt", "-err_detect", "ignore_err"];

    private static readonly string[] _quiet = ["-hide_banner", "-nostdin", "-v", "error"];

    /// <param name="output">Dónde se escribe mientras no está comprobado.</param>
    public static IReadOnlyList<string> Convert(MediaFile media, ConvertProfile profile, PickedTracks tracks, PreparedFiles files, Means means, string output)
    {
        var rule = FormatRules.Of(profile.Format);
        List<string> command = [.. _quiet, "-y", "-progress", "pipe:1", "-nostats", .. _tolerant, .. ReadWith(means), "-i", media.Path];
        List<string> maps = [];
        var inputs = 1;

        if (rule.Video.Length == 0)
        {
            command.Add("-vn");
        }
        else if (FormatRules.VideoOf(profile) == VideoCodec.Copy)
        {
            maps.AddRange("-map", $"0:{media.Video!.Stream}");
        }
        else
        {
            var logo = AddLogo(command, profile, ref inputs);
            command.AddRange("-filter_complex", VideoFilters.Build(media.Video!, profile, tracks.Burned, files.Burned, logo));
            maps.AddRange("-map", "[v]");
        }

        maps.AddRange(tracks.Audio.SelectMany(one => (string[])["-map", $"0:{one.Stream}"]));
        foreach (var subtitle in tracks.Kept)
        {
            if (files.Kept.TryGetValue(subtitle, out var file))
            {
                command.InsertRange(IndexAfterInputs(command), ["-i", file]);
                maps.AddRange("-map", $"{inputs++}:0");
            }
            else
            {
                maps.AddRange("-map", $"0:{subtitle.Stream}");
            }
        }

        command.AddRange(maps);
        if (rule.Video.Length > 0)
        {
            command.AddRange(VideoArguments.Of(media.Video!, profile, means.Encoder));
        }

        command.AddRange(AudioArguments.Of(profile, tracks.Audio));
        command.AddRange(SubtitleArguments(profile.Format, tracks.Kept));
        // El título de dentro suele ser la publicidad de una página, y es lo que enseña el televisor.
        command.AddRange("-metadata", "title=");
        if (profile.Format == OutputFormat.Mp4)
        {
            command.AddRange("-movflags", "+faststart");
        }

        command.AddRange("-f", rule.Muxer, output);
        return command;
    }

    /// <summary>Un fotograma, para ver cómo quedará. Sale en JPEG por la salida del proceso.</summary>
    public static IReadOnlyList<string> Preview(MediaFile media, ConvertProfile profile, string? burnedFile, double second)
    {
        // En el primer instante la marca aún está entrando: se enseña ya puesta.
        if (profile.Watermark is { } mark)
        {
            profile = profile with { Watermark = mark with { Effect = WatermarkEffect.None, Seconds = null } };
        }

        List<string> command = [.. _quiet, "-ss", second.ToString("0.###", CultureInfo.InvariantCulture), "-i", media.Path];
        var inputs = 1;
        var logo = AddLogo(command, profile, ref inputs);
        command.AddRange("-filter_complex", VideoFilters.Build(media.Video!, profile, null, burnedFile, logo));
        command.AddRange("-map", "[v]", "-an", "-frames:v", "1", "-c:v", "mjpeg", "-q:v", "3", "-pix_fmt", "yuvj420p", "-f", "image2pipe", "pipe:1");
        return command;
    }

    /// <summary>Saca unos subtítulos de texto de dentro del vídeo.</summary>
    public static IReadOnlyList<string> Extract(MediaFile media, SubtitleTrack subtitle, string output) =>
        [.. _quiet, "-y", "-progress", "pipe:1", "-nostats", "-i", media.Path, "-map", $"0:{subtitle.Stream}", output];

    /// <summary>La primera que sirva en el equipo; sin ninguna, el procesador.</summary>
    private static string[] ReadWith(Means means) => means.ReadsWithCard ? ["-hwaccel", "auto"] : [];

    private static int? AddLogo(List<string> command, ConvertProfile profile, ref int inputs)
    {
        if (profile.Watermark is not { } mark)
        {
            return null;
        }

        command.AddRange("-loop", "1", "-framerate", "25", "-i", mark.Image);
        return inputs++;
    }

    private static int IndexAfterInputs(List<string> command) => command.LastIndexOf("-i") + 2;

    private static IEnumerable<string> SubtitleArguments(OutputFormat format, IReadOnlyList<SubtitleTrack> kept)
    {
        if (kept.Count == 0)
        {
            return ["-sn"];
        }

        return kept.SelectMany((one, at) => (string[])
        [
            $"-c:s:{at}", format == OutputFormat.Mp4 ? "mov_text" : format == OutputFormat.Srt || one.Codec is "mov_text" or "vtt" ? "srt" : "copy",
            // Lo que va suelto al lado no lo dice dentro.
            .. one is { File: not null, Language: { } language } ? [$"-metadata:s:s:{at}", $"language={language}"] : (string[])[],
            $"-disposition:s:{at}", one.IsForced ? "forced" : at == 0 && one.IsDefault ? "default" : "0",
        ]);
    }
}
