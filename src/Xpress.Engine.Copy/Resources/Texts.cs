using System.Globalization;
using System.Resources;

[assembly: NeutralResourcesLanguage("en")]

namespace Xpress.Engine.Copy.Internal;

/// <summary>Una razón: su código estable y su texto ya traducido.</summary>
internal readonly record struct Reason(ReasonCode Code, string Text);

/// <summary>
/// Los textos del engine en un idioma (<c>Resources/Strings*.resx</c>; el neutro es el inglés).
/// El engine crea uno con <see cref="EngineOptions.Culture"/> y lo pasa a quien lo necesita. Lo que
/// no tiene engine a mano (constructores de opciones, errores internos) usa <see cref="Current"/>.
/// </summary>
internal sealed class Texts(CultureInfo culture)
{
    // Solo lectura y sin estado: el lector de recursos, no un ajuste global.
    private static readonly ResourceManager Strings = new("Xpress.Engine.Copy.Resources.Strings", typeof(Texts).Assembly);

    /// <summary>Los textos de una cultura; null es la neutra (inglés).</summary>
    public static Texts For(CultureInfo? culture) => new(culture ?? CultureInfo.InvariantCulture);

    /// <summary>Los textos de <see cref="CultureInfo.CurrentUICulture"/>, como las excepciones de la BCL.</summary>
    public static Texts Current => new(CultureInfo.CurrentUICulture);

    public CultureInfo Culture { get; } = culture;

    /// <summary>El texto de una clave; si faltara, la propia clave (nunca lanza).</summary>
    public string Get(string key) => Strings.GetString(key, Culture) ?? key;

    public string Format(string key, params object?[] args) => string.Format(Culture, Get(key), args);

    public static string KeyOf(ReasonCode code) => "Reason_" + code;

    /// <summary>La razón de un código, con su detalle si el texto lo lleva (<c>{0}</c>…).</summary>
    public Reason Reason(ReasonCode code, params object?[] args) => new(code, Format(KeyOf(code), args));

    /// <summary>La razón de un error: con su código si es del engine; si no, su mensaje tal cual.</summary>
    public Reason Reason(Exception error) => error switch
    {
        ReasonIOException own => Reason(own.Code, own.Args),
        _ when Errors.Permanent(error) is { } code => Reason(code),
        _ => new(ReasonCode.Other, error.Message),
    };
}

/// <summary>
/// Un error de E/S del engine con su código. Su <see cref="Exception.Message"/> va en la cultura del
/// hilo; el engine lo vuelve a traducir a la suya al convertirlo en razón.
/// </summary>
internal sealed class ReasonIOException(ReasonCode code, params object?[] args)
    : IOException(Texts.Current.Reason(code, args).Text)
{
    public ReasonCode Code { get; } = code;
    public object?[] Args { get; } = args;
}
