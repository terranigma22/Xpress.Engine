using Xpress.Engine.Copy.Internal;

namespace Xpress.Engine.Copy;

/// <summary>
/// Reconoce las excepciones del engine por su código estable, sin mirar el texto. Para mostrarlas
/// en otro idioma: <see cref="CopyEngine.Describe(Exception)"/>.
/// </summary>
public static class EngineErrors
{
    /// <summary>El código del mensaje si la excepción es del engine (validación, explorador…); si no, null.</summary>
    public static MessageCode? MessageOf(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Data[Texts.MessageKey] as MessageCode?;
    }

    /// <summary>El código de la razón si es un error de copia del engine (origen cambiado, tamaño…); si no, null.</summary>
    public static ReasonCode? ReasonOf(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Data[Texts.ReasonKey] as ReasonCode?;
    }

    /// <summary>Los datos del mensaje (rutas, tamaños…), en el orden de sus marcadores <c>{0}</c>, <c>{1}</c>…</summary>
    public static IReadOnlyList<object?> ArgsOf(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return Texts.ArgsOf(error);
    }
}
