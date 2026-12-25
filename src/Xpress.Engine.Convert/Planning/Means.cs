namespace Xpress.Engine.Convert.Planning;

/// <summary>Con qué se hace un trabajo: quién comprime y quién lee el original.</summary>
/// <param name="ReadsWithCard">El original lo descomprime la tarjeta. Si no sabe con ese vídeo, FFmpeg sigue solo con el procesador.</param>
internal sealed record Means(Acceleration Encoder, bool ReadsWithCard)
{
    /// <summary>Todo con el procesador: siempre se puede.</summary>
    public static Means Plain { get; } = new(Acceleration.Off, ReadsWithCard: false);

    /// <summary>Los que le cuestan al procesador casi tanto como comprimir.</summary>
    private static readonly string[] _heavy = ["hevc", "av1", "vp9"];

    /// <param name="wanted">Lo pedido: sin tarjeta es sin ella para todo.</param>
    /// <param name="encoder">Quien va a comprimir.</param>
    public static Means Of(VideoTrack video, Acceleration wanted, Acceleration encoder) => new(encoder, wanted != Acceleration.Off && encoder switch
    {
        // Medido en un Mac: H.264 lo lee antes el procesador, también cuando comprime la tarjeta.
        Acceleration.Off or Acceleration.Apple => _heavy.Contains(video.Codec),
        _ => true,
    });
}
