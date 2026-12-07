namespace Xpress.Engine.Server.Services;

/// <summary>Atajos sobre el engine que usan varios endpoints.</summary>
public static class EngineExtensions
{
    /// <summary>El destino con ese id, o null si no existe.</summary>
    public static Target? FindTarget(this CopyEngine engine, int id) => engine.Targets.FirstOrDefault(t => t.Id == id);
}
