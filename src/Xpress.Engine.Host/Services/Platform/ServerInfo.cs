namespace Xpress.Engine.Server.Services;

/// <summary>Datos del proceso del servidor: cuándo se abrió.</summary>
public sealed class ServerInfo
{
    /// <summary>Hora local en que el servidor quedó listo (se crea al arrancar el engine).</summary>
    public DateTime StartedAt { get; } = DateTime.Now;
}
