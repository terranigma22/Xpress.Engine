using System.Globalization;
using System.Resources;

[assembly: NeutralResourcesLanguage("en")]

namespace Xpress.Engine.Copy.Internal;

/// <summary>Una razón: su código estable y su texto ya traducido.</summary>
internal readonly record struct Reason(ReasonCode Code, string Text);

/// <summary>
/// Los textos del engine en un idioma (<c>Resources/Strings*.resx</c>; el neutro es el inglés).
/// Todo texto sale de aquí por su código (<see cref="MessageCode"/> o <see cref="ReasonCode"/>).
/// El engine crea uno con <see cref="EngineOptions.Culture"/>, lo pasa a quien lo necesita y le
/// cambia el idioma en caliente (<see cref="CopyEngine.Culture"/>). Lo que no tiene engine a mano
/// (constructores de opciones, errores internos) usa <see cref="Current"/>.
/// </summary>
internal sealed class Texts
{
    // Solo lectura y sin estado: el lector de recursos, no un ajuste global.
    private static readonly ResourceManager Strings = new("Xpress.Engine.Copy.Resources.Strings", typeof(Texts).Assembly);

    // Las claves que una excepción del engine guarda en Exception.Data.
    internal const string MessageKey = "Xpress.Engine.Copy.MessageCode";
    internal const string ReasonKey = "Xpress.Engine.Copy.ReasonCode";
    internal const string ArgsKey = "Xpress.Engine.Copy.Args";

    private volatile CultureInfo _culture;

    public Texts(CultureInfo culture) => _culture = culture;

    /// <summary>Los textos de una cultura; null es la neutra (inglés).</summary>
    public static Texts For(CultureInfo? culture) => new(culture ?? CultureInfo.InvariantCulture);

    /// <summary>Los textos de <see cref="CultureInfo.CurrentUICulture"/>, como las excepciones de la BCL.</summary>
    public static Texts Current => new(CultureInfo.CurrentUICulture);

    /// <summary>El idioma; se puede cambiar en caliente (lo ya publicado no cambia).</summary>
    public CultureInfo Culture
    {
        get => _culture;
        set => _culture = value ?? CultureInfo.InvariantCulture;
    }

    public string Get(MessageCode code) => Text(code.ToString(), []);

    public string Format(MessageCode code, params object?[] args) => Text(code.ToString(), args);

    public static string KeyOf(ReasonCode code) => "Reason_" + code;

    /// <summary>La razón de un código, con su detalle si el texto lo lleva (<c>{0}</c>…).</summary>
    public Reason Reason(ReasonCode code, params object?[] args) => new(code, Text(KeyOf(code), args));

    /// <summary>La razón de un error: con su código si es del engine; si no, su mensaje tal cual.</summary>
    public Reason Reason(Exception error) => error switch
    {
        ReasonIOException own => Reason(own.Code, own.Args),
        _ when error.Data[ReasonKey] is ReasonCode code => Reason(code, ArgsOf(error)),
        _ when Errors.Permanent(error) is { } code => Reason(code),
        _ => new(ReasonCode.Other, error.Message),
    };

    /// <summary>
    /// Crea una excepción con el texto de <paramref name="code"/> y le deja el código y sus datos en
    /// <see cref="Exception.Data"/>, para que el cliente la reconozca o la traduzca.
    /// </summary>
    public E Error<E>(Func<string, E> create, MessageCode code, params object?[] args) where E : Exception
    {
        var error = create(Format(code, args));
        error.Data[MessageKey] = code;
        error.Data[ArgsKey] = args;
        return error;
    }

    /// <summary>Lo mismo con una razón (<see cref="ReasonCode"/>).</summary>
    public E Error<E>(Func<string, E> create, ReasonCode code, params object?[] args) where E : Exception
    {
        var error = create(Reason(code, args).Text);
        error.Data[ReasonKey] = code;
        error.Data[ArgsKey] = args;
        return error;
    }

    /// <summary>El mensaje de un error en este idioma si es del engine; si no, el suyo.</summary>
    public string Describe(Exception error)
    {
        if (error.Data[MessageKey] is MessageCode message) return Format(message, ArgsOf(error));
        if (error is ReasonIOException || error.Data[ReasonKey] is ReasonCode) return Reason(error).Text;
        return error.Message;
    }

    internal static object?[] ArgsOf(Exception error) => error.Data[ArgsKey] as object?[] ?? [];

    private string Text(string key, object?[] args)
    {
        var culture = _culture;
        var text = Strings.GetString(key, culture) ?? key;   // nunca lanza: si faltara, la clave
        return args.Length == 0 ? text : string.Format(culture, text, args);
    }
}

/// <summary>
/// Un error de E/S del engine con su código. Su <see cref="Exception.Message"/> va en la cultura del
/// hilo; el engine lo vuelve a traducir a la suya al convertirlo en razón.
/// </summary>
internal sealed class ReasonIOException : IOException
{
    public ReasonIOException(ReasonCode code, params object?[] args) : base(Texts.Current.Reason(code, args).Text)
    {
        Code = code;
        Args = args;
        Data[Texts.ReasonKey] = code;
        Data[Texts.ArgsKey] = args;
    }

    public ReasonCode Code { get; }
    public object?[] Args { get; }
}
