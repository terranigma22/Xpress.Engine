namespace Xpress.Engine.Copy;

/// <summary>
/// La hora del engine. Todo lo que mide tiempo (velocidad, sondas, diario, índice) la lee de aquí.
/// Se puede sustituir con <see cref="EngineServices.Clock"/>, por ejemplo para pruebas.
/// </summary>
public interface IClock
{
    /// <summary>La hora actual en UTC.</summary>
    DateTime UtcNow { get; }
}

/// <summary>El reloj del sistema: <see cref="DateTime.UtcNow"/>. Es el valor por defecto.</summary>
public sealed class SystemClock : IClock
{
    /// <summary>La instancia única: no tiene estado.</summary>
    public static SystemClock Instance { get; } = new();

    private SystemClock()
    {
    }

    public DateTime UtcNow => DateTime.UtcNow;
}
