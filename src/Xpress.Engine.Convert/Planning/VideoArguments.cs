using System.Globalization;
using Xpress.Engine.Convert.Tools;

namespace Xpress.Engine.Convert.Planning;

/// <summary>Cómo se le pide a cada compresor la calidad, la tasa y el esfuerzo: cada uno lo llama a su manera.</summary>
internal static class VideoArguments
{
    /// <summary>En kilobits: el de la norma del DVD.</summary>
    private const int _dvdBuffer = 1835;

    public static IEnumerable<string> Of(VideoTrack video, ConvertProfile profile, Acceleration acceleration)
    {
        var codec = FormatRules.VideoOf(profile);
        if (codec == VideoCodec.Copy)
        {
            return ["-c:v", "copy"];
        }

        var wanted = profile.Video ?? new();
        return
        [
            "-c:v", Encoders.Of(codec, acceleration),
            .. EffortOf(wanted.Effort, codec, acceleration),
            .. Rates.Kbps(video, wanted, codec) is { } kbps
                ? Fixed(kbps, codec)
                : [.. ByQuality(wanted, codec, acceleration), .. Capped(Rates.Limit(video, wanted, codec), codec, acceleration)],
            .. KeyFrames(codec),
            .. Compatible(codec, profile.Format),
        ];
    }

    /// <summary>La calidad de 1 a 100 en la escala de x264: 70 es 22,5, donde ya no se nota la diferencia.</summary>
    public static double Crf(int quality) => 40 - Math.Clamp(quality, 1, 100) * 0.25;

    private static IEnumerable<string> EffortOf(Effort effort, VideoCodec codec, Acceleration acceleration) => (codec, acceleration) switch
    {
        (_, Acceleration.Nvidia) => ["-preset", Pick(effort, "p1", "p3", "p6")],
        (_, Acceleration.Intel) => ["-preset", Pick(effort, "veryfast", "veryfast", "slow")],
        (_, Acceleration.Amd) => ["-quality", Pick(effort, "speed", "speed", "quality")],
        (_, Acceleration.Apple) => [],
        // Medido: «medium» tarda el doble y, a la misma tasa, solo gana un punto de cien en VMAF.
        (VideoCodec.H264, _) => ["-preset", Pick(effort, "superfast", "veryfast", "slow")],
        (VideoCodec.Hevc, _) => ["-preset", Pick(effort, "ultrafast", "superfast", "slow")],
        // Medido: «trellis» se nota y casi no tarda más; lo demás tarda mucho más y apenas gana.
        _ when effort == Effort.Fast => [],
        _ when effort == Effort.Balanced => ["-trellis", "2"],
        (VideoCodec.Mpeg4, _) => ["-trellis", "2", "-cmp", "2", "-subcmp", "2", "-mbd", "rd"],
        _ => ["-trellis", "2", "-cmp", "2", "-subcmp", "2"],
    };

    private static IEnumerable<string> ByQuality(VideoProfile wanted, VideoCodec codec, Acceleration acceleration)
    {
        var quality = wanted.Quality;
        return (codec, acceleration) switch
        {
            (_, Acceleration.Nvidia) => ["-rc", "vbr", "-cq", Number(Crf(quality)), "-b:v", "0"],
            (_, Acceleration.Intel) => ["-global_quality", Number(Math.Round(Crf(quality)))],
            (_, Acceleration.Amd) => ["-rc", "cqp", "-qp_i", Number(Math.Round(Crf(quality))), "-qp_p", Number(Math.Round(Crf(quality)))],
            (_, Acceleration.Apple) => ["-q:v", Number(Math.Clamp(quality - 10, 1, 100))],
            // x265 da lo mismo con unos cuatro pasos más.
            (VideoCodec.Hevc, _) => ["-crf", Number(Crf(quality) + 4)],
            // Lo poco que pierde por ir deprisa se le devuelve en tasa.
            (VideoCodec.H264, _) => ["-crf", Number(Crf(quality) - (wanted.Effort == Effort.Balanced ? 1 : 0))],
            _ => ["-q:v", Number(Math.Round(2 + (100 - Math.Clamp(quality, 1, 100)) * 0.12))],
        };
    }

    /// <summary>Por calidad, sin pasar nunca de lo que traía. Los que no saben respetar las dos cosas, solo la calidad.</summary>
    private static IEnumerable<string> Capped(int? limit, VideoCodec codec, Acceleration acceleration) =>
        limit is { } most && codec is VideoCodec.H264 or VideoCodec.Hevc && acceleration is Acceleration.Off or Acceleration.Nvidia
            ? ["-maxrate", $"{most}k", "-bufsize", $"{most * 2}k"]
            : [];

    private static IEnumerable<string> Fixed(int kbps, VideoCodec codec) => codec is VideoCodec.Mpeg1 or VideoCodec.Mpeg2
        // Un reproductor de DVD lee a un ritmo fijo.
        ? ["-b:v", $"{kbps}k", "-minrate", $"{kbps}k", "-maxrate", $"{kbps}k", "-bufsize", $"{BufferOf(kbps, codec)}k"]
        : ["-b:v", $"{kbps}k", "-maxrate", $"{kbps * 3 / 2}k", "-bufsize", $"{kbps * 2}k"];

    /// <summary>Lo que se guarda por delante quien lo lee. En un DVD, más que esto no cabe y da tirones.</summary>
    private static int BufferOf(int kbps, VideoCodec codec) => codec == VideoCodec.Mpeg2 ? Math.Min(kbps * 2, _dvdBuffer) : kbps * 2;

    /// <summary>Lo que piden los televisores y los reproductores de mesa para abrirlo.</summary>
    private static IEnumerable<string> Compatible(VideoCodec codec, OutputFormat format) => codec switch
    {
        VideoCodec.Mpeg4 when format == OutputFormat.Avi => ["-bf", "0", "-vtag", "XVID"],
        VideoCodec.Hevc when format == OutputFormat.Mp4 => ["-tag:v", "hvc1"],
        _ => [],
    };

    /// <summary>Cada cuánto va una imagen entera. De serie son 12, y en eso se irían los kilobits que le faltan al resto.</summary>
    private static string[] KeyFrames(VideoCodec codec) => codec switch
    {
        VideoCodec.Mpeg4 => ["-g", "250"],
        // Un reproductor de discos no admite más.
        VideoCodec.Mpeg1 or VideoCodec.Mpeg2 => ["-g", "15"],
        _ => [],
    };

    private static string Pick(Effort effort, string fast, string balanced, string best) => effort switch
    {
        Effort.Fast => fast,
        Effort.Best => best,
        _ => balanced,
    };

    private static string Number(double number) => number.ToString(CultureInfo.InvariantCulture);
}
