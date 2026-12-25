using System.Globalization;

namespace Xpress.Engine.Convert.Planning;

/// <summary>Todo lo que se le hace a la imagen, en orden: el tamaño, corregir el color, los subtítulos y la marca.</summary>
internal static class VideoFilters
{
    /// <summary>Los colores de un vídeo HDR, a los de una pantalla normal.</summary>
    private const string _toNormalColors =
        "zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv";

    private const int _boxMargin = 3;

    /// <param name="burned">El fichero de texto que se pega, junto a la orden; null si no hay o son dibujos.</param>
    /// <param name="logoInput">Qué entrada es la marca; null, no hay.</param>
    /// <returns>El filtro entero; el resultado se llama <c>[v]</c>.</returns>
    public static string Build(VideoTrack video, ConvertProfile profile, SubtitleTrack? burned, string? burnedFile, int? logoInput)
    {
        var wanted = profile.Video ?? new();
        var size = FrameSize.Of(video, wanted);
        // El color, después: corregirlo cuesta según los puntos que haya, y en 4K es lo que más tarda de todo.
        List<string> steps = [$"scale={size.Width}:{size.Height}{(wanted.Effort == Effort.Fast ? "" : ":flags=lanczos")}"];
        if (video.IsHdr)
        {
            steps.Add(_toNormalColors);
        }

        if (size.HasBars)
        {
            steps.Add($"pad={size.FullWidth}:{size.FullHeight}:(ow-iw)/2:(oh-ih)/2");
        }

        steps.Add(wanted.Aspect is { } aspect ? $"setdar={aspect.Replace(':', '/')}" : "setsar=1");
        if (Rates.Frames(video, wanted, FormatRules.VideoOf(profile)) is { } frames)
        {
            steps.Add($"fps={frames.ToString("0.#####", CultureInfo.InvariantCulture)}");
        }

        if (burnedFile is not null)
        {
            steps.Add($"subtitles={burnedFile}{StyleOf(profile.Subtitles?.Style, burnedFile)}");
        }

        steps.Add("format=yuv420p");

        // Los subtítulos en dibujos se ponen antes de cambiar el tamaño: están hechos para la imagen original.
        var start = burned is { IsImage: true } ? $"[0:{video.Stream}][0:{burned.Stream}]overlay=(W-w)/2:H-h," : $"[0:{video.Stream}]";
        var image = start + string.Join(',', steps);
        if (profile.Watermark is not { } mark || logoInput is null)
        {
            return $"{image}[v]";
        }

        var (prepare, overlay) = WatermarkFilter.Of(mark, $"[{logoInput}:v]", size.FullWidth);
        return $"{image}[clean];{prepare}[logo];[clean][logo]{overlay},format=yuv420p[v]";
    }

    /// <summary>Unos subtítulos con su propio estilo (ASS) lo conservan mientras no se pida otro.</summary>
    private static string StyleOf(SubtitleStyle? style, string file)
    {
        if (style is null && file.EndsWith(".ass", StringComparison.Ordinal))
        {
            return "";
        }

        style ??= new SubtitleStyle();
        List<string> parts =
        [
            $"FontSize={style.Size}", $"Bold={(style.IsBold ? 1 : 0)}", $"PrimaryColour={ColorOf(style.Color)}", $"OutlineColour={ColorOf(style.OutlineColor)}",
            $"Outline={style.Outline}", $"MarginV={style.Margin}", .. BackOf(style),
        ];
        // El nombre de una letra acaba dentro de la orden: solo lo que puede llevar un nombre.
        if (style.Font is { } font)
        {
            parts.Insert(0, $"FontName={string.Concat(font.Where(letter => char.IsLetterOrDigit(letter) || letter is ' ' or '-'))}");
        }

        return $":force_style='{string.Join(',', parts)}'";
    }

    /// <summary>Lo de detrás de la letra. En una caja (4), la sombra es lo que la caja sobresale.</summary>
    private static string[] BackOf(SubtitleStyle style) => style.Background is { } background
        ? ["BorderStyle=4", $"BackColour={ColorOf(background, style.BackgroundOpacity)}", $"Shadow={_boxMargin}"]
        : ["BorderStyle=1", "BackColour=&H00000000", $"Shadow={style.Shadow}"];

    /// <summary>De «#RRGGBB» a como lo escribe ASS: al revés, y delante lo que deja ver.</summary>
    private static string ColorOf(string color, int opacity = 100) =>
        $"&H{255 - (255 * opacity / 100):X2}{color[5..7]}{color[3..5]}{color[1..3]}".ToUpperInvariant();
}
